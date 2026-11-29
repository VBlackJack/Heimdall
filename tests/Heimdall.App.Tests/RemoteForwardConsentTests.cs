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
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

// A remote forward from a profile that came from a file is asked about at connect time, through
// the real shell: the connection service, the coordinator that answers it, and the session list
// that records the answer. A refused forward is cleared on the copy the handlers receive, so no
// route (library session, external client, Plink, gateway tunnel) opens it.
public sealed partial class SessionCoordinatorPreMountTests
{
    private const int ForwardBindPort = 2222;
    private const int ForwardLocalPort = 8080;

    private static ServerProfileDto ForwardProfile(TestHarness harness, string protocol = "SSH")
    {
        ServerProfileDto server = harness.CreateServer(protocol);
        server.RemoteBindPort = ForwardBindPort;
        server.RemoteLocalPort = ForwardLocalPort;
        server.ExecutionConfirmed = false;
        return server;
    }

    private static ConnectionResult Connected() => new(true, null, null);

    [Fact]
    public async Task RemoteForwardConsent_UnconfirmedForwardOnlyProfile_AsksBeforeTheForwardOpensAndKeepsItWhenAllowed()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = ForwardProfile(harness);
        harness.GetHandler("SSH").Result.SetResult(Connected());

        ConnectionResult result = await harness.Main.ServerList.ConnectionService
            .ConnectSshAsync(server, new AppSettings());

        Assert.True(result.Success);
        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.Contains(ForwardBindPort.ToString(System.Globalization.CultureInfo.InvariantCulture), harness.DialogService.LastConfirmMessage!, StringComparison.Ordinal);
        Assert.Contains(ForwardLocalPort.ToString(System.Globalization.CultureInfo.InvariantCulture), harness.DialogService.LastConfirmMessage!, StringComparison.Ordinal);
        Assert.Equal(ForwardBindPort, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
        Assert.Equal(ForwardLocalPort, harness.GetHandler("SSH").LastServer!.RemoteLocalPort);
        Assert.True(server.ExecutionConfirmed);
    }

    [Fact]
    public async Task RemoteForwardConsent_Declined_ConnectsWithoutTheForwardAndSaysSo()
    {
        using TestHarness harness = TestHarness.Create();
        harness.DialogService.ConfirmResult = false;
        ServerProfileDto server = ForwardProfile(harness);
        harness.GetHandler("SSH").Result.SetResult(Connected());

        ConnectionResult result = await harness.Main.ServerList.ConnectionService
            .ConnectSshAsync(server, new AppSettings());

        Assert.True(result.Success);
        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        ServerProfileDto received = harness.GetHandler("SSH").LastServer!;
        Assert.Equal(0, received.RemoteBindPort);
        Assert.Equal(0, received.RemoteLocalPort);
        Assert.False(server.ExecutionConfirmed);
        Assert.Contains(server.DisplayName, harness.Main.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemoteForwardConsent_DeclinedOnTheExternalClient_ClearsTheForwardToo()
    {
        using TestHarness harness = TestHarness.Create();
        harness.DialogService.ConfirmResult = false;
        ServerProfileDto server = ForwardProfile(harness);
        server.SshMode = "External";
        harness.GetHandler("SSH").Result.SetResult(Connected());

        await harness.Main.ServerList.ConnectionService.ConnectSshAsync(server, new AppSettings());

        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
        Assert.Equal(0, harness.GetHandler("SSH").LastServer!.RemoteLocalPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_DeclinedBehindAGatewayTunnel_ClearsTheForwardBeforeTheTunnelIsBuilt()
    {
        using TestHarness harness = TestHarness.Create();
        harness.DialogService.ConfirmResult = false;
        ServerProfileDto server = ForwardProfile(harness);
        server.UseDirectConnection = false;
        server.SshGatewayId = "gateway-1";
        harness.GetHandler("SSH").Result.SetResult(Connected());

        await harness.Main.ServerList.ConnectionService.ConnectSshAsync(server, new AppSettings());

        Assert.Equal("gateway-1", harness.GetHandler("SSH").LastServer!.SshGatewayId);
        Assert.Equal(0, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_AnotherProtocol_IsNeverAskedAndNeverKeepsTheForward()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = ForwardProfile(harness, "RDP");
        harness.GetHandler("RDP").Result.SetResult(Connected());

        await harness.Main.ServerList.ConnectionService.ConnectRdpAsync(server, new AppSettings());

        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, harness.GetHandler("RDP").LastServer!.RemoteBindPort);
        Assert.Equal(0, harness.GetHandler("RDP").LastServer!.RemoteLocalPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_ConfirmedProfile_IsNotAskedAndKeepsTheForward()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = ForwardProfile(harness);
        server.ExecutionConfirmed = true;
        harness.GetHandler("SSH").Result.SetResult(Connected());

        await harness.Main.ServerList.ConnectionService.ConnectSshAsync(server, new AppSettings());

        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
        Assert.Equal(ForwardBindPort, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_Allowed_IsRecordedOnTheStoredProfileAndTheNextConnectIsSilent()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = ForwardProfile(harness);
        await harness.PersistServerAsync(server);
        harness.GetHandler("SSH").Result.SetResult(Connected());
        ConnectionService connections = harness.Main.ServerList.ConnectionService;

        await connections.ConnectSshAsync(server.CloneFaithfully(), new AppSettings());

        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        List<ServerProfileDto> stored = await harness.Main.ConfigManager.LoadServersAsync();
        ServerProfileDto reloaded = Assert.Single(stored);
        Assert.True(reloaded.ExecutionConfirmed);

        harness.GetHandler("SSH").Reset();
        harness.GetHandler("SSH").Result.SetResult(Connected());
        await connections.ConnectSshAsync(reloaded, new AppSettings());

        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.Equal(ForwardBindPort, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_Declined_IsNotRecordedAndTheNextConnectAsksAgain()
    {
        using TestHarness harness = TestHarness.Create();
        harness.DialogService.ConfirmResult = false;
        ServerProfileDto server = ForwardProfile(harness);
        await harness.PersistServerAsync(server);
        harness.GetHandler("SSH").Result.SetResult(Connected());
        ConnectionService connections = harness.Main.ServerList.ConnectionService;

        await connections.ConnectSshAsync(server.CloneFaithfully(), new AppSettings());
        ServerProfileDto reloaded = Assert.Single(await harness.Main.ConfigManager.LoadServersAsync());
        Assert.False(reloaded.ExecutionConfirmed);

        harness.GetHandler("SSH").Reset();
        harness.GetHandler("SSH").Result.SetResult(Connected());
        await connections.ConnectSshAsync(reloaded, new AppSettings());

        Assert.Equal(2, harness.DialogService.ConfirmCallCount);
    }

    [Fact]
    public async Task RemoteForwardConsent_StartupCommandAndForward_AreAskedOnceAndTheQuestionListsBoth()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = ForwardProfile(harness);
        server.SshStartupCommand = "uptime";
        harness.GetHandler("SSH").Result.SetResult(Connected());

        await harness.Main.ServerList.ConnectionService.ConnectSshAsync(server, new AppSettings());

        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.Contains("uptime", harness.DialogService.LastConfirmMessage!, StringComparison.Ordinal);
        Assert.Contains(ForwardBindPort.ToString(System.Globalization.CultureInfo.InvariantCulture), harness.DialogService.LastConfirmMessage!, StringComparison.Ordinal);
        Assert.Equal(ForwardBindPort, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_StartupCommandDeclined_WithholdsTheForwardWithoutAskingAgain()
    {
        using TestHarness harness = TestHarness.Create();
        harness.DialogService.ConfirmResult = false;
        ServerProfileDto server = ForwardProfile(harness);
        server.SshStartupCommand = "uptime";
        harness.GetHandler("SSH").Result.SetResult(Connected());

        await harness.Main.ServerList.ConnectionService.ConnectSshAsync(server, new AppSettings());

        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
        Assert.Equal(0, harness.GetHandler("SSH").LastServer!.RemoteBindPort);
    }

    [Fact]
    public async Task RemoteForwardConsent_ForwardOnlyProfile_IsAskedByTheCoordinatorEvenWithoutAnyCommand()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = ForwardProfile(harness);

        // No startup command, no step, no environment variable: the post-connect gate has nothing
        // to ask about, and the forward still must be.
        Assert.False(ProfileExecutionTrust.RequiresPostConnectConfirmation(server));
        bool allowed = await harness.Main.Session.AuthorizeRemoteForwardAsync(server);

        Assert.True(allowed);
        Assert.Equal(1, harness.DialogService.ConfirmCallCount);
    }

    [Fact]
    public async Task RemoteForwardConsent_SharedProfile_IsAskedEveryTimeAndNothingIsStored()
    {
        SharedSessionTestData shared = SharedSessionTestData.Create();
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: configManager =>
                new Heimdall.App.Services.SharedSessions.ProfileLookup(configManager, shared.Provider));
        ServerProfileDto profile = shared.Provider.FindProfile(shared.Profile.Id)!;
        profile.RemoteBindPort = ForwardBindPort;
        profile.RemoteLocalPort = ForwardLocalPort;
        profile.ExecutionConfirmed = true;

        Assert.True(await harness.Main.Session.AuthorizeRemoteForwardAsync(profile));
        Assert.True(await harness.Main.Session.AuthorizeRemoteForwardAsync(profile));

        Assert.Equal(2, harness.DialogService.ConfirmCallCount);
        Assert.Empty(await harness.Main.ConfigManager.LoadServersAsync());
    }
}
