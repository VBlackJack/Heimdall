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

using System.Security.Cryptography;
using System.Text;
using Heimdall.App.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

internal sealed record PlinkHostKeyDecision(
    bool ShouldProceed,
    string? Fingerprint,
    SshFailureCode? FailureCode,
    string? FailureMessageKey,
    string? StoredFingerprint,
    string? PresentedFingerprint);

internal static class PlinkHostKeyDecider
{
    /// <summary>
    /// Resolves the host-key fingerprint Heimdall will pass to plink via
    /// -hostkey. When <paramref name="plinkPath"/> is absent, the probe is
    /// skipped: an existing stored fingerprint proceeds, while first-use
    /// returns a structured fail-closed decision.
    /// </summary>
    internal static async Task<PlinkHostKeyDecision> DecideAsync(
        string host,
        int port,
        string? username,
        string? plinkPath,
        int probeTimeoutMs,
        string? storedFingerprint,
        IPlinkHostKeyProbe probe,
        IHostKeyVerifier verifier,
        IHostKeyTrustService trustService,
        CancellationToken ct)
    {
        return await DecideAsync(
                transportHost: host,
                transportPort: port,
                verificationHost: host,
                verificationPort: port,
                username: username,
                plinkPath: plinkPath,
                probeTimeoutMs: probeTimeoutMs,
                storedFingerprint: storedFingerprint,
                probe: probe,
                verifier: verifier,
                trustService: trustService,
                ct: ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves the host-key fingerprint Heimdall will pass to plink via
    /// -hostkey, while separating the transport endpoint from the logical
    /// host-key trust identity.
    /// </summary>
    internal static async Task<PlinkHostKeyDecision> DecideAsync(
        string transportHost,
        int transportPort,
        string verificationHost,
        int verificationPort,
        string? username,
        string? plinkPath,
        int probeTimeoutMs,
        string? storedFingerprint,
        IPlinkHostKeyProbe probe,
        IHostKeyVerifier verifier,
        IHostKeyTrustService trustService,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transportHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(verificationHost);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(trustService);
        ct.ThrowIfCancellationRequested();

        bool isViaGateway = !string.Equals(transportHost, verificationHost, StringComparison.OrdinalIgnoreCase)
            || transportPort != verificationPort;
        return await DecideAsync(
                verificationHost,
                verificationPort,
                isViaGateway,
                storedFingerprint,
                presentationProvider: string.IsNullOrWhiteSpace(plinkPath)
                    ? static _ => Task.FromResult<PlinkHostKeyPresentation?>(null)
                    : probeCt => probe.ProbeAsync(
                        plinkPath,
                        transportHost,
                        transportPort,
                        username,
                        probeTimeoutMs,
                        probeCt),
                verifier,
                trustService,
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Decides the host-key fingerprint from a presentation supplied by any backend, so the
    /// same trust decision serves Plink and the native OpenSSH client. The provider yields the
    /// presented key, or null when none could be obtained, in which case an existing stored
    /// fingerprint proceeds and first use fails closed.
    /// </summary>
    internal static async Task<PlinkHostKeyDecision> DecideAsync(
        string verificationHost,
        int verificationPort,
        bool isViaGateway,
        string? storedFingerprint,
        Func<CancellationToken, Task<PlinkHostKeyPresentation?>> presentationProvider,
        IHostKeyVerifier verifier,
        IHostKeyTrustService trustService,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verificationHost);
        ArgumentNullException.ThrowIfNull(presentationProvider);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(trustService);
        ct.ThrowIfCancellationRequested();

        string? normalizedStored = string.IsNullOrWhiteSpace(storedFingerprint)
            ? null
            : storedFingerprint;
        PlinkHostKeyPresentation? presentation = await presentationProvider(ct).ConfigureAwait(false);
        if (presentation is not null
            && EvaluateCertificate(verificationHost, verificationPort, presentation, trustService)
                is { } certificateDecision)
        {
            return certificateDecision;
        }

        // Trusted keys stored under two spellings of this host name that disagree are a changed
        // key: no stored fingerprint may be proceeded on, and the user is shown the disagreeing one.
        string? spellingConflict = trustService.FindSpellingConflict(
            verificationHost,
            verificationPort,
            presentation?.Fingerprint,
            presentation?.Algorithm);
        normalizedStored ??= spellingConflict
            ?? (presentation is null
                ? null
                : trustService.GetEntry(verificationHost, verificationPort, presentation.Algorithm)?.Fingerprint);

        // A host known only by additional pins of other key types (the primary was removed) is a
        // known host presenting a new key type, not a first use: route it to the new-type prompt.
        if (normalizedStored is null
            && presentation is not null
            && trustService.ClassifyNewAlgorithm(
                verificationHost,
                verificationPort,
                presentation.Fingerprint,
                presentation.Algorithm) is { Count: > 0 })
        {
            string canonicalKey = HostKeyHostName.CanonicalKey(verificationHost, verificationPort);
            normalizedStored = trustService.GetAllAlgorithmEntries()
                .FirstOrDefault(item => string.Equals(
                    HostKeyHostName.CanonicalKeyOfStored(item.HostPort),
                    canonicalKey,
                    StringComparison.Ordinal)).Entry?.Fingerprint;
        }

        if (normalizedStored is not null)
        {
            return await DecideWithStoredFingerprintAsync(
                    verificationHost,
                    verificationPort,
                    normalizedStored,
                    spellingConflict,
                    presentation,
                    isViaGateway,
                    verifier,
                    trustService,
                    ct)
                .ConfigureAwait(false);
        }

        return await DecideFirstUseAsync(
                verificationHost,
                verificationPort,
                presentation,
                isViaGateway,
                verifier,
                trustService,
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The outcome the certificate rules settle on their own, before any stored key is looked at;
    /// null when the presented plain key decides.
    /// </summary>
    private static PlinkHostKeyDecision? EvaluateCertificate(
        string host,
        int port,
        PlinkHostKeyPresentation presentation,
        IHostKeyTrustService trustService)
    {
        byte[] hostKey = DecodeBlob(presentation).ToArray();
        byte[]? certificate = HostCertificateRules.CertificateOf(presentation.CertificateBlob(), hostKey);
        if (certificate is null)
        {
            return null;
        }

        // A revoked plain key is refused whatever the certificate says about it.
        if (trustService.IsRevoked(host, port, presentation.Fingerprint))
        {
            return Reject(
                SshFailureCode.HostKeyRevoked,
                SshLocalizationKeys.ErrorSshHostKeyRevoked,
                null,
                presentation.Fingerprint);
        }

        return HostCertificateRules.FromTrustService(trustService).Evaluate(certificate, hostKey, host, port) switch
        {
            HostCertificateDecision.Revoked => Reject(
                SshFailureCode.HostKeyRevoked,
                SshLocalizationKeys.ErrorSshHostKeyRevoked,
                null,
                presentation.Fingerprint),
            HostCertificateDecision.Invalid => Reject(
                SshFailureCode.HostCertificateInvalid,
                SshLocalizationKeys.ErrorSshHostCertificateInvalid,
                null,
                presentation.Fingerprint),
            HostCertificateDecision.Trusted => Proceed(presentation.Fingerprint, null, presentation.Fingerprint),
            _ => null,
        };
    }

    private static async Task<PlinkHostKeyDecision> DecideWithStoredFingerprintAsync(
        string host,
        int port,
        string storedFingerprint,
        string? spellingConflict,
        PlinkHostKeyPresentation? presentation,
        bool isViaGateway,
        IHostKeyVerifier verifier,
        IHostKeyTrustService trustService,
        CancellationToken ct)
    {
        if (presentation is null)
        {
            if (trustService.IsRevoked(host, port, storedFingerprint))
            {
                return Reject(
                    SshFailureCode.HostKeyRevoked,
                    SshLocalizationKeys.ErrorSshHostKeyRevoked,
                    storedFingerprint,
                    storedFingerprint);
            }

            if (spellingConflict is not null)
            {
                // Nothing to ask the user about and the stored keys disagree: fail closed.
                return Reject(
                    SshFailureCode.HostKeyUnavailable,
                    SshLocalizationKeys.ErrorSshHostKeyUnavailable,
                    spellingConflict,
                    null);
            }

            Core.Logging.FileLogger.Warn(
                $"Host-key probe returned no presentation; proceeding with stored Heimdall fingerprint.");
            return Proceed(storedFingerprint);
        }

        if (trustService.IsRevoked(host, port, presentation.Fingerprint))
        {
            return Reject(
                SshFailureCode.HostKeyRevoked,
                SshLocalizationKeys.ErrorSshHostKeyRevoked,
                storedFingerprint,
                presentation.Fingerprint);
        }

        if (spellingConflict is not null)
        {
            // Neither an equal stored key nor a pinned key type nor the softer new-key-type
            // prompt applies: the host is a changed key, shown with the disagreeing stored key.
            HostKeyDecision conflictDecision = await verifier.VerifyAsync(
                    host,
                    port,
                    presentation.Algorithm,
                    presentation.Fingerprint,
                    spellingConflict,
                    DecodeBlob(presentation),
                    isViaGateway,
                    ct)
                .ConfigureAwait(false);

            return ApplyVerifierDecision(
                host,
                port,
                presentation,
                spellingConflict,
                conflictDecision,
                trustService);
        }

        if (ConstantTimeEquals(presentation.Fingerprint, storedFingerprint))
        {
            return Proceed(storedFingerprint);
        }

        // Multi-algorithm match: if Heimdall already pinned a key for this host under the exact
        // algorithm presented by Plink (e.g. ssh-ed25519 vs rsa-sha2-512), accept without a
        // false-positive MITM mismatch prompt.
        string? algorithmStored = trustService.GetEntry(host, port, presentation.Algorithm)?.Fingerprint;
        if (!string.IsNullOrWhiteSpace(algorithmStored)
            && ConstantTimeEquals(presentation.Fingerprint, algorithmStored))
        {
            return Proceed(algorithmStored);
        }

        // Known host, key type not stored yet: ask to ADD it (OpenSSH behaviour) instead of
        // reporting a changed key. A refusal is a cancellation, never a mismatch.
        IReadOnlyList<string>? knownAlgorithms = trustService.ClassifyNewAlgorithm(
            host,
            port,
            presentation.Fingerprint,
            presentation.Algorithm);
        if (knownAlgorithms is { Count: > 0 })
        {
            HostKeyDecision newTypeDecision = await verifier.VerifyNewAlgorithmAsync(
                    host,
                    port,
                    presentation.Algorithm,
                    presentation.Fingerprint,
                    knownAlgorithms,
                    storedFingerprint,
                    DecodeBlob(presentation),
                    isViaGateway,
                    ct)
                .ConfigureAwait(false);

            if (newTypeDecision == HostKeyDecision.Accept
                && trustService.TrustNewAlgorithm(
                    host,
                    port,
                    presentation.Fingerprint,
                    presentation.Algorithm,
                    HostKeySource.UserConfirmed,
                    presentation.PublicKeyBase64))
            {
                return Proceed(presentation.Fingerprint, storedFingerprint, presentation.Fingerprint);
            }

            if (newTypeDecision == HostKeyDecision.TrustOnce)
            {
                trustService.TrustForSession(
                    host,
                    port,
                    presentation.Fingerprint,
                    presentation.Algorithm,
                    presentation.PublicKeyBase64);
                return Proceed(presentation.Fingerprint, storedFingerprint, presentation.Fingerprint);
            }

            return Reject(
                SshFailureCode.Cancelled,
                SshLocalizationKeys.ErrorSshCancelled,
                null,
                presentation.Fingerprint);
        }

        HostKeyDecision decision = await verifier.VerifyAsync(
                host,
                port,
                presentation.Algorithm,
                presentation.Fingerprint,
                storedFingerprint,
                DecodeBlob(presentation),
                isViaGateway,
                ct)
            .ConfigureAwait(false);

        return ApplyVerifierDecision(
            host,
            port,
            presentation,
            storedFingerprint,
            decision,
            trustService);
    }

    private static async Task<PlinkHostKeyDecision> DecideFirstUseAsync(
        string host,
        int port,
        PlinkHostKeyPresentation? presentation,
        bool isViaGateway,
        IHostKeyVerifier verifier,
        IHostKeyTrustService trustService,
        CancellationToken ct)
    {
        if (presentation is null)
        {
            ct.ThrowIfCancellationRequested();
            return Reject(
                SshFailureCode.HostKeyUnavailable,
                SshLocalizationKeys.ErrorSshHostKeyUnavailable,
                null,
                null);
        }

        if (trustService.IsRevoked(host, port, presentation.Fingerprint))
        {
            return Reject(
                SshFailureCode.HostKeyRevoked,
                SshLocalizationKeys.ErrorSshHostKeyRevoked,
                null,
                presentation.Fingerprint);
        }

        HostKeyDecision decision = await verifier.VerifyAsync(
                host,
                port,
                presentation.Algorithm,
                presentation.Fingerprint,
                storedFingerprint: null,
                DecodeBlob(presentation),
                isViaGateway,
                ct)
            .ConfigureAwait(false);

        return ApplyVerifierDecision(
            host,
            port,
            presentation,
            storedFingerprint: null,
            decision,
            trustService);
    }

    private static PlinkHostKeyDecision ApplyVerifierDecision(
        string host,
        int port,
        PlinkHostKeyPresentation presentation,
        string? storedFingerprint,
        HostKeyDecision decision,
        IHostKeyTrustService trustService)
    {
        if (decision == HostKeyDecision.Accept)
        {
            trustService.Trust(
                host,
                port,
                presentation.Fingerprint,
                presentation.Algorithm,
                HostKeySource.UserConfirmed,
                presentation.PublicKeyBase64);
            return Proceed(presentation.Fingerprint, storedFingerprint, presentation.Fingerprint);
        }

        if (decision == HostKeyDecision.TrustOnce)
        {
            trustService.TrustForSession(
                host,
                port,
                presentation.Fingerprint,
                presentation.Algorithm,
                presentation.PublicKeyBase64);
            return Proceed(presentation.Fingerprint, storedFingerprint, presentation.Fingerprint);
        }

        return storedFingerprint is null
            ? Reject(
                SshFailureCode.Cancelled,
                SshLocalizationKeys.ErrorSshCancelled,
                null,
                presentation.Fingerprint)
            : Reject(
                SshFailureCode.HostKeyMismatch,
                SshLocalizationKeys.ErrorHostKeyMismatch,
                storedFingerprint,
                presentation.Fingerprint);
    }

    /// <summary>
    /// The raw host-key blob of a presentation, or empty when the backend could not capture it
    /// (the Plink text probe). The verifier uses it for DNS fingerprint checks.
    /// </summary>
    private static ReadOnlyMemory<byte> DecodeBlob(PlinkHostKeyPresentation presentation)
    {
        if (string.IsNullOrWhiteSpace(presentation.PublicKeyBase64))
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        try
        {
            return Convert.FromBase64String(presentation.PublicKeyBase64);
        }
        catch (FormatException)
        {
            return ReadOnlyMemory<byte>.Empty;
        }
    }

    private static bool ConstantTimeEquals(string a, string b)
    {
        byte[] aBytes = Encoding.UTF8.GetBytes(a);
        byte[] bBytes = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }

    private static PlinkHostKeyDecision Proceed(
        string fingerprint,
        string? storedFingerprint = null,
        string? presentedFingerprint = null)
    {
        return new PlinkHostKeyDecision(
            ShouldProceed: true,
            fingerprint,
            FailureCode: null,
            FailureMessageKey: null,
            storedFingerprint,
            presentedFingerprint);
    }

    private static PlinkHostKeyDecision Reject(
        SshFailureCode failureCode,
        string failureMessageKey,
        string? storedFingerprint,
        string? presentedFingerprint)
    {
        return new PlinkHostKeyDecision(
            ShouldProceed: false,
            Fingerprint: null,
            failureCode,
            failureMessageKey,
            storedFingerprint,
            presentedFingerprint);
    }
}
