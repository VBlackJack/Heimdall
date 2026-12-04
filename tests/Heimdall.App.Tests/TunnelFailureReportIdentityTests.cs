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
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Pageant;
using Heimdall.Ssh.Plink;
using Microsoft.Extensions.Time.Testing;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// What a tunnel failure report line may name. The log is the one place a
/// reader outside the owner's machine may see, so a line carries the failure
/// code and per-run numbers, and never a server, a gateway or a target.
/// </summary>
public sealed class TunnelFailureReportIdentityTests : IDisposable
{
    private const string RelayedServerRefusal = "Permission denied (publickey) for relayed-account-name.";
    private const string GatewayHost = "gw-host.example.test";
    private const string GatewayUser = "gateway-account-name";
    private const string TargetHost = "target-host.example.test";
    private const int GatewayPort = 2222;
    private const int TargetPort = 4455;
    private const string NoAgentKeySentence = "FIXTURE no agent key was loaded.";
    private const string OneAgentKeySentence = "FIXTURE one agent key was offered and refused.";
    private const string FallbackHostKeyUnavailableSentence =
        "FIXTURE the Plink fallback could not read the gateway host key.";

    private static readonly Regex ChainNumber = new(@"gateway chain #(\d+)", RegexOptions.Compiled);

    private readonly string _keyFilePath;
    private readonly string _localesPath;

    public TunnelFailureReportIdentityTests()
    {
        _localesPath = Path.Combine(Path.GetTempPath(), $"heimdall-locales-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_localesPath);
        File.WriteAllText(
            Path.Combine(_localesPath, "en.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [SshAuthFailureLocaleKeys.NoAgentKeyLoaded] = NoAgentKeySentence,
                [SshAuthFailureLocaleKeys.OneAgentKeyRefused] = OneAgentKeySentence,
                [SshLocalizationKeys.ErrorSshHostKeyUnavailable] = FallbackHostKeyUnavailableSentence,
            }));

        _keyFilePath = Path.Combine(Path.GetTempPath(), $"heimdall-gateway-{Guid.NewGuid():N}.pem");
        File.WriteAllText(_keyFilePath, "not parsed: the SSH client factory is replaced in these tests");
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_keyFilePath);
            Directory.Delete(_localesPath, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp file is not worth failing a test over.
        }
    }

    [Fact]
    public async Task TheFullReport_NamesNoServerGatewayTargetOrRelayedText()
    {
        Harness harness = await HarnessAsync();

        await harness.ConnectAsync("gateway-one", "server-secret-1");

        string report = Assert.Single(harness.FullReports);
        Assert.Contains("(AuthRejected, ", report, StringComparison.Ordinal);
        Assert.Contains(NoAgentKeySentence, report, StringComparison.Ordinal);
        AssertNamesNothingOfTheSetup(report, "gateway-one", "server-secret-1");
    }

    [Fact]
    public async Task AHeldBackRepeat_NamesNoServerGatewayTargetOrRelayedText()
    {
        Harness harness = await HarnessAsync();

        await harness.ConnectAsync("gateway-one", "server-secret-1");
        await harness.ConnectAsync("gateway-one", "server-secret-2");

        string repeat = Assert.Single(harness.HeldBackRepeats);
        Assert.Contains("(AuthRejected, ", repeat, StringComparison.Ordinal);
        Assert.Contains(NoAgentKeySentence, repeat, StringComparison.Ordinal);
        AssertNamesNothingOfTheSetup(repeat, "gateway-one", "server-secret-2");
    }

    [Fact]
    public async Task TwoGateways_GetTwoChainNumbers()
    {
        Harness harness = await HarnessAsync();

        await harness.ConnectAsync("gateway-one", "server-1");
        await harness.ConnectAsync("gateway-two", "server-2");

        Assert.Equal(2, harness.FullReports.Count);
        Assert.NotEqual(ChainOf(harness.FullReports[0]), ChainOf(harness.FullReports[1]));
    }

    [Fact]
    public async Task TenProfilesOnOneGateway_ShareOneChainNumber_AcrossTheReportAndItsRepeats()
    {
        Harness harness = await HarnessAsync();

        for (int profile = 0; profile < 10; profile++)
        {
            await harness.ConnectAsync("gateway-one", $"server-{profile}");
            harness.Clock.Advance(TimeSpan.FromMilliseconds(200));
        }

        List<string> lines = [.. harness.FullReports, .. harness.HeldBackRepeats];

        Assert.Equal(10, lines.Count);
        Assert.Single(lines.Select(ChainOf).Distinct());
    }

    // One agent key refused, then the Plink fallback fails closed for want of a host key: the
    // report keeps Heimdall's own two sentences and drops the gateway's wording.
    [Fact]
    public async Task APlinkFallbackThatFails_KeepsTheAgentAndFallbackSentences_AndNotTheRelayedRefusal()
    {
        Harness harness = await HarnessAsync(
            [new FakeAgent(PageantAgent.AgentName, [new FakeAgentKey()])],
            new NoPresentationPlinkHostKeyProbe());

        await harness.ConnectAsync("gateway-one", "server-secret-1");

        string report = Assert.Single(harness.FullReports);
        Assert.Contains($"({SshFailureCode.HostKeyUnavailable}, ", report, StringComparison.Ordinal);
        Assert.Contains(OneAgentKeySentence, report, StringComparison.Ordinal);
        Assert.Contains(FallbackHostKeyUnavailableSentence, report, StringComparison.Ordinal);
        Assert.DoesNotContain(RelayedServerRefusal, report, StringComparison.Ordinal);
    }

    private async Task<Harness> HarnessAsync(
        IReadOnlyList<ISshAgent>? agents = null,
        IPlinkHostKeyProbe? probe = null)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(_localesPath, "en");
        return new Harness(_keyFilePath, localizer, agents ?? [], probe ?? new NeverProbedPlinkHostKeyProbe());
    }

    private static void AssertNamesNothingOfTheSetup(string line, string gatewayId, string serverId)
    {
        string[] forbidden =
        [
            serverId,
            gatewayId,
            "server-",
            "sha256:",
            RelayedServerRefusal,
            "relayed-account-name",
            GatewayHost,
            GatewayUser,
            TargetHost,
            GatewayPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            TargetPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ];

        foreach (string term in forbidden)
        {
            Assert.DoesNotContain(term, line, StringComparison.Ordinal);
        }
    }

    private static int ChainOf(string line)
    {
        Match match = ChainNumber.Match(line);
        Assert.True(match.Success, $"No chain number in: {line}");
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A tunnel service whose dial always fails the way a gateway refuses a
    /// key, with the failure log captured through the writer seam.
    /// </summary>
    private sealed class Harness
    {
        private readonly string _keyFilePath;

        public Harness(
            string keyFilePath,
            LocalizationManager localizer,
            IReadOnlyList<ISshAgent> agents,
            IPlinkHostKeyProbe plinkHostKeyProbe)
        {
            _keyFilePath = keyFilePath;
            Clock = new FakeTimeProvider();

            Service = new TunnelService(
                new TunnelManager(ResolveVerifierAsync, CreateClient, ConnectAndFailAsync),
                new HostKeyStore(),
                new HostKeyTrustService(new HostKeyStore()),
                new ConnectionStateMachine(),
                localizer,
                RejectingHostKeyVerifier.Instance,
                plinkHostKeyProbe,
                Clock,
                _ => new SshAgentRegistry(agents),
                new TunnelFailureLogCoalescer(Clock, TunnelFailureLogCoalescer.DefaultWindow),
                RecordLogLine);
        }

        public FakeTimeProvider Clock { get; }

        public TunnelService Service { get; }

        public List<string> FullReports { get; } = new();

        public List<string> HeldBackRepeats { get; } = new();

        public Task<TunnelSetupOutcome> ConnectAsync(string gatewayId, string serverId)
        {
            SshGatewayDto gateway = new SshGatewayDto
            {
                Id = gatewayId,
                Name = $"bastion-{gatewayId}",
                Host = $"{gatewayId}.{GatewayHost}",
                Port = GatewayPort,
                User = GatewayUser,
                KeyPath = _keyFilePath
            };
            ServerProfileDto server = new ServerProfileDto
            {
                Id = serverId,
                RemoteServer = TargetHost,
                RemotePort = TargetPort,
                ConnectionType = "RDP",
                SshGatewayId = gateway.Id,
                UseDirectConnection = false
            };

            return Service.SetupTunnelIfNeededAsync(
                server,
                TargetPort,
                new AppSettings { SshGateways = [gateway] },
                CancellationToken.None);
        }

        private void RecordLogLine(bool fullReport, string message)
        {
            if (fullReport)
            {
                FullReports.Add(message);
            }
            else
            {
                HeldBackRepeats.Add(message);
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
    }

    private sealed class NoPresentationPlinkHostKeyProbe : IPlinkHostKeyProbe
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

    private sealed class FakeAgent(string name, IReadOnlyList<ISshAgentKey> identities) : ISshAgent
    {
        public string Name { get; } = name;
        public bool IsAvailable() => true;
        public IReadOnlyList<ISshAgentKey> GetIdentities() => identities;
    }

    private sealed class FakeAgentKey : ISshAgentKey
    {
        public string Comment => "fake";
        public string KeyType => "ssh-ed25519";
        public byte[] PublicKeyBlob => [0, 0, 0, 11, 115, 115, 104, 45, 101, 100, 50, 53, 53, 49, 57];
        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [1];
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
            throw new InvalidOperationException("These tests never reach the Plink fallback.");
    }
}
