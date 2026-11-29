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

using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Pins how the SSH.NET connection path handles a known host that presents a key of a new type:
/// the verifier is asked through the new-algorithm entry point, Accept adds the key beside the
/// stored ones, and a refusal is a user refusal, never a changed-key mismatch.
/// </summary>
public sealed class HostKeyFactoryNewAlgorithmTests
{
    private const string Host = "host.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string RsaSha2 = "rsa-sha2-512";
    private static readonly byte[] PinnedKey = [0x01, 0x02, 0x03, 0x04, 0x05];
    private static readonly byte[] NewTypeKey = [0xAA, 0xBB, 0xCC, 0xDD, 0xEE];

    private static HostKeyStore StoreWithPinnedEd25519()
    {
        var store = new HostKeyStore();
        var now = DateTimeOffset.UtcNow;
        store.TrustEntry(
            Host,
            Port,
            new HostKeyEntry(HostKeyStore.ComputeFingerprint(PinnedKey), now, now, Ed25519, HostKeySource.UserConfirmed));
        return store;
    }

    private static Task<PinnedFingerprintVerifier> PresentRsaAsync(HostKeyStore store, IHostKeyVerifier verifier)
    {
        var presentation = new SshConnectionFactory.HostKeyPresentation(
            Host,
            Port,
            RsaSha2,
            HostKeyStore.ComputeFingerprint(NewTypeKey),
            NewTypeKey);
        return SshConnectionFactory.ResolvePresentedHostKeyAsync(
            Host,
            Port,
            presentation,
            store,
            verifier,
            CancellationToken.None);
    }

    [Fact]
    public async Task Accept_AddsTheKeyAsAnAdditionalEntry_AndKeepsThePrimary()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RecordingVerifier(HostKeyDecision.Accept);

        await PresentRsaAsync(store, verifier);

        Assert.Equal(1, verifier.NewAlgorithmCalls);
        Assert.Equal(0, verifier.LegacyCalls);
        Assert.Equal([Ed25519], verifier.LastKnownAlgorithms);
        Assert.Equal(HostKeyStore.ComputeFingerprint(PinnedKey), store.GetEntry(Host, Port)!.Fingerprint);
        Assert.Equal(
            HostKeyStore.ComputeFingerprint(NewTypeKey),
            store.GetAdditionalEntry(Host, Port, "ssh-rsa")!.Fingerprint);
    }

    [Fact]
    public async Task Reject_IsAUserRefusal_NotAMismatch_AndStoresNothing()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RecordingVerifier(HostKeyDecision.Reject);

        var ex = await Assert.ThrowsAsync<HostKeyRejectedException>(() => PresentRsaAsync(store, verifier));

        Assert.Equal(HostKeyRejectionReason.UserRejected, ex.Reason);
        Assert.False(ex.IsMismatch);
        Assert.Null(store.GetAdditionalEntry(Host, Port, "ssh-rsa"));
    }

    [Fact]
    public async Task TrustOnce_DoesNotAddAPersistentEntry()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RecordingVerifier(HostKeyDecision.TrustOnce);

        await PresentRsaAsync(store, verifier);

        Assert.Null(store.GetAdditionalEntry(Host, Port, "ssh-rsa"));
        Assert.Equal(HostKeyStore.ComputeFingerprint(PinnedKey), store.GetEntry(Host, Port)!.Fingerprint);
    }

    [Fact]
    public async Task AVerifierThatDoesNotKnowTheNewEntryPoint_SeesANonNullStoredFingerprint()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new LegacyOnlyVerifier();

        var ex = await Assert.ThrowsAsync<HostKeyRejectedException>(() => PresentRsaAsync(store, verifier));

        Assert.Equal(HostKeyRejectionReason.UserRejected, ex.Reason);
        Assert.Equal(1, verifier.Calls);
        Assert.Equal(HostKeyStore.ComputeFingerprint(PinnedKey), verifier.LastStoredFingerprint);
    }

    [Fact]
    public async Task ASameTypeDifferentKey_StillUsesTheChangedKeyEntryPoint()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RecordingVerifier(HostKeyDecision.Reject);
        var presentation = new SshConnectionFactory.HostKeyPresentation(
            Host,
            Port,
            Ed25519,
            HostKeyStore.ComputeFingerprint(NewTypeKey),
            NewTypeKey);

        var ex = await Assert.ThrowsAsync<HostKeyRejectedException>(
            () => SshConnectionFactory.ResolvePresentedHostKeyAsync(
                Host,
                Port,
                presentation,
                store,
                verifier,
                CancellationToken.None));

        Assert.Equal(0, verifier.NewAlgorithmCalls);
        Assert.Equal(1, verifier.LegacyCalls);
        Assert.True(ex.IsMismatch);
    }

    [Fact]
    public async Task Accept_WhenTheTypeWasAddedMeanwhileWithAnotherKey_IsAUserRefusal()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RacingVerifier(
            store,
            s => s.TrustAdditionalAlgorithm(Host, Port, "SHA256:someoneElse", "ssh-rsa", HostKeySource.UserConfirmed));

        var ex = await Assert.ThrowsAsync<HostKeyRejectedException>(() => PresentRsaAsync(store, verifier));

        Assert.Equal(HostKeyRejectionReason.UserRejected, ex.Reason);
        Assert.Equal("SHA256:someoneElse", store.GetAdditionalEntry(Host, Port, "ssh-rsa")!.Fingerprint);
    }

    [Fact]
    public async Task Accept_WhenTheSameKeyWasAddedMeanwhile_ContinuesWithThePinnedKey()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RacingVerifier(
            store,
            s => s.TrustAdditionalAlgorithm(
                Host,
                Port,
                HostKeyStore.ComputeFingerprint(NewTypeKey),
                "ssh-rsa",
                HostKeySource.UserConfirmed));

        var pinned = await PresentRsaAsync(store, verifier);

        Assert.NotNull(pinned);
    }

    [Fact]
    public async Task Accept_WhenTheRecheckSeesNoHostAnyMore_IsAUserRefusal()
    {
        var store = StoreWithPinnedEd25519();
        var verifier = new RacingVerifier(store, s => s.Remove(Host, Port));

        var ex = await Assert.ThrowsAsync<HostKeyRejectedException>(() => PresentRsaAsync(store, verifier));

        Assert.Equal(HostKeyRejectionReason.UserRejected, ex.Reason);
        Assert.Null(store.GetEntry(Host, Port));
    }

    private sealed class RacingVerifier(HostKeyStore store, Action<HostKeyStore> race) : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
            => Task.FromResult(HostKeyDecision.Reject);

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
            race(store);
            return Task.FromResult(HostKeyDecision.Accept);
        }
    }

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

    private sealed class LegacyOnlyVerifier : IHostKeyVerifier
    {
        public int Calls { get; private set; }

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
            return Task.FromResult(HostKeyDecision.Reject);
        }
    }
}
