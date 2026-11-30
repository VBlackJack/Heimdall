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
using System.Reflection;
using System.Text;
using System.Text.Json;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Pageant;
using Heimdall.Ssh.Plink;
using Microsoft.Extensions.Time.Testing;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// After the user declines an agent signature, nothing outside the prompt-guarded path may sign
/// the declined key: neither the Plink retry of a session, nor the Plink fallback of a gateway,
/// nor the next sign-in of an unattended reconnect.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SshAgentDeclineRetryGateTests : IDisposable
{
    private const string RefusalFromServer = "Permission denied.";
    private const string GatewayRefusal = "Permission denied (publickey).";
    private const string GatewayId = "0b6d1f52-6a37-4a3c-93de-7d2f8e41c9a7";
    private const string ServerId = "5d3a9a40-6b7c-4b9e-8a53-0f7c2e1d6b18";
    private const string RetryingViaPlinkStatus = "FIXTURE retrying through the interactive client.";
    private const string AuthRejectedSentence = "FIXTURE the server refused this sign-in.";
    private const string DeclinedSentence = "FIXTURE the agent signature was declined.";
    private const string ForwardingModeSentence = "FIXTURE the Plink fallback cannot open this forward.";
    private const int SocksProxyPort = 1080;

    private readonly CredentialProtectorStateScope _protectorState = new();
    private readonly string _scratch;
    private readonly string _localesPath;
    private readonly string _keyFilePath;

    public SshAgentDeclineRetryGateTests()
    {
        _scratch = Path.Combine(Path.GetTempPath(), $"heimdall-decline-gate-{Guid.NewGuid():N}");
        _localesPath = Path.Combine(_scratch, "locales");
        Directory.CreateDirectory(_localesPath);
        File.WriteAllText(
            Path.Combine(_localesPath, "en.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["ErrorSshAuthRejected"] = AuthRejectedSentence,
                ["ErrorSshAgentSigningDeclined"] = DeclinedSentence,
                [SshLocalizationKeys.StatusSshRetryingViaPlink] = RetryingViaPlinkStatus,
                [SshLocalizationKeys.ErrorPlinkForwardingModeUnsupported] = ForwardingModeSentence
            }));

        _keyFilePath = Path.Combine(_scratch, "gateway.pem");
        File.WriteAllText(_keyFilePath, "not parsed: the SSH client factory is replaced in these tests");
    }

    public void Dispose()
    {
        _protectorState.Dispose();

        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    /// <summary>The control: the same refusal without a decline is retried through Plink.</summary>
    [Fact]
    public async Task ARefusalWithoutADecline_IsRetriedThroughPlink()
    {
        using Harness harness = await CreateHarnessAsync(declined: false);

        await harness.ConnectAsync();

        Assert.Contains(RetryingViaPlinkStatus, harness.Statuses);
    }

    [Fact]
    public async Task ARefusalAfterADecline_IsNotRetriedThroughPlink_AndIsReportedAsTheDecline()
    {
        using Harness harness = await CreateHarnessAsync(declined: true);

        ConnectionResult result = await harness.ConnectAsync();

        Assert.False(result.Success);
        Assert.DoesNotContain(RetryingViaPlinkStatus, harness.Statuses);
        Assert.Equal(DeclinedSentence, result.ErrorMessage);
    }

    /// <summary>The control: a refused gateway sign-in with no decline reaches the Plink fallback.</summary>
    [Fact]
    public async Task AGatewayRefusalWithoutADecline_ReachesThePlinkFallback()
    {
        GatewayHarness harness = await CreateGatewayHarnessAsync(declined: false);

        TunnelSetupOutcome outcome = await harness.ConnectAsync();

        Assert.False(outcome.Success);
        Assert.Equal(SshFailureCode.ForwardingFailed, outcome.FailureCode);
        Assert.Contains(ForwardingModeSentence, outcome.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGatewayRefusalAfterADecline_NeverReachesThePlinkFallback()
    {
        GatewayHarness harness = await CreateGatewayHarnessAsync(declined: true);

        TunnelSetupOutcome outcome = await harness.ConnectAsync();

        Assert.False(outcome.Success);
        Assert.Equal(SshFailureCode.AgentSigningDeclined, outcome.FailureCode);
        Assert.DoesNotContain(ForwardingModeSentence, outcome.ErrorMessage!, StringComparison.Ordinal);
        Assert.Empty(harness.TunnelManager.GetActiveTunnels());
    }

    /// <summary>
    /// The copy the tunnel service makes of each hop keeps the decline of the hop it copies.
    /// </summary>
    [Fact]
    public async Task TheHopCopiesOfTheTunnelService_ShareTheDeclineOfTheirSource()
    {
        GatewayHarness harness = await CreateGatewayHarnessAsync(declined: false);
        List<SshConnectionParams> chain =
        [
            new() { Host = "gw.example.test", Port = 22, Username = "user" },
        ];
        MethodInfo attach = typeof(TunnelService).GetMethod(
            "AttachInteractiveAuth",
            BindingFlags.NonPublic | BindingFlags.Instance)!;

        var copies = (List<SshConnectionParams>)attach.Invoke(
            harness.Service,
            [chain, new AppSettings(), CancellationToken.None, null])!;

        Assert.Same(chain[0].AgentSigning, copies[0].AgentSigning);
    }

    /// <summary>
    /// An unattended reconnect that must not ask refuses each key once, records that a
    /// confirmation is waiting, and stops.
    /// </summary>
    [Fact]
    public void AnUnattendedRefusal_AsksEachKeyOnce_RecordsTheNeed_AndStopsOnTheDecline()
    {
        FakeAgentKey first = new("ssh-rsa", "first");
        FakeAgentKey second = new("ssh-rsa", "second");
        BackgroundPromptRecorder recorder = new();
        Func<ISshAgentKey, bool> refuse = BackgroundPrompts.AgentConfirm(
            new AppSettings { SshConfirmAgentSigning = true },
            recorder)!;
        int asked = 0;
        SshAgentSigningObservation observation = new();
        SshAgentDeclineLedger ledger = new(observation);
        IPrivateKeySource[] sources = SshAgentAlgorithmSource.BuildSources(
            [first, second],
            confirmSign: key =>
            {
                asked++;
                return refuse(key);
            },
            targetHost: "host.example.test",
            targetPort: 22,
            declineLedger: ledger);

        Assert.Throws<SshAgentSigningDeclinedException>(() =>
            SshAgentAuthenticationMethod.Authenticate(
                () =>
                {
                    foreach (HostAlgorithm algorithm in sources.SelectMany(s => s.HostKeyAlgorithms))
                    {
                        algorithm.Sign([1]);
                    }

                    return AuthenticationResult.Failure;
                },
                () => null,
                () => sources.Any(s => s.HostKeyAlgorithms.Count > 0),
                ledger,
                new SshAuthenticationRecorder(),
                "host.example.test",
                22));

        Assert.Equal(2, asked);
        Assert.True(recorder.AgentConfirmNeeded);
        Assert.True(observation.AnyDeclined);
    }

    [Fact]
    public void ADeclinedAgentSignature_StopsASudoBatch()
    {
        Assert.True(SudoBatchGuard.IsBatchFatal(
            new SshAgentSigningDeclinedException("host.example.test", 22, "SHA256:x")));
    }

    private async Task<Harness> CreateHarnessAsync(bool declined)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(_localesPath, "en");
        return new Harness(localizer, declined);
    }

    private async Task<GatewayHarness> CreateGatewayHarnessAsync(bool declined)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(_localesPath, "en");
        return new GatewayHarness(localizer, declined, _keyFilePath, Path.Combine(_scratch, "plink.exe"));
    }

    private sealed class Harness : IDisposable
    {
        private readonly SshHandler _handler;

        public Harness(LocalizationManager localizer, bool declined)
        {
            _handler = new SshHandler(
                new NoTunnelService(),
                new ConnectionStateMachine(),
                localizer,
                new HostKeyStore(),
                hostKeyTrustService: new HostKeyTrustService(new HostKeyStore()),
                RejectingHostKeyVerifier.Instance,
                x11ServerManager: null!,
                dialogService: null!,
                plinkHostKeyProbe: new NeverProbedPlinkHostKeyProbe(),
                agentRegistryFactory: _ => new SshAgentRegistry([]),
                connectShellSession: (_, connectionParams, _, _, _, _, _) =>
                {
                    if (declined)
                    {
                        connectionParams.AgentSigning.RecordDeclined();
                    }

                    throw new SshAuthenticationException(RefusalFromServer);
                },
                startPipeModeSession: (_, _, _, _, _, _) =>
                    throw new InvalidOperationException("The Plink launch was reached."),
                puttySessionRegistry: new InMemoryPuttySessionRegistry());

            _handler.SetStatusText = text => Statuses.Add(text);
        }

        public List<string> Statuses { get; } = [];

        public Task<ConnectionResult> ConnectAsync()
        {
            ServerProfileDto server = new()
            {
                Id = ServerId,
                DisplayName = "shell",
                RemoteServer = "host.example.test",
                SshPort = 22,
                ConnectionType = "SSH",
                SshMode = "Embedded",
                SshUsername = "ssh-user",
                UseDirectConnection = true
            };

            return _handler.ConnectAsync(server, new AppSettings(), CancellationToken.None);
        }

        public void Dispose()
        {
            _handler.Dispose();
        }
    }

    /// <summary>
    /// A TunnelService whose SSH.NET dial is refused by the gateway and whose agent registry
    /// holds a reachable Pageant, which is what makes the service attempt the Plink fallback.
    /// </summary>
    private sealed class GatewayHarness
    {
        private readonly string _keyPath;
        private readonly string _plinkPath;
        private readonly bool _declined;

        public GatewayHarness(LocalizationManager localizer, bool declined, string keyPath, string plinkPath)
        {
            _declined = declined;
            _keyPath = keyPath;
            _plinkPath = plinkPath;
            TunnelManager = new TunnelManager(ResolveVerifierAsync, CreateClient, RefuseDialAsync);
            Service = new TunnelService(
                TunnelManager,
                new HostKeyStore(),
                new HostKeyTrustService(new HostKeyStore()),
                new ConnectionStateMachine(),
                localizer,
                RejectingHostKeyVerifier.Instance,
                new NeverProbedPlinkHostKeyProbe(),
                new FakeTimeProvider(),
                _ => new SshAgentRegistry([new PageantLikeAgent()]));
        }

        public TunnelManager TunnelManager { get; }

        public TunnelService Service { get; }

        public async Task<TunnelSetupOutcome> ConnectAsync()
        {
            SshGatewayDto gateway = new()
            {
                Id = GatewayId,
                Name = "bastion",
                Host = "gw.example.test",
                Port = 22,
                User = "ssh-user",
                KeyPath = _keyPath
            };
            ServerProfileDto server = new()
            {
                Id = "server-rdp-1",
                RemoteServer = "target.example.test",
                RemotePort = 3389,
                ConnectionType = "RDP",
                SshGatewayId = gateway.Id,
                UseDirectConnection = false,
                SocksProxyPort = SocksProxyPort,
                RemoteBindPort = 0
            };

            return await Service.SetupTunnelIfNeededAsync(
                server,
                3389,
                new AppSettings { SshGateways = [gateway], PlinkPath = _plinkPath },
                CancellationToken.None);
        }

        private static Task<PinnedFingerprintVerifier> ResolveVerifierAsync(
            SshConnectionParams connectionParams,
            string verificationHost,
            int verificationPort,
            HostKeyStore hostKeyStore,
            IHostKeyVerifier verifier,
            CancellationToken cancellationToken) =>
            Task.FromResult(new PinnedFingerprintVerifier(verificationHost, verificationPort, "SHA256:pinned"));

        // The client factory is where the dial learns its parameters: the decline the agent
        // method would have recorded during the refused sign-in is recorded here.
        private SshClient CreateClient(SshConnectionParams connectionParams)
        {
            if (_declined)
            {
                connectionParams.AgentSigning.RecordDeclined();
            }

            return new SshClient(new ConnectionInfo(
                connectionParams.Host,
                connectionParams.Port,
                connectionParams.Username,
                new NoneAuthenticationMethod(connectionParams.Username)));
        }

        private static Task RefuseDialAsync(
            SshClient client,
            string verificationHost,
            int verificationPort,
            PinnedFingerprintVerifier pinnedVerifier,
            CancellationToken cancellationToken,
            string cancelLogMessage) =>
            throw new SshAuthenticationException(GatewayRefusal);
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

    private sealed class PageantLikeAgent : ISshAgent
    {
        public string Name => PageantAgent.AgentName;

        public bool IsAvailable() => true;

        public IReadOnlyList<ISshAgentKey> GetIdentities() => [];
    }

    private sealed class FakeAgentKey(string keyType, string id) : ISshAgentKey
    {
        public string Comment => id;

        public string KeyType => keyType;

        public byte[] PublicKeyBlob { get; } =
            [.. Encoding.ASCII.GetBytes(keyType), .. Encoding.ASCII.GetBytes(id)];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [4, 5, 6];
    }
}
