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
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh;

/// <summary>
/// Trust-On-First-Use host key verification store.
/// Stores host key entries per host:port, blocks on mismatch.
/// Thread-safe via <see cref="ConcurrentDictionary{TKey, TValue}"/>.
/// </summary>
public sealed class HostKeyStore
{
    private const string UnknownAlgorithm = "unknown";
    private const int DefaultSshPort = 22;

    private readonly ConcurrentDictionary<string, HostKeyEntry> _trustedKeys = new();
    private readonly ConcurrentDictionary<string, HostKeyEntry> _sessionTrustedKeys = new();
    private readonly ConcurrentDictionary<string, HostKeyEntry> _additionalAlgorithmKeys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string HostPatterns, string Fingerprint)> _certAuthorities = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string HostPatterns, string Fingerprint)> _revokedKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Raised whenever a host key is explicitly trusted.
    /// Parameters: host:port key, fingerprint, whether it was trusted.
    /// </summary>
    public event Action<string, string, bool>? HostKeyEvent;

    /// <summary>
    /// Raised when a trusted entry is removed by its stored key (the replacement of a
    /// hashed known_hosts entry). Parameter: the stored host:port key. It is raised on
    /// the store because the trust service that triggers it can be a detached instance
    /// whose own removal event reaches nobody.
    /// </summary>
    public event Action<string>? KeyRemoved;

    /// <summary>
    /// Raised when <c>@cert-authority</c> or <c>@revoked</c> policy rules change via user action or import.
    /// </summary>
    public event Action? PolicyChanged;

    /// <summary>Raised when an additional algorithm entry is added or updated (key: <c>host:port|algorithm</c>).</summary>
    public event Action<string, HostKeyEntry>? AdditionalKeyTrusted;

    /// <summary>Raised when an additional algorithm entry is removed (key: <c>host:port|algorithm</c>).</summary>
    public event Action<string>? AdditionalKeyRemoved;

    /// <summary>
    /// Compare two fingerprint strings without leaking the position of any
    /// differing byte through timing variations. Inputs are OpenSSH-style
    /// fingerprints (<c>SHA256:&lt;base64&gt;</c>) and so are ASCII in practice;
    /// the method itself does not enforce an ASCII charset.
    /// </summary>
    /// <remarks>
    /// The early-exit on length mismatch is acceptable here: OpenSSH host-key
    /// fingerprints are fixed at <c>SHA256:</c> + 43 base64 chars (= 50 chars),
    /// so an attacker observing the timing of a length-mismatch branch learns
    /// nothing useful. <b>Do not copy this pattern</b> to compare variable-length
    /// secrets - re-implement padded equal-length comparison there.
    /// </remarks>
    internal static bool ConstantTimeEquals(string a, string b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        if (a.Length != b.Length)
        {
            return false;
        }

        var aBytes = Encoding.ASCII.GetBytes(a);
        var bBytes = Encoding.ASCII.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }

    /// <summary>
    /// Populate the store from persisted gateway/server configurations.
    /// Called at startup before any connections are made.
    /// </summary>
    /// <remarks>
    /// Seeds only hosts the store does not already trust under any spelling of the host name
    /// (<c>JUMP.corp</c> is not seeded next to a stored <c>jump.corp</c>). A gateway fingerprint is a field of
    /// the inventory, which a profile import writes, while the trusted key list is what the user
    /// accepted: letting the first overwrite the second replaced a pinned key with whatever a
    /// shared file declared for the same host and port.
    /// </remarks>
    /// <param name="entries">Tuples of (host, port, fingerprint) from config.</param>
    public void LoadFromConfig(IEnumerable<(string host, int port, string? fingerprint)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        foreach (var (host, port, fingerprint) in entries)
        {
            if (!string.IsNullOrWhiteSpace(fingerprint)
                && FindPrimarySpellings(host, port).Count == 0)
            {
                _trustedKeys.TryAdd(HostKeyFormats.MakeKey(host, port), CreateLegacyEntry(fingerprint));
            }
        }
    }

    /// <summary>
    /// Populate the store from persisted metadata-rich host key entries.
    /// Called at startup before any connections are made.
    /// </summary>
    public void LoadEntriesFromConfig(IEnumerable<(string host, int port, HostKeyEntry? entry)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        foreach (var (host, port, entry) in entries)
        {
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.Fingerprint))
            {
                _trustedKeys[HostKeyFormats.MakeKey(host, port)] = NormalizeEntry(entry);
            }
        }
    }

    /// <summary>
    /// Get the stored fingerprint for a host, or null if unknown.
    /// </summary>
    public string? GetFingerprint(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        return _trustedKeys.TryGetValue(HostKeyFormats.MakeKey(host, port), out var entry) ? entry.Fingerprint : null;
    }

    /// <summary>
    /// Get the stored metadata entry for a host, or null if unknown.
    /// </summary>
    public HostKeyEntry? GetEntry(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        return _trustedKeys.TryGetValue(HostKeyFormats.MakeKey(host, port), out var entry) ? entry : null;
    }

    /// <summary>
    /// Get the session-only metadata entry for a host, or null if none was
    /// trusted for this process lifetime. Session trust is kept under the canonical
    /// spelling of the host name, so it applies to every spelling of that host.
    /// </summary>
    public HostKeyEntry? GetSessionEntry(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        return _sessionTrustedKeys.TryGetValue(HostKeyHostName.CanonicalKey(host, port), out var entry)
            ? entry
            : null;
    }

    /// <summary>
    /// Manually trust a host key (e.g., after user confirmation dialog).
    /// Trust uses upsert semantics and emits <see cref="HostKeyEvent"/> for persistence.
    /// </summary>
    public void Trust(string host, int port, string fingerprint)
        => Trust(host, port, fingerprint, UnknownAlgorithm, HostKeySource.UserConfirmed);

    /// <summary>
    /// Manually trust a host key with metadata.
    /// Trust uses upsert semantics and emits <see cref="HostKeyEvent"/> for persistence.
    /// </summary>
    public void Trust(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        HostKeySource source)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        var key = HostKeyFormats.MakeKey(host, port);
        _trustedKeys[key] = new HostKeyEntry(
            fingerprint,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(algorithm) ? UnknownAlgorithm : algorithm,
            source);
        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(key), out _);
        HostKeyEvent?.Invoke(key, fingerprint, true);
    }

    /// <summary>
    /// Trust a host key for the current process only. This does not write to
    /// persisted trust state and does not emit <see cref="HostKeyEvent"/>.
    /// </summary>
    public void TrustForSession(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        var now = DateTimeOffset.UtcNow;
        var key = HostKeyHostName.CanonicalKey(host, port);
        _sessionTrustedKeys[key] = new HostKeyEntry(
            fingerprint,
            now,
            now,
            string.IsNullOrWhiteSpace(algorithm) ? UnknownAlgorithm : algorithm,
            HostKeySource.UserConfirmed)
        { PublicKeyBase64 = publicKeyBase64 };
    }

    /// <summary>
    /// Store a pre-built host key entry.
    /// </summary>
    public void TrustEntry(string host, int port, HostKeyEntry entry)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);

        var normalized = NormalizeEntry(entry);
        var key = HostKeyFormats.MakeKey(host, port);
        _trustedKeys[key] = normalized;
        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(key), out _);
        HostKeyEvent?.Invoke(key, normalized.Fingerprint, true);
    }

    /// <summary>
    /// Remove a previously trusted host key.
    /// </summary>
    public bool Remove(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        var key = HostKeyFormats.MakeKey(host, port);
        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(key), out _);
        RemoveAdditionalAlgorithms(key);
        return _trustedKeys.TryRemove(key, out _);
    }

    /// <summary>
    /// Loads persisted additional algorithm entries (keyed <c>host:port|algorithm</c>) at startup
    /// without raising persistence events.
    /// </summary>
    public void LoadAdditionalEntriesFromConfig(IEnumerable<KeyValuePair<string, HostKeyEntry>>? entries)
    {
        foreach ((string compositeKey, HostKeyEntry entry) in entries ?? [])
        {
            if (string.IsNullOrWhiteSpace(compositeKey)
                || entry is null
                || string.IsNullOrWhiteSpace(entry.Fingerprint)
                || compositeKey.LastIndexOf('|') <= 0)
            {
                continue;
            }

            _additionalAlgorithmKeys[compositeKey] = NormalizeEntry(entry);
        }

        // Only now are all the pins known that could forbid a repair.
        RepairCertificateTypeLabels();
    }

    /// <summary>
    /// Gives back its key type to a primary entry that was filed under the certificate algorithm
    /// name the server negotiated. The fingerprint never changes, and the entry is left as it is
    /// unless its own stored key proves the type and no pin of that host contradicts it.
    /// </summary>
    private void RepairCertificateTypeLabels()
    {
        foreach ((string hostPort, HostKeyEntry entry) in _trustedKeys.ToList())
        {
            if (ProvenKeyType(entry) is { } type && !IsContradicted(hostPort, type, entry.Fingerprint))
            {
                _trustedKeys.TryUpdate(hostPort, entry with { Algorithm = type }, entry);
            }
        }
    }

    private static string? ProvenKeyType(HostKeyEntry entry)
    {
        if (!OpenSshHostKeyTypes.IsCertificateAlgorithm(entry.Algorithm)
            || string.IsNullOrWhiteSpace(entry.PublicKeyBase64))
        {
            return null;
        }

        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(entry.PublicKeyBase64);
        }
        catch (FormatException)
        {
            return null;
        }

        string type = LabelledType(entry);
        return KnownHostsParser.IsSupportedKeyType(type)
            && string.Equals(OpenSshHostKeyTypes.ReadBlobKeyType(blob), type, StringComparison.Ordinal)
            && ConstantTimeEquals(ComputeFingerprint(blob), entry.Fingerprint)
                ? type
                : null;
    }

    /// <summary>
    /// The key type an entry stands for, also when it was filed under a certificate name and could
    /// not be repaired: it must still be compared with keys of that type.
    /// </summary>
    internal static string LabelledType(HostKeyEntry entry)
        => KnownHostsParser.CanonicalizeKeyType(OpenSshHostKeyTypes.WithoutCertificateSuffix(entry.Algorithm));

    private bool IsContradicted(string hostPort, string type, string fingerprint)
    {
        // The plain hosts behind a hashed token are unknown, so its pins cannot be compared.
        if (!HostKeyFormats.TryParseKey(hostPort, out string host, out int port)
            || KnownHostsHash.IsHashedToken(host))
        {
            return true;
        }

        IReadOnlyList<string> hashedTexts = KnownHostsHash.HashedTexts(host, port);
        bool IsHashedPinOfHost(string storedHostPort)
            => HostKeyFormats.TryParseKey(storedHostPort, out string storedHost, out _)
                && KnownHostsHash.IsHashedToken(storedHost)
                && KnownHostsHash.MatchesAny(storedHost, hashedTexts);

        IEnumerable<HostKeyEntry> pinsOfHost = FindPrimarySpellings(host, port)
            .Select(static pin => pin.Entry)
            .Concat(FindAdditionalSpellings(host, port).Select(static pin => pin.Entry))
            .Concat(_trustedKeys
                .Where(pin => IsHashedPinOfHost(pin.Key))
                .Select(static pin => pin.Value))
            .Concat(_additionalAlgorithmKeys
                .Where(pin => IsHashedPinOfHost(pin.Key[..pin.Key.LastIndexOf('|')]))
                .Select(static pin => pin.Value));

        // A pin of unknown type may be of this type, so it counts.
        return pinsOfHost.Any(pin => !ConstantTimeEquals(pin.Fingerprint, fingerprint)
            && KnownHostsParser.KeyTypesConflict(type, LabelledType(pin)));
    }

    /// <summary>Returns all additional algorithm entries keyed by <c>host:port|algorithm</c>.</summary>
    public IReadOnlyDictionary<string, HostKeyEntry> GetAllAdditionalEntries()
        => _additionalAlgorithmKeys.ToDictionary(
            static kvp => kvp.Key,
            static kvp => kvp.Value,
            StringComparer.Ordinal);

    /// <summary>
    /// Registers an additional trusted host key for a different algorithm on the same
    /// <c>(host, port)</c> (for servers that serve both RSA and Ed25519 keys) without
    /// replacing the primary entry.
    /// </summary>
    public void TrustAdditionalAlgorithm(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        HostKeySource source,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);

        var canonicalAlgorithm = KnownHostsParser.CanonicalizeKeyType(algorithm);
        var compositeKey = MakeAlgorithmKey(HostKeyFormats.MakeKey(host, port), canonicalAlgorithm);
        var now = DateTimeOffset.UtcNow;
        var entry = new HostKeyEntry(
            fingerprint,
            now,
            now,
            canonicalAlgorithm,
            source)
        { PublicKeyBase64 = publicKeyBase64 };
        _additionalAlgorithmKeys[compositeKey] = entry;
        AdditionalKeyTrusted?.Invoke(compositeKey, entry);
    }

    /// <summary>
    /// Returns an additional algorithm-specific trusted entry for <c>(host, port, algorithm)</c>,
    /// or null if none is stored.
    /// </summary>
    public HostKeyEntry? GetAdditionalEntry(string host, int port, string algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (string.IsNullOrWhiteSpace(algorithm))
        {
            return null;
        }

        var canonicalAlgorithm = KnownHostsParser.CanonicalizeKeyType(algorithm);
        var compositeKey = MakeAlgorithmKey(HostKeyFormats.MakeKey(host, port), canonicalAlgorithm);
        return _additionalAlgorithmKeys.TryGetValue(compositeKey, out var entry) ? entry : null;
    }

    /// <summary>
    /// Returns all trusted entries (primary plus any additional algorithms) stored for
    /// <c>(host, port)</c>.
    /// </summary>
    public IReadOnlyList<HostKeyEntry> GetEntries(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);

        var list = new List<HostKeyEntry>();
        var hostPort = HostKeyFormats.MakeKey(host, port);
        if (_trustedKeys.TryGetValue(hostPort, out var primary))
        {
            list.Add(primary);
        }

        var prefix = hostPort + "|";
        foreach (var kvp in _additionalAlgorithmKeys)
        {
            if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                list.Add(kvp.Value);
            }
        }

        return list;
    }

    /// <summary>
    /// Removes a single additional algorithm entry for <c>(host, port, algorithm)</c>.
    /// </summary>
    public bool RemoveAdditionalAlgorithm(string host, int port, string algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (string.IsNullOrWhiteSpace(algorithm))
        {
            return false;
        }

        var canonicalAlgorithm = KnownHostsParser.CanonicalizeKeyType(algorithm);
        var compositeKey = MakeAlgorithmKey(HostKeyFormats.MakeKey(host, port), canonicalAlgorithm);
        var removed = _additionalAlgorithmKeys.TryRemove(compositeKey, out _);
        if (removed)
        {
            AdditionalKeyRemoved?.Invoke(compositeKey);
        }

        return removed;
    }

    /// <summary>
    /// Returns every trusted entry across all hosts, including both primary and additional
    /// algorithm entries.
    /// </summary>
    public IReadOnlyList<(string HostPort, HostKeyEntry Entry, bool IsAdditional)> GetAllAlgorithmEntries()
    {
        var results = new List<(string HostPort, HostKeyEntry Entry, bool IsAdditional)>(_trustedKeys.Count + _additionalAlgorithmKeys.Count);
        foreach (var kvp in _trustedKeys)
        {
            results.Add((kvp.Key, kvp.Value, false));
        }

        foreach (var kvp in _additionalAlgorithmKeys)
        {
            var separatorIndex = kvp.Key.LastIndexOf('|');
            if (separatorIndex > 0)
            {
                results.Add((kvp.Key[..separatorIndex], kvp.Value, true));
            }
        }

        return results;
    }

    /// <summary>
    /// Removes only the primary entry for <c>(host, port)</c>, promoting the first additional
    /// algorithm entry to primary when one exists.
    /// </summary>
    internal bool RemovePrimaryOrPromote(string host, int port, out HostKeyEntry? promotedPrimary)
    {
        ArgumentNullException.ThrowIfNull(host);
        promotedPrimary = null;

        var hostPort = HostKeyFormats.MakeKey(host, port);
        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(hostPort), out _);

        var prefix = hostPort + "|";
        KeyValuePair<string, HostKeyEntry>? firstAdditional = null;
        foreach (var kvp in _additionalAlgorithmKeys)
        {
            if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                firstAdditional = kvp;
                break;
            }
        }

        if (firstAdditional is { } next && _additionalAlgorithmKeys.TryRemove(next.Key, out var promoted))
        {
            AdditionalKeyRemoved?.Invoke(next.Key);
            _trustedKeys[hostPort] = promoted;
            promotedPrimary = promoted;
            HostKeyEvent?.Invoke(hostPort, promoted.Fingerprint, true);
            return true;
        }

        return _trustedKeys.TryRemove(hostPort, out _);
    }

    /// <summary>
    /// Removes every additional algorithm entry stored under <paramref name="hostPortKey"/>,
    /// raising <see cref="AdditionalKeyRemoved"/> for each so persistence drops them too.
    /// </summary>
    internal void RemoveAdditionalAlgorithms(string hostPortKey)
    {
        var prefix = hostPortKey + "|";
        foreach (var key in _additionalAlgorithmKeys.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal)
                && _additionalAlgorithmKeys.TryRemove(key, out _))
            {
                AdditionalKeyRemoved?.Invoke(key);
            }
        }
    }

    /// <summary>Loads persisted <c>@cert-authority</c> and <c>@revoked</c> rules at startup without emitting <see cref="PolicyChanged"/>.</summary>
    public void LoadPoliciesFromConfig(
        IEnumerable<KnownHostsPolicyRuleDto>? certAuthorities,
        IEnumerable<KnownHostsPolicyRuleDto>? revokedKeys)
    {
        if (certAuthorities is not null)
        {
            foreach (var rule in certAuthorities)
            {
                if (!string.IsNullOrWhiteSpace(rule.HostPatterns)
                    && !string.IsNullOrWhiteSpace(rule.Fingerprint))
                {
                    var patterns = rule.HostPatterns.Trim();
                    var fp = rule.Fingerprint.Trim();
                    _certAuthorities[$"{patterns}|{fp}"] = (patterns, fp);
                }
            }
        }

        if (revokedKeys is not null)
        {
            foreach (var rule in revokedKeys)
            {
                if (!string.IsNullOrWhiteSpace(rule.HostPatterns)
                    && !string.IsNullOrWhiteSpace(rule.Fingerprint))
                {
                    var patterns = rule.HostPatterns.Trim();
                    var fp = rule.Fingerprint.Trim();
                    _revokedKeys[$"{patterns}|{fp}"] = (patterns, fp);
                }
            }
        }
    }

    /// <summary>Registers a trusted OpenSSH <c>@cert-authority</c> rule.</summary>
    public void AddCertAuthority(string hostPatterns, string caFingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPatterns);
        ArgumentException.ThrowIfNullOrWhiteSpace(caFingerprint);
        var patterns = hostPatterns.Trim();
        var fp = caFingerprint.Trim();
        var key = $"{patterns}|{fp}";
        if (_certAuthorities.TryAdd(key, (patterns, fp)))
        {
            PolicyChanged?.Invoke();
        }
    }

    /// <summary>Removes a trusted OpenSSH <c>@cert-authority</c> rule.</summary>
    public bool RemoveCertAuthority(string hostPatterns, string caFingerprint)
    {
        if (string.IsNullOrWhiteSpace(hostPatterns) || string.IsNullOrWhiteSpace(caFingerprint))
        {
            return false;
        }

        var key = $"{hostPatterns.Trim()}|{caFingerprint.Trim()}";
        if (_certAuthorities.TryRemove(key, out _))
        {
            PolicyChanged?.Invoke();
            return true;
        }

        return false;
    }

    /// <summary>Registers an OpenSSH <c>@revoked</c> host key or CA rule.</summary>
    public void AddRevokedKey(string hostPatterns, string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPatterns);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        var patterns = hostPatterns.Trim();
        var fp = fingerprint.Trim();
        var key = $"{patterns}|{fp}";
        if (_revokedKeys.TryAdd(key, (patterns, fp)))
        {
            PolicyChanged?.Invoke();
        }
    }

    /// <summary>Removes an OpenSSH <c>@revoked</c> host key or CA rule.</summary>
    public bool RemoveRevokedKey(string hostPatterns, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(hostPatterns) || string.IsNullOrWhiteSpace(fingerprint))
        {
            return false;
        }

        var key = $"{hostPatterns.Trim()}|{fingerprint.Trim()}";
        if (_revokedKeys.TryRemove(key, out _))
        {
            PolicyChanged?.Invoke();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Loads only the <c>@revoked</c> rules of an OpenSSH <c>known_hosts</c> document. A
    /// <c>@cert-authority</c> rule is never loaded here: it widens trust and is admitted only
    /// through <see cref="AddCertAuthority"/> after an explicit decision.
    /// </summary>
    /// <returns>The number of distinct <c>@cert-authority</c> rules that were ignored (not already trusted).</returns>
    public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent)
    {
        var policy = KnownHostsParser.ParsePolicyEntries(knownHostsContent);
        var changed = false;
        foreach (var revoked in policy.RevokedKeys)
        {
            var patterns = revoked.HostPatterns.Trim();
            var fp = revoked.Fingerprint.Trim();
            if (_revokedKeys.TryAdd($"{patterns}|{fp}", (patterns, fp)))
            {
                changed = true;
            }
        }

        if (changed && raiseEvent)
        {
            PolicyChanged?.Invoke();
        }

        // A CA the user already trusts is not "ignored": only count the ones this load left out.
        return policy.CertAuthorities.Count(ca =>
            !_certAuthorities.ContainsKey($"{ca.HostPatterns.Trim()}|{ca.CaFingerprint.Trim()}"));
    }

    /// <summary>Returns all active <c>@cert-authority</c> rules.</summary>
    public IReadOnlyList<(string HostPatterns, string Fingerprint)> GetCertAuthorities()
        => _certAuthorities.Values
            .OrderBy(static r => r.HostPatterns, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static r => r.Fingerprint, StringComparer.Ordinal)
            .ToList();

    /// <summary>Returns all active <c>@revoked</c> rules.</summary>
    public IReadOnlyList<(string HostPatterns, string Fingerprint)> GetRevokedKeys()
        => _revokedKeys.Values
            .OrderBy(static r => r.HostPatterns, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static r => r.Fingerprint, StringComparer.Ordinal)
            .ToList();

    /// <summary>Returns true if <paramref name="caFingerprint"/> is trusted as a CA for <paramref name="host"/>:<paramref name="port"/>.</summary>
    public bool IsTrustedCertAuthority(string host, int port, string caFingerprint)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(caFingerprint))
        {
            return false;
        }

        foreach (var (_, rule) in _certAuthorities)
        {
            if (ConstantTimeEquals(rule.Fingerprint, caFingerprint)
                && OpenSshHostPatternMatcher.Matches(rule.HostPatterns, host, port))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns true if <paramref name="fingerprint"/> is explicitly revoked for <paramref name="host"/>:<paramref name="port"/>.</summary>
    public bool IsRevoked(string host, int port, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(fingerprint))
        {
            return false;
        }

        // A revocation can only narrow what is trusted, so it wins under any spelling of the
        // host name: the rule and the connection are compared as written, under every spelling
        // a hashed token or pattern may have been written with, and in canonical form. The
        // evaluations are OR-ed on purpose: a negation pattern can never lift a revocation
        // another evaluation found.
        IReadOnlyList<string> spellings = HostKeyHostName.MatchSpellings(host);
        string canonicalHost = HostKeyHostName.Canonicalize(host);
        foreach (var (_, rule) in _revokedKeys)
        {
            if (!ConstantTimeEquals(rule.Fingerprint, fingerprint))
            {
                continue;
            }

            if (OpenSshHostPatternMatcher.Matches(rule.HostPatterns, host, port))
            {
                return true;
            }

            foreach (string spelling in spellings)
            {
                if (OpenSshHostPatternMatcher.Matches(rule.HostPatterns, spelling, port))
                {
                    return true;
                }
            }

            if (OpenSshHostPatternMatcher.Matches(
                    HostKeyHostName.CanonicalizePatternList(rule.HostPatterns),
                    canonicalHost,
                    port))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Port-free revocation check for a hashed known_hosts token, which hides both its host and its
    /// port: true when a revoked rule holding <paramref name="fingerprint"/> names a literal host
    /// whose hash is <paramref name="hashedHost"/> (hashed with the rule's port and with the default port 22), or names a wildcard
    /// host or port that could match it (refused conservatively). Used by the known_hosts import only; a
    /// connection always knows its host and port and keeps using <see cref="IsRevoked"/>.
    /// </summary>
    public bool IsRevokedForAnyPort(string hashedHost, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(hashedHost) || string.IsNullOrWhiteSpace(fingerprint))
        {
            return false;
        }

        foreach (var (_, rule) in _revokedKeys)
        {
            if (!ConstantTimeEquals(rule.Fingerprint, fingerprint))
            {
                continue;
            }

            foreach (string rawToken in rule.HostPatterns.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string token = rawToken.Trim();

                // A negated token only narrows what a rule matches; it can never make a rule match,
                // so it is not a reason to refuse.
                if (token.Length == 0 || token.StartsWith('!') || KnownHostsHash.IsHashedToken(token))
                {
                    continue;
                }

                if (TokenCouldMatchHashedHost(token, hashedHost))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TokenCouldMatchHashedHost(string token, string hashedHost)
    {
        string hostPart = token;
        int port = DefaultSshPort;
        if (token.StartsWith('['))
        {
            int close = token.LastIndexOf("]:", StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }

            hostPart = token[1..close];
            if (!int.TryParse(token[(close + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out port))
            {
                // A wildcard port part: a hashed token cannot be tried against every port, so the rule
                // could match this row on some port and the row is refused conservatively.
                return true;
            }
        }

        if (hostPart.AsSpan().IndexOfAny('*', '?') >= 0)
        {
            return true;
        }

        return KnownHostsHash.MatchesHost(hashedHost, hostPart, port)
            || (port != DefaultSshPort && KnownHostsHash.MatchesHost(hashedHost, hostPart, DefaultSshPort));
    }

    private static string MakeAlgorithmKey(string hostPortKey, string canonicalAlgorithm) =>
        $"{hostPortKey}|{canonicalAlgorithm}";

    /// <summary>
    /// Every plain primary entry whose host name is the same host as <paramref name="host"/> under
    /// canonical spelling (case, trailing dot, IPv6 spelling): the entry stored under exactly
    /// <c>host:port</c> first, then the others in ordinal key order. Hashed known_hosts entries
    /// are not plain and never appear here. Read-only: nothing is rewritten.
    /// </summary>
    internal List<(string HostPort, HostKeyEntry Entry)> FindPrimarySpellings(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);

        string exactKey = HostKeyFormats.MakeKey(host, port);
        string canonicalKey = HostKeyHostName.CanonicalKey(host, port);
        var found = new List<(string HostPort, HostKeyEntry Entry)>();
        foreach (KeyValuePair<string, HostKeyEntry> stored in _trustedKeys)
        {
            if (IsPlainSpelling(stored.Key, canonicalKey))
            {
                found.Add((stored.Key, stored.Value));
            }
        }

        found.Sort((x, y) => CompareSpellingOrder(x.HostPort, y.HostPort, exactKey));
        return found;
    }

    /// <summary>
    /// Every additional algorithm entry stored under a plain spelling of <paramref name="host"/>,
    /// orphans (no primary left under that spelling) included, with its composite
    /// <c>host:port|algorithm</c> key. The exact <c>host:port</c> spelling first, then ordinal key order.
    /// </summary>
    internal List<(string CompositeKey, string HostPort, HostKeyEntry Entry)> FindAdditionalSpellings(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);

        string exactKey = HostKeyFormats.MakeKey(host, port);
        string canonicalKey = HostKeyHostName.CanonicalKey(host, port);
        var found = new List<(string CompositeKey, string HostPort, HostKeyEntry Entry)>();
        foreach (KeyValuePair<string, HostKeyEntry> stored in _additionalAlgorithmKeys)
        {
            int separator = stored.Key.LastIndexOf('|');
            if (separator <= 0)
            {
                continue;
            }

            string hostPort = stored.Key[..separator];
            if (IsPlainSpelling(hostPort, canonicalKey))
            {
                found.Add((stored.Key, hostPort, stored.Value));
            }
        }

        found.Sort((x, y) =>
        {
            int byHost = CompareSpellingOrder(x.HostPort, y.HostPort, exactKey);
            return byHost != 0 ? byHost : string.CompareOrdinal(x.CompositeKey, y.CompositeKey);
        });
        return found;
    }

    /// <summary>The additional entry stored under exactly <paramref name="compositeKey"/> (<c>host:port|algorithm</c>).</summary>
    internal HostKeyEntry? TryGetAdditionalByKey(string compositeKey)
        => _additionalAlgorithmKeys.TryGetValue(compositeKey, out var entry) ? entry : null;

    /// <summary>
    /// Replaces the additional entry stored under exactly <paramref name="compositeKey"/> only
    /// while it still holds <paramref name="expected"/>, so a pin wiped meanwhile is never brought back.
    /// </summary>
    internal bool TryRefreshAdditionalEntryByKey(string compositeKey, HostKeyEntry expected, HostKeyEntry updated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compositeKey);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(updated);

        if (!_additionalAlgorithmKeys.TryUpdate(compositeKey, updated, expected))
        {
            return false;
        }

        AdditionalKeyTrusted?.Invoke(compositeKey, updated);
        return true;
    }

    /// <summary>Enumerates the additional entries without copying them.</summary>
    internal IEnumerable<KeyValuePair<string, HostKeyEntry>> EnumerateAdditionalEntries() => _additionalAlgorithmKeys;

    private static bool IsPlainSpelling(string storedHostPort, string canonicalKey)
        => string.Equals(
                HostKeyHostName.CanonicalKeyOfStored(storedHostPort),
                canonicalKey,
                StringComparison.Ordinal)
            && (!HostKeyFormats.TryParseKey(storedHostPort, out string storedHost, out _)
                || !KnownHostsHash.IsHashedToken(storedHost));

    private static int CompareSpellingOrder(string x, string y, string exactKey)
    {
        bool xExact = string.Equals(x, exactKey, StringComparison.Ordinal);
        bool yExact = string.Equals(y, exactKey, StringComparison.Ordinal);
        if (xExact != yExact)
        {
            return xExact ? -1 : 1;
        }

        return string.CompareOrdinal(x, y);
    }

    /// <summary>
    /// Remove a trusted entry by its stored key, which for a hashed known_hosts
    /// entry is the <c>|1|salt|hash:port</c> form that cannot be rebuilt from a
    /// plain host name.
    /// </summary>
    internal bool RemoveKey(string hostPortKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPortKey);
        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(hostPortKey), out _);
        bool removed = _trustedKeys.TryRemove(hostPortKey, out _);
        if (removed)
        {
            KeyRemoved?.Invoke(hostPortKey);
        }

        return removed;
    }

    /// <summary>
    /// Get all trusted entries for persistence to config.
    /// </summary>
    public IReadOnlyDictionary<string, string> GetAllTrusted()
        => _trustedKeys.ToDictionary(
            static kvp => kvp.Key,
            static kvp => kvp.Value.Fingerprint,
            StringComparer.Ordinal);

    /// <summary>
    /// Enumerates the trusted entries without copying them. The dictionary's own
    /// enumeration is safe under concurrent mutation; a lookup that scans the
    /// hashed entries runs once per known_hosts line during a sync and must not
    /// pay a full copy each time.
    /// </summary>
    internal IEnumerable<KeyValuePair<string, HostKeyEntry>> EnumerateEntries() => _trustedKeys;

    /// <summary>
    /// Get all trusted metadata entries.
    /// </summary>
    public IReadOnlyDictionary<string, HostKeyEntry> GetAllEntries()
        => _trustedKeys.ToDictionary(
            static kvp => kvp.Key,
            static kvp => kvp.Value,
            StringComparer.Ordinal);

    /// <summary>The primary entry stored under exactly <paramref name="hostPortKey"/> (a hashed entry's own key included).</summary>
    internal HostKeyEntry? TryGetEntryByKey(string hostPortKey)
        => _trustedKeys.TryGetValue(hostPortKey, out var entry) ? entry : null;

    /// <summary>
    /// Replaces the primary entry under <paramref name="hostPortKey"/> only while it still holds
    /// <paramref name="expected"/>. A concurrent removal or accept of another key wins: nothing
    /// is written and nothing is resurrected.
    /// </summary>
    internal bool TryRefreshEntry(string hostPortKey, HostKeyEntry expected, HostKeyEntry updated, bool raiseEvent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPortKey);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(updated);

        var normalized = NormalizeEntry(updated);
        if (!_trustedKeys.TryUpdate(hostPortKey, normalized, expected))
        {
            return false;
        }

        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(hostPortKey), out _);
        if (raiseEvent)
        {
            HostKeyEvent?.Invoke(hostPortKey, normalized.Fingerprint, true);
        }

        return true;
    }

    /// <summary>
    /// Confirms that the primary entry under <paramref name="hostPortKey"/> still equals
    /// <paramref name="expected"/> and drops the session trust of its host, as a refresh does,
    /// but writes nothing and raises no event: a LastSeen move that is not yet due to be persisted.
    /// </summary>
    internal bool TryTouchEntry(string hostPortKey, HostKeyEntry expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPortKey);
        ArgumentNullException.ThrowIfNull(expected);

        if (!_trustedKeys.TryGetValue(hostPortKey, out var current) || current != expected)
        {
            return false;
        }

        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(hostPortKey), out _);
        return true;
    }

    /// <summary>
    /// Replaces the additional entry of <c>(host, port, algorithm)</c> only while it still holds
    /// <paramref name="expected"/>, so a pin wiped meanwhile is never brought back.
    /// </summary>
    internal bool TryRefreshAdditionalEntry(
        string host,
        int port,
        string algorithm,
        HostKeyEntry expected,
        HostKeyEntry updated)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(updated);

        var canonicalAlgorithm = KnownHostsParser.CanonicalizeKeyType(algorithm);
        var compositeKey = MakeAlgorithmKey(HostKeyFormats.MakeKey(host, port), canonicalAlgorithm);
        if (!_additionalAlgorithmKeys.TryUpdate(compositeKey, updated, expected))
        {
            return false;
        }

        AdditionalKeyTrusted?.Invoke(compositeKey, updated);
        return true;
    }

    /// <summary>
    /// Adds a primary entry under <c>host:port</c> only while nothing is stored under exactly that
    /// key, so a concurrent writer is never overwritten. The event is raised only after a write.
    /// </summary>
    internal bool TryAddEntry(string host, int port, HostKeyEntry entry, bool raiseEvent)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);

        var normalized = NormalizeEntry(entry);
        var key = HostKeyFormats.MakeKey(host, port);
        if (!_trustedKeys.TryAdd(key, normalized))
        {
            return false;
        }

        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(key), out _);
        if (raiseEvent)
        {
            HostKeyEvent?.Invoke(key, normalized.Fingerprint, true);
        }

        return true;
    }

    internal void SetEntry(string host, int port, HostKeyEntry entry, bool raiseEvent)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);

        var normalized = NormalizeEntry(entry);
        var key = HostKeyFormats.MakeKey(host, port);
        SetEntry(key, normalized, raiseEvent);
    }

    internal void SetEntry(string hostPort, HostKeyEntry entry, bool raiseEvent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPort);
        ArgumentNullException.ThrowIfNull(entry);

        var normalized = NormalizeEntry(entry);
        var key = hostPort;
        _trustedKeys[key] = normalized;
        _sessionTrustedKeys.TryRemove(HostKeyHostName.CanonicalKeyOfStored(key), out _);
        if (raiseEvent)
        {
            HostKeyEvent?.Invoke(key, normalized.Fingerprint, true);
        }
    }

    /// <summary>
    /// Compute a SHA256 fingerprint from raw host key bytes.
    /// Format: "SHA256:&lt;base64-no-padding&gt;" (matches OpenSSH convention).
    /// </summary>
    internal static string ComputeFingerprint(byte[] hostKey)
    {
        return HostKeyFormats.ComputeSha256Fingerprint(hostKey);
    }

    private static HostKeyEntry CreateLegacyEntry(string fingerprint)
    {
        return new HostKeyEntry(
            fingerprint,
            DateTimeOffset.MinValue,
            DateTimeOffset.MinValue,
            UnknownAlgorithm,
            HostKeySource.Unknown);
    }

    private static HostKeyEntry NormalizeEntry(HostKeyEntry entry)
    {
        return entry with
        {
            Algorithm = string.IsNullOrWhiteSpace(entry.Algorithm) ? UnknownAlgorithm : entry.Algorithm
        };
    }
}
