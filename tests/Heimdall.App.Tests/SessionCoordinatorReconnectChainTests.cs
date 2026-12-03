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
using Heimdall.App.ViewModels.Session;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The shape of an automatic reconnect chain that is refused every time: every attempt is made,
/// only the last one reports, and the chain ends. The logs once read as if the first refusal were
/// final; this pins what actually happens.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Fact]
    public async Task AutoReconnect_RefusedThreeTimes_MakesThreeAttemptsAndOneFailedTab()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new ManualReconnectDelayScheduler();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        SessionDiagnostic refused = new(
            SessionFailureStage.GenericFailure,
            "ErrorSshNetworkRefused",
            (int)SshFailureCode.NetworkRefused);
        int failedTabsPublished = 0;
        harness.Main.ServerList.SessionFailed += (_, _, _, _, _, _) => failedTabsPublished++;
        int handlerStarts = 0;

        ControlledProtocolHandler firstHandler = harness.GetHandler("SSH");
        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);
        await firstHandler.Started.Task.WaitAsync(TestTimeout);
        handlerStarts++;
        firstHandler.Result.SetResult(new ConnectionResult(false, "refused 1", null, refused));

        ScheduledReconnectDelay secondDelay = await scheduler.TakeAsync();
        harness.ResetHandler("SSH");
        ControlledProtocolHandler secondHandler = harness.GetHandler("SSH");
        secondDelay.Release();
        await secondHandler.Started.Task.WaitAsync(TestTimeout);
        handlerStarts++;
        secondHandler.Result.SetResult(new ConnectionResult(false, "refused 2", null, refused));

        ScheduledReconnectDelay thirdDelay = await scheduler.TakeAsync();
        harness.ResetHandler("SSH");
        ControlledProtocolHandler thirdHandler = harness.GetHandler("SSH");
        thirdDelay.Release();
        await thirdHandler.Started.Task.WaitAsync(TestTimeout);
        handlerStarts++;
        thirdHandler.Result.SetResult(new ConnectionResult(false, "refused 3", null, refused));

        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);
        await WaitUntilAsync(() => harness.Main.Connection.ActiveSessions.Count == 1);

        Assert.Equal(3, handlerStarts);
        Assert.Equal(TimeSpan.FromSeconds(5), secondDelay.Delay);
        Assert.Equal(TimeSpan.FromSeconds(15), thirdDelay.Delay);
        Assert.Equal(2, scheduler.ScheduledCount);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(1, failedTabsPublished);
        SessionTabViewModel failed = Assert.Single(harness.Main.Connection.ActiveSessions);
        Assert.Same(refused, failed.FailureDetails);
        Assert.Equal(0, harness.Main.Session.ActiveReconnectChainCount);
    }
}
