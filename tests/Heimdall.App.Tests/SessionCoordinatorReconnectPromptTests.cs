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

using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.ViewModels;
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
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions
            .Any(tab => string.Equals(tab.Status, status, StringComparison.Ordinal)));
        return harness.Main.Connection.ActiveSessions
            .First(tab => string.Equals(tab.Status, status, StringComparison.Ordinal));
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

        string expected = harness.Main.GetLocalizer().Format(key, ExecutionTrustDescriber.Visible(server.DisplayName));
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
            ExecutionTrustDescriber.Visible(snapshot.DisplayName));
        SessionTabViewModel kept = await WaitForTabWithStatusAsync(harness, expected);

        Assert.True(kept.IsAdHoc);
        Assert.True(kept.HasFailureDetails);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    // The SFTP pane beside an automatically reconnected session asks nothing either: it is marked,
    // and when it needed a question it stays as a failed pane (with its own Reconnect) instead of
    // vanishing. Mutants: the companion is not marked (an automatic reconnect opens its dialogs);
    // the pane is removed instead of failed.
    [Fact]
    public async Task AutoReconnect_TheSftpCompanion_IsMarkedAndFailsWithItsReason()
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
        recorder.SignInNeeded = true;
        sftp.Result.SetResult(new ConnectionResult(false, "generic refusal", null));

        await WaitUntilAsync(() => companion.HasFailureDetails);
        string expected = harness.Main.GetLocalizer().Format(
            "StatusSessionReconnectNeedsSignIn",
            ExecutionTrustDescriber.Visible(server.DisplayName));

        Assert.False(companion.IsPendingCompanion);
        Assert.Equal(expected, companion.FailureDetails?.Detail);
        Assert.Same(companion, ((SplitContainerModel)tab.RootContent).Second);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }
}
