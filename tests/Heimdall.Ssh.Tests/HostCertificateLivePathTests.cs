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

using System.Text;
using Heimdall.Core.Ssh;
using Heimdall.TestSupport;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The shape of a real connection: SSH.NET reports the plain host key, and the certificate beside
/// it. Every live decision must apply the certificate rules to that shape.
/// </summary>
public sealed class HostCertificateLivePathTests
{
    private const string Host = "web01.corp.example.com";
    private const int Port = 22;
    private const string Patterns = "*.corp.example.com";
    private const string CertificateName = "ssh-ed25519-cert-v01@openssh.com";

    private sealed class RecordingVerifier(HostKeyDecision decision) : IHostKeyVerifier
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
            return Task.FromResult(decision);
        }
    }

    public enum Case
    {
        RevokedAuthority,
        RevokedCertificate,
        WrongPrincipal,
        Expired,
        CertifiesAnotherKey,
        Unreadable,
    }

    /// <summary>A pinned plain key, and a certificate that must be refused despite the pin.</summary>
    private static (HostKeyStore Store, byte[] HostKey, byte[] Certificate, HostKeyRejectionReason Reason) Refused(Case which)
    {
        TestHostAuthority authority = new();
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = PinnedStore(hostKey);
        HostKeyRejectionReason reason = HostKeyRejectionReason.CertificateInvalid;
        byte[] certificate = authority.Certify(hostKey, Host);
        if (which != Case.RevokedAuthority)
        {
            store.AddCertAuthority(Patterns, authority.Fingerprint);
        }

        switch (which)
        {
            case Case.RevokedAuthority:
                store.AddRevokedKey(Patterns, authority.Fingerprint);
                reason = HostKeyRejectionReason.Revoked;
                break;
            case Case.RevokedCertificate:
                store.AddRevokedKey(Patterns, HostKeyFormats.ComputeSha256Fingerprint(certificate));
                reason = HostKeyRejectionReason.Revoked;
                break;
            case Case.WrongPrincipal:
                certificate = authority.Certify(hostKey, "other.corp.example.com");
                break;
            case Case.Expired:
                certificate = authority.Certify(
                    hostKey,
                    Host,
                    DateTimeOffset.UtcNow.AddHours(-2),
                    DateTimeOffset.UtcNow.AddHours(-1));
                break;
            case Case.CertifiesAnotherKey:
                certificate = authority.Certify(TestHostAuthority.NewEd25519HostKey(), Host);
                break;
            case Case.Unreadable:
                certificate = [];
                break;
        }

        return (store, hostKey, certificate, reason);
    }

    private static HostKeyStore PinnedStore(byte[] hostKey)
    {
        HostKeyStore store = new();
        new HostKeyTrustService(store).Trust(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(hostKey),
            "ssh-ed25519",
            HostKeySource.UserConfirmed);
        return store;
    }

    private static SshConnectionFactory.HostKeyPresentation Presentation(byte[] hostKey, byte[] certificate)
        => new(Host, Port, CertificateName, HostKeyFormats.ComputeSha256Fingerprint(hostKey), hostKey, certificate);

    private static PinnedFingerprintVerifier Pin(HostKeyStore store, byte[] hostKey)
        => new(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(hostKey))
        {
            CertificateRules = HostCertificateRules.FromStore(store),
        };

    [Theory]
    [InlineData(Case.RevokedAuthority)]
    [InlineData(Case.RevokedCertificate)]
    [InlineData(Case.WrongPrincipal)]
    [InlineData(Case.Expired)]
    [InlineData(Case.CertifiesAnotherKey)]
    [InlineData(Case.Unreadable)]
    public async Task Resolve_RefusedCertificateOnAPinnedKey_IsRefusedWithoutAPrompt(Case which)
    {
        (HostKeyStore store, byte[] hostKey, byte[] certificate, HostKeyRejectionReason reason) = Refused(which);
        RecordingVerifier verifier = new(HostKeyDecision.Accept);

        HostKeyRejectedException refusal = await Assert.ThrowsAsync<HostKeyRejectedException>(() =>
            SshConnectionFactory.ResolvePresentedHostKeyAsync(
                Host, Port, Presentation(hostKey, certificate), store, verifier));

        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(0, verifier.Calls);
    }

    [Theory]
    [InlineData(Case.RevokedAuthority)]
    [InlineData(Case.RevokedCertificate)]
    [InlineData(Case.WrongPrincipal)]
    [InlineData(Case.Expired)]
    [InlineData(Case.CertifiesAnotherKey)]
    [InlineData(Case.Unreadable)]
    public void PinnedConnect_RefusedCertificateOnAPinnedKey_IsRefused(Case which)
    {
        (HostKeyStore store, byte[] hostKey, byte[] certificate, HostKeyRejectionReason reason) = Refused(which);

        SshConnectionFactory.HostKeyPinEvaluation outcome = SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, CertificateName, hostKey, Pin(store, hostKey), certificate);

        Assert.False(outcome.Trusted);
        Assert.Equal(reason, outcome.Rejection);
    }

    [Theory]
    [InlineData(Case.RevokedAuthority, ScanHostKeyRefusalReason.Revoked)]
    [InlineData(Case.RevokedCertificate, ScanHostKeyRefusalReason.Revoked)]
    [InlineData(Case.WrongPrincipal, ScanHostKeyRefusalReason.CertificateInvalid)]
    [InlineData(Case.Expired, ScanHostKeyRefusalReason.CertificateInvalid)]
    [InlineData(Case.CertifiesAnotherKey, ScanHostKeyRefusalReason.CertificateInvalid)]
    [InlineData(Case.Unreadable, ScanHostKeyRefusalReason.CertificateInvalid)]
    public void Scan_RefusedCertificateOnAPinnedKey_IsRefused(Case which, ScanHostKeyRefusalReason reason)
    {
        (HostKeyStore store, byte[] hostKey, byte[] certificate, _) = Refused(which);
        ScanHostKeyPins pins = new(new HostKeyTrustService(store));

        Assert.False(pins.Evaluate(Host, Port, CertificateName, hostKey, certificate));
        Assert.Equal(reason, pins.TryGetRefusal(Host, Port)?.Reason);
    }

    [Fact]
    public async Task TrustedAuthority_AcceptsAnUnpinnedKeyOnEveryPathWithoutAPromptOrAWrite()
    {
        TestHostAuthority authority = new();
        byte[] pinned = TestHostAuthority.NewEd25519HostKey();
        byte[] rotated = TestHostAuthority.NewEd25519HostKey();
        byte[] certificate = authority.Certify(rotated, Host);
        HostKeyStore store = PinnedStore(pinned);
        store.AddCertAuthority(Patterns, authority.Fingerprint);
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PinnedFingerprintVerifier resolved = await SshConnectionFactory.ResolvePresentedHostKeyAsync(
            Host, Port, Presentation(rotated, certificate), store, verifier);

        Assert.Equal(0, verifier.Calls);
        Assert.Equal(HostKeyFormats.ComputeSha256Fingerprint(rotated), resolved.Fingerprint);
        Assert.Equal(certificate, resolved.HostKeyBlob);
        Assert.NotNull(resolved.CertificateRules);
        Assert.Equal(
            HostKeyFormats.ComputeSha256Fingerprint(pinned),
            store.GetEntry(Host, Port)?.Fingerprint);
        Assert.True(SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, CertificateName, rotated, Pin(store, pinned), certificate).Trusted);
        Assert.True(new ScanHostKeyPins(new HostKeyTrustService(store))
            .Evaluate(Host, Port, CertificateName, rotated, certificate));
    }

    [Fact]
    public async Task UnknownAuthority_LeavesTheDecisionToThePlainKey()
    {
        TestHostAuthority authority = new();
        byte[] pinned = TestHostAuthority.NewEd25519HostKey();
        byte[] other = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = PinnedStore(pinned);
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        await SshConnectionFactory.ResolvePresentedHostKeyAsync(
            Host, Port, Presentation(pinned, authority.Certify(pinned, Host)), store, verifier);
        Assert.Equal(0, verifier.Calls);
        await Assert.ThrowsAsync<HostKeyRejectedException>(() =>
            SshConnectionFactory.ResolvePresentedHostKeyAsync(
                Host, Port, Presentation(other, authority.Certify(other, Host)), store, verifier));
        Assert.Equal(1, verifier.Calls);

        Assert.True(SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, CertificateName, pinned, Pin(store, pinned), authority.Certify(pinned, Host)).Trusted);
        SshConnectionFactory.HostKeyPinEvaluation changed = SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, CertificateName, other, Pin(store, pinned), authority.Certify(other, Host));
        Assert.False(changed.Trusted);
        Assert.Null(changed.Rejection);
        Assert.False(new ScanHostKeyPins(new HostKeyTrustService(store))
            .Evaluate(Host, Port, CertificateName, other, authority.Certify(other, Host)));
    }

    [Fact]
    public void PinnedConnect_CertificateWithoutRules_IsRefused()
    {
        TestHostAuthority authority = new();
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        PinnedFingerprintVerifier bare = new(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(hostKey));

        Assert.False(SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, CertificateName, hostKey, bare, authority.Certify(hostKey, Host)).Trusted);
    }

    [Theory]
    [InlineData(SshKeyAlgorithm.Ed25519, "ssh-ed25519-cert-v01@openssh.com")]
    [InlineData(SshKeyAlgorithm.Rsa2048, "rsa-sha2-512-cert-v01@openssh.com")]
    [InlineData(SshKeyAlgorithm.EcdsaP256, "ecdsa-sha2-nistp256-cert-v01@openssh.com")]
    public void Capture_ThroughSshNet_KeepsTheRawCertificateBesideThePlainKey(SshKeyAlgorithm algorithm, string name)
    {
        TestHostAuthority authority = new();
        byte[] hostKey = Convert.FromBase64String(
            SshKeyPairGenerator.Generate(algorithm, comment: string.Empty).PublicKeyOpenSsh.Split(' ')[1]);
        byte[] certificate = authority.Certify(hostKey, Host);
        ConnectionInfo connection = new(Host, "probe", new NoneAuthenticationMethod("probe"));

        HostCertificateCapture.Attach(connection);
        HostCertificateCapture.Attach(connection);
        HostKeyEventArgs received = new(connection.HostKeyAlgorithms[name](certificate));

        Assert.Equal(hostKey, received.HostKey);
        Assert.Equal(certificate, HostCertificateCapture.BlobOf(received));
    }

    [Fact]
    public void Capture_KeepsTheAlgorithmPreferenceOrder()
    {
        ConnectionInfo untouched = new(Host, "probe", new NoneAuthenticationMethod("probe"));
        ConnectionInfo instrumented = new(Host, "probe", new NoneAuthenticationMethod("probe"));

        HostCertificateCapture.Attach(instrumented);

        Assert.Equal(untouched.HostKeyAlgorithms.Keys, instrumented.HostKeyAlgorithms.Keys);
    }

    [Fact]
    public void Capture_PlainKey_HasNoCertificate()
    {
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        ConnectionInfo connection = new(Host, "probe", new NoneAuthenticationMethod("probe"));
        HostCertificateCapture.Attach(connection);

        HostKeyEventArgs received = new(connection.HostKeyAlgorithms["ssh-ed25519"](hostKey));

        Assert.Null(HostCertificateCapture.BlobOf(received));
    }
}
