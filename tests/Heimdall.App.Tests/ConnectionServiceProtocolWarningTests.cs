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
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// The warning a connection ends with is kept for the connected status whatever the protocol, and
/// every place that writes a status after a connection repeats it.
/// </summary>
public sealed class ConnectionServiceProtocolWarningTests
{
    [Theory]
    [InlineData("RDP")]
    [InlineData("SFTP")]
    [InlineData("WINRM")]
    public async Task AWarningOfAnyProtocol_IsKeptForTheStatus(string protocol)
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-protocol-warning", Guid.NewGuid().ToString("N"));
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        using ConnectionService service = new(
            new ConfigManager(root),
            localizer,
            new NoTunnel(),
            [new WarningHandler(protocol)]);
        ServerProfileDto server = new()
        {
            Id = "session-" + protocol,
            DisplayName = "Warning Test",
            ConnectionType = protocol,
            RemoteServer = "host.example.com"
        };
        try
        {
            _ = protocol switch
            {
                "RDP" => await service.ConnectRdpAsync(server, new AppSettings()),
                "SFTP" => await service.ConnectSftpAsync(server, new AppSettings()),
                _ => await service.ConnectWinRmAsync(server, new AppSettings()),
            };

            Assert.Equal("kept warning", service.TakeConnectWarning(server.Id));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("ViewModels/Session/SessionCoordinator.cs")]
    [InlineData("ViewModels/MainViewModel.cs")]
    [InlineData("ViewModels/CommandPalette/CommandPaletteViewModel.cs")]
    public void NoExternalLaunchStatus_DropsTheConnectWarning(string relativePath)
    {
        string source = File.ReadAllText(Path.Combine(
            [Views.EmbeddedRdp.ViewSource.RepoRoot(), "src", "Heimdall.App", .. relativePath.Split('/')]));

        Assert.DoesNotContain(
            "StatusText = _localizer[\"StatusLaunchedExternalClient\"];",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheCompanionSftpConnection_TakesItsStoredWarning()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            "private async Task AutoOpenSftpAsync(");

        SourceStatements.AssertStatementChain(
            logic,
            "try",
            "_ = _main.ServerList.ConnectionService.TakeConnectWarning(sftpSessionId);");
    }

    private sealed class WarningHandler(string protocol) : IProtocolHandler
    {
        public string Protocol => protocol;

        public Task<ConnectionResult> ConnectAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
            => Task.FromResult(new ConnectionResult(true, null, null, Warning: "kept warning"));
    }

    private sealed class NoTunnel : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
            => Task.FromResult(new TunnelSetupOutcome(true, false, server.RemoteServer ?? string.Empty, remotePort, (string?)null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort)
            => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }
}
