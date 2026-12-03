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

using System.ComponentModel;
using System.IO;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Tests;

/// <summary>
/// A PuTTY or Plink that cannot be started shows a fixed localized sentence chosen by the kind of
/// failure, never the exception text (which names the executable path and so the Windows account).
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SshHandlerLaunchFailureTests
{
    private const string TrustedHost = "server01.contoso.local";
    private const string TrustedFingerprint = "SHA256:stored-test-fingerprint";
    private const string ServerId = "ssh-launch-failure";
    private const string LeakedPath = @"C:\Users\secret-account\tools\plink.exe";
    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorPathNotFound = 3;
    private const int ErrorVirusInfected = 225;
    private const int ErrorBlockedByPolicy = 1260;
    private const int ErrorWdacBlocked = 4551;

    public static TheoryData<Exception, string> PlinkStartFailures => new()
    {
        { new FileNotFoundException("not found " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchFileNotFound },
        { new DirectoryNotFoundException("no folder " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchFileNotFound },
        { new Win32Exception(ErrorFileNotFound, "cannot find " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchFileNotFound },
        { new Win32Exception(ErrorPathNotFound, "no path " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchFileNotFound },
        { new Win32Exception(ErrorBlockedByPolicy, "policy " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchAccessDenied },
        { new Win32Exception(ErrorWdacBlocked, "wdac " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchAccessDenied },
        { new Win32Exception(ErrorVirusInfected, "virus " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchAccessDenied },
        { new UnauthorizedAccessException("denied " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchAccessDenied },
        { new Win32Exception(ErrorAccessDenied, "denied " + LeakedPath), SshLocalizationKeys.ErrorSshLaunchAccessDenied },
        { new InvalidOperationException("other " + LeakedPath), SshLocalizationKeys.ErrorConnectionFailed },
    };

    [Theory]
    [MemberData(nameof(PlinkStartFailures))]
    public async Task APlinkThatCannotStart_ShowsAFixedSentenceChosenByTheKind(Exception failure, string expectedKey)
    {
        ConnectionStateMachine stateMachine = new ConnectionStateMachine();
        ConnectionResult result = await ConnectViaPlinkAsync(failure, stateMachine);

        string expected = new LocalizationManager()[expectedKey];
        Assert.False(result.Success);
        Assert.Equal(expected, result.ErrorMessage);
        Assert.Equal(expected, result.Failure?.Detail);
        Assert.Equal(expected, stateMachine.GetStateData(ServerId)?.ErrorMessage);
        Assert.DoesNotContain("secret-account", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-account", result.Failure?.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APuttyThatCannotStart_ShowsAFixedSentence_NotTheExceptionText()
    {
        string puttyPath = Path.GetTempFileName();
        string keyPath = Path.GetTempFileName();
        try
        {
            HostKeyStore hostKeyStore = new HostKeyStore();
            hostKeyStore.Trust(TrustedHost, DefaultPorts.Ssh, TrustedFingerprint);
            ConnectionStateMachine stateMachine = new ConnectionStateMachine();
            using SshHandler handler = CreateHandler(
                startPipeModeSession: null,
                hostKeyTrustService: new HostKeyTrustService(hostKeyStore),
                stateMachine: stateMachine);
            ServerProfileDto server = CreateServer(keyPath);
            server.SshMode = "External";

            // An empty file passes the existence check and is not a program Windows can start.
            ConnectionResult result = await handler.ConnectAsync(
                server,
                new AppSettings { PuttyPath = puttyPath, PlinkPath = puttyPath },
                CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(new LocalizationManager()[SshLocalizationKeys.ErrorConnectionFailed], result.ErrorMessage);
            Assert.Equal(result.ErrorMessage, result.Failure?.Detail);
            Assert.Equal(result.ErrorMessage, stateMachine.GetStateData(ServerId)?.ErrorMessage);
        }
        finally
        {
            File.Delete(puttyPath);
            File.Delete(keyPath);
        }
    }

    private static async Task<ConnectionResult> ConnectViaPlinkAsync(
        Exception startFailure,
        ConnectionStateMachine stateMachine)
    {
        string plinkPath = Path.GetTempFileName();
        string keyPath = Path.GetTempFileName();
        try
        {
            HostKeyStore hostKeyStore = new HostKeyStore();
            hostKeyStore.Trust(TrustedHost, DefaultPorts.Ssh, TrustedFingerprint);
            using SshHandler handler = CreateHandler(
                startPipeModeSession: (_, _, _, _, _, _) => throw startFailure,
                hostKeyTrustService: new HostKeyTrustService(hostKeyStore),
                stateMachine: stateMachine);
            handler.ResolveInitialTerminalSize = (_, _, _) =>
                Task.FromResult(TerminalSizeLookup.Reported(new TerminalSize(80, 24)));

            return await handler.ConnectSshViaPlinkAsync(
                CreateServer(keyPath),
                new AppSettings { PlinkPath = plinkPath },
                TrustedHost,
                DefaultPorts.Ssh,
                usesTunnel: false,
                originalFailure: null,
                CancellationToken.None);
        }
        finally
        {
            File.Delete(plinkPath);
            File.Delete(keyPath);
        }
    }

    private static ServerProfileDto CreateServer(string keyPath) => new ServerProfileDto
    {
        Id = ServerId,
        DisplayName = "launch failure",
        ConnectionType = "SSH",
        RemoteServer = TrustedHost,
        SshPort = DefaultPorts.Ssh,
        SshMode = "Embedded",
        SshUsername = "operator",
        SshKeyPath = keyPath,
        UseDirectConnection = true
    };

    private static SshHandler CreateHandler(
        SshHandler.StartPipeModeSession? startPipeModeSession,
        IHostKeyTrustService hostKeyTrustService,
        ConnectionStateMachine stateMachine)
    {
        LocalizationManager localizer = new LocalizationManager();
        return new SshHandler(
            new NoTunnelService(),
            stateMachine,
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
            startPipeModeSession: startPipeModeSession,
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
