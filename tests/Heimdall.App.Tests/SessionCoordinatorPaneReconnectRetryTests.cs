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
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// The automatic reconnect of a pane makes the configured number of attempts.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private static ConnectionResult Refused() => new(false, "refused", null);

    [Fact]
    public async Task AutomaticPaneReconnect_MakesEveryConfiguredAttempt()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));

        for (int attempt = 1; attempt < 3; attempt++)
        {
            await ssh.Started.Task.WaitAsync(TestTimeout);
            TaskCompletionSource<ConnectionResult> result = ssh.Result;
            ssh.Reset();
            result.SetResult(Refused());
            ScheduledReconnectDelay next = await scheduler.TakeAsync();
            next.Release();
        }

        await ssh.Started.Task.WaitAsync(TestTimeout);
        ssh.Result.SetResult(Refused());
        await WaitUntilAsync(() => pane.HasFailureDetails);

        Assert.Equal(2, scheduler.ScheduledCount);
    }

    // A pane closed, or reconnected by hand, while the chain waits gets no further attempt.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticPaneReconnect_StopsWhenThePaneIsTakenOver(bool closed)
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(Refused());

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));
        ScheduledReconnectDelay next = await scheduler.TakeAsync();
        ssh.Reset();

        if (closed)
        {
            tab.RootContent = tab.PrimaryPane;
        }
        else
        {
            ssh.Result.SetResult(Refused());
            await harness.Main.Split.ReconnectPaneAsync(tab, pane.PaneId).WaitAsync(TestTimeout);
            ssh.Reset();
        }

        next.Release();
        await Task.Delay(200);

        Assert.False(ssh.Started.Task.IsCompleted);
        Assert.Equal(1, scheduler.ScheduledCount);
    }
}
