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
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Tests;

/// <summary>
/// The lines the SSH handler writes about the initial PTY size say what size was used and why,
/// and never name the profile or the host they were written for.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SshHandlerTerminalSizeLogIdentityTests
{
    private const string ProfileName = "identity probe profile";
    private const string ProfileHost = "identity-probe.example.test";

    [Fact]
    public async Task TheReportedSizeLineNamesNeitherTheProfileNorTheHost()
    {
        List<string> sizeLog = new();
        using SshHandler handler = CreateHandler(sizeLog);
        handler.ResolveInitialTerminalSize = static (_, _, _) =>
            Task.FromResult(TerminalSizeLookup.Reported(new TerminalSize(132, 43)));

        ConnectionResult result = await handler.ConnectAsync(CreateServer(), new AppSettings(), CancellationToken.None);
        DisposeSession(result);

        Assert.True(result.Success, result.ErrorMessage);
        string line = Assert.Single(sizeLog);
        Assert.True(line.Contains("132x43", StringComparison.Ordinal), line);
        Assert.True(!line.Contains(ProfileName, StringComparison.Ordinal), line);
        Assert.True(!line.Contains(ProfileHost, StringComparison.Ordinal), line);
    }

    [Fact]
    public async Task TheDefaultSizeLineNamesNeitherTheProfileNorTheHost()
    {
        List<string> sizeLog = new();
        using SshHandler handler = CreateHandler(sizeLog);
        handler.ResolveInitialTerminalSize = static (_, _, _) => Task.FromResult(TerminalSizeLookup.NotReportedYet);

        ConnectionResult result = await handler.ConnectAsync(CreateServer(), new AppSettings(), CancellationToken.None);
        DisposeSession(result);

        Assert.True(result.Success, result.ErrorMessage);
        string line = Assert.Single(sizeLog);
        Assert.True(line.Contains("at the default", StringComparison.Ordinal), line);
        Assert.True(!line.Contains(ProfileName, StringComparison.Ordinal), line);
        Assert.True(!line.Contains(ProfileHost, StringComparison.Ordinal), line);
    }

    [Fact]
    public async Task TheCancelledWaitLineNamesNeitherTheProfileNorTheHost()
    {
        List<string> sizeLog = new();
        using CancellationTokenSource cancellation = new();
        using SshHandler handler = CreateHandler(sizeLog);
        handler.ResolveInitialTerminalSize = (_, _, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        };

        try
        {
            ConnectionResult result = await handler.ConnectAsync(CreateServer(), new AppSettings(), cancellation.Token);
            DisposeSession(result);
        }
        catch (OperationCanceledException)
        {
            // The handler rethrows the cancellation after writing its line.
        }

        string line = Assert.Single(sizeLog);
        Assert.True(line.Contains("cancelled", StringComparison.Ordinal), line);
        Assert.True(!line.Contains(ProfileName, StringComparison.Ordinal), line);
        Assert.True(!line.Contains(ProfileHost, StringComparison.Ordinal), line);
    }

    private static void DisposeSession(ConnectionResult? result)
    {
        switch (result?.Session)
        {
            case SshSessionResult ssh:
                ssh.Session.Dispose();
                break;
            case TerminalSessionResult terminal:
                terminal.Session.Dispose();
                break;
        }
    }

    private static SshHandler CreateHandler(List<string> sizeLog)
    {
        LocalizationManager localizer = new LocalizationManager();
        SshHandler handler = new SshHandler(
            new NoTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            AutoAcceptHostKeyVerifier.Instance,
            new X11ServerManager(new InMemoryConfigManager(), localizer),
            dialogService: null!,
            plinkHostKeyProbe: new NeverProbedPlinkHostKeyProbe(),
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: static _ => []),
            plinkAttestation: static _ => PlinkAttestationLease.NotAttested,
            agentRegistryFactory: static _ => new SshAgentRegistry([]),
            connectShellSession: static (_, _, _, _, _, _, _) => Task.CompletedTask,
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
        handler.TerminalSizeLog = line =>
        {
            lock (sizeLog)
            {
                sizeLog.Add(line);
            }
        };
        return handler;
    }

    private static ServerProfileDto CreateServer() => new ServerProfileDto
    {
        Id = "ssh-identity-direct",
        DisplayName = ProfileName,
        RemoteServer = ProfileHost,
        SshPort = DefaultPorts.Ssh,
        ConnectionType = "SSH",
        SshMode = "Embedded",
        SshUsername = "operator",
        UseDirectConnection = true
    };

    /// <summary>A direct connection: no tunnel is set up and none is released.</summary>
    private sealed class NoTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false) =>
            Task.FromResult(
                new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private sealed class NeverProbedPlinkHostKeyProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            Task.FromResult<PlinkHostKeyPresentation?>(null);
    }
}
