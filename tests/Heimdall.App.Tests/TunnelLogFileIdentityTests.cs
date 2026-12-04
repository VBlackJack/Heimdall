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
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;
using Microsoft.Extensions.Time.Testing;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// The whole tunnel log, read from the file the shipped writer produces: no
/// line a tunnel attempt wrote names the gateway, the server or the relayed
/// refusal.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class TunnelLogFileIdentityTests : IDisposable
{
    private const string RelayedServerRefusal = "Permission denied (publickey) for relayed-account-name.";

    private readonly string _logDirectory;
    private readonly string _keyFilePath;
    private readonly string _gatewayId = Guid.NewGuid().ToString("N");

    public TunnelLogFileIdentityTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-log-{Guid.NewGuid():N}");
        _keyFilePath = Path.Combine(Path.GetTempPath(), $"heimdall-gateway-{Guid.NewGuid():N}.pem");
        File.WriteAllText(_keyFilePath, "not parsed: the SSH client factory is replaced in these tests");

        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            File.Delete(_keyFilePath);
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp file is not worth failing a test over.
        }
    }

    [Fact]
    public async Task NoTunnelLogLine_NamesTheGatewayTheServerOrTheRefusal()
    {
        FakeTimeProvider clock = new();
        TunnelService service = new(
            new TunnelManager(ResolveVerifierAsync, CreateClient, ConnectAndFailAsync),
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            new ConnectionStateMachine(),
            new LocalizationManager(),
            RejectingHostKeyVerifier.Instance,
            new NeverProbedPlinkHostKeyProbe(),
            clock,
            _ => new SshAgentRegistry([]),
            new TunnelFailureLogCoalescer(clock, TunnelFailureLogCoalescer.DefaultWindow));

        SshGatewayDto gateway = new SshGatewayDto
        {
            Id = _gatewayId,
            Name = "bastion",
            Host = "gw.example.test",
            Port = 2222,
            User = "ssh-user",
            KeyPath = _keyFilePath
        };

        for (int profile = 0; profile < 3; profile++)
        {
            await service.SetupTunnelIfNeededAsync(
                new ServerProfileDto
                {
                    Id = $"server-{profile}",
                    RemoteServer = "target.example.test",
                    RemotePort = 3389,
                    ConnectionType = "RDP",
                    SshGatewayId = gateway.Id,
                    UseDirectConnection = false
                },
                3389,
                new AppSettings { SshGateways = [gateway] },
                CancellationToken.None);
            clock.Advance(TimeSpan.FromMilliseconds(200));
        }

        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        List<string> tunnelLines = File.ReadAllLines(path)
            .Where(line => line.Contains("tunnel", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // The positive control: the attempts did write tunnel lines, so the
        // absence checks below are not passing over an empty list.
        Assert.True(tunnelLines.Count >= 6, $"Only {tunnelLines.Count} tunnel lines were written.");

        foreach (string line in tunnelLines)
        {
            Assert.DoesNotContain(_gatewayId, line, StringComparison.Ordinal);
            Assert.DoesNotContain("server-", line, StringComparison.Ordinal);
            Assert.DoesNotContain("relayed-account-name", line, StringComparison.Ordinal);
            Assert.DoesNotContain("example.test", line, StringComparison.Ordinal);
        }
    }

    private static Task<PinnedFingerprintVerifier> ResolveVerifierAsync(
        SshConnectionParams connectionParams,
        string verificationHost,
        int verificationPort,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken cancellationToken) =>
        Task.FromResult(new PinnedFingerprintVerifier(verificationHost, verificationPort, "SHA256:pinned"));

    private static SshClient CreateClient(SshConnectionParams connectionParams) =>
        new SshClient(new ConnectionInfo(
            connectionParams.Host,
            connectionParams.Port,
            connectionParams.Username,
            new NoneAuthenticationMethod(connectionParams.Username)));

    private static Task ConnectAndFailAsync(
        SshClient client,
        string verificationHost,
        int verificationPort,
        PinnedFingerprintVerifier pinnedVerifier,
        CancellationToken cancellationToken,
        string cancelLogMessage) =>
        throw new SshAuthenticationException(RelayedServerRefusal);

    private sealed class NeverProbedPlinkHostKeyProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            throw new InvalidOperationException("These tests never reach the Plink fallback.");
    }
}
