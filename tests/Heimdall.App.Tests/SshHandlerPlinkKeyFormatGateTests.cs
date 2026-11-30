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
using System.Text;
using System.Text.Json;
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
using Heimdall.Ssh.Pageant;
using Heimdall.Ssh.Plink;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// The Plink retry after a refused sign-in is not made with a key file Plink cannot read.
/// </summary>
/// <remarks>
/// The dial is replaced and nothing else: the classification, the retry decision and the message
/// composition run as they ship. The retry is observed through the relay the shell uses, which the
/// handler calls on the line after the decision and nowhere else.
/// </remarks>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SshHandlerPlinkKeyFormatGateTests : IDisposable
{
    private const string ServerId = "ssh-plink-key-format";
    private const string TrustedHost = "server01.contoso.local";
    private const string TrustedFingerprint = "SHA256:stored-test-fingerprint";
    private const string RefusalText = "Permission denied (publickey).";
    private const string NotPpkSentence = "FIXTURE this key file is not a PuTTY key.";
    private const string PuttyHeader = "PuTTY-User-Key-File-3: ssh-ed25519\r\nEncryption: none\r\n";
    private const string OpenSshHeader = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n";

    private readonly CredentialProtectorStateScope _protectorState = new();
    private readonly string _directory;

    public SshHandlerPlinkKeyFormatGateTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"heimdall-keygate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "en.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [SshLocalizationKeys.ErrorPlinkKeyFileNotPpk] = NotPpkSentence
            }));
    }

    public void Dispose()
    {
        _protectorState.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public async Task AnOpenSshKey_WithNoPasswordAndNoAgent_IsNotRetriedThroughPlink()
    {
        Outcome outcome = await ConnectAsync(OpenSshBytes());

        Assert.False(outcome.Result.Success);
        Assert.Empty(outcome.RetryRelayed);
        Assert.EndsWith($" {NotPpkSentence}", outcome.Result.ErrorMessage, StringComparison.Ordinal);
        Assert.NotNull(outcome.Result.Failure);
        Assert.Equal(SessionFailureStage.SshPlinkFallback, outcome.Result.Failure.Stage);
        Assert.Equal(outcome.Result.ErrorMessage, outcome.Result.Failure.Detail);
    }

    [Fact]
    public async Task APuttyKey_IsRetriedThroughPlink()
    {
        Outcome outcome = await ConnectAsync(Encoding.ASCII.GetBytes(PuttyHeader));

        Assert.Equal([ServerId], outcome.RetryRelayed);
    }

    [Fact]
    public async Task APuttyKeyAfterAByteOrderMark_IsRetriedThroughPlink()
    {
        byte[] body = [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes(PuttyHeader)];

        Outcome outcome = await ConnectAsync(body);

        Assert.Equal([ServerId], outcome.RetryRelayed);
    }

    [Fact]
    public async Task AnEmptyKeyFile_IsRetriedThroughPlink()
    {
        Outcome empty = await ConnectAsync([]);

        Assert.Equal([ServerId], empty.RetryRelayed);
    }

    [Fact]
    public async Task AnOpenSshKey_WithAStoredPassword_IsRetriedThroughPlink()
    {
        Outcome outcome = await ConnectAsync(OpenSshBytes(), storedPassword: "cipher");

        Assert.Equal([ServerId], outcome.RetryRelayed);
    }

    [Fact]
    public async Task AnOpenSshKey_WithAPlinkCompatibleAgent_IsRetriedThroughPlink()
    {
        Outcome outcome = await ConnectAsync(OpenSshBytes(), agentName: PageantAgent.AgentName);

        Assert.Equal([ServerId], outcome.RetryRelayed);
    }

    [Fact]
    public async Task AnOpenSshKey_OnAServerOfferingGssapi_IsRetriedThroughPlink()
    {
        Outcome outcome = await ConnectAsync(
            OpenSshBytes(),
            refusal: "Permission denied (publickey,gssapi-with-mic).");

        Assert.Equal([ServerId], outcome.RetryRelayed);
    }

    private static byte[] OpenSshBytes() => Encoding.ASCII.GetBytes(OpenSshHeader);

    private async Task<Outcome> ConnectAsync(
        byte[] keyContent,
        string? storedPassword = null,
        string? agentName = null,
        string refusal = RefusalText)
    {
        string plinkPath = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".exe");
        string keyPath = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".key");
        File.WriteAllBytes(plinkPath, []);
        File.WriteAllBytes(keyPath, keyContent);

        List<string> relayed = [];
        ConnectionResult? result = null;
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(_directory, "en");
        HostKeyStore hostKeyStore = new HostKeyStore();
        hostKeyStore.Trust(TrustedHost, DefaultPorts.Ssh, TrustedFingerprint);
        IReadOnlyList<ISshAgent> agents = agentName is null ? [] : [new FakeAgent(agentName)];
        using SshHandler handler = new SshHandler(
            new NoTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            new HostKeyStore(),
            new HostKeyTrustService(hostKeyStore),
            AutoAcceptHostKeyVerifier.Instance,
            new X11ServerManager(new InMemoryConfigManager(), localizer),
            dialogService: null!,
            plinkHostKeyProbe: new NeverProbedPlinkHostKeyProbe(),
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: static _ => []),
            plinkAttestation: static _ => PlinkAttestationLease.NotAttested,
            agentRegistryFactory: _ => new SshAgentRegistry(agents),
            connectShellSession: (_, _, _, _, _, _, _) => throw new SshAuthenticationException(refusal),
            startPipeModeSession: (_, _, _, _, _, _) => Task.CompletedTask,
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
        handler.PlinkRetryStarting = relayed.Add;
        handler.ResolveInitialTerminalSize = (_, _, _) =>
            Task.FromResult(TerminalSizeLookup.Reported(new TerminalSize(80, 24)));

        ServerProfileDto server = new ServerProfileDto
        {
            Id = ServerId,
            DisplayName = "plink key format",
            ConnectionType = "SSH",
            RemoteServer = TrustedHost,
            SshPort = DefaultPorts.Ssh,
            SshMode = "Embedded",
            SshUsername = "operator",
            SshKeyPath = keyPath,
            SshPasswordEncrypted = storedPassword,
            UseDirectConnection = true
        };

        try
        {
            result = await handler.ConnectAsync(
                server,
                new AppSettings { PlinkPath = plinkPath },
                CancellationToken.None);
            return new Outcome(result, relayed);
        }
        finally
        {
            if (result?.Session is TerminalSessionResult terminal)
            {
                terminal.Session.Dispose();
            }
        }
    }

    private sealed record Outcome(ConnectionResult Result, List<string> RetryRelayed);

    private sealed class FakeAgent(string name) : ISshAgent
    {
        public string Name { get; } = name;
        public bool IsAvailable() => true;
        public IReadOnlyList<ISshAgentKey> GetIdentities() => [];
    }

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
