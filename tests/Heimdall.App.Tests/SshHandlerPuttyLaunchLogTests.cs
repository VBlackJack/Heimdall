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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Tests;

/// <summary>
/// The line logged when PuTTY is launched names the host and port, never the executable path
/// (the path carries the Windows account name). Read from the log file the shipped writer produces.
/// </summary>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class SshHandlerPuttyLaunchLogTests : IDisposable
{
    private const string TrustedHost = "server01.contoso.local";
    private const string TrustedFingerprint = "SHA256:stored-test-fingerprint";
    private const string ServerId = "ssh-putty-launch-log";

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"Heimdall.PuttyLaunchLog.Tests.{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public SshHandlerPuttyLaunchLogTests()
    {
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public async Task LaunchingPutty_LogsTheLaunchWithoutTheHost_NotTheExecutablePath()
    {
        string puttyPath = Path.GetTempFileName();
        string keyPath = Path.GetTempFileName();
        try
        {
            HostKeyStore hostKeyStore = new HostKeyStore();
            hostKeyStore.Trust(TrustedHost, DefaultPorts.Ssh, TrustedFingerprint);
            using SshHandler handler = CreateHandler(new HostKeyTrustService(hostKeyStore));
            ServerProfileDto server = CreateServer(keyPath);
            server.SshMode = "External";

            // An empty file passes the existence check and is not a program Windows can start.
            await handler.ConnectAsync(
                server,
                new AppSettings { PuttyPath = puttyPath, PlinkPath = puttyPath },
                CancellationToken.None);

            FileLogger.Flush();
            string log = File.ReadAllText(Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log")));

            Assert.Contains("Launching PuTTY", log, StringComparison.Ordinal);
            Assert.DoesNotContain(TrustedHost, log, StringComparison.Ordinal);
            Assert.DoesNotContain("putty launch log", log, StringComparison.Ordinal);
            // The writer masks full paths, so the file name is what would survive in the log.
            Assert.DoesNotContain(Path.GetFileName(puttyPath), log, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(puttyPath);
            File.Delete(keyPath);
        }
    }

    private static ServerProfileDto CreateServer(string keyPath) => new ServerProfileDto
    {
        Id = ServerId,
        DisplayName = "putty launch log",
        ConnectionType = "SSH",
        RemoteServer = TrustedHost,
        SshPort = DefaultPorts.Ssh,
        SshMode = "Embedded",
        SshUsername = "operator",
        SshKeyPath = keyPath,
        UseDirectConnection = true
    };

    private static SshHandler CreateHandler(IHostKeyTrustService hostKeyTrustService)
    {
        LocalizationManager localizer = new LocalizationManager();
        return new SshHandler(
            new NoTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            new HostKeyStore(),
            hostKeyTrustService,
            AutoAcceptHostKeyVerifier.Instance,
            new X11ServerManager(new InMemoryConfigManager(), localizer),

            // Key-only: nothing is asked, so touching the dialog fails loudly.
            dialogService: null!,
            plinkHostKeyProbe: new NeverProbedPlinkHostKeyProbe(),
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: static _ => []),
            plinkAttestation: static _ => PlinkAttestationLease.NotAttested,
            agentRegistryFactory: static _ => new SshAgentRegistry([]),
            startPipeModeSession: null,
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
    }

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
