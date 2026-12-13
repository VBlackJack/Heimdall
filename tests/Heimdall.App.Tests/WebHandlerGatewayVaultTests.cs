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
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.Tests;

/// <summary>
/// Decrypting a web console password must happen before opening a gateway SOCKS tunnel so a
/// locked vault never leaves an orphaned tunnel lease behind.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class WebHandlerGatewayVaultTests : IDisposable
{
    private const int TestSocksPort = 41001;
    private const int TunnelLocalPort = 52000;

    private readonly CredentialProtectorStateScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
    }

    [Fact]
    public async Task ConnectAsync_LockedVaultBehindGateway_ThrowsBeforeRequestingTunnel()
    {
        using var dek = VaultKeyManager.GenerateDek();
        CredentialProtector.SetVaultEnabled(true);
        CredentialProtector.SetVaultKey(dek);
        string blob = CredentialProtector.Protect("web-secret-password");
        CredentialProtector.ClearVaultKey();

        var stateMachine = new ConnectionStateMachine();
        Assert.True(stateMachine.TryTransition("web-gw-locked", ConnectionState.Initializing));

        var tunnels = new RecordingTunnelService();
        var ports = new WebGatewayProxyPorts(() => TestSocksPort);
        var handler = new WebHandler(
            stateMachine,
            new LocalizationManager(),
            _ => throw new InvalidOperationException("no external launch expected"),
            tunnels,
            ports);

        ServerProfileDto profile = new()
        {
            Id = "web-gw-locked",
            DisplayName = "iLO",
            ConnectionType = "WEB",
            RemoteServer = "ilo.example.test",
            WebPort = DefaultPorts.HttpsStd,
            WebUsername = "admin",
            WebPasswordEncrypted = blob,
            SshGatewayId = "gw-1",
            UseDirectConnection = false,
            WebOpenExternally = false,
        };

        await Assert.ThrowsAsync<VaultLockedException>(
            () => handler.ConnectAsync(profile, new AppSettings(), CancellationToken.None));

        Assert.Empty(tunnels.Requests);
    }

    [Fact]
    public async Task ConnectAsync_ExternalDirectWithLockedPassword_SkipsDecryption()
    {
        using var dek = VaultKeyManager.GenerateDek();
        CredentialProtector.SetVaultEnabled(true);
        CredentialProtector.SetVaultKey(dek);
        string blob = CredentialProtector.Protect("web-secret-password");
        CredentialProtector.ClearVaultKey();

        var stateMachine = new ConnectionStateMachine();
        Assert.True(stateMachine.TryTransition("web-ext-locked", ConnectionState.Initializing));

        int launches = 0;
        var tunnels = new RecordingTunnelService();
        var handler = new WebHandler(
            stateMachine,
            new LocalizationManager(),
            _ =>
            {
                launches++;
                return null;
            },
            tunnels,
            new WebGatewayProxyPorts(() => TestSocksPort));

        ServerProfileDto profile = new()
        {
            Id = "web-ext-locked",
            DisplayName = "iLO",
            ConnectionType = "WEB",
            RemoteServer = "ilo.example.test",
            WebPort = DefaultPorts.HttpsStd,
            WebPasswordEncrypted = blob,
            UseDirectConnection = true,
            WebOpenExternally = true,
        };

        ConnectionResult result = await handler.ConnectAsync(profile, new AppSettings(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, launches);
        Assert.Empty(tunnels.Requests);
    }

    private sealed class RecordingTunnelService : ITunnelService
    {
        public List<(ServerProfileDto Profile, int RemotePort)> Requests { get; } = [];

        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
        {
            Requests.Add((server, remotePort));
            return Task.FromResult(new TunnelSetupOutcome(true, true, "127.0.0.1", TunnelLocalPort, null, null));
        }

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }
}
