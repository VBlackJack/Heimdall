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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the consumers that never call <c>Verify</c> when two spellings of one host name hold
/// disagreeing keys: they must see a changed key, not an equal stored key, and the gateway
/// fingerprint seeded from a profile must be cleared under every spelling of the host.
/// </summary>
public sealed class HostKeySpellingConflictTests : IDisposable
{
    private const string Host = "web01.corp";
    private const string FpA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FpB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static readonly DateTimeOffset Old = DateTimeOffset.UtcNow.AddDays(-30);

    private readonly string _tempDir;

    public HostKeySpellingConflictTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"heimdall-spelling-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(
            Path.Combine(_tempDir, "en.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["ErrorGatewayHostKeyNotTrusted"] = "Not trusted: {0}:{1}",
                ["ErrorGatewayRouteEmpty"] = "Empty route.",
                [SshLocalizationKeys.ErrorSshHostKeyRevoked] = "Host key revoked."
            }));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class RecordingVerifier(HostKeyDecision decision) : IHostKeyVerifier
    {
        public int Calls { get; private set; }

        public int NewAlgorithmCalls { get; private set; }

        public string? LastStoredFingerprint { get; private set; }

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            Calls++;
            LastStoredFingerprint = storedFingerprint;
            return Task.FromResult(decision);
        }

        public Task<HostKeyDecision> VerifyNewAlgorithmAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            IReadOnlyList<string> knownAlgorithms,
            string storedFingerprint,
            ReadOnlyMemory<byte> hostKeyBlob,
            bool isViaGateway = false,
            CancellationToken ct = default)
        {
            NewAlgorithmCalls++;
            return Task.FromResult(decision);
        }
    }

    private static HostKeyTrustService ConflictingSpellings(out HostKeyStore store)
    {
        store = new HostKeyStore();
        store.TrustEntry("WEB01.corp", 22, new HostKeyEntry(FpA, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));
        store.TrustEntry("web01.corp", 22, new HostKeyEntry(FpB, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));
        return new HostKeyTrustService(store);
    }

    private static Task<PlinkHostKeyDecision> DecideAsync(
        HostKeyTrustService trust,
        IHostKeyVerifier verifier,
        PlinkHostKeyPresentation? presentation,
        string storedFingerprint = FpA)
        => PlinkHostKeyDecider.DecideAsync(
            "WEB01.corp",
            22,
            isViaGateway: false,
            storedFingerprint,
            _ => Task.FromResult(presentation),
            verifier,
            trust,
            CancellationToken.None);

    [Fact]
    public async Task Decide_TwoSpellingsDisagree_AKeyEqualToOneOfThemIsStillAskedAbout()
    {
        HostKeyTrustService trust = ConflictingSpellings(out _);
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PlinkHostKeyDecision decision = await DecideAsync(
            trust,
            verifier,
            new PlinkHostKeyPresentation("ssh-ed25519", FpA, null));

        Assert.False(decision.ShouldProceed);
        Assert.Equal(SshFailureCode.HostKeyMismatch, decision.FailureCode);
        Assert.Equal(1, verifier.Calls);
        Assert.Equal(0, verifier.NewAlgorithmCalls);
        Assert.Equal(FpB, verifier.LastStoredFingerprint);
    }

    [Fact]
    public async Task Decide_TwoSpellingsDisagree_ANewKeyTypeIsNeverTheSofterPrompt()
    {
        HostKeyTrustService trust = ConflictingSpellings(out _);
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PlinkHostKeyDecision decision = await DecideAsync(
            trust,
            verifier,
            new PlinkHostKeyPresentation("ssh-rsa", "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR", null));

        Assert.False(decision.ShouldProceed);
        Assert.Equal(1, verifier.Calls);
        Assert.Equal(0, verifier.NewAlgorithmCalls);
    }

    [Fact]
    public async Task Decide_TwoSpellingsDisagree_WithNothingPresented_FailsClosedInsteadOfProceedingOnTheStoredKey()
    {
        HostKeyTrustService trust = ConflictingSpellings(out _);
        RecordingVerifier verifier = new(HostKeyDecision.Accept);

        PlinkHostKeyDecision decision = await DecideAsync(trust, verifier, presentation: null);

        Assert.False(decision.ShouldProceed);
        Assert.Equal(SshFailureCode.HostKeyUnavailable, decision.FailureCode);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task Decide_TwoSpellingsDisagree_AcceptingClearsTheDisagreement()
    {
        HostKeyTrustService trust = ConflictingSpellings(out HostKeyStore store);
        RecordingVerifier verifier = new(HostKeyDecision.Accept);

        PlinkHostKeyDecision decision = await DecideAsync(
            trust,
            verifier,
            new PlinkHostKeyPresentation("ssh-ed25519", FpA, null));

        Assert.True(decision.ShouldProceed);
        Assert.Equal(["WEB01.corp:22"], store.GetAllEntries().Keys.OrderBy(static k => k, StringComparer.Ordinal).ToArray());
        Assert.Null(trust.FindSpellingConflict("web01.corp", 22, FpA, "ssh-ed25519"));
        Assert.True(trust.Verify("web01.corp", 22, FpA, "ssh-ed25519").Trusted);
    }

    [Fact]
    public async Task Decide_OneSpellingStored_AnEqualKeyStillProceedsWithoutAsking()
    {
        HostKeyStore store = new();
        store.TrustEntry("web01.corp", 22, new HostKeyEntry(FpA, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));
        HostKeyTrustService trust = new(store);
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PlinkHostKeyDecision decision = await DecideAsync(
            trust,
            verifier,
            new PlinkHostKeyPresentation("ssh-ed25519", FpA, null));

        Assert.True(decision.ShouldProceed);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task ConnectCore_AGatewayHopWhoseSpellingsDisagree_IsNotTrusted()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(_tempDir, "en");
        HostKeyTrustService trust = ConflictingSpellings(out _);
        bool dialed = false;
        SshConnectionParams[] chain =
        [
            new SshConnectionParams { Host = Host, Port = 22, Username = "ops", Password = "secret" }
        ];

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ToolGatewayConnector.ConnectCoreAsync(
                chain,
                trust,
                localizer,
                keepAliveSeconds: 30,
                CancellationToken.None,
                createClient: (_, _) =>
                {
                    dialed = true;
                    throw new InvalidOperationException("Should not dial.");
                }));

        Assert.Equal($"Not trusted: {Host}:22", ex.Message);
        Assert.False(dialed);
    }

    private static SshGatewayDto Gateway(string id, string host, int port, string? fingerprint)
        => new() { Id = id, Name = id, Host = host, Port = port, HostKeyFingerprint = fingerprint };

    [Fact]
    public async Task ClearGatewayFingerprints_ClearsEverySpellingOfTheHost_AndNotOtherHostsOrPorts()
    {
        InMemoryConfigManager config = new();
        await config.MergeSettingAsync(settings => settings.SshGateways =
        [
            Gateway("dotted", "JUMP.example.com.", 22, "SHA256:one"),
            Gateway("plain", "jump.example.com", 22, "SHA256:two"),
            Gateway("v6", "0:0:0:0:0:0:0:1", 22, "SHA256:three"),
            Gateway("port", "jump.example.com", 2222, "SHA256:four"),
            Gateway("other", "other.example.com", 22, "SHA256:five"),
        ]);
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, TimeSpan.FromMilliseconds(250));

        coalescer.ClearGatewayFingerprints("jump.example.com:22");
        coalescer.ClearGatewayFingerprints("[::1]:22");
        await coalescer.FlushAsync();

        List<SshGatewayDto> gateways = [];
        await config.MergeSettingAsync(settings => gateways = [.. settings.SshGateways]);
        Assert.Null(gateways.Single(g => g.Id == "dotted").HostKeyFingerprint);
        Assert.Null(gateways.Single(g => g.Id == "plain").HostKeyFingerprint);
        Assert.Null(gateways.Single(g => g.Id == "v6").HostKeyFingerprint);
        Assert.Equal("SHA256:four", gateways.Single(g => g.Id == "port").HostKeyFingerprint);
        Assert.Equal("SHA256:five", gateways.Single(g => g.Id == "other").HostKeyFingerprint);
    }
}
