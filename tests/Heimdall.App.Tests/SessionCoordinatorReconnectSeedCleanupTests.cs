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
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

public sealed partial class SessionCoordinatorPreMountTests
{
    // A pane reconnect keeps its tab, so a count queued for a host that failed to build would be
    // taken by the next host of that tab.
    // Mutant: the pane path does not clear the queued attempt after the host creation.
    [Fact]
    public async Task PaneReconnect_WhenTheHostFails_LeavesNothingQueuedAndTheNextConnectStartsAtZero()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        harness.EmbeddedSessionManager.CreateHostControlBehavior = (_, _) =>
            throw new InvalidOperationException("host creation failed");
        (SessionTabViewModel tab, SessionPaneModel pane) = await AddTwoPaneSshTabAsync(harness);

        Task failed = harness.Main.Split.ReconnectPaneAsync(
            tab,
            pane.PaneId,
            backgroundPrompts: null,
            seedAttempt: 2);
        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SuccessWithTerminalSession());
        await failed.WaitAsync(TestTimeout);

        // Nothing has read the queue yet: the next connect of the tab is the first to look at it.
        harness.ResetHandler("SSH");
        ControlledProtocolHandler nextHandler = harness.GetHandler("SSH");
        TaskCompletionSource<int> seenAtCreation = CaptureAttemptAtHostCreation(harness);
        Task next = harness.Main.Split.ReconnectPaneAsync(
            tab,
            pane.PaneId,
            backgroundPrompts: null,
            seedAttempt: 0);
        await nextHandler.Started.Task.WaitAsync(TestTimeout);
        nextHandler.Result.SetResult(SuccessWithTerminalSession());
        await next.WaitAsync(TestTimeout);
        Assert.Equal(0, await seenAtCreation.Task.WaitAsync(TestTimeout));
    }

    // Mutant: the quick-connect path does not clear the queued attempt after the host creation.
    [Fact]
    public async Task AutoReconnect_OfAQuickConnectTerminal_WhenTheHostFails_LeavesNothingQueued()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        SessionTabViewModel? attempted = null;
        harness.EmbeddedSessionManager.CreateHostControlBehavior = (tab, _) =>
        {
            attempted = tab;
            throw new InvalidOperationException("host creation failed");
        };
        SessionTabViewModel source = AddAdHocReconnectSource(harness);

        RaiseAutomaticReconnect(harness, source, attempt: 2, maxAttempts: 3);
        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SuccessWithTerminalSession());

        // The failed tab leaves the strip after the clear ran.
        await WaitUntilAsync(() => attempted is not null
            && !harness.Main.Connection.ActiveSessions.Contains(attempted));
        Assert.Equal(0, QueuedAttemptOf(Assert.IsType<SessionTabViewModel>(attempted)));
    }

    // Mutant: the late materialization does not clear the queued attempt after the host creation.
    [Fact]
    public async Task AutoReconnect_OfALateMaterializedTerminal_WhenTheHostFails_LeavesNothingQueued()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("WINRM");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = harness.Main.Connection.AddSession(
            "source-runtime",
            server.DisplayName,
            "WINRM");
        source.OriginalServerId = server.Id;
        ControlledProtocolHandler handler = harness.GetHandler("WINRM");
        SessionTabViewModel? attempted = null;
        harness.EmbeddedSessionManager.CreateHostControlBehavior = (tab, _) =>
        {
            attempted = tab;
            throw new InvalidOperationException("host creation failed");
        };

        RaiseAutomaticReconnect(harness, source, attempt: 2, maxAttempts: 3);
        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SuccessWithTerminalSession());

        await WaitUntilAsync(() => attempted is not null
            && !harness.Main.Connection.ActiveSessions.Contains(attempted));
        Assert.Equal(0, QueuedAttemptOf(Assert.IsType<SessionTabViewModel>(attempted)));
    }

    // The one rule every path shares for queueing a seed.
    // Mutant: an attempt of zero is queued (the condition no longer requires it to be past zero).
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TryQueueReconnectSeed_WithoutAnAttemptPastZero_QueuesNothing(int attempt)
    {
        SessionTabViewModel tab = new SessionTabViewModel();

        bool queued = EmbeddedSessionManager.TryQueueReconnectSeed(
            tab,
            attempt,
            new TerminalSessionResult(new FakeTerminalSession()));

        Assert.False(queued);
        Assert.Equal(0, QueuedAttemptOf(tab));
    }

    // Mutant: the session-kind condition is dropped, so any session result is seeded.
    [Fact]
    public void TryQueueReconnectSeed_ForASessionTheTerminalViewDoesNotTake_QueuesNothing()
    {
        SessionTabViewModel tab = new SessionTabViewModel();

        bool queued = EmbeddedSessionManager.TryQueueReconnectSeed(tab, 2, new OtherSessionResult());

        Assert.False(queued);
        Assert.Equal(0, QueuedAttemptOf(tab));
    }

    // Mutant: a session that is not known yet (the pre-mounted tab) is not seeded.
    // Mutant: the SSH session result is not accepted.
    [Fact]
    public void TryQueueReconnectSeed_ForTerminalSshAndPreMountedSessions_QueuesTheAttempt()
    {
        SessionTabViewModel terminalTab = new SessionTabViewModel();
        SessionTabViewModel sshTab = new SessionTabViewModel();
        SessionTabViewModel preMountedTab = new SessionTabViewModel();

        Assert.True(EmbeddedSessionManager.TryQueueReconnectSeed(
            terminalTab,
            2,
            new TerminalSessionResult(new FakeTerminalSession())));
        Assert.True(EmbeddedSessionManager.TryQueueReconnectSeed(
            sshTab,
            3,
            new SshSessionResult(new SshShellSession(null, SshShellSession.Transport.Default))));
        Assert.True(EmbeddedSessionManager.TryQueueReconnectSeed(preMountedTab, 1, session: null));

        Assert.Equal(2, QueuedAttemptOf(terminalTab));
        Assert.Equal(3, QueuedAttemptOf(sshTab));
        Assert.Equal(1, QueuedAttemptOf(preMountedTab));
    }

    private static int QueuedAttemptOf(SessionTabViewModel tab)
    {
        EmbeddedSshView view = (EmbeddedSshView)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(EmbeddedSshView));
        EmbeddedSessionManager.ApplyQueuedReconnectAttempt(view, tab);
        return view.AutoReconnectAttempt;
    }

    private sealed class OtherSessionResult : ISessionResult
    {
    }
}
