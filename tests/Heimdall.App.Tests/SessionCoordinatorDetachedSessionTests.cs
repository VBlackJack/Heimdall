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

using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Sessions detached to their own window, and scheduled connections that come due behind a locked
/// workspace, driven through the real shell.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    // ── Split panes ──────────────────────────────────────────────────

    // Without the wiring a pane silently goes back to connecting with no vault or shared password.
    [Fact]
    public void Panes_AreWiredToThePaneCredentials()
    {
        using TestHarness harness = TestHarness.Create();

        Assert.NotNull(harness.Main.Split.PreparePaneCredentials);
    }

    // ── Broadcast ────────────────────────────────────────────────────

    [Fact]
    public void Broadcast_CurrentTab_FromADetachedWindow_ReachesNobody()
    {
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(sessionWindows: DetachedWindows(detached));
        SessionTabViewModel away = harness.Main.Connection.AddSession("away", "Away", "SSH");
        SessionTabViewModel shown = harness.Main.Connection.AddSession("shown", "Shown", "SSH");
        harness.Main.Connection.RemoveFromStrip(away);
        detached.Add(away);
        harness.Main.Connection.ActiveSession = shown;
        object typedIn = UninitializedTerminal();
        away.HostControl = typedIn;
        shown.HostControl = UninitializedTerminal();

        Assert.Empty(ResolveBroadcastTargets(harness, typedIn));
        Assert.Empty(ResolveBroadcastTargets(harness, UninitializedTerminal()));
        Assert.Same(shown.PrimaryPane, Assert.Single(ResolveBroadcastTargets(harness, sender: null)));

        away.HostControl = null;
        shown.HostControl = null;
    }

    [Fact]
    public void Broadcast_CurrentTab_FollowsTheTabOfTheSenderNotTheSelectedOne()
    {
        using TestHarness harness = TestHarness.Create();
        SessionTabViewModel typing = harness.Main.Connection.AddSession("typing", "Typing", "SSH");
        SessionTabViewModel other = harness.Main.Connection.AddSession("other", "Other", "SSH");
        harness.Main.Connection.ActiveSession = other;
        object typedIn = UninitializedTerminal();
        typing.HostControl = typedIn;
        other.HostControl = UninitializedTerminal();

        Assert.Empty(ResolveBroadcastTargets(harness, typedIn));

        typing.HostControl = null;
        other.HostControl = null;
    }

    [Theory]
    [InlineData(BroadcastScope.CurrentTab, false)]
    [InlineData(BroadcastScope.AllTabs, true)]
    [InlineData(BroadcastScope.SelectedPanes, true)]
    public void Broadcast_DetachedBadge_ShowsOnlyWhereWhatIsTypedIsSent(BroadcastScope scope, bool expected)
        => Assert.Equal(expected, Heimdall.App.ViewModels.Session.SessionCoordinator.ShowsBroadcastBadgeWhenDetached(scope));

    [Fact]
    public void Broadcast_ResettingTheTargets_ClearsTheDetachedSessionsToo()
    {
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(sessionWindows: DetachedWindows(detached));
        SessionTabViewModel away = new() { ServerId = "away", IsBroadcastTarget = true };
        away.PrimaryPane.IsBroadcastTarget = true;
        detached.Add(away);

        typeof(Heimdall.App.ViewModels.Session.SessionCoordinator)
            .GetMethod("ResetBroadcastTargets", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(harness.Main.Session, null);

        Assert.False(away.PrimaryPane.IsBroadcastTarget);
        Assert.False(away.IsBroadcastTarget);
    }

    // ── Detached sessions ────────────────────────────────────────────

    [Fact]
    public void DetachingATab_AnnouncesTheDetachedSessionsOnceTheWindowExists()
    {
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(
            sessionWindows: new SessionWindowService((tab, _) => detached.Add(tab), () => detached));
        SessionTabViewModel tab = harness.Main.Connection.AddSession("moving", "Moving", "SSH");
        tab.HostControl = new object();
        List<int> seen = [];
        harness.Main.Connection.DetachedSessionsChanged += () => seen.Add(detached.Count);

        harness.Main.Connection.SessionWindows.DetachSessionToFloatingWindow(tab, harness.Main);

        Assert.Equal([1], seen);
    }

    [Fact]
    public async Task ClosingATunnel_AsksAboutTheDetachedSessionsOnIt()
    {
        const int LocalPort = 45871;
        const string SessionId = "detached-on-tunnel";
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(sessionWindows: DetachedWindows(detached));
        SessionTabViewModel tab = new() { ServerId = SessionId };
        detached.Add(tab);
        harness.StateMachine.TryTransition(SessionId, ConnectionState.Initializing);
        harness.StateMachine.SetTunnelInfo(SessionId, LocalPort, processId: 1);
        TunnelInfo tunnel = new("gateway", LocalPort, "target.internal", 22, DateTime.UtcNow, true);
        Assert.True(harness.TunnelManager.TryRegisterExternalTunnel(tunnel, new TrackingDisposable(), () => true));
        harness.DialogService.ConfirmResult = false;

        await harness.Main.Tunnels.CloseCommand.ExecuteAsync(tunnel);

        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.True(harness.TunnelManager.HasTunnel(LocalPort));
    }

    [Fact]
    public async Task Ssh_DetachedWhileConnecting_AttachesToTheDetachedTab()
    {
        (TestHarness harness, SessionTabViewModel tab, Task<bool> connect) = await StartDetachedSshConnectAsync();
        using (harness)
        {
            harness.GetHandler("SSH").Result.SetResult(SuccessWithTerminalSession());
            await connect.WaitAsync(TestTimeout);

            Assert.Empty(harness.Main.Connection.ActiveSessions);
            Assert.Equal(1, harness.EmbeddedSessionManager.AttachSshSessionCalls);
            Assert.Equal(SessionStatusTokens.Connected, tab.Status);
        }
    }

    [Fact]
    public async Task Ssh_DetachedWhileConnecting_AFailureClosesTheDetachedTab()
    {
        (TestHarness harness, SessionTabViewModel tab, Task<bool> connect) = await StartDetachedSshConnectAsync();
        using (harness)
        {
            harness.GetHandler("SSH").Result.SetResult(new ConnectionResult(false, "refused", null));
            await connect.WaitAsync(TestTimeout);
            await WaitUntilAsync(() => tab.IsClosed);

            Assert.True(tab.IsClosed);
        }
    }

    [Fact]
    public void CloseFailedMaterialization_ClosesADetachedTab()
    {
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(sessionWindows: DetachedWindows(detached));
        SessionTabViewModel tab = new() { ServerId = "detached" };
        detached.Add(tab);

        harness.Main.Connection.CloseFailedMaterialization(tab);

        Assert.True(tab.IsClosed);
    }

    [Fact]
    public async Task EditProfileButton_AdHocInADetachedWindow_OpensTheSessionDialog()
    {
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(sessionWindows: DetachedWindows(detached));
        ServerProfileDto snapshot = harness.CreateServer("SSH");
        snapshot.Id = "adhoc-ssh-demo.example.com";
        SessionTabViewModel source = harness.Main.Connection.AddSession(snapshot.Id, snapshot.DisplayName, "SSH");
        source.MarkAsAdHoc(snapshot);
        harness.Main.Connection.RemoveFromStrip(source);
        detached.Add(source);

        harness.EmbeddedSessionManager.EditServerRequestedCallback!(source.ProfileLookupServerId);

        Assert.NotNull(await harness.DialogService.ServerDialogShown.Task.WaitAsync(TestTimeout));
    }

    [Fact]
    public async Task CloseQuestion_NamesTheTabAsTheUserRenamedIt()
    {
        using TestHarness harness = TestHarness.Create();
        SessionTabViewModel tab = harness.Main.Connection.AddSession("renamed", "Profile name", "SSH");
        tab.Status = SessionStatusTokens.Connected;
        tab.CustomTitle = "Renamed by me";
        harness.DialogService.ConfirmResult = false;

        await harness.Main.Connection.CloseSessionAsync(tab, DisconnectReason.TabClose);

        Assert.Contains("Renamed by me", harness.DialogService.LastConfirmMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitPalette_ListsAMergeSourceUnderTheNameOfItsTab()
    {
        using TestHarness harness = TestHarness.Create();
        SessionTabViewModel source = harness.Main.Connection.AddSession("source", "Profile name", "SSH");
        source.HostControl = new object();
        source.CustomTitle = "Renamed by me";
        SessionTabViewModel target = harness.Main.Connection.AddSession("target", "Profile name", "SSH");

        harness.Main.CommandPalette.OpenSplit(target, SplitOrientation.Vertical);

        Assert.Contains(
            harness.Main.CommandPalette.Results,
            item => item.Id == "session-source"
                && item.DisplayName.Contains("Renamed by me", StringComparison.Ordinal));
    }

    [Fact]
    public void SplitPalette_TellsApartTwoTabsOfOneName()
    {
        using TestHarness harness = TestHarness.Create();
        SessionTabViewModel first = harness.Main.Connection.AddSession("first", "Profile name", "SSH");
        first.HostControl = new object();
        SessionTabViewModel second = harness.Main.Connection.AddSession("second", "Profile name", "SSH");
        second.HostControl = new object();
        SessionTabViewModel target = harness.Main.Connection.AddSession("target", "Target", "SSH");

        harness.Main.CommandPalette.OpenSplit(target, SplitOrientation.Vertical);

        string[] merges = harness.Main.CommandPalette.Results
            .Where(item => item.Id.StartsWith("session-", StringComparison.Ordinal))
            .Select(item => item.DisplayName)
            .ToArray();
        Assert.Equal(2, merges.Distinct().Count());
    }

    [Fact]
    public async Task QuickConnect_WhenTheViewCannotBeCreated_ClosesTheSessionAndTheTab()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        FakeTerminalSession terminal = new();
        handler.Result.SetResult(new ConnectionResult(true, null, new TerminalSessionResult(terminal)));
        harness.EmbeddedSessionManager.CreateHostControlBehavior =
            (_, _) => throw new InvalidOperationException("no view");
        ServerItemViewModel typed = new()
        {
            Id = "adhoc-ssh-demo.example.com",
            DisplayName = "admin@demo.example.com",
            RemoteServer = "demo.example.com",
            ConnectionType = "SSH",
        };
        Task connect = (Task)harness.Main.CommandPalette.GetType()
            .GetMethod("ConnectAdHocAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(harness.Main.CommandPalette, [typed])!;

        await Record.ExceptionAsync(() => connect.WaitAsync(TestTimeout));

        Assert.Empty(harness.Main.Connection.ActiveSessions);
        Assert.True(terminal.DisposeCount > 0);
        Assert.Equal(harness.Main.GetLocalizer()["ErrorConnectionFailed"], harness.Main.StatusText);
    }

    // ── Scheduled connections behind the lock ────────────────────────

    [Fact]
    public async Task ScheduledTask_DueWhileLocked_RunsOnceAfterTheUnlock()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        ScheduledTaskDto task = await SeedScheduledTaskAsync(harness);
        harness.Main.IsWorkspaceLocked = true;

        await RunDueTaskAsync(harness, task);
        await RunDueTaskAsync(harness, task);

        Assert.Equal(0, handler.ConnectCount);

        harness.Main.IsWorkspaceLocked = false;
        Task resume = harness.Main.Scheduled.ResumeTasksDeferredWhileLockedAsync();
        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SuccessWithTerminalSession());
        await resume.WaitAsync(TestTimeout);
        await harness.Main.Scheduled.ResumeTasksDeferredWhileLockedAsync();

        Assert.Equal(1, handler.ConnectCount);
        Assert.NotNull(task.LastRun);
        Assert.Equal(
            harness.Main.GetLocalizer().Format("StatusScheduledTasksResumedOne", 1),
            harness.Main.StatusText);
    }

    [Fact]
    public async Task ScheduledTask_DisabledWhileLocked_DoesNotRunAfterTheUnlock()
    {
        using TestHarness harness = TestHarness.Create();
        ScheduledTaskDto task = await SeedScheduledTaskAsync(harness);
        harness.Main.IsWorkspaceLocked = true;
        await RunDueTaskAsync(harness, task);
        task.Enabled = false;

        harness.Main.IsWorkspaceLocked = false;
        await harness.Main.Scheduled.ResumeTasksDeferredWhileLockedAsync().WaitAsync(TestTimeout);

        Assert.Equal(0, harness.GetHandler("SSH").ConnectCount);
    }

    [Fact]
    public async Task ScheduledTask_WhoseServerIsGoneAtTheUnlock_KeepsItsErrorOnTheStatusLine()
    {
        using TestHarness harness = TestHarness.Create();
        ScheduledTaskDto task = await SeedScheduledTaskAsync(harness);
        harness.Main.IsWorkspaceLocked = true;
        await RunDueTaskAsync(harness, task);
        task.ServerId = "deleted-profile";

        harness.Main.IsWorkspaceLocked = false;
        await harness.Main.Scheduled.ResumeTasksDeferredWhileLockedAsync().WaitAsync(TestTimeout);

        Assert.Equal(
            harness.Main.GetLocalizer().Format("ErrorScheduledTaskServerNotFound", task.ServerName),
            harness.Main.StatusText);
    }

    [Fact]
    public async Task ScheduledTask_ThatFails_SaysSoOnTheStatusLineWithoutADialog()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        ScheduledTaskDto task = await SeedScheduledTaskAsync(harness);
        handler.Result.SetResult(new ConnectionResult(false, "refused by the server", null));

        await RunDueTaskAsync(harness, task);
        await handler.Started.Task.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => harness.Main.StatusText.Contains("refused by the server", StringComparison.Ordinal));

        Assert.Contains("refused by the server", harness.Main.StatusText, StringComparison.Ordinal);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    // The next task's own lines overwrite the failure of the one before it, and a failure with no
    // structured cause leaves no failed tab either.
    [Fact]
    public async Task ScheduledTasks_WhenOneFailsAndTheNextConnects_TheLastLineNamesTheFailedOne()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        ScheduledTaskDto first = await SeedScheduledTaskAsync(harness);
        ServerProfileDto other = harness.CreateServer("SSH");
        other.Id = "second-profile";
        other.DisplayName = "Second server";
        await harness.PersistServerAsync(other);
        ScheduledTaskDto second = new()
        {
            Id = "second-task",
            ServerId = other.Id,
            ServerName = other.DisplayName,
            ConnectionType = "SSH",
            Enabled = true,
        };
        harness.Main.Scheduled.Tasks = new ObservableCollection<ScheduledTaskDto> { first, second };
        harness.Main.IsWorkspaceLocked = true;
        await RunDueTaskAsync(harness, first);
        await RunDueTaskAsync(harness, second);

        harness.Main.IsWorkspaceLocked = false;
        Task resume = harness.Main.Scheduled.ResumeTasksDeferredWhileLockedAsync();
        await handler.Started.Task.WaitAsync(TestTimeout);
        TaskCompletionSource<ConnectionResult> refused = handler.Result;
        handler.Reset();
        refused.SetResult(new ConnectionResult(false, "refused by the server", null));
        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SuccessWithTerminalSession());
        await resume.WaitAsync(TestTimeout);

        Assert.Equal(2, handler.ConnectCount);
        Assert.Equal(
            harness.Main.GetLocalizer().Format("StatusScheduledTasksResumedWithFailures", 2, first.ServerName),
            harness.Main.StatusText);
        Assert.Contains(first.ServerName, harness.Main.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWorkspaceUnlock_ResumesTheDeferredScheduledTasks()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "MainViewModel.cs"),
            "private void OnWorkspaceLockStateChanged()");

        SourceStatements.AssertStatementChain(
            logic,
            "_uiDispatcher.Invoke(() =>",
            "else",
            "Scheduled.ResumeTasksDeferredWhileLockedAsync().SafeFireAndForget();");
    }

    private static SessionWindowService DetachedWindows(List<SessionTabViewModel> detached)
        => new(static (_, _) => { }, () => detached);

    private static object UninitializedTerminal()
        => RuntimeHelpers.GetUninitializedObject(typeof(EmbeddedSshView));

    private static IReadOnlyList<SessionPaneModel> ResolveBroadcastTargets(TestHarness harness, object? sender)
        => (IReadOnlyList<SessionPaneModel>)typeof(Heimdall.App.ViewModels.Session.SessionCoordinator)
            .GetMethod("ResolveBroadcastTargets", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(harness.Main.Session, [sender])!;

    private static async Task<(TestHarness, SessionTabViewModel, Task<bool>)> StartDetachedSshConnectAsync()
    {
        List<SessionTabViewModel> detached = [];
        TestHarness harness = TestHarness.Create(sessionWindows: DetachedWindows(detached));
        ServerProfileDto server = harness.CreateServer("SSH");
        server.SshUsername = string.Empty;
        await harness.PersistServerAsync(server);
        ServerItemViewModel item = Assert.Single(harness.Main.ServerList.AllServers);
        Task<bool> connect = harness.Main.ServerList.ConnectAlongsideAsync(item);
        await harness.GetHandler("SSH").Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel tab = Assert.Single(harness.Main.Connection.ActiveSessions);
        harness.Main.Connection.RemoveFromStrip(tab);
        detached.Add(tab);
        return (harness, tab, connect);
    }

    private static async Task<ScheduledTaskDto> SeedScheduledTaskAsync(TestHarness harness)
    {
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        ScheduledTaskDto task = new()
        {
            ServerId = server.Id,
            ServerName = server.DisplayName,
            ConnectionType = "SSH",
            Enabled = true,
        };
        harness.Main.Scheduled.Tasks = new ObservableCollection<ScheduledTaskDto> { task };
        return task;
    }

    private static Task RunDueTaskAsync(TestHarness harness, ScheduledTaskDto task)
        => (Task)typeof(Heimdall.App.ViewModels.Scheduled.ScheduledTasksViewModel)
            .GetMethod("OnTaskDueAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(harness.Main.Scheduled, [task])!;
}
