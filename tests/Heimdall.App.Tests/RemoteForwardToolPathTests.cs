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

using System.Runtime.Versioning;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The tools that build their own tunnel (key scan and revocation here) cannot ask, so a profile
/// whose remote forward is not confirmed reaches the tunnel service with the forward cleared.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class RemoteForwardToolPathTests : IDisposable
{
    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    public void Dispose() => _scope.Dispose();

    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(true, 2222, 8080)]
    public async Task FleetTarget_Tunnel_ReceivesTheForwardOnlyWhenItIsConfirmed(
        bool confirmed,
        int expectedBind,
        int expectedLocal)
    {
        RecordingTunnelService tunnels = new();
        ServerProfileDto server = new()
        {
            Id = "srv-1",
            DisplayName = "App1",
            ConnectionType = "SSH",
            RemoteServer = "app1.internal",
            SshPort = 22,
            UseDirectConnection = false,
            SshGatewayId = "gateway-1",
            RemoteBindPort = 2222,
            RemoteLocalPort = 8080,
            ExecutionConfirmed = confirmed
        };

        SshFleetAuthorizedKeysTarget target = SshFleetAuthorizedKeysDialogViewModel.BuildTarget(
            server,
            new AppSettings(),
            tunnels,
            services: null,
            new LocalizationManager(),
            CancellationToken.None);
        await target.ResolveConnectionAsync!(CancellationToken.None);

        Assert.Equal(expectedBind, tunnels.SeenBindPort);
        Assert.Equal(expectedLocal, tunnels.SeenLocalPort);

        // The profile of the inventory is never changed by the tool.
        Assert.Equal(2222, server.RemoteBindPort);
        Assert.Equal(8080, server.RemoteLocalPort);
    }

    private sealed class RecordingTunnelService : ITunnelService
    {
        public int SeenBindPort { get; private set; } = -1;

        public int SeenLocalPort { get; private set; } = -1;

        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
        {
            SeenBindPort = server.RemoteBindPort;
            SeenLocalPort = server.RemoteLocalPort;
            return Task.FromResult(
                new TunnelSetupOutcome(true, false, server.RemoteServer ?? string.Empty, remotePort, (string?)null, null));
        }

        public void UpdateSettings(AppSettings settings)
        {
        }

        public TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }
}
