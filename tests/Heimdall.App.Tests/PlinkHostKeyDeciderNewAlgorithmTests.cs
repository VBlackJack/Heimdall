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
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the Plink / native OpenSSH decision for a known host presenting a key of a new type: the
/// first-use style prompt, Accept adds the key beside the stored ones, a refusal cancels.
/// </summary>
public sealed class PlinkHostKeyDeciderNewAlgorithmTests
{
    private const string Host = "dual.example.com";
    private const string Ed25519Fp = "SHA256:PrimaryEd25519Key1234567890123456789012345";
    private const string RsaFp = "SHA256:NewTypeRsaKey123456789012345678901234567890";

    private sealed class RecordingVerifier(HostKeyDecision decision) : IHostKeyVerifier
    {
        public int NewAlgorithmCalls { get; private set; }

        public int LegacyCalls { get; private set; }

        public IReadOnlyList<string>? LastKnownAlgorithms { get; private set; }

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            LegacyCalls++;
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
            LastKnownAlgorithms = knownAlgorithms;
            return Task.FromResult(decision);
        }
    }

    private static (HostKeyStore Store, HostKeyTrustService Trust) PinnedEd25519()
    {
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(Host, 22, Ed25519Fp, "ssh-ed25519", HostKeySource.UserConfirmed);
        return (store, trust);
    }

    private static Task<PlinkHostKeyDecision> DecideAsync(
        HostKeyTrustService trust,
        IHostKeyVerifier verifier,
        string algorithm,
        string fingerprint)
        => PlinkHostKeyDecider.DecideAsync(
            Host,
            22,
            isViaGateway: false,
            storedFingerprint: Ed25519Fp,
            _ => Task.FromResult<PlinkHostKeyPresentation?>(new PlinkHostKeyPresentation(algorithm, fingerprint, null)),
            verifier,
            trust,
            CancellationToken.None);

    [Fact]
    public async Task NewKeyType_Accept_AddsTheKeyAndKeepsThePrimary()
    {
        var (store, trust) = PinnedEd25519();
        RecordingVerifier verifier = new(HostKeyDecision.Accept);

        PlinkHostKeyDecision decision = await DecideAsync(trust, verifier, "rsa-sha2-512", RsaFp);

        Assert.True(decision.ShouldProceed);
        Assert.Equal(RsaFp, decision.Fingerprint);
        Assert.Equal(1, verifier.NewAlgorithmCalls);
        Assert.Equal(0, verifier.LegacyCalls);
        Assert.Equal(["ssh-ed25519"], verifier.LastKnownAlgorithms);
        Assert.Equal(Ed25519Fp, store.GetEntry(Host, 22)!.Fingerprint);
        Assert.Equal(RsaFp, store.GetAdditionalEntry(Host, 22, "ssh-rsa")!.Fingerprint);
    }

    [Fact]
    public async Task NewKeyType_Reject_IsACancellation_NotAMismatch()
    {
        var (store, trust) = PinnedEd25519();
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PlinkHostKeyDecision decision = await DecideAsync(trust, verifier, "rsa-sha2-512", RsaFp);

        Assert.False(decision.ShouldProceed);
        Assert.Equal(SshFailureCode.Cancelled, decision.FailureCode);
        Assert.Null(store.GetAdditionalEntry(Host, 22, "ssh-rsa"));
    }

    [Fact]
    public async Task SameTypeDifferentKey_StillAsksTheChangedKeyQuestion()
    {
        var (_, trust) = PinnedEd25519();
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PlinkHostKeyDecision decision = await DecideAsync(trust, verifier, "ssh-ed25519", RsaFp);

        Assert.False(decision.ShouldProceed);
        Assert.Equal(SshFailureCode.HostKeyMismatch, decision.FailureCode);
        Assert.Equal(0, verifier.NewAlgorithmCalls);
        Assert.Equal(1, verifier.LegacyCalls);
    }

    [Fact]
    public async Task ATrustServiceThatDoesNotClassify_FailsClosedToTheChangedKeyQuestion()
    {
        var (_, trust) = PinnedEd25519();
        RecordingVerifier verifier = new(HostKeyDecision.Reject);
        NoClassifyTrustService noClassify = new(trust);

        PlinkHostKeyDecision decision = await PlinkHostKeyDecider.DecideAsync(
            Host,
            22,
            isViaGateway: false,
            storedFingerprint: Ed25519Fp,
            _ => Task.FromResult<PlinkHostKeyPresentation?>(new PlinkHostKeyPresentation("rsa-sha2-512", RsaFp, null)),
            verifier,
            noClassify,
            CancellationToken.None);

        Assert.False(decision.ShouldProceed);
        Assert.Equal(SshFailureCode.HostKeyMismatch, decision.FailureCode);
        Assert.Equal(0, verifier.NewAlgorithmCalls);
    }

    /// <summary>Forwards everything but the two new-verdict members, which keep their interface defaults.</summary>
    private sealed class NoClassifyTrustService(HostKeyTrustService inner) : IHostKeyTrustService
    {
        public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

        public event Action<string>? EntryRemoved { add { } remove { } }

        public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

        public HostKeyEntry? GetEntry(string host, int port) => inner.GetEntry(host, port);

        public HostKeyEntry? GetEntry(string host, int port, string algorithm) => inner.GetEntry(host, port, algorithm);

        public HostKeyEntry? GetEffectiveEntry(string host, int port) => inner.GetEffectiveEntry(host, port);

        public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries() => inner.GetAllEntries();

        public HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm)
            => inner.Verify(host, port, presentedFingerprint, algorithm);

        public void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null)
            => inner.Trust(host, port, fingerprint, algorithm, source, publicKeyBase64);

        public void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null)
            => inner.TrustForSession(host, port, fingerprint, algorithm, publicKeyBase64);

        public void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null)
            => inner.Import(host, port, fingerprint, algorithm, importedAt, publicKeyBase64);

        public bool Remove(string host, int port) => inner.Remove(host, port);

        public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent)
            => inner.LoadRevokedFromKnownHosts(knownHostsContent, raiseEvent);

        public bool IsRevoked(string host, int port, string fingerprint) => inner.IsRevoked(host, port, fingerprint);
    }
}
