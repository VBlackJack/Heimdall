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

using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.Ssh;

public sealed class HostKeyTrustService(HostKeyStore store) : IHostKeyTrustService
{
    private readonly HostKeyStore _store = store;

    public event Action<string, HostKeyEntry>? EntryTrusted;

    public event Action<string>? EntryRemoved;

    public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced;

    public event Action<string, HostKeyEntry>? AdditionalEntryTrusted
    {
        add => _store.AdditionalKeyTrusted += value;
        remove => _store.AdditionalKeyTrusted -= value;
    }

    public event Action<string>? AdditionalEntryRemoved
    {
        add => _store.AdditionalKeyRemoved += value;
        remove => _store.AdditionalKeyRemoved -= value;
    }

    public event Action? PolicyChanged
    {
        add => _store.PolicyChanged += value;
        remove => _store.PolicyChanged -= value;
    }

    public HostKeyEntry? GetEntry(string host, int port)
    {
        var matches = FindStoredEntries(host, port);
        return matches.Count > 0 ? matches[0].Entry : null;
    }

    public HostKeyEntry? GetEntry(string host, int port, string algorithm)
    {
        if (string.IsNullOrWhiteSpace(algorithm))
        {
            return GetEntry(host, port);
        }

        var canonical = KnownHostsParser.CanonicalizeKeyType(algorithm);

        // A host listed in a hashed known_hosts under several key types has one primary per
        // line: prefer the line of the requested algorithm over the first one found.
        var matches = DecidingCandidates(FindStoredEntries(host, port), host, port);
        HostKeyEntry? primary = null;
        foreach (var candidate in matches)
        {
            if (string.Equals(
                    KnownHostsParser.CanonicalizeKeyType(candidate.Entry.Algorithm),
                    canonical,
                    StringComparison.Ordinal))
            {
                primary = candidate.Entry;
                break;
            }
        }

        primary ??= matches.Count > 0 ? matches[0].Entry : null;
        if (primary is not null)
        {
            var primaryCanonical = KnownHostsParser.CanonicalizeKeyType(primary.Algorithm);
            if (string.Equals(primaryCanonical, canonical, StringComparison.Ordinal)
                || string.Equals(primaryCanonical, "unknown", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(primaryCanonical))
            {
                return primary;
            }
        }

        return _store.GetAdditionalEntry(host, port, canonical);
    }

    public HostKeyEntry? GetEffectiveEntry(string host, int port)
        => _store.GetSessionEntry(host, port) ?? GetEntry(host, port);

    /// <summary>
    /// Every stored entry that applies to <paramref name="host"/>:<paramref name="port"/>: the
    /// plain entry first (when there is one), then each hashed known_hosts entry whose token
    /// matches, in ordinal key order so the result never depends on the dictionary's
    /// enumeration order. Each hashed line has its own salt, so a host listed under several
    /// key types is several entries.
    /// </summary>
    private List<(string HostPort, HostKeyEntry Entry)> FindStoredEntries(string host, int port)
    {
        var matches = new List<(string HostPort, HostKeyEntry Entry)>();
        var direct = _store.GetEntry(host, port);
        if (direct is not null)
        {
            matches.Add((HostKeyFormats.MakeKey(host, port), direct));
        }

        // A hashed known_hosts token can only ever match the very same token, which the
        // direct lookup above already tried: its plain host is unknown, so hashing it under
        // every stored salt compares two unrelated digests. A startup sync of a hashed
        // known_hosts against a store of hashed entries used to run that comparison for
        // every line, one HMAC per stored entry, for nothing.
        if (KnownHostsHash.IsHashedToken(host))
        {
            return matches;
        }

        string hashedHostCandidate = port == 22 ? host : $"[{host}]:{port}";
        var hashed = new List<(string HostPort, HostKeyEntry Entry)>();
        foreach (KeyValuePair<string, HostKeyEntry> stored in _store.EnumerateEntries())
        {
            if (!HostKeyFormats.TryParseKey(stored.Key, out var storedHost, out _)
                || !KnownHostsHash.IsHashedToken(storedHost))
            {
                continue;
            }

            if (KnownHostsHash.TryMatches(storedHost, hashedHostCandidate))
            {
                hashed.Add((stored.Key, stored.Value));
            }
        }

        hashed.Sort(static (x, y) => string.CompareOrdinal(x.HostPort, y.HostPort));
        matches.AddRange(hashed);
        return matches;
    }

    /// <summary>
    /// The entries that may decide trust for <paramref name="host"/>:<paramref name="port"/>: the
    /// plain entry alone when there is one (it has always won over hashed twins), otherwise every
    /// hashed match in ordinal key order.
    /// </summary>
    private static List<(string HostPort, HostKeyEntry Entry)> DecidingCandidates(
        List<(string HostPort, HostKeyEntry Entry)> matches,
        string host,
        int port)
    {
        return matches.Count > 0
            && string.Equals(matches[0].HostPort, HostKeyFormats.MakeKey(host, port), StringComparison.Ordinal)
                ? matches.GetRange(0, 1)
                : matches;
    }

    public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries()
    {
        return _store.GetAllEntries()
            .Select(static kvp => (kvp.Key, kvp.Value))
            .ToList();
    }

    public IReadOnlyList<(string HostPort, HostKeyEntry Entry, bool IsAdditional)> GetAllAlgorithmEntries()
        => _store.GetAllAlgorithmEntries();

    public HostKeyVerifyResult Verify(
        string host,
        int port,
        string presentedFingerprint,
        string algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(presentedFingerprint);

        if (_store.IsRevoked(host, port, presentedFingerprint))
        {
            return new HostKeyVerifyResult(
                Trusted: false,
                FirstUse: false,
                presentedFingerprint,
                StoredFingerprint: null);
        }

        var sessionEntry = _store.GetSessionEntry(host, port);
        if (sessionEntry is not null
            && HostKeyStore.ConstantTimeEquals(sessionEntry.Fingerprint, presentedFingerprint))
        {
            return new HostKeyVerifyResult(
                Trusted: true,
                FirstUse: false,
                presentedFingerprint,
                sessionEntry.Fingerprint);
        }

        return DecideAgainstStore(host, port, presentedFingerprint, algorithm, sessionEntry, canRetry: true);
    }

    private HostKeyVerifyResult DecideAgainstStore(
        string host,
        int port,
        string presentedFingerprint,
        string algorithm,
        HostKeyEntry? sessionEntry,
        bool canRetry)
    {
        var allMatches = FindStoredEntries(host, port);
        if (allMatches.Count == 0)
        {
            // No primary left, but additional entries of the plain host can outlive it (a hashed
            // primary removed under them): they still decide trust and are never a first use.
            var plainOrphans = _store.GetEntries(host, port);
            var orphans = new List<HostKeyEntry>(plainOrphans);
            foreach (var (_, hashedOrphan) in HashedAdditionalEntries(host, port))
            {
                orphans.Add(hashedOrphan);
            }

            if (orphans.Count > 0)
            {
                var canonical = KnownHostsParser.CanonicalizeKeyType(algorithm);
                HostKeyEntry? sameType = orphans.FirstOrDefault(entry => string.Equals(
                    KnownHostsParser.CanonicalizeKeyType(entry.Algorithm),
                    canonical,
                    StringComparison.Ordinal));
                if (sameType is not null
                    && plainOrphans.Contains(sameType)
                    && HostKeyStore.ConstantTimeEquals(sameType.Fingerprint, presentedFingerprint)
                    && RefreshAdditionalOrConfirm(host, port, algorithm, sameType, presentedFingerprint))
                {
                    return new HostKeyVerifyResult(
                        Trusted: true,
                        FirstUse: false,
                        presentedFingerprint,
                        sameType.Fingerprint);
                }

                return new HostKeyVerifyResult(
                    Trusted: false,
                    FirstUse: false,
                    presentedFingerprint,
                    (sameType ?? orphans[0]).Fingerprint)
                {
                    KnownAlgorithms = ClassifyCore(host, port, presentedFingerprint, algorithm)
                };
            }

            if (sessionEntry is not null)
            {
                return new HostKeyVerifyResult(
                    Trusted: false,
                    FirstUse: false,
                    presentedFingerprint,
                    sessionEntry.Fingerprint);
            }

            return new HostKeyVerifyResult(
                Trusted: true,
                FirstUse: true,
                presentedFingerprint,
                StoredFingerprint: null);
        }

        // A plain entry alone decides trust: hashed twins are consulted only for a host that
        // has no plain entry (the direct lookup has always won over them).
        var matches = DecidingCandidates(allMatches, host, port);

        // Compare against every match (no early exit) so the time taken does not tell
        // which stored entry the presented key equals.
        int matchedIndex = -1;
        for (int i = 0; i < matches.Count; i++)
        {
            if (HostKeyStore.ConstantTimeEquals(matches[i].Entry.Fingerprint, presentedFingerprint)
                && matchedIndex < 0)
            {
                matchedIndex = i;
            }
        }

        if (matchedIndex < 0)
        {
            var additional = _store.GetAdditionalEntry(host, port, algorithm);
            if (additional is not null
                && HostKeyStore.ConstantTimeEquals(additional.Fingerprint, presentedFingerprint)
                && RefreshAdditionalOrConfirm(host, port, algorithm, additional, presentedFingerprint))
            {
                return new HostKeyVerifyResult(
                    Trusted: true,
                    FirstUse: false,
                    presentedFingerprint,
                    additional.Fingerprint);
            }

            return new HostKeyVerifyResult(
                Trusted: false,
                FirstUse: false,
                presentedFingerprint,
                SelectStoredForReport(matches, algorithm).Fingerprint)
            {
                KnownAlgorithms = ClassifyCore(host, port, presentedFingerprint, algorithm)
            };
        }

        var (hostPort, existing) = matches[matchedIndex];
        var refreshed = existing with
        {
            LastSeen = DateTimeOffset.UtcNow,
            Algorithm = NormalizeAlgorithm(algorithm, existing.Algorithm)
        };

        // Compare-and-set: a concurrent accept of a different key (or a removal) must not be
        // overwritten by this LastSeen refresh. When the swap loses, the entry is read again and
        // the presented key is trusted only if it is still the stored one.
        if (!_store.TryRefreshEntry(hostPort, existing, refreshed, raiseEvent: true))
        {
            var current = _store.TryGetEntryByKey(hostPort);
            if (current is null
                || !HostKeyStore.ConstantTimeEquals(current.Fingerprint, presentedFingerprint))
            {
                if (canRetry)
                {
                    // The store changed under us: decide again, read-only, against what it holds now.
                    return DecideAgainstStore(host, port, presentedFingerprint, algorithm, sessionEntry, canRetry: false);
                }

                return new HostKeyVerifyResult(
                    Trusted: false,
                    FirstUse: false,
                    presentedFingerprint,
                    current?.Fingerprint);
            }
        }

        return new HostKeyVerifyResult(
            Trusted: true,
            FirstUse: false,
            presentedFingerprint,
            existing.Fingerprint);
    }

    public IReadOnlyList<string>? ClassifyNewAlgorithm(
        string host,
        int port,
        string presentedFingerprint,
        string algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(presentedFingerprint);
        return ClassifyCore(host, port, presentedFingerprint, algorithm);
    }

    public bool TrustNewAlgorithm(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        HostKeySource source,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        // Re-classify under the current store state: the type may have been added (or the host
        // changed) between the verdict and the user's click. Never goes through Trust()/Store():
        // that would replace the primary entry and forget the other key types of the host.
        if (ClassifyCore(host, port, fingerprint, algorithm) is null)
        {
            return false;
        }

        _store.TrustAdditionalAlgorithm(
            host,
            port,
            fingerprint,
            NormalizeAlgorithm(algorithm),
            source,
            publicKeyBase64);
        return true;
    }

    /// <summary>
    /// "Known host, new key type": null unless the host has stored entries, the presented key is
    /// not revoked, the presented type and every stored type are recognized, and no stored entry
    /// (deciding primary or additional) has the presented type. Types are compared canonicalized
    /// (the RSA SHA-2 signature names are an <c>ssh-rsa</c> key). Pure: writes nothing.
    /// </summary>
    private IReadOnlyList<string>? ClassifyCore(
        string host,
        int port,
        string presentedFingerprint,
        string algorithm)
    {
        if (_store.IsRevoked(host, port, presentedFingerprint)
            || !KnownHostsParser.IsSupportedKeyType(algorithm))
        {
            return null;
        }

        // Every match counts, plain and hashed: a hashed twin of another key type is a key the
        // host is known by even while a plain entry decides trust.
        var matches = FindStoredEntries(host, port);
        var hashedAdditional = HashedAdditionalEntries(host, port);
        if (matches.Count == 0 && _store.GetEntries(host, port).Count == 0 && hashedAdditional.Count == 0)
        {
            return null;
        }

        var presented = KnownHostsParser.CanonicalizeKeyType(algorithm);

        // A key already trusted for this session under the presented type makes another key of
        // that type a changed key, not a new type.
        var sessionEntry = _store.GetSessionEntry(host, port);
        if (sessionEntry is not null
            && (!KnownHostsParser.IsSupportedKeyType(sessionEntry.Algorithm)
                || string.Equals(
                    KnownHostsParser.CanonicalizeKeyType(sessionEntry.Algorithm),
                    presented,
                    StringComparison.Ordinal)))
        {
            return null;
        }

        var known = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var match in matches)
        {
            if (!AddKnownType(known, match.Entry.Algorithm))
            {
                return null;
            }

            // The additional entries of this match's own key (the plain key, or a hashed token).
            if (HostKeyFormats.TryParseKey(match.HostPort, out string matchHost, out int matchPort))
            {
                foreach (var additional in _store.GetEntries(matchHost, matchPort))
                {
                    if (!AddKnownType(known, additional.Algorithm))
                    {
                        return null;
                    }
                }
            }
        }

        foreach (var additional in _store.GetEntries(host, port))
        {
            if (!AddKnownType(known, additional.Algorithm))
            {
                return null;
            }
        }

        foreach (var (_, additional) in hashedAdditional)
        {
            if (!AddKnownType(known, additional.Algorithm))
            {
                return null;
            }
        }

        return known.Contains(presented) ? null : known.ToList();
    }

    /// <summary>
    /// Additional entries stored under a hashed <c>known_hosts</c> token that matches
    /// <paramref name="host"/>, whether or not the token's primary entry still exists (removing
    /// the primary alone leaves them behind). Each is reported with its token key
    /// (<c>token:port</c>).
    /// </summary>
    private List<(string HostPort, HostKeyEntry Entry)> HashedAdditionalEntries(string host, int port)
    {
        var found = new List<(string HostPort, HostKeyEntry Entry)>();
        if (KnownHostsHash.IsHashedToken(host))
        {
            return found;
        }

        string hashedHostCandidate = port == 22 ? host : $"[{host}]:{port}";
        foreach (KeyValuePair<string, HostKeyEntry> stored in _store.GetAllAdditionalEntries())
        {
            int separator = stored.Key.LastIndexOf('|');
            if (separator <= 0
                || !HostKeyFormats.TryParseKey(stored.Key[..separator], out string storedHost, out _)
                || !KnownHostsHash.IsHashedToken(storedHost)
                || !KnownHostsHash.TryMatches(storedHost, hashedHostCandidate))
            {
                continue;
            }

            found.Add((stored.Key[..separator], stored.Value));
        }

        return found;
    }

    private static bool AddKnownType(SortedSet<string> known, string? storedAlgorithm)
    {
        if (!KnownHostsParser.IsSupportedKeyType(storedAlgorithm))
        {
            return false;
        }

        known.Add(KnownHostsParser.CanonicalizeKeyType(storedAlgorithm));
        return true;
    }

    private bool RefreshAdditionalOrConfirm(
        string host,
        int port,
        string algorithm,
        HostKeyEntry additional,
        string presentedFingerprint)
    {
        var now = DateTimeOffset.UtcNow;
        var refreshed = new HostKeyEntry(
            additional.Fingerprint,
            now,
            now,
            NormalizeAlgorithm(algorithm, additional.Algorithm),
            additional.Source)
        { PublicKeyBase64 = additional.PublicKeyBase64 };

        if (_store.TryRefreshAdditionalEntry(host, port, algorithm, additional, refreshed))
        {
            return true;
        }

        // Lost the swap: the pin was refreshed, replaced or wiped meanwhile. Trust only what
        // is still stored, and never write anything back.
        var current = _store.GetAdditionalEntry(host, port, algorithm);
        return current is not null
            && HostKeyStore.ConstantTimeEquals(current.Fingerprint, presentedFingerprint);
    }

    private static HostKeyEntry SelectStoredForReport(
        List<(string HostPort, HostKeyEntry Entry)> matches,
        string algorithm)
    {
        if (!string.IsNullOrWhiteSpace(algorithm))
        {
            var canonical = KnownHostsParser.CanonicalizeKeyType(algorithm);
            foreach (var candidate in matches)
            {
                if (string.Equals(
                        KnownHostsParser.CanonicalizeKeyType(candidate.Entry.Algorithm),
                        canonical,
                        StringComparison.Ordinal))
                {
                    return candidate.Entry;
                }
            }
        }

        return matches[0].Entry;
    }

    public void TrustForSession(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        _store.TrustForSession(
            host,
            port,
            fingerprint,
            NormalizeAlgorithm(algorithm),
            publicKeyBase64);
    }

    public void Trust(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        HostKeySource source,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        var now = DateTimeOffset.UtcNow;
        Store(
            host,
            port,
            fingerprint,
            algorithm,
            publicKeyBase64,
            existing => new HostKeyEntry(
                fingerprint,
                existing?.FirstSeen > DateTimeOffset.MinValue ? existing.FirstSeen : now,
                now,
                NormalizeAlgorithm(algorithm, existing?.Algorithm),
                source));
    }

    public void Import(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        DateTimeOffset importedAt,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        Store(
            host,
            port,
            fingerprint,
            algorithm,
            publicKeyBase64,
            existing => new HostKeyEntry(
                fingerprint,
                importedAt,
                importedAt,
                NormalizeAlgorithm(algorithm, existing?.Algorithm),
                HostKeySource.ImportedKnownHosts));
    }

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

        _store.TrustAdditionalAlgorithm(
            host,
            port,
            fingerprint,
            NormalizeAlgorithm(algorithm),
            source,
            publicKeyBase64);
    }

    public IReadOnlyDictionary<string, HostKeyEntry> GetAllAdditionalEntries()
        => _store.GetAllAdditionalEntries();

    /// <summary>
    /// Writes a durable entry under the plain <c>host:port</c> key and reconciles it
    /// with whatever the store already held for that host, hashed entries included.
    /// The previous public key blob is carried over only while the fingerprint is
    /// unchanged: a replaced key gets the caller's blob or none, never the blob of
    /// the key the user just decided against, which the known_hosts export would
    /// otherwise write back out under the new fingerprint.
    /// When the fingerprint changed, every additional-algorithm pin of the host and port is
    /// forgotten first (as <c>ssh-keygen -R</c> forgets the host), and so is every hashed
    /// twin: a pin of another key type must not keep vouching for the key the user just
    /// replaced.
    /// </summary>
    private void Store(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        string? publicKeyBase64,
        Func<HostKeyEntry?, HostKeyEntry> build)
    {
        var hostPort = HostKeyFormats.MakeKey(host, port);
        var matches = FindStoredEntries(host, port);

        // Which match plays "existing": the one already carrying the new fingerprint, else the
        // one of the same key type, else the first (plain, then hashed in ordinal key order).
        // A plain entry is the only candidate when there is one: a stale hashed twin holding
        // the new fingerprint must not make a changed accept look unchanged.
        int candidateCount = DecidingCandidates(matches, host, port).Count;
        int existingIndex = -1;
        for (int i = 0; i < candidateCount; i++)
        {
            if (HostKeyStore.ConstantTimeEquals(matches[i].Entry.Fingerprint, fingerprint)
                && existingIndex < 0)
            {
                existingIndex = i;
            }
        }

        bool fingerprintChanged = matches.Count > 0 && existingIndex < 0;
        if (fingerprintChanged)
        {
            var canonical = KnownHostsParser.CanonicalizeKeyType(algorithm);
            existingIndex = 0;
            for (int i = 0; i < candidateCount; i++)
            {
                if (string.Equals(
                        KnownHostsParser.CanonicalizeKeyType(matches[i].Entry.Algorithm),
                        canonical,
                        StringComparison.Ordinal))
                {
                    existingIndex = i;
                    break;
                }
            }
        }

        HostKeyEntry? existing = existingIndex >= 0 ? matches[existingIndex].Entry : null;
        string existingHostPort = existingIndex >= 0 ? matches[existingIndex].HostPort : hostPort;

        var entry = build(existing) with
        {
            PublicKeyBase64 = fingerprintChanged
                ? publicKeyBase64
                : publicKeyBase64 ?? existing?.PublicKeyBase64
        };

        if (matches.Count == 0)
        {
            // No primary left, but additional pins can outlive it (a primary removed under them,
            // plain or under a hashed token). Replacing the host's key forgets them too, as
            // ssh-keygen -R does: a server still holding the old key must be asked again.
            _store.RemoveAdditionalAlgorithms(hostPort);
            foreach (var (orphanKey, _) in HashedAdditionalEntries(host, port))
            {
                _store.RemoveAdditionalAlgorithms(orphanKey);
            }
        }

        if (fingerprintChanged)
        {
            // Before the new pin is written: a window between the two steps must fail closed.
            _store.RemoveAdditionalAlgorithms(hostPort);
            foreach (var match in matches)
            {
                if (!string.Equals(match.HostPort, hostPort, StringComparison.Ordinal))
                {
                    _store.RemoveAdditionalAlgorithms(match.HostPort);
                }
            }
        }

        _store.SetEntry(host, port, entry, raiseEvent: true);

        if (fingerprintChanged)
        {
            foreach (var match in matches)
            {
                if (!string.Equals(match.HostPort, hostPort, StringComparison.Ordinal)
                    && _store.RemoveKey(match.HostPort))
                {
                    EntryRemoved?.Invoke(match.HostPort);
                }
            }
        }
        else if (existing is not null
            && !string.Equals(existingHostPort, hostPort, StringComparison.Ordinal)
            && _store.RemoveKey(existingHostPort))
        {
            // The plain entry now carries the trust; leaving the hashed one behind
            // would resurrect the old fingerprint as soon as the plain row is removed.
            EntryRemoved?.Invoke(existingHostPort);
        }

        if (fingerprintChanged)
        {
            EntryReplaced?.Invoke(hostPort, existing!, entry);
        }
        else
        {
            EntryTrusted?.Invoke(hostPort, entry);
        }
    }

    public bool Remove(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);

        var hostPort = HostKeyFormats.MakeKey(host, port);
        if (!_store.Remove(host, port))
        {
            return false;
        }

        EntryRemoved?.Invoke(hostPort);
        return true;
    }

    public bool RemoveAlgorithm(string host, int port, string algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);

        var hostPort = HostKeyFormats.MakeKey(host, port);
        if (!string.IsNullOrWhiteSpace(algorithm)
            && _store.RemoveAdditionalAlgorithm(host, port, algorithm))
        {
            // Keep the persisted primary host key intact; notify observers to refresh multi-algorithm rows.
            if (_store.GetEntry(host, port) is { } remainingPrimary)
            {
                EntryReplaced?.Invoke(hostPort, remainingPrimary, remainingPrimary);
            }
            else
            {
                EntryRemoved?.Invoke(hostPort);
            }

            return true;
        }

        var existing = _store.GetEntry(host, port);
        if (existing is null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(algorithm))
        {
            var requestedCanonical = KnownHostsParser.CanonicalizeKeyType(algorithm);
            var existingCanonical = KnownHostsParser.CanonicalizeKeyType(existing.Algorithm);
            if (!string.Equals(requestedCanonical, existingCanonical, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (!_store.RemovePrimaryOrPromote(host, port, out var promoted))
        {
            return false;
        }

        if (promoted is not null)
        {
            EntryReplaced?.Invoke(hostPort, existing, promoted);
        }
        else
        {
            EntryRemoved?.Invoke(hostPort);
        }

        return true;
    }

    public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent)
        => _store.LoadRevokedFromKnownHosts(knownHostsContent, raiseEvent);

    public IReadOnlyList<(string HostPatterns, string Fingerprint)> GetCertAuthorities()
        => _store.GetCertAuthorities();

    public IReadOnlyList<(string HostPatterns, string Fingerprint)> GetRevokedKeys()
        => _store.GetRevokedKeys();

    public bool IsRevoked(string host, int port, string fingerprint)
        => _store.IsRevoked(host, port, fingerprint);

    public void AddCertAuthority(string hostPatterns, string caFingerprint)
        => _store.AddCertAuthority(hostPatterns, caFingerprint);

    public bool RemoveCertAuthority(string hostPatterns, string caFingerprint)
        => _store.RemoveCertAuthority(hostPatterns, caFingerprint);

    public void AddRevokedKey(string hostPatterns, string fingerprint)
        => _store.AddRevokedKey(hostPatterns, fingerprint);

    public bool RemoveRevokedKey(string hostPatterns, string fingerprint)
        => _store.RemoveRevokedKey(hostPatterns, fingerprint);

    private static string NormalizeAlgorithm(string? candidate, string? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(candidate) && !string.Equals(candidate, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            // Algorithms outside the OpenSSH allow-list are kept (back-compat with
            // legacy entries) but logged so an operator can spot tampering or drift.
            if (!KnownHostsParser.IsSupportedKeyType(candidate))
            {
                FileLogger.Warn(
                    $"HostKeyTrustService: unrecognized host key algorithm '{candidate}' accepted; "
                    + "verify the source of this entry.");
            }

            return KnownHostsParser.CanonicalizeKeyType(candidate);
        }

        return string.IsNullOrWhiteSpace(fallback) ? "unknown" : fallback;
    }
}
