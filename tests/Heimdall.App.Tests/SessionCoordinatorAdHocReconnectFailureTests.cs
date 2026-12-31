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
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// A quick-connect tab has no inventory row: a reconnect that fails leaves it in place, and an
/// automatic one makes the configured number of attempts.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private static (SessionTabViewModel Tab, ServerProfileDto Snapshot) AddQuickConnectTab(TestHarness harness)
    {
        ServerProfileDto snapshot = harness.CreateServer("SSH");
        snapshot.Id = "adhoc-ssh-demo.example.com";
        SessionTabViewModel source = harness.Main.Connection.AddSession(
            snapshot.Id,
            snapshot.DisplayName,
            snapshot.ConnectionType);
        source.MarkAsAdHoc(snapshot);
        return (source, snapshot);
    }

    private static SessionTabViewModel? FailedQuickConnectTab(TestHarness harness, SessionTabViewModel source)
        => harness.Main.Connection.ActiveSessions.ToArray()
            .FirstOrDefault(tab => tab is not null
                && !ReferenceEquals(tab, source)
                && tab.IsAdHoc
                && tab.HasFailureDetails);

    [Fact]
    public async Task ManualReconnect_OfAQuickConnectTab_ThatFails_KeepsTheTab()
    {
        using TestHarness harness = TestHarness.Create();
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        harness.GetHandler("SSH").Result.SetResult(Refused());

        harness.Main.Session.ReconnectSession(source);

        await WaitUntilAsync(() => FailedQuickConnectTab(harness, source) is not null);
        Assert.Single(harness.Main.Connection.ActiveSessions);
    }

    [Fact]
    public async Task AutoReconnect_OfAQuickConnectTab_ThatIsRefused_RetriesAndKeepsTheTab()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(Refused());

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        for (int attempt = 1; attempt < 3; attempt++)
        {
            ScheduledReconnectDelay next = await scheduler.TakeAsync();
            Assert.NotNull(FailedQuickConnectTab(harness, source));
            next.Release();
        }

        await WaitUntilAsync(() => FailedQuickConnectTab(harness, source) is not null);
        await Task.Delay(200);
        Assert.Equal(2, scheduler.ScheduledCount);
        Assert.Single(harness.Main.Connection.ActiveSessions);
    }

    // The program closes the tab of a host it could not build, which cancels the tab's token like
    // a close by the user does: the failure is still reported.
    [Fact]
    public async Task ManualReconnect_OfAQuickConnectTab_WhenTheHostFails_KeepsAFailedTabWithTheReason()
    {
        using TestHarness harness = TestHarness.Create();
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        harness.EmbeddedSessionManager.CreateHostControlBehavior = (_, _) =>
            throw new InvalidOperationException("host creation failed");
        harness.GetHandler("SSH").Result.SetResult(SuccessWithTerminalSession());

        harness.Main.Session.ReconnectSession(source);

        await WaitUntilAsync(() => FailedQuickConnectTab(harness, source) is not null);
        SessionTabViewModel failed = Assert.Single(harness.Main.Connection.ActiveSessions);
        Assert.True(failed.IsAdHoc);
        Assert.True(failed.HasFailureDetails);
        Assert.Equal("StatusReconnectFailed", failed.FailureDetails!.MessageKey);
    }

    // The tab is there while the attempt runs, and closing it cancels the connect. The cancelled
    // attempt ends after the tab has left the strip, as with the real handlers: nothing comes back.
    // What it ends with does not matter, a handler can fail on a resource the cancel took away.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reconnect_OfAQuickConnectTab_KeepsATabDuringTheAttempt_AndClosingItCancels(
        bool failsOtherwise)
    {
        using TestHarness harness = TestHarness.Create();
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        TaskCompletionSource<Exception> ending = new();
        ssh.LateCancellation = ending;

        harness.Main.Session.ReconnectSession(source);
        CancellationToken attempt = await ssh.Started.Task.WaitAsync(TestTimeout);

        SessionTabViewModel pending = Assert.Single(harness.Main.Connection.ActiveSessions);
        Assert.True(pending.IsAdHoc);
        Assert.False(attempt.IsCancellationRequested);

        await harness.Main.Connection.CloseSessionAsync(pending, DisconnectReason.TabClose, confirm: false);

        Assert.True(attempt.IsCancellationRequested);
        Assert.Empty(harness.Main.Connection.ActiveSessions);
        string statusAfterClose = harness.Main.StatusText;
        ending.SetResult(failsOtherwise ? new System.IO.IOException() : new OperationCanceledException(attempt));
        await Task.Delay(200);

        Assert.Empty(harness.Main.Connection.ActiveSessions);
        Assert.Equal(statusAfterClose, harness.Main.StatusText);
    }

    // Reconnect chosen on a tab that is still connecting replaces the attempt: one tab remains.
    [Fact]
    public async Task Reconnect_OfAConnectingQuickConnectTab_LeavesOneTab()
    {
        using TestHarness harness = TestHarness.Create();
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        TaskCompletionSource<Exception> ending = new();
        ssh.LateCancellation = ending;

        harness.Main.Session.ReconnectSession(source);
        CancellationToken first = await ssh.Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel pending = Assert.Single(harness.Main.Connection.ActiveSessions);
        ssh.Reset();
        ssh.LateCancellation = null;

        harness.Main.Session.ReconnectSession(pending);
        await ssh.Started.Task.WaitAsync(TestTimeout);
        SessionTabViewModel replacement = Assert.Single(harness.Main.Connection.ActiveSessions);
        ending.SetResult(new OperationCanceledException(first));
        await Task.Delay(200);

        Assert.Same(replacement, Assert.Single(harness.Main.Connection.ActiveSessions));
        Assert.False(replacement.HasFailureDetails);
    }

    // Between and during attempts it is one tab, which does not leave the strip.
    [Fact]
    public async Task AutoReconnect_OfAQuickConnectTab_KeepsTheSameTabForTheNextAttempt()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(Refused());

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);
        ScheduledReconnectDelay next = await scheduler.TakeAsync();
        SessionTabViewModel failed = Assert.Single(harness.Main.Connection.ActiveSessions);
        ssh.Reset();
        next.Release();
        await ssh.Started.Task.WaitAsync(TestTimeout);

        Assert.Same(failed, Assert.Single(harness.Main.Connection.ActiveSessions));
        Assert.False(failed.HasFailureDetails);
        ssh.Result.SetResult(Refused());
        await WaitUntilAsync(() => failed.HasFailureDetails);
    }

    // The failed tab is the same object after a Reconnect pressed by hand: the waiting series
    // must see that somebody else has had it.
    [Fact]
    public async Task AutoReconnect_OfAQuickConnectTab_ReconnectedByHandWhileWaiting_StopsThere()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(Refused());

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);
        ScheduledReconnectDelay next = await scheduler.TakeAsync();
        SessionTabViewModel failed = Assert.Single(harness.Main.Connection.ActiveSessions);
        ssh.Reset();
        ssh.Result.SetResult(Refused());
        harness.Main.Session.ReconnectSession(failed);
        await ssh.Started.Task.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => failed.HasFailureDetails);
        ssh.Reset();

        next.Release();
        await Task.Delay(200);

        Assert.False(ssh.Started.Task.IsCompleted);
    }

    [Fact]
    public async Task AutoReconnect_OfAQuickConnectTab_ClosedWhileWaiting_StopsThere()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        (SessionTabViewModel source, _) = AddQuickConnectTab(harness);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(Refused());

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);
        ScheduledReconnectDelay next = await scheduler.TakeAsync();
        ssh.Reset();
        harness.Main.Connection.RemoveFromStrip(FailedQuickConnectTab(harness, source)!);
        next.Release();
        await Task.Delay(200);

        Assert.False(ssh.Started.Task.IsCompleted);
    }
}
