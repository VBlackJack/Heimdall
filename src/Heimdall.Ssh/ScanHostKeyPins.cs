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

using System.Collections.Concurrent;
using System.Globalization;
using Heimdall.Core.Ssh;
using Renci.SshNet;

namespace Heimdall.Ssh;

/// <summary>Why a scanner refused the host key a server presented.</summary>
public enum ScanHostKeyRefusalReason
{
    /// <summary>The trust store lists the presented key as revoked.</summary>
    Revoked,

    /// <summary>The trust store holds a different key of the same type for the host.</summary>
    StoreMismatch,

    /// <summary>An earlier connection of the same scan saw another key from the host.</summary>
    PinMismatch,

    /// <summary>The check itself failed (for example the trust store threw), so the key was not trusted.</summary>
    CheckFailed,

    /// <summary>The server presented a host certificate its certificate authority rules refuse.</summary>
    CertificateInvalid,
}

/// <summary>A host key a scanner refused, kept so the scan can report it.</summary>
/// <param name="Host">The scanned host.</param>
/// <param name="Port">The scanned port.</param>
/// <param name="Algorithm">The key type the server presented.</param>
/// <param name="Fingerprint">The SHA-256 fingerprint the server presented.</param>
/// <param name="Reason">Why the key was refused.</param>
public sealed record ScanHostKeyRefusal(
    string Host,
    int Port,
    string Algorithm,
    string Fingerprint,
    ScanHostKeyRefusalReason Reason);

/// <summary>A host key a scan pinned for its own duration.</summary>
/// <param name="Algorithm">The key type the server presented.</param>
/// <param name="Fingerprint">The SHA-256 fingerprint the server presented.</param>
public sealed record ScanHostKeyRecord(string Algorithm, string Fingerprint);

/// <summary>
/// Pins the host keys seen by one scan (default-credential scanner, security audit) and refuses a
/// host whose key contradicts the trust store. The decision is taken in
/// <see cref="BaseClient.HostKeyReceived"/>, which runs during key exchange, so no credential is
/// ever sent to a refused host. The trust store is only read: this class never verifies, trusts
/// or stores a key, and never prompts.
/// </summary>
public sealed class ScanHostKeyPins
{
    private readonly IHostKeyTrustService? _trust;
    private readonly ConcurrentDictionary<string, ScanHostKeyRecord> _pins = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ScanHostKeyRefusal> _refusals = new(StringComparer.Ordinal);

    /// <summary>Initializes the pins of one scan.</summary>
    /// <param name="trust">
    /// The trust store consulted read-only; when null, only the keys pinned by the scan itself
    /// are enforced.
    /// </param>
    public ScanHostKeyPins(IHostKeyTrustService? trust)
    {
        _trust = trust;
    }

    /// <summary>
    /// Decides on the host key during key exchange, before any authentication, for every
    /// connection <paramref name="client"/> makes to <paramref name="host"/>:<paramref name="port"/>.
    /// </summary>
    /// <param name="client">The client about to connect.</param>
    /// <param name="host">The host the client connects to.</param>
    /// <param name="port">The port the client connects to.</param>
    public void Attach(BaseClient client, string host, int port)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(host);

        HostCertificateCapture.Attach(client.ConnectionInfo);
        client.HostKeyReceived += (_, e) => e.CanTrust =
            Evaluate(host, port, e.HostKeyName, e.HostKey, HostCertificateCapture.BlobOf(e));
    }

    /// <summary>
    /// Decides whether a scan may continue with the presented host key. A refusal is recorded and
    /// can be read back with <see cref="TryGetRefusal"/>; an accepted key is recorded and can be
    /// read back with <see cref="Recorded"/>.
    /// </summary>
    /// <param name="host">The scanned host.</param>
    /// <param name="port">The scanned port.</param>
    /// <param name="hostKeyName">The key type SSH.NET reported, when known.</param>
    /// <param name="hostKey">The raw host key blob.</param>
    /// <returns>True when the key is acceptable for the scan.</returns>
    internal bool Evaluate(string host, int port, string? hostKeyName, byte[] hostKey, byte[]? certificateBlob = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(hostKey);

        string slot = Slot(host, port);
        try
        {
            return EvaluateCore(slot, host, port, hostKeyName, hostKey, certificateBlob);
        }
        catch (Exception ex)
        {
            // A failed check never trusts the key: the host is refused and the scan says so.
            Heimdall.Core.Logging.FileLogger.Warn($"Scan host key check failed: {ex.GetType().Name}");
            return Refuse(slot, host, port, "unknown", string.Empty, ScanHostKeyRefusalReason.CheckFailed);
        }
    }

    /// <summary>Every refusal recorded so far by this scan.</summary>
    public IReadOnlyCollection<ScanHostKeyRefusal> Refusals => _refusals.Values.ToArray();

    private bool EvaluateCore(
        string slot,
        string host,
        int port,
        string? hostKeyName,
        byte[] hostKey,
        byte[]? certificateBlob)
    {
        // A refusal sticks for the rest of the scan, even for a key type the store does not hold.
        if (_refusals.ContainsKey(slot))
        {
            return false;
        }

        string fingerprint = HostKeyFormats.ComputeSha256Fingerprint(hostKey);
        string algorithm = SshConnectionFactory.ExtractKeyAlgorithm(hostKeyName, hostKey);

        if (_trust is not null)
        {
            if (_trust.IsRevoked(host, port, fingerprint))
            {
                return Refuse(slot, host, port, algorithm, fingerprint, ScanHostKeyRefusalReason.Revoked);
            }

            byte[]? certificate = HostCertificateRules.CertificateOf(certificateBlob, hostKey);
            if (certificate is not null)
            {
                switch (HostCertificateRules.FromTrustService(_trust).Evaluate(certificate, hostKey, host, port))
                {
                    case HostCertificateDecision.Revoked:
                        return Refuse(slot, host, port, algorithm, fingerprint, ScanHostKeyRefusalReason.Revoked);
                    case HostCertificateDecision.Invalid:
                        return Refuse(slot, host, port, algorithm, fingerprint, ScanHostKeyRefusalReason.CertificateInvalid);
                    case HostCertificateDecision.Trusted:
                        return Accept(slot, algorithm, fingerprint);
                }
            }

            if (_trust.FindSpellingConflict(host, port, fingerprint, algorithm) is not null)
            {
                return Refuse(slot, host, port, algorithm, fingerprint, ScanHostKeyRefusalReason.StoreMismatch);
            }

            HostKeyEntry? stored = _trust.GetEntry(host, port, KnownHostsParser.CanonicalizeKeyType(algorithm));
            if (stored is not null)
            {
                // An entry of the same type (or a legacy entry of unknown type) that lists another
                // key contradicts the store, whatever an earlier connection of this scan saw.
                return string.Equals(stored.Fingerprint, fingerprint, StringComparison.Ordinal)
                    ? Accept(slot, algorithm, fingerprint)
                    : Refuse(slot, host, port, algorithm, fingerprint, ScanHostKeyRefusalReason.StoreMismatch);
            }
        }

        // Unknown host, or a key type the store does not hold: pin it for this scan only. Parallel
        // first connections race on GetOrAdd; the loser is compared with the winner.
        ScanHostKeyRecord pinned = _pins.GetOrAdd(slot, new ScanHostKeyRecord(algorithm, fingerprint));
        return string.Equals(pinned.Fingerprint, fingerprint, StringComparison.Ordinal)
            || Refuse(slot, host, port, algorithm, fingerprint, ScanHostKeyRefusalReason.PinMismatch);
    }

    /// <summary>Returns the refusal recorded for <paramref name="host"/>:<paramref name="port"/>, if any.</summary>
    /// <param name="host">The scanned host.</param>
    /// <param name="port">The scanned port.</param>
    /// <returns>The refusal, or null when none was recorded.</returns>
    public ScanHostKeyRefusal? TryGetRefusal(string host, int port)
        => _refusals.TryGetValue(Slot(host, port), out ScanHostKeyRefusal? refusal) ? refusal : null;

    /// <summary>Returns the host key the scan saw and accepted for <paramref name="host"/>:<paramref name="port"/>, if any.</summary>
    /// <param name="host">The scanned host.</param>
    /// <param name="port">The scanned port.</param>
    /// <returns>The algorithm and fingerprint, or null when no key was accepted yet.</returns>
    public ScanHostKeyRecord? Recorded(string host, int port)
        => _pins.TryGetValue(Slot(host, port), out ScanHostKeyRecord? record) ? record : null;

    private bool Accept(string slot, string algorithm, string fingerprint)
    {
        // A key the store already holds is still recorded, so the scan result names it.
        _pins.TryAdd(slot, new ScanHostKeyRecord(algorithm, fingerprint));
        return true;
    }

    private bool Refuse(
        string slot,
        string host,
        int port,
        string algorithm,
        string fingerprint,
        ScanHostKeyRefusalReason reason)
    {
        _refusals.TryAdd(slot, new ScanHostKeyRefusal(host, port, algorithm, fingerprint, reason));
        return false;
    }

    private static string Slot(string host, int port)
        => string.Create(CultureInfo.InvariantCulture, $"{host.ToLowerInvariant()}:{port}");
}
