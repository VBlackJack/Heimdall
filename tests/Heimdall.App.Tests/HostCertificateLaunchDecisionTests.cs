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
using Heimdall.TestSupport;

namespace Heimdall.App.Tests;

/// <summary>The native OpenSSH and Plink decisions, given a probe that saw a host certificate.</summary>
public sealed class HostCertificateLaunchDecisionTests
{
    private const string Host = "app.corp.example";
    private const int Port = 22;

    private sealed class Probe(PlinkHostKeyPresentation presentation) : IOpenSshHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string host,
            int port,
            SshCryptoPolicy cryptoPolicy,
            int timeoutMs,
            CancellationToken ct)
            => Task.FromResult<PlinkHostKeyPresentation?>(presentation);
    }

    private sealed class CountingVerifier : IHostKeyVerifier
    {
        public int Calls { get; private set; }

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(HostKeyDecision.Reject);
        }
    }

    private static PlinkHostKeyPresentation Presentation(byte[] hostKey, byte[] certificate)
        => new(
            "ssh-ed25519-cert-v01@openssh.com",
            HostKeyFormats.ComputeSha256Fingerprint(hostKey),
            Convert.ToBase64String(hostKey),
            Convert.ToBase64String(certificate));

    private static void Pin(HostKeyStore store, byte[] hostKey)
        => new HostKeyTrustService(store).Trust(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(hostKey),
            "ssh-ed25519",
            HostKeySource.UserConfirmed);

    private static Task<OpenSshHostKeyResolution> ResolveAsync(
        HostKeyStore store,
        PlinkHostKeyPresentation presentation,
        CountingVerifier verifier)
        => new OpenSshHostKeyResolver(store, new HostKeyTrustService(store), verifier, new Probe(presentation))
            .ResolveAsync(Host, Port, Host, Port, SshCryptoPolicy.Standard, 1000, CancellationToken.None);

    private static Task<PlinkHostKeyDecision> DecideAsync(
        HostKeyStore store,
        PlinkHostKeyPresentation presentation,
        CountingVerifier verifier)
    {
        HostKeyTrustService trust = new(store);
        return PlinkHostKeyDecider.DecideAsync(
            Host,
            Port,
            isViaGateway: false,
            trust.GetEffectiveEntry(Host, Port)?.Fingerprint,
            _ => Task.FromResult<PlinkHostKeyPresentation?>(presentation),
            verifier,
            trust,
            CancellationToken.None);
    }

    [Fact]
    public async Task RevokedAuthorityOnAPinnedKey_IsRefusedByBothBackends()
    {
        TestHostAuthority authority = new();
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = new();
        Pin(store, hostKey);
        store.AddRevokedKey(Host, authority.Fingerprint);
        PlinkHostKeyPresentation presentation = Presentation(hostKey, authority.Certify(hostKey, Host));
        CountingVerifier verifier = new();

        OpenSshHostKeyResolution native = await ResolveAsync(store, presentation, verifier);
        PlinkHostKeyDecision plink = await DecideAsync(store, presentation, verifier);

        Assert.Equal(OpenSshHostKeyFailure.Revoked, native.Failure);
        Assert.False(plink.ShouldProceed);
        Assert.Equal(SshFailureCode.HostKeyRevoked, plink.FailureCode);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task InvalidCertificateOfATrustedAuthority_IsRefusedByBothBackends()
    {
        TestHostAuthority authority = new();
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = new();
        Pin(store, hostKey);
        store.AddCertAuthority(Host, authority.Fingerprint);
        PlinkHostKeyPresentation presentation =
            Presentation(hostKey, authority.Certify(hostKey, "other.corp.example"));
        CountingVerifier verifier = new();

        OpenSshHostKeyResolution native = await ResolveAsync(store, presentation, verifier);
        PlinkHostKeyDecision plink = await DecideAsync(store, presentation, verifier);

        Assert.Equal(OpenSshHostKeyFailure.CertificateInvalid, native.Failure);
        Assert.False(plink.ShouldProceed);
        Assert.Equal(SshFailureCode.HostCertificateInvalid, plink.FailureCode);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task TrustedAuthority_IsAcceptedByBothBackendsWithoutAPrompt()
    {
        TestHostAuthority authority = new();
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = new();
        store.AddCertAuthority(Host, authority.Fingerprint);
        PlinkHostKeyPresentation presentation = Presentation(hostKey, authority.Certify(hostKey, Host));
        CountingVerifier verifier = new();

        OpenSshHostKeyResolution native = await ResolveAsync(store, presentation, verifier);
        PlinkHostKeyDecision plink = await DecideAsync(store, presentation, verifier);

        Assert.True(native.Succeeded);
        Assert.Equal(Convert.ToBase64String(hostKey), Assert.Single(native.Keys).PublicKeyBase64);
        Assert.True(plink.ShouldProceed);
        Assert.Equal(presentation.Fingerprint, plink.Fingerprint);
        Assert.Equal(0, verifier.Calls);
        Assert.Null(store.GetEntry(Host, Port));
    }
}
