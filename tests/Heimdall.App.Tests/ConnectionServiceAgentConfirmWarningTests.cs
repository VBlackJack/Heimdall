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
/// A connection that signs without the confirmation prompt says so once it is established: the
/// warning is appended to the handler's own, kept for the session shell, and taken once.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class ConnectionServiceAgentConfirmWarningTests : IDisposable
{
    private const string NotApplied =
        "Signing confirmation does not apply to this connection: the agent signs without Heimdall's prompt.";

    private readonly CredentialProtectorStateScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
    }

    private static async Task<(ConnectionService Service, string Root)> CreateServiceAsync(IProtocolHandler handler)
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-agent-confirm", Guid.NewGuid().ToString("N"));
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        ConnectionService service = new(new ConfigManager(root), localizer, new NoTunnel(), [handler]);
        return (service, root);
    }

    private static ServerProfileDto Profile(string sshMode, bool forwarding = false) => new()
    {
        Id = "session-1",
        DisplayName = "Confirm Test",
        ConnectionType = "SSH",
        RemoteServer = "ssh.example.com",
        SshMode = sshMode,
        SshAgentForwarding = forwarding
    };

    [Fact]
    public async Task UncoveredConnection_StoresTheWarningAndItIsTakenOnce()
    {
        (ConnectionService service, string root) = await CreateServiceAsync(
            new FixedHandler(new ConnectionResult(true, null, new TerminalSessionResult(new AgentConfirmCoverageTests.InertTerminalSession()))));
        try
        {
            ConnectionResult result = await service.ConnectSshAsync(
                Profile("Embedded", forwarding: true),
                new AppSettings { SshConfirmAgentSigning = true });

            Assert.Equal(NotApplied, result.Warning);
            Assert.Equal(NotApplied, service.TakeConnectWarning("session-1"));
            Assert.Null(service.TakeConnectWarning("session-1"));
        }
        finally
        {
            service.Dispose();
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task ExistingWarning_IsKeptAndTheNewOneIsAppended()
    {
        (ConnectionService service, string root) = await CreateServiceAsync(
            new FixedHandler(new ConnectionResult(true, null, null, Warning: "Port forward failed.")));
        try
        {
            ConnectionResult result = await service.ConnectSshAsync(
                Profile("OpenSsh"),
                new AppSettings { SshConfirmAgentSigning = true });

            Assert.Equal("Port forward failed. " + NotApplied, result.Warning);
            Assert.Equal("Port forward failed. " + NotApplied, service.TakeConnectWarning("session-1"));
        }
        finally
        {
            service.Dispose();
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task CoveredConnection_AddsNothing()
    {
        (ConnectionService service, string root) = await CreateServiceAsync(
            new FixedHandler(new ConnectionResult(true, null, null)));
        try
        {
            ConnectionResult result = await service.ConnectSshAsync(
                Profile("Embedded"),
                new AppSettings { SshConfirmAgentSigning = true });

            Assert.Null(result.Warning);
            Assert.Null(service.TakeConnectWarning("session-1"));
        }
        finally
        {
            service.Dispose();
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task ConfirmationOff_AddsNothing()
    {
        (ConnectionService service, string root) = await CreateServiceAsync(
            new FixedHandler(new ConnectionResult(true, null, null)));
        try
        {
            ConnectionResult result = await service.ConnectSshAsync(
                Profile("OpenSsh"),
                new AppSettings { SshConfirmAgentSigning = false });

            Assert.Null(result.Warning);
        }
        finally
        {
            service.Dispose();
            DeleteQuietly(root);
        }
    }

    private static void DeleteQuietly(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FixedHandler(ConnectionResult result) : IProtocolHandler
    {
        public string Protocol => "SSH";

        public Task<ConnectionResult> ConnectAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
            => Task.FromResult(result);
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
