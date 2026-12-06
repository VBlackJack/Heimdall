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

using System.IO;
using System.Net.Sockets;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Session;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// An automatic SSH reconnect chain keeps a tab in the strip for its whole length: the tab of a
/// failed attempt stays until the next attempt's tab, or the single failed tab of the last
/// attempt, replaces it. Before, the tab vanished for the whole delay between two attempts.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Fact]
    public async Task AutoReconnect_BetweenSilentAttempts_TheStripNeverLosesItsTab()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel firstPlaceholder = Assert.Single(harness.Main.Connection.ActiveSessions);
        StripCountRecorder strip = new StripCountRecorder(harness.Main.Connection.ActiveSessions);

        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();

        // The delay is running: the tab of the failed attempt is still there, still connecting.
        Assert.Same(firstPlaceholder, Assert.Single(harness.Main.Connection.ActiveSessions));
        Assert.Equal("Connecting", firstPlaceholder.Status);

        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !harness.Main.Connection.ActiveSessions.Contains(firstPlaceholder));
        SessionTabViewModel secondPlaceholder = Assert.Single(harness.Main.Connection.ActiveSessions);
        Assert.NotSame(firstPlaceholder, secondPlaceholder);

        secondHandler.Result.SetResult(new ConnectionResult(false, "second failure", null));
        ScheduledReconnectDelay thirdDelay = await scheduler.TakeAsync();
        Assert.Same(secondPlaceholder, Assert.Single(harness.Main.Connection.ActiveSessions));

        Assert.Equal(TimeSpan.FromSeconds(15), thirdDelay.Delay);
        Assert.True(strip.MinimumCount >= 1, "The strip was empty at some moment between two attempts.");

        // End the chain the way a user would, so nothing is left waiting.
        await harness.Main.Connection.CloseSessionAsync(secondPlaceholder, DisconnectReason.UserAction, confirm: false);
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
    }

    [Fact]
    public async Task AutoReconnect_FinalFailure_LeavesExactlyOneFailedTab()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");
        SessionDiagnostic diagnostic = new(SessionFailureStage.SshAuth, "ErrorSshAuthRejected", 7, "Access denied");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 2);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        StripCountRecorder strip = new StripCountRecorder(harness.Main.Connection.ActiveSessions);

        // Subscribed after the coordinator, so it runs once the failed tab has been published: at
        // that very moment the strip must hold the failed tab alone, not the kept tab beside it.
        List<int> stripCountsAtFailure = [];
        harness.Main.ServerList.SessionFailed += (_, _, _, _, _, _) =>
            stripCountsAtFailure.Add(harness.Main.Connection.ActiveSessions.Count);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null, diagnostic));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();

        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);

        // The kept tab and the failed tab of the same session swap inside one dispatcher frame
        // (see the ordering test below), so the count is watched up to that swap.
        strip.Stop();
        secondHandler.Result.SetResult(new ConnectionResult(false, "last failure", null, diagnostic));

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions.Count == 1);
        SessionTabViewModel failed = Assert.Single(harness.Main.Connection.ActiveSessions);
        Assert.Same(diagnostic, failed.FailureDetails);
        Assert.Equal("last failure", failed.Status);
        Assert.Equal([1], stripCountsAtFailure);
        Assert.True(strip.MinimumCount >= 1, "The strip was empty at some moment of the chain.");
    }

    [Fact]
    public async Task AutoReconnect_SuccessAfterRefusals_ReplacesTheKeptTab()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel firstPlaceholder = Assert.Single(harness.Main.Connection.ActiveSessions);
        StripCountRecorder strip = new StripCountRecorder(harness.Main.Connection.ActiveSessions);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();

        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);
        secondHandler.Result.SetResult(SuccessWithTerminalSession());

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions.Count == 1);
        SessionTabViewModel connected = Assert.Single(harness.Main.Connection.ActiveSessions);
        Assert.NotSame(firstPlaceholder, connected);
        Assert.Equal(SessionStatusTokens.Connected, connected.Status);
        Assert.True(strip.MinimumCount >= 1, "The strip was empty at some moment of the chain.");
    }

    [Fact]
    public async Task AutoReconnect_ClosingTheKeptTab_EndsTheChain()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();
        SessionTabViewModel kept = Assert.Single(harness.Main.Connection.ActiveSessions);

        await harness.Main.Connection.CloseSessionAsync(kept, DisconnectReason.UserAction, confirm: false);

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        Assert.Empty(harness.Main.Connection.ActiveSessions);
        Assert.Equal(1, scheduler.ScheduledCount);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.False(secondDelay.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task AutoReconnect_LastFailureWithoutAFailedTab_DoesNotStrandTheKeptTab()
    {
        // A failure that carries no diagnostic publishes no failed tab: the tab the chain kept
        // for the last attempt must not outlive the chain.
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 2);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();

        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);
        secondHandler.Result.SetResult(new ConnectionResult(false, "last failure", null));

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions.Count == 0);
        Assert.Empty(harness.Main.Connection.ActiveSessions);
    }

    [Fact]
    public void ReconnectFailureKey_ChoosesTheSentenceByKind()
    {
        Assert.Equal("StatusReconnectFailedTimeout", SessionCoordinator.ReconnectFailureKey(new TimeoutException("host.example")));
        Assert.Equal("StatusReconnectFailedTimeout", SessionCoordinator.ReconnectFailureKey(new SshOperationTimeoutException("late")));
        Assert.Equal("StatusReconnectFailedConnection", SessionCoordinator.ReconnectFailureKey(new SshConnectionException("closed")));
        Assert.Equal("StatusReconnectFailedConnection", SessionCoordinator.ReconnectFailureKey(new SocketException()));
        Assert.Equal("StatusReconnectFailedConnection", SessionCoordinator.ReconnectFailureKey(new System.IO.IOException("pipe")));
        Assert.Equal("StatusReconnectFailed", SessionCoordinator.ReconnectFailureKey(new InvalidOperationException("/etc/shadow")));
    }

    [Fact]
    public void TheReconnectFailureStatus_NeverCarriesTheExceptionMessage()
    {
        string raw = File.ReadAllText(Path.Combine(
            Views.EmbeddedRdp.ViewSource.RepoRoot(),
            "src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"));
        foreach (string signature in new[]
        {
            "private async Task OnReconnectRequestedAsync(",
            "private async Task OnReconnectAdHocRequestedAsync(",
        })
        {
            string method = Views.EmbeddedRdp.ViewSource.HandlerBody(raw, signature);
            string handler = method[method.LastIndexOf("catch (Exception ex)", StringComparison.Ordinal)..];

            Assert.DoesNotContain("ex.Message", handler, StringComparison.Ordinal);
            Assert.DoesNotContain("ex.ToString", handler, StringComparison.Ordinal);
            Assert.DoesNotContain("InnerException", handler, StringComparison.Ordinal);
            Assert.DoesNotContain("StatusReconnectFailed\"", handler, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AutoReconnect_UserClosesTheKeptTab_WithAnInlineDelayContinuation_ClosesItOnce()
    {
        // The delay continuation runs inside the cancel call of the user's own close, while the
        // tab is still in the strip: the chain must not close the tab a second time.
        using TestHarness harness = TestHarness.Create();
        TaskCompletionSource scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Main.Session.ReconnectDelayAsync = (_, cancellationToken) =>
        {
            TaskCompletionSource inline = new TaskCompletionSource();
            cancellationToken.Register(static state => ((TaskCompletionSource)state!).TrySetCanceled(), inline);
            scheduled.TrySetResult();
            return inline.Task;
        };
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        await scheduled.Task.WaitAsync(TestTimeout);
        SessionTabViewModel kept = Assert.Single(harness.Main.Connection.ActiveSessions);
        TrackingDisposable host = new TrackingDisposable();
        kept.HostControl = host;
        harness.CloseArbiter.Reset();

        await harness.Main.Connection.CloseSessionAsync(kept, DisconnectReason.UserAction, confirm: false);

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        Assert.Equal(1, host.DisposeCount);
        Assert.Single(harness.CloseArbiter.Polled);
        Assert.Equal(1, harness.Main.Connection.RecentlyClosedGroupCount);
        Assert.Empty(harness.Main.Connection.ActiveSessions);
    }

    [Fact]
    public async Task AutoReconnect_KeptTabDetachedToAWindow_IsClosedWhenTheNextAttemptTakesOver()
    {
        List<SessionTabViewModel> detached = [];
        using TestHarness harness = TestHarness.Create(
            sessionWindows: new Heimdall.App.Services.SessionWindowService(static (_, _) => { }, () => detached));
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();
        SessionTabViewModel kept = Assert.Single(harness.Main.Connection.ActiveSessions);

        // The user drags the kept tab out into a floating window during the delay.
        harness.Main.Connection.ActiveSessions.Remove(kept);
        detached.Add(kept);

        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);

        await WaitUntilAsync(() => kept.IsClosed);
        Assert.True(kept.IsClosed);

        secondHandler.Result.SetResult(SuccessWithTerminalSession());
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
    }

    [Fact]
    public async Task AutoReconnect_FinalFailure_ClosesTheKeptTabBeforeTheFailedTabOfTheSameSessionAppears()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");
        SessionDiagnostic diagnostic = new(SessionFailureStage.SshAuth, "ErrorSshAuthRejected", 7, "Access denied");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 2);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();

        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions.Count == 1);
        SessionTabViewModel lastPlaceholder = Assert.Single(harness.Main.Connection.ActiveSessions);
        string sessionId = lastPlaceholder.ServerId;

        // The failed tab carries the placeholder's session id, so the placeholder's teardown of
        // that id (connection state, size hints, tunnel lease) must be over before it exists.
        List<string> events = [];
        harness.Main.Connection.ActiveSessions.CollectionChanged += (_, e) =>
        {
            foreach (SessionTabViewModel added in e.NewItems?.Cast<SessionTabViewModel>() ?? [])
            {
                events.Add("add:" + added.ServerId);
            }

            foreach (SessionTabViewModel removed in e.OldItems?.Cast<SessionTabViewModel>() ?? [])
            {
                events.Add("remove:" + removed.ServerId);
            }
        };
        secondHandler.Result.SetResult(new ConnectionResult(false, "last failure", null, diagnostic));

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions.Count == 1
            && harness.Main.Connection.ActiveSessions[0].FailureDetails is not null);
        int removedAt = events.IndexOf("remove:" + sessionId);
        int failedAddedAt = events.IndexOf("add:" + sessionId);
        Assert.True(removedAt >= 0 && failedAddedAt >= 0, string.Join(", ", events));
        Assert.True(removedAt < failedAddedAt, "The failed tab appeared before the kept tab of its session left: " + string.Join(", ", events));
    }

    [Fact]
    public async Task AutoReconnect_DisposingTheCoordinator_ReleasesTheKeptTab()
    {
        using TestHarness harness = TestHarness.Create();

        // A delay nothing completes: only the coordinator's own disposal can take the tab away.
        // Taking the delay is also the signal that the chain has reached its wait and kept the tab.
        TaskCompletionSource scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Main.Session.ReconnectDelayAsync = (_, _) =>
        {
            scheduled.TrySetResult();
            return new TaskCompletionSource().Task;
        };
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel placeholder = Assert.Single(harness.Main.Connection.ActiveSessions);
        firstHandler.Result.SetResult(new ConnectionResult(false, "first failure", null));
        await scheduled.Task.WaitAsync(TestTimeout);
        Assert.Equal(1, harness.Main.Session.ActiveReconnectChainCount);
        Assert.Same(placeholder, Assert.Single(harness.Main.Connection.ActiveSessions));

        harness.Main.Session.Dispose();

        await WaitUntilAsync(() => !harness.Main.Connection.ActiveSessions.Contains(placeholder));
        Assert.True(placeholder.IsClosed);
    }

    [Fact]
    public void ReconnectFailureKey_ALocalFileProblem_IsNotReadAsALostConnection()
    {
        Assert.Equal("StatusReconnectFailed", SessionCoordinator.ReconnectFailureKey(new FileNotFoundException("missing key")));
        Assert.Equal("StatusReconnectFailed", SessionCoordinator.ReconnectFailureKey(new DirectoryNotFoundException("missing dir")));
    }

    [Fact]
    public void TheAutoReconnectAttemptLog_NeverCarriesTheException()
    {
        string raw = File.ReadAllText(Path.Combine(
            Views.EmbeddedRdp.ViewSource.RepoRoot(),
            "src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"));
        string method = Views.EmbeddedRdp.ViewSource.HandlerBody(raw, "private async Task RunReconnectAttemptAsync(");

        Assert.DoesNotContain("FileLogger.Error(", method, StringComparison.Ordinal);
        Assert.DoesNotContain("ex.Message", method, StringComparison.Ordinal);
    }

    /// <summary>Records the number of tabs in the strip after every change, so a gap cannot slip past.</summary>
    private sealed class StripCountRecorder
    {
        private bool _stopped;

        public StripCountRecorder(System.Collections.ObjectModel.ObservableCollection<SessionTabViewModel> strip)
        {
            MinimumCount = strip.Count;
            strip.CollectionChanged += (_, _) =>
            {
                if (!_stopped)
                {
                    MinimumCount = Math.Min(MinimumCount, strip.Count);
                }
            };
        }

        public int MinimumCount { get; private set; }

        /// <summary>Stops recording: what follows happens inside one dispatcher frame.</summary>
        public void Stop() => _stopped = true;
    }
}
