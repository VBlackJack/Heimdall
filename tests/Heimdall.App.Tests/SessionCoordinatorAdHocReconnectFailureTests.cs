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
