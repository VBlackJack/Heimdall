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
using Heimdall.TestSupport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A certificate from a trusted authority that names a pattern, or no principal at all, accepts
/// nothing by itself and refuses nothing: the pin or the prompt decides.
/// </summary>
public sealed class HostCertificatePatternPrincipalTests
{
    private const string Host = "web01.corp.example.com";
    private const int Port = 22;
    private const string Pattern = "*.corp.example.com";

    public enum Principals
    {
        Wildcard,
        SingleCharacter,
        None,
    }

    public enum Failure
    {
        UserCertificate,
        Expired,
        CriticalOption,
        BadSignature,
        PatternOfAnotherDomain,
        CertificateOfAnotherKey,
        NotYetValid,
    }

    public enum Revocation
    {
        Certificate,
        Authority,
        SubjectKey,
    }

    private static byte[] Certificate(TestHostAuthority authority, byte[] key, Principals principals)
        => authority.Certify(
            key,
            principals == Principals.SingleCharacter ? "web0?.corp.example.com" : Pattern,
            noPrincipal: principals == Principals.None);

    private static (HostKeyStore Store, TestHostAuthority Authority) TrustedAuthority()
    {
        TestHostAuthority authority = new();
        HostKeyStore store = new();
        store.AddCertAuthority("*", authority.Fingerprint);
        return (store, authority);
    }

    private static HostCertificateDecision Evaluate(HostKeyStore store, byte[] certificate, byte[] key)
        => HostCertificateRules.FromStore(store).Evaluate(certificate, key, Host, Port);

    [Theory]
    [InlineData(Principals.Wildcard)]
    [InlineData(Principals.SingleCharacter)]
    [InlineData(Principals.None)]
    public void LeavesTheDecisionToThePlainKey(Principals principals)
    {
        (HostKeyStore store, TestHostAuthority authority) = TrustedAuthority();
        byte[] key = TestHostAuthority.NewEd25519HostKey();

        Assert.Equal(
            HostCertificateDecision.PlainKeyDecides,
            Evaluate(store, Certificate(authority, key, principals), key));
    }

    [Theory]
    [InlineData(Principals.Wildcard)]
    [InlineData(Principals.None)]
    public void OnAPinnedConnect_OnlyTheMatchingPinIsAccepted(Principals principals)
    {
        (HostKeyStore store, TestHostAuthority authority) = TrustedAuthority();
        byte[] pinned = TestHostAuthority.NewEd25519HostKey();
        byte[] other = TestHostAuthority.NewEd25519HostKey();
        PinnedFingerprintVerifier pin = new(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(pinned))
        {
            CertificateRules = HostCertificateRules.FromStore(store),
        };

        bool Accepted(byte[] key) => SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, "ssh-ed25519", key, pin, Certificate(authority, key, principals)).Trusted;

        Assert.True(Accepted(pinned));
        Assert.False(Accepted(other));
    }

    [Theory]
    [InlineData(Principals.Wildcard)]
    [InlineData(Principals.None)]
    public void WithoutAPin_NothingIsAcceptedByTheCertificateAlone(Principals principals)
    {
        (HostKeyStore store, TestHostAuthority authority) = TrustedAuthority();
        byte[] key = TestHostAuthority.NewEd25519HostKey();
        ScanHostKeyPins scan = new(new HostKeyTrustService(store));
        PinnedFingerprintVerifier noPin = new(Host, Port, string.Empty)
        {
            CertificateRules = HostCertificateRules.FromStore(store),
        };

        Assert.False(SshConnectionFactory.EvaluatePinnedHostKey(
            Host, Port, "ssh-ed25519", key, noPin, Certificate(authority, key, principals)).Trusted);
        Assert.True(scan.Evaluate(Host, Port, "ssh-ed25519", key, Certificate(authority, key, principals)));
        // The scan pinned it as an unknown key: another key is now refused despite its certificate.
        byte[] other = TestHostAuthority.NewEd25519HostKey();
        Assert.False(scan.Evaluate(Host, Port, "ssh-ed25519", other, Certificate(authority, other, principals)));
    }

    [Theory]
    [InlineData(Failure.UserCertificate)]
    [InlineData(Failure.Expired)]
    [InlineData(Failure.CriticalOption)]
    [InlineData(Failure.BadSignature)]
    [InlineData(Failure.PatternOfAnotherDomain)]
    [InlineData(Failure.CertificateOfAnotherKey)]
    [InlineData(Failure.NotYetValid)]
    public void StillRefused_WhenAnotherConditionFails(Failure failure)
    {
        AssertInvalid(failure, noPrincipal: false);
    }

    [Theory]
    [InlineData(Failure.UserCertificate)]
    [InlineData(Failure.Expired)]
    [InlineData(Failure.CriticalOption)]
    [InlineData(Failure.BadSignature)]
    [InlineData(Failure.CertificateOfAnotherKey)]
    [InlineData(Failure.NotYetValid)]
    public void WithoutAnyPrincipal_StillRefused_WhenAnotherConditionFails(Failure failure)
    {
        AssertInvalid(failure, noPrincipal: true);
    }

    private static void AssertInvalid(Failure failure, bool noPrincipal)
    {
        (HostKeyStore store, TestHostAuthority authority) = TrustedAuthority();
        byte[] key = TestHostAuthority.NewEd25519HostKey();
        DateTimeOffset past = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset future = DateTimeOffset.UtcNow.AddDays(1);
        byte[] certificate = authority.Certify(
            failure == Failure.CertificateOfAnotherKey ? TestHostAuthority.NewEd25519HostKey() : key,
            failure == Failure.PatternOfAnotherDomain ? "*.other.example.com" : Pattern,
            validAfter: failure == Failure.Expired ? past.AddDays(-1)
                : failure == Failure.NotYetValid ? future : null,
            validBefore: failure == Failure.Expired ? past
                : failure == Failure.NotYetValid ? future.AddDays(1) : null,
            certificateType: failure == Failure.UserCertificate ? 1u : 2u,
            criticalOption: failure == Failure.CriticalOption ? "force-command" : null,
            tamperSignature: failure == Failure.BadSignature,
            noPrincipal: noPrincipal);

        Assert.Equal(HostCertificateDecision.Invalid, Evaluate(store, certificate, key));
    }

    [Theory]
    [InlineData(Revocation.Certificate, Principals.Wildcard)]
    [InlineData(Revocation.Authority, Principals.Wildcard)]
    [InlineData(Revocation.SubjectKey, Principals.Wildcard)]
    [InlineData(Revocation.Certificate, Principals.None)]
    [InlineData(Revocation.Authority, Principals.None)]
    [InlineData(Revocation.SubjectKey, Principals.None)]
    public void ARevocationStillWins(Revocation revocation, Principals principals)
    {
        (HostKeyStore store, TestHostAuthority authority) = TrustedAuthority();
        byte[] key = TestHostAuthority.NewEd25519HostKey();
        byte[] certificate = Certificate(authority, key, principals);
        store.AddRevokedKey("*", revocation switch
        {
            Revocation.Certificate => HostKeyFormats.ComputeSha256Fingerprint(certificate),
            Revocation.Authority => authority.Fingerprint,
            _ => HostKeyFormats.ComputeSha256Fingerprint(key),
        });

        Assert.Equal(HostCertificateDecision.Revoked, Evaluate(store, certificate, key));
    }
}
