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

namespace Heimdall.Ssh;

/// <summary>
/// The one decision every live path takes on a host certificate: revocation first, then a
/// certificate a trusted authority signed but that is not valid, then trust through the authority,
/// and otherwise nothing, so the plain key decides.
/// </summary>
public sealed class HostCertificateRules : IHostCertificateRules
{
    private readonly Func<string, int, string, bool> _isRevoked;
    private readonly Func<string, int, string, bool> _isTrustedAuthority;

    private HostCertificateRules(
        Func<string, int, string, bool> isRevoked,
        Func<string, int, string, bool> isTrustedAuthority)
    {
        _isRevoked = isRevoked;
        _isTrustedAuthority = isTrustedAuthority;
    }

    /// <summary>Rules read from a host key store, at the time of each evaluation.</summary>
    public static HostCertificateRules FromStore(HostKeyStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new HostCertificateRules(store.IsRevoked, store.IsTrustedCertAuthority);
    }

    /// <summary>Rules read from a trust service, at the time of each evaluation.</summary>
    public static HostCertificateRules FromTrustService(IHostKeyTrustService trust)
    {
        ArgumentNullException.ThrowIfNull(trust);
        return new HostCertificateRules(
            trust.IsRevoked,
            (host, port, fingerprint) => trust.GetCertAuthorities().Any(rule =>
                HostKeyStore.ConstantTimeEquals(rule.Fingerprint, fingerprint)
                && OpenSshHostPatternMatcher.Matches(rule.HostPatterns, host, port)));
    }

    /// <summary>
    /// The certificate a presentation carries: the captured one, or the host key itself when a
    /// caller hands over a certificate blob as the key. Null when there is no certificate.
    /// </summary>
    public static byte[]? CertificateOf(byte[]? certificateBlob, byte[] hostKey)
    {
        ArgumentNullException.ThrowIfNull(hostKey);
        if (certificateBlob is not null)
        {
            return certificateBlob;
        }

        return OpenSshCertificateParser.TryParseBlob(hostKey, out _) ? hostKey : null;
    }

    /// <inheritdoc />
    public HostCertificateDecision Evaluate(byte[] certificateBlob, byte[] hostKey, string host, int port)
    {
        ArgumentNullException.ThrowIfNull(certificateBlob);
        ArgumentNullException.ThrowIfNull(hostKey);
        ArgumentNullException.ThrowIfNull(host);

        // A certificate that cannot be read cannot be checked against the revocation list.
        if (!OpenSshCertificateParser.TryParseBlob(certificateBlob, out OpenSshCertificateInfo? certificate)
            || certificate is null)
        {
            return HostCertificateDecision.Invalid;
        }

        HostCertificateVerificationStatus status = OpenSshCertificateVerifier.Verify(
            certificate,
            host,
            port,
            _isRevoked,
            _isTrustedAuthority,
            DateTimeOffset.UtcNow);
        return status switch
        {
            HostCertificateVerificationStatus.Revoked => HostCertificateDecision.Revoked,
            HostCertificateVerificationStatus.InvalidForTrustedCertAuthority => HostCertificateDecision.Invalid,

            // The authority vouches for the key named in the certificate, and for no other one.
            HostCertificateVerificationStatus.TrustedByCertAuthority => Certifies(certificate, certificateBlob, hostKey)
                ? HostCertificateDecision.Trusted
                : HostCertificateDecision.Invalid,
            _ => HostCertificateDecision.PlainKeyDecides,
        };
    }

    private static bool Certifies(OpenSshCertificateInfo certificate, byte[] certificateBlob, byte[] hostKey)
        => hostKey.AsSpan().SequenceEqual(certificateBlob)
            || (certificate.SubjectPublicKeyBlob is { } subject && hostKey.AsSpan().SequenceEqual(subject));
}
