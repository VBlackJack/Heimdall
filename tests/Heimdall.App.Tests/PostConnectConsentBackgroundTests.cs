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
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

// An automatic SSH reconnect never asks about a profile's post-connect commands (startup command,
// SetEnv variables, post-connect steps): it stops, the tab says what waits for the user, and the
// Reconnect click is the one moment the question opens. Approved profiles and launch restore are
// unchanged. Each test names the mutant it is red against.
public sealed partial class SessionCoordinatorPreMountTests
{
    private const string UnconfirmedCommand = "uptime";

    private static ServerProfileDto StartupProfile(TestHarness harness, bool envOnly, bool confirmed = false)
    {
        ServerProfileDto server = harness.CreateServer("SSH");
        server.ExecutionConfirmed = confirmed;
        if (envOnly)
        {
            server.SshEnvironmentVariables = ["LANG=C"];
        }
        else
        {
            server.SshStartupCommand = UnconfirmedCommand;
        }

        return server;
    }

    private static ServerProfileDto StepsProfile(TestHarness harness, string sshMode = "Embedded", bool confirmed = false)
    {
        ServerProfileDto server = harness.CreateServer("SSH");
        server.ExecutionConfirmed = confirmed;
        server.SshMode = sshMode;
        server.PostConnectSteps = [new PostConnectStep { Input = "id", Enabled = true }];
        return server;
    }

    private static ConnectionResult SignedInShell() => new(true, null, new SshSessionResult(new SshShellSession()));

    private static string PostConnectReason(TestHarness harness, ServerProfileDto server) =>
        harness.Main.GetLocalizer().Format(BackgroundPrompts.PostConnectNeedKey, BackgroundPrompts.NameFor(server));

    private static string DeclinedStatus(TestHarness harness, ServerProfileDto server) =>
        harness.Main.GetLocalizer().Format(
            "StatusPostConnectDeclined",
            ExecutionTrustDescriber.Visible(server.DisplayName));

    private static ServerProfileDto SharedStartupProfile(SharedSessionTestData shared)
    {
        ServerProfileDto profile = shared.Provider.FindProfile(shared.DirectProfile.Id)!;
        profile.SshStartupCommand = UnconfirmedCommand;
        return profile;
    }

    // Mutant M1: the stop in the startup block is removed (the refusal falls through to the
    // declined path and the connection goes on without the command).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostConnectConsent_AutomaticConnectWithAnUnconfirmedStartupCommandOrSetEnv_NeverAsksAndStops(bool envOnly)
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = StartupProfile(harness, envOnly);
        BackgroundPromptRecorder recorder = new();
        BackgroundConnectGate.Set(server, recorder);
        harness.GetHandler("SSH").Result.SetResult(Connected());

        ConnectionResult result = await harness.Main.ServerList.ConnectionService
            .ConnectSshAsync(server, new AppSettings());

        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.False(result.Success);
        Assert.Null(harness.GetHandler("SSH").LastServer);
        Assert.True(recorder.PostConnectConsentNeeded);
        Assert.True(recorder.AnyNeeded);
        Assert.Equal(PostConnectReason(harness, server), result.ErrorMessage);
        Assert.NotEqual(DeclinedStatus(harness, server), harness.Main.StatusText);
        Assert.Null(SshStartupTrustGate.Take(server));
    }

    // Mutant M2: the stop is applied to an approved profile too (the mark alone stops the connect).
    [Fact]
    public async Task PostConnectConsent_AutomaticConnectOfAnApprovedProfile_RunsWithoutAsking()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = StartupProfile(harness, envOnly: false, confirmed: true);
        BackgroundPromptRecorder recorder = new();
        BackgroundConnectGate.Set(server, recorder);
        harness.GetHandler("SSH").Result.SetResult(Connected());

        ConnectionResult result = await harness.Main.ServerList.ConnectionService
            .ConnectSshAsync(server, new AppSettings());

        Assert.True(result.Success);
        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.False(recorder.AnyNeeded);
        ServerProfileDto received = Assert.IsType<ServerProfileDto>(harness.GetHandler("SSH").LastServer);
        Assert.True(SshStartupTrustGate.Take(received)?.Approved);
    }

    // Mutant M3: the shared approval is bypassed (the refuser is consulted before the stored
    // approval).
    [Fact]
    public async Task PostConnectConsent_AutomaticConnectOfASharedProfileWithAStoredApproval_Runs()
    {
        SharedSessionTestData shared = SharedSessionTestData.Create();
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: configManager => new ProfileLookup(configManager, shared.Provider));
        ConnectionService connections = harness.Main.ServerList.ConnectionService;
        harness.GetHandler("SSH").Result.SetResult(Connected());
        await connections.ConnectSshAsync(SharedStartupProfile(shared), new AppSettings());
        int asked = harness.DialogService.ConfirmCallCount;
        Assert.Equal(1, asked);

        harness.GetHandler("SSH").Reset();
        harness.GetHandler("SSH").Result.SetResult(Connected());
        ServerProfileDto second = SharedStartupProfile(shared);
        BackgroundPromptRecorder recorder = new();
        BackgroundConnectGate.Set(second, recorder);

        ConnectionResult result = await connections.ConnectSshAsync(second, new AppSettings());

        Assert.True(result.Success);
        Assert.Equal(asked, harness.DialogService.ConfirmCallCount);
        Assert.False(recorder.AnyNeeded);
        Assert.True(SshStartupTrustGate.Take(Assert.IsType<ServerProfileDto>(harness.GetHandler("SSH").LastServer))?.Approved);
    }

    // Mutant M4: a refusal given instead of the question is stored as an approval (or the stop is
    // lost): the shared profile without an approval must stop and store nothing.
    [Fact]
    public async Task PostConnectConsent_AutomaticConnectOfASharedProfileWithoutAnApproval_StopsAndStoresNothing()
    {
        SharedSessionTestData shared = SharedSessionTestData.Create();
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: configManager => new ProfileLookup(configManager, shared.Provider));
        ServerProfileDto profile = SharedStartupProfile(shared);
        BackgroundPromptRecorder recorder = new();
        BackgroundConnectGate.Set(profile, recorder);
        harness.GetHandler("SSH").Result.SetResult(Connected());

        ConnectionResult result = await harness.Main.ServerList.ConnectionService
            .ConnectSshAsync(profile, new AppSettings());

        Assert.False(result.Success);
        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.Null(harness.GetHandler("SSH").LastServer);
        Assert.True(recorder.PostConnectConsentNeeded);
        Assert.Empty((await harness.Main.ConfigManager.LoadSettingsAsync()).SharedPostConnectApprovals);
    }

    // Mutant M5: the refuser is passed even when no mark is set (a launch restore stops silently).
    [Fact]
    public async Task PostConnectConsent_ALaunchRestoreWithAnUnconfirmedStartupCommand_StillAsks()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = StartupProfile(harness, envOnly: false);
        await harness.PersistServerAsync(server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        handler.Result.SetResult(Connected());

        bool restored = await harness.Main.ServerList.RestoreServerAsync(server.Id, CancellationToken.None)
            .WaitAsync(TestTimeout);

        Assert.True(restored);
        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.NotNull(handler.LastServer);
    }

    // Mutant M6: the chain goes on after the stop (the recorder flag is left out of AnyNeeded, so
    // a second attempt is scheduled and the tab reports a generic failure).
    [Fact]
    public async Task PostConnectConsent_AutoReconnectChainWithAStartupCommand_StopsAndLeavesATabWithTheReason()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = StartupProfile(harness, envOnly: false);
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        SessionTabViewModel failed = await WaitForTabWithStatusAsync(harness, PostConnectReason(harness, server));
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(0, scheduler.ScheduledCount);
        Assert.False(handler.Started.Task.IsCompleted);
        Assert.Equal(SessionFailureStage.SshPostConnect, failed.FailureDetails?.Stage);
        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, harness.DialogService.ErrorCallCount);
    }

    // Mutant M7: the Reconnect click is run as a background connect (the question is refused).
    [Fact]
    public async Task PostConnectConsent_ManualReconnectWithAStartupCommand_AsksOnceAndRunsOnAllow()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = StartupProfile(harness, envOnly: false);
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        harness.Main.Session.ReconnectSession(source);

        await handler.Started.Task.WaitAsync(TestTimeout);
        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        ServerProfileDto received = Assert.IsType<ServerProfileDto>(handler.LastServer);
        Assert.Null(BackgroundConnectGate.Peek(received));
        Assert.True(SshStartupTrustGate.Take(received)?.Approved);
        handler.Result.SetResult(SuccessWithTerminalSession());
    }

    // Mutant M8: the steps hint is never set (the attempt connects and asks afterwards).
    [Fact]
    public async Task PostConnectConsent_AutoReconnectChainWithUnconfirmedSteps_StopsBeforeConnectingAndNeverAsks()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = StepsProfile(harness);
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        SessionTabViewModel failed = await WaitForTabWithStatusAsync(harness, PostConnectReason(harness, server));
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(0, scheduler.ScheduledCount);
        Assert.False(handler.Started.Task.IsCompleted);
        Assert.Equal(SessionFailureStage.SshPostConnect, failed.FailureDetails?.Stage);
        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
    }

    // Mutant M9: the mode filter is removed (an OpenSSH connection, which never runs the steps,
    // is stopped for them). The SshSessionResult stands in for the built-in client here: it is
    // what makes the post-connect run reachable at all.
    [Fact]
    public async Task PostConnectConsent_AutoReconnectOfAnOpenSshProfileWithUnconfirmedSteps_IsNotStoppedForTheSteps()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = StepsProfile(harness, sshMode: "OpenSsh");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SignedInShell());
        await WaitUntilAsync(() => harness.Main.StatusText == DeclinedStatus(harness, server));
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, scheduler.ScheduledCount);
    }

    // Mutant M10: the automatic flag is not handed to the post-connect run (a session an automatic
    // reconnect produced asks after it has connected).
    [Fact]
    public async Task PostConnectConsent_AnAutomaticallyReconnectedSessionWithUnconfirmedSteps_SkipsThemWithoutAsking()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = StepsProfile(harness, sshMode: "OpenSsh");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);
        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SignedInShell());

        await WaitUntilAsync(() => harness.Main.StatusText == DeclinedStatus(harness, server));
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
    }

    // Mutant M11: the hint counts as a question that was asked (it is part of AnyNeeded), so a
    // generic failure of a profile whose steps are not confirmed stops the retries.
    [Fact]
    public async Task PostConnectConsent_AGenericFailureOfAProfileWithUnconfirmedSteps_StillSchedulesTheNextAttempt()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = StepsProfile(harness, sshMode: "OpenSsh");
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

    // Mutant M12: the approved local profile is refused too (the refuser runs before the
    // profile's own approval is read).
    [Fact]
    public async Task PostConnectConsent_AutoReconnectChainWithApprovedSteps_IsNotStopped()
    {
        using TestHarness harness = TestHarness.Create();
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = StepsProfile(harness, confirmed: true);
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddReconnectSource(harness, server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SignedInShell());
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, scheduler.ScheduledCount);
    }

    // Mutant M13: the hint ignores the stored approval of a shared profile (the refuser is
    // consulted before it).
    [Fact]
    public async Task PostConnectConsent_AutoReconnectChainOfASharedProfileWithAStoredApproval_IsNotStopped()
    {
        SharedSessionTestData shared = SharedSessionTestData.Create();
        shared.DirectProfile.PostConnectSteps = [new PostConnectStep { Input = "id", Enabled = true }];
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: configManager => new ProfileLookup(configManager, shared.Provider));
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto stored = shared.Provider.FindProfile(shared.DirectProfile.Id)!;
        Assert.True(await harness.Main.Session.AuthorizePostConnectAsync(stored, 1));
        int asked = harness.DialogService.ConfirmCallCount;
        SessionTabViewModel source = AddReconnectSource(harness, shared.DirectProfile);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");

        RaiseAutomaticReconnect(harness, source, attempt: 1, maxAttempts: 3);

        await handler.Started.Task.WaitAsync(TestTimeout);
        handler.Result.SetResult(SignedInShell());
        await WaitUntilAsync(() => harness.Main.Session.ActiveReconnectChainCount == 0);

        Assert.Equal(asked, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, scheduler.ScheduledCount);
    }

    // Mutant M14: the stop follows the mark alone (the hint condition is dropped), which would
    // also stop a pane reconnect that no chain prepared.
    [Fact]
    public async Task PostConnectConsent_AnAutomaticPaneReconnectOfAStepsOnlyProfile_IsNotStopped()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = StepsProfile(harness);
        await harness.PersistServerAsync(server);
        ControlledProtocolHandler handler = harness.GetHandler("SSH");
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));

        await handler.Started.Task.WaitAsync(TestTimeout);
        Assert.NotNull(BackgroundConnectGate.Peek(Assert.IsType<ServerProfileDto>(handler.LastServer)));
        handler.Result.SetResult(new ConnectionResult(false, "generic refusal", null));
    }
}
