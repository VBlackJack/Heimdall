/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// An automatic reconnect never opens a sign-in, agent or host key question: the attempt refuses
/// it, the chain stops, and the tab left behind says which question is waiting. A reconnect the
/// user asked for is unchanged.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private static void NotePrompt(BackgroundPromptRecorder recorder, string kind)
    {
        switch (kind)
        {
            case "SignIn":
                recorder.SignInNeeded = true;
                break;
            case "AgentConfirm":
                recorder.AgentConfirmNeeded = true;
                break;
            case "HostKeyUnknown":
                recorder.HostKeyUnknown = true;
                break;
            case "HostKeyChanged":
                recorder.HostKeyChanged = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private static async Task<SessionTabViewModel> WaitForTabWithStatusAsync(TestHarness harness, string status)
    {
        // The coordinator adds the tab from another thread, so the live collection can change
        // under an enumeration: take the snapshot inside the poll and retry until the timeout.
        SessionTabViewModel? found = null;
        await WaitUntilAsync(() =>
        {
            try
            {
                found = harness.Main.Connection.ActiveSessions.ToArray()
                    .FirstOrDefault(tab => string.Equals(tab.Status, status, StringComparison.Ordinal));
                return found is not null;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        });
        return found!;
    }

    // Mutants: no recorder on an automatic attempt (the gate is not set); the chain goes on after
    // a needed prompt (a second attempt is scheduled); an attempt that would stay silent is not
    // promoted to a failed tab (no tab); the generic message is not replaced by the reason.
    [Theory]
    [InlineData("SignIn", "StatusSessionReconnectNeedsSignIn")]
    [InlineData("AgentConfirm", "StatusSessionReconnectNeedsAgentConfirm")]
    [InlineData("HostKeyUnknown", "StatusSessionReconnectHostKeyNeedsConfirmation")]
    [InlineData("HostKeyChanged", "StatusSessionReconnectHostKeyChanged")]
    public async Task AutoReconnect_ANeededPrompt_StopsTheChainAndLeavesATabWithTheReason(string kind, string key)
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await handler.Started.Task.WaitAsync(TestTimeout);
        BackgroundPromptRecorder recorder = Assert.IsType<BackgroundPromptRecorder>(
            BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        NotePrompt(recorder, kind);
        handler.Result.SetResult(new ConnectionResult(false, "generic refusal", null));

        string expected = harness.Main.GetLocalizer().Format(key, BackgroundPrompts.NameFor(server));
        SessionTabViewModel failed = await WaitForTabWithStatusAsync(harness, expected);
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(0, scheduler.ScheduledCount);
        Assert.True(failed.HasFailureDetails);
        Assert.NotEqual("generic refusal", failed.Status);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    // A failure that asked nothing keeps the retry behaviour. Mutant: the chain stops on every
    // failure (no second attempt is scheduled).
    [Fact]
    public async Task AutoReconnect_AFailureThatAskedNothing_StillSchedulesTheNextAttempt()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(new ConnectionResult(false, "refused", null));

        ScheduledReconnectDelay next = await scheduler.TakeAsync();
        Assert.Equal(1, scheduler.ScheduledCount);
        next.Release();
    }

    // A click on Reconnect is an ordinary connect: no mark, so every question may open. Mutant:
    // the manual reconnect is run as a background one (the gate is set).
    [Fact]
    public async Task ManualReconnect_CarriesNoBackgroundMark()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        handler.Result.SetResult(SuccessWithTerminalSession());
        BulkConnectOutcome first = await harness.RunPipelineAsync(server, "session-ssh-prompt-first").WaitAsync(TestTimeout);
        Assert.Equal(BulkConnectOutcomeStatus.Success, first.Status);
        SessionTabViewModel oldTab = Assert.Single(harness.Main.Connection.ActiveSessions);
        harness.ResetHandler("SSH");

        harness.Main.Session.ReconnectSession(oldTab);

        await handler.Started.Task.WaitAsync(TestTimeout);
        Assert.Null(BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        handler.Result.SetResult(SuccessWithTerminalSession());
    }

    // A quick-connect tab has no inventory row: an automatic reconnect that needs a question
    // leaves the tab in place with the reason (and its interactive Reconnect). Mutants: the
    // ad-hoc automatic reconnect stays interactive (no mark); it leaves no tab.
    [Fact]
    public async Task AutoReconnect_OfAQuickConnectTab_KeepsTheTabWithTheReason()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        ServerProfileDto snapshot = harness.CreateServer("SSH");
        snapshot.Id = "adhoc-ssh-demo.example.com";
        SessionTabViewModel source = harness.Main.Connection.AddSession(
            snapshot.Id,
            snapshot.DisplayName,
            snapshot.ConnectionType);
        source.MarkAsAdHoc(snapshot);

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await handler.Started.Task.WaitAsync(TestTimeout);
        BackgroundPromptRecorder recorder = Assert.IsType<BackgroundPromptRecorder>(
            BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        recorder.SignInNeeded = true;
        handler.Result.SetResult(new ConnectionResult(false, "generic refusal", null));

        string expected = harness.Main.GetLocalizer().Format(
            "StatusSessionReconnectNeedsSignIn",
            BackgroundPrompts.NameFor(snapshot));
        SessionTabViewModel kept = await WaitForTabWithStatusAsync(harness, expected);

        Assert.True(kept.IsAdHoc);
        Assert.True(kept.HasFailureDetails);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    // The SFTP pane beside an automatically reconnected session asks nothing either: it is marked,
    // and when it needed a question it stays as a failed pane (with its own Reconnect) instead of
    // vanishing. Mutants: the companion is not marked (an automatic reconnect opens its dialogs);
    // the pane is removed instead of failed.
    [Theory]
    [InlineData("SignIn", "StatusSessionReconnectNeedsSignIn")]
    [InlineData("HostKeyChanged", "StatusSessionReconnectHostKeyChanged")]
    public async Task AutoReconnect_TheSftpCompanion_IsMarkedAndFailsWithItsReason(string kind, string key)
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await harness.Main.ReloadConfigurationAsync(CompanionSettings());
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ControlledProtocolHandler sftp = harness.GetHandler("SFTP");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await ssh.Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel tab = harness.Main.Connection.ActiveSessions.Single();
        SessionPaneModel companion = CompanionOf(tab);
        ssh.Result.SetResult(SuccessWithTerminalSession());

        await sftp.Started.Task.WaitAsync(TestTimeout);
        BackgroundPromptRecorder recorder = Assert.IsType<BackgroundPromptRecorder>(
            BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(sftp.LastServer)));
        NotePrompt(recorder, kind);
        sftp.Result.SetResult(new ConnectionResult(false, "generic refusal", null));

        await WaitUntilAsync(() => companion.HasFailureDetails);
        string expected = harness.Main.GetLocalizer().Format(key, BackgroundPrompts.NameFor(server));
        Assert.Equal(expected, companion.Status);

        Assert.False(companion.IsPendingCompanion);
        Assert.Equal(expected, companion.FailureDetails?.Detail);
        Assert.Same(companion, ((SplitContainerModel)tab.RootContent).Second);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    private static void RaiseHostReconnect(
        TestHarness harness,
        SessionTabViewModel tab,
        SessionPaneModel pane,
        ReconnectRequestContext context)
    {
        MethodInfo handler = typeof(SessionCoordinator).GetMethod(
            "OnHostReconnectRequested",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        EmbeddedSessionManager.ForwardReconnectRequest(
            tab,
            context,
            (t, _, _) => handler.Invoke(harness.Main.Session, [t, pane]));
    }

    private static (SessionTabViewModel Tab, SessionPaneModel Pane) AddSplitSshTab(
        TestHarness harness,
        ServerProfileDto server)
    {
        SessionTabViewModel tab = harness.Main.Connection.AddSession("ssh-split-session", server.DisplayName, "SSH");
        tab.OriginalServerId = server.Id;
        SessionPaneModel first = tab.PrimaryPane;
        first.ServerId = "ssh-split-session";
        first.OriginalServerId = server.Id;
        first.ConnectionType = "SSH";
        first.HostControl = new object();
        SessionPaneModel second = new()
        {
            PaneId = "ssh-split-pane",
            ServerId = "ssh-split-session-2",
            OriginalServerId = server.Id,
            ConnectionType = "SSH",
            Title = "SSH",
            HostControl = new object(),
        };
        tab.RootContent = new SplitContainerModel
        {
            First = first,
            Second = second,
            Orientation = SplitOrientation.Vertical,
        };
        return (tab, second);
    }

    // An SSH pane in a split reconnects through the pane path, which used to drop the request's
    // automatic flag. An automatic one now carries the mark and, when it needed a question, the
    // pane fails with the reason. Mutant: the request context is discarded again.
    [Fact]
    public async Task AutoReconnect_OfASplitSshPane_IsMarkedAndFailsWithItsReason()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));

        await handler.Started.Task.WaitAsync(TestTimeout);
        BackgroundPromptRecorder recorder = Assert.IsType<BackgroundPromptRecorder>(
            BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        recorder.HostKeyChanged = true;
        handler.Result.SetResult(new ConnectionResult(false, "generic refusal", null));

        await WaitUntilAsync(() => pane.HasFailureDetails);
        string expected = harness.Main.GetLocalizer().Format(
            "StatusSessionReconnectHostKeyChanged",
            BackgroundPrompts.NameFor(server));
        Assert.Equal(expected, pane.Status);
        Assert.Equal(expected, pane.FailureDetails?.Detail);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    // A pane reconnect asked for while the vault is locked waits for the unlock and keeps what
    // started it: an automatic one is still marked when it runs, a manual one is not. Mutant: the
    // automatic flag is dropped when the request is deferred.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeferredSplitPaneReconnect_KeepsItsAutomaticMarkAfterTheUnlock(bool automatic)
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        harness.Main.IsWorkspaceLocked = true;

        RaiseHostReconnect(
            harness,
            tab,
            pane,
            automatic ? ReconnectRequestContext.Automatic(1, 3) : ReconnectRequestContext.Manual);

        Assert.False(handler.Started.Task.IsCompleted);
        harness.Main.IsWorkspaceLocked = false;
        harness.Main.Session.ResumeDeferredReconnects();

        await handler.Started.Task.WaitAsync(TestTimeout);
        BackgroundPromptRecorder? mark = BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer));
        Assert.Equal(automatic, mark is not null);
        handler.Result.SetResult(SuccessWithTerminalSession());
    }

    // The same pane reconnected by a click is an ordinary connect. Mutant: every pane reconnect
    // is marked.
    [Fact]
    public async Task ManualReconnect_OfASplitSshPane_IsNotMarked()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Manual);

        await handler.Started.Task.WaitAsync(TestTimeout);
        Assert.Null(BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        handler.Result.SetResult(SuccessWithTerminalSession());
    }

    // A click on Reconnect opens the companion like any connect: no mark on it. Mutant: the
    // companion is marked whatever started the session.
    [Fact]
    public async Task ManualReconnect_TheSftpCompanion_IsNotMarked()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await harness.Main.ReloadConfigurationAsync(CompanionSettings());
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ControlledProtocolHandler sftp = harness.GetHandler("SFTP");

        harness.Main.Session.ReconnectSession(source);

        await ssh.Started.Task.WaitAsync(TestTimeout);
        ssh.Result.SetResult(SuccessWithTerminalSession());
        await sftp.Started.Task.WaitAsync(TestTimeout);

        Assert.Null(BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(sftp.LastServer)));
        sftp.Result.SetResult(new ConnectionResult(false, "stop here", null));
    }

    // The overlay's Reconnect of a quick-connect tab is a manual request: no mark. Mutant: the
    // ad-hoc route reconnects automatically whatever the request says.
    [Fact]
    public async Task ManualReconnect_OfAQuickConnectTab_IsNotMarked()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        ServerProfileDto snapshot = harness.CreateServer("SSH");
        snapshot.Id = "adhoc-ssh-demo.example.com";
        SessionTabViewModel source = harness.Main.Connection.AddSession(
            snapshot.Id,
            snapshot.DisplayName,
            snapshot.ConnectionType);
        source.MarkAsAdHoc(snapshot);
        Action<SessionTabViewModel, string, string> callback = Assert.IsType<Action<SessionTabViewModel, string, string>>(
            harness.EmbeddedSessionManager.ReconnectRequestedCallback);

        EmbeddedSessionManager.ForwardReconnectRequest(source, ReconnectRequestContext.Manual, callback);

        await handler.Started.Task.WaitAsync(TestTimeout);
        Assert.Null(BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        handler.Result.SetResult(SuccessWithTerminalSession());
    }

    // A profile with no display name is named by its host in the sentence, as the connected
    // status does. Mutant: the empty display name is used.
    [Fact]
    public void ABlankDisplayName_IsReplacedByTheHostInTheSentence()
    {
        ServerProfileDto profile = new() { DisplayName = "  ", RemoteServer = "host.example.test" };

        Assert.Equal("host.example.test", BackgroundPrompts.NameFor(profile));
    }
}
