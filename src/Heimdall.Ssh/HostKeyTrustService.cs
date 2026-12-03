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

        foreach (var additional in _store.FindAdditionalSpellings(host, port))
        {
            if (string.Equals(AlgorithmOfCompositeKey(additional.CompositeKey), canonical, StringComparison.Ordinal))
            {
                return additional.Entry;
            }
        }

        return null;
    }

    public HostKeyEntry? GetEffectiveEntry(string host, int port)
        => _store.GetSessionEntry(host, port) ?? GetEntry(host, port);

    public string? FindSpellingConflict(
        string host,
        int port,
        string? presentedFingerprint,
        string? algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);

        // Verify trusts a key the user trusted for this session before it reads the store.
        if (presentedFingerprint is not null
            && _store.GetSessionEntry(host, port) is { } session
            && HostKeyStore.ConstantTimeEquals(session.Fingerprint, presentedFingerprint))
        {
            return null;
        }

        return FindConflictFingerprint(host, port, presentedFingerprint);
    }

    /// <summary>
    /// Every stored entry that applies to <paramref name="host"/>:<paramref name="port"/>: the
    /// plain entry stored under exactly that spelling first (when there is one), then the plain
    /// entries of the other spellings of the host name (case, trailing dot, IPv6 spelling) in
    /// ordinal key order, then each hashed known_hosts entry whose token matches under any
    /// spelling, in ordinal key order so the result never depends on the dictionary's
    /// enumeration order. Each hashed line has its own salt, so a host listed under several
    /// key types is several entries. Nothing is rewritten.
    /// </summary>
    private List<(string HostPort, HostKeyEntry Entry)> FindStoredEntries(string host, int port)
    {
        var matches = new List<(string HostPort, HostKeyEntry Entry)>();
        string exactKey = HostKeyFormats.MakeKey(host, port);
        var direct = _store.GetEntry(host, port);
        if (direct is not null)
        {
            matches.Add((exactKey, direct));
        }

        foreach (var spelling in _store.FindPrimarySpellings(host, port))
        {
            if (!string.Equals(spelling.HostPort, exactKey, StringComparison.Ordinal))
            {
                matches.Add(spelling);
            }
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

        var candidates = KnownHostsHash.HashedTexts(host, port);
        var hashed = new List<(string HostPort, HostKeyEntry Entry)>();
        foreach (KeyValuePair<string, HostKeyEntry> stored in _store.EnumerateEntries())
        {
            if (!HostKeyFormats.TryParseKey(stored.Key, out var storedHost, out _)
                || !KnownHostsHash.IsHashedToken(storedHost))
            {
                continue;
            }

            if (KnownHostsHash.MatchesAny(storedHost, candidates))
            {
                hashed.Add((stored.Key, stored.Value));
            }
        }

        hashed.Sort(static (x, y) => string.CompareOrdinal(x.HostPort, y.HostPort));
        matches.AddRange(hashed);
        return matches;
    }

    /// <summary>
    /// The entries that may decide trust for <paramref name="host"/>:<paramref name="port"/>: every
    /// plain entry (any spelling of the host name) when there is one (a plain entry has always won
    /// over hashed twins), otherwise every hashed match in ordinal key order. The plain entries are
    /// a prefix of <paramref name="matches"/>.
    /// </summary>
    private static List<(string HostPort, HostKeyEntry Entry)> DecidingCandidates(
        List<(string HostPort, HostKeyEntry Entry)> matches,
        string host,
        int port)
    {
        string canonicalKey = HostKeyHostName.CanonicalKey(host, port);
        int plainCount = 0;
        while (plainCount < matches.Count
            && string.Equals(
                HostKeyHostName.CanonicalKeyOfStored(matches[plainCount].HostPort),
                canonicalKey,
                StringComparison.Ordinal))
        {
            plainCount++;
        }

        return plainCount > 0 ? matches.GetRange(0, plainCount) : matches;
    }

    private readonly record struct GroupPin(string HostPort, HostKeyEntry Entry);

    /// <summary>
    /// The plain trusted keys of every spelling of the host (primaries and additional pins, orphans
    /// included), tagged with the stored spelling they live under.
    /// </summary>
    private List<GroupPin> PlainGroup(string host, int port)
    {
        var group = new List<GroupPin>();
        foreach (var primary in _store.FindPrimarySpellings(host, port))
        {
            group.Add(new GroupPin(primary.HostPort, primary.Entry));
        }

        foreach (var additional in _store.FindAdditionalSpellings(host, port))
        {
            group.Add(new GroupPin(additional.HostPort, additional.Entry));
        }

        return group;
    }

    /// <summary>
    /// A spelling conflict: two plain pins stored under different spellings of the host name, with
    /// different fingerprints, whose key types conflict (the same canonical type, or either one
    /// unknown or unsupported). Returns the fingerprint to report as "stored" (one of the
    /// disagreeing pins that is not the presented key when there is one), else null.
    /// </summary>
    private string? FindConflictFingerprint(
        string host,
        int port,
        string? presentedFingerprint,
        List<GroupPin>? knownGroup = null)
    {
        List<GroupPin> group = knownGroup ?? PlainGroup(host, port);
        if (group.Count < 2)
        {
            return null;
        }

        string? firstParticipant = null;
        string? other = null;
        for (int i = 0; i < group.Count; i++)
        {
            for (int j = i + 1; j < group.Count; j++)
            {
                GroupPin a = group[i];
                GroupPin b = group[j];
                if (string.Equals(a.HostPort, b.HostPort, StringComparison.Ordinal)
                    || HostKeyStore.ConstantTimeEquals(a.Entry.Fingerprint, b.Entry.Fingerprint)
                    || !KnownHostsParser.KeyTypesConflict(a.Entry.Algorithm, b.Entry.Algorithm))
                {
                    continue;
                }

                foreach (GroupPin participant in new[] { a, b })
                {
                    firstParticipant ??= participant.Entry.Fingerprint;
                    if (other is null
                        && (presentedFingerprint is null
                            || !HostKeyStore.ConstantTimeEquals(participant.Entry.Fingerprint, presentedFingerprint)))
                    {
                        other = participant.Entry.Fingerprint;
                    }
                }
            }
        }

        return other ?? firstParticipant;
    }

    private static string AlgorithmOfCompositeKey(string compositeKey)
        => compositeKey[(compositeKey.LastIndexOf('|') + 1)..];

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
        // Two spellings of the host name holding disagreeing keys are one host with a changed key:
        // never trusted, whichever of them the presented key equals, and never the softer prompt.
        List<GroupPin> group = PlainGroup(host, port);
        string? conflict = FindConflictFingerprint(host, port, presentedFingerprint, group);
        if (conflict is not null)
        {
            return new HostKeyVerifyResult(
                Trusted: false,
                FirstUse: false,
                presentedFingerprint,
                conflict);
        }

        var allMatches = FindStoredEntries(host, port);
        if (allMatches.Count == 0)
        {
            // No primary left, but additional entries of the plain host can outlive it (a hashed
            // primary removed under them): they still decide trust and are never a first use.
            var orphans = new List<(string? CompositeKey, HostKeyEntry Entry)>();
            foreach (var plainOrphan in _store.FindAdditionalSpellings(host, port))
            {
                orphans.Add((plainOrphan.CompositeKey, plainOrphan.Entry));
            }

            foreach (var (_, hashedOrphan) in HashedAdditionalEntries(host, port))
            {
                orphans.Add((null, hashedOrphan));
            }

            if (orphans.Count > 0)
            {
                var canonical = KnownHostsParser.CanonicalizeKeyType(algorithm);
                var sameType = orphans.FirstOrDefault(orphan => string.Equals(
                    KnownHostsParser.CanonicalizeKeyType(orphan.Entry.Algorithm),
                    canonical,
                    StringComparison.Ordinal));

                // Only a plain pin (it has a composite key under a plain spelling) can trust; a
                // pin under a hashed token never does by itself.
                if (sameType.Entry is not null
                    && sameType.CompositeKey is not null
                    && HostKeyStore.ConstantTimeEquals(sameType.Entry.Fingerprint, presentedFingerprint)
                    && RefreshAdditionalOrConfirm(sameType.CompositeKey, algorithm, sameType.Entry, presentedFingerprint))
                {
                    return new HostKeyVerifyResult(
                        Trusted: true,
                        FirstUse: false,
                        presentedFingerprint,
                        sameType.Entry.Fingerprint);
                }

                return new HostKeyVerifyResult(
                    Trusted: false,
                    FirstUse: false,
                    presentedFingerprint,
                    (sameType.Entry ?? orphans[0].Entry).Fingerprint)
                {
                    KnownAlgorithms = ClassifyCore(host, port, presentedFingerprint, algorithm, group)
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
            if (!string.IsNullOrWhiteSpace(algorithm))
            {
                string presentedType = KnownHostsParser.CanonicalizeKeyType(algorithm);
                foreach (var additional in _store.FindAdditionalSpellings(host, port))
                {
                    if (string.Equals(AlgorithmOfCompositeKey(additional.CompositeKey), presentedType, StringComparison.Ordinal)
                        && HostKeyStore.ConstantTimeEquals(additional.Entry.Fingerprint, presentedFingerprint)
                        && RefreshAdditionalOrConfirm(additional.CompositeKey, algorithm, additional.Entry, presentedFingerprint))
                    {
                        return new HostKeyVerifyResult(
                            Trusted: true,
                            FirstUse: false,
                            presentedFingerprint,
                            additional.Entry.Fingerprint);
                    }
                }
            }

            return new HostKeyVerifyResult(
                Trusted: false,
                FirstUse: false,
                presentedFingerprint,
                SelectStoredForReport(matches, algorithm).Fingerprint)
            {
                KnownAlgorithms = ClassifyCore(host, port, presentedFingerprint, algorithm, group)
            };
        }

        var (hostPort, existing) = matches[matchedIndex];
        var now = DateTimeOffset.UtcNow;
        var refreshed = existing with
        {
            LastSeen = now,
            Algorithm = NormalizeAlgorithm(algorithm, existing.Algorithm)
        };

        // Record equality covers every field but LastSeen: any difference is a trust-relevant
        // change and is persisted at once. A pure LastSeen move is persisted at most once an hour.
        bool trustChange = (refreshed with { LastSeen = existing.LastSeen }) != existing;
        bool refreshOk = trustChange || IsLastSeenPersistDue(existing.LastSeen, now)
            ? _store.TryRefreshEntry(hostPort, existing, refreshed, raiseEvent: true)
            : _store.TryTouchEntry(hostPort, existing);

        // Compare-and-set: a concurrent accept of a different key (or a removal) must not be
        // overwritten by this LastSeen refresh. When the swap loses, the entry is read again and
        // the presented key is trusted only if it is still the stored one.
        if (!refreshOk)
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

        // A key blob that names another type than the label is never stored as an additional pin.
        if (!PublicKeyMatchesAlgorithm(publicKeyBase64, algorithm))
        {
            return false;
        }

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
    /// (deciding primary or additional, under any spelling of the host name) has the presented
    /// type. Types are compared canonicalized (the RSA SHA-2 signature names are an
    /// <c>ssh-rsa</c> key). A spelling conflict is a changed key, never a new type. Pure: writes
    /// nothing.
    /// </summary>
    private IReadOnlyList<string>? ClassifyCore(
        string host,
        int port,
        string presentedFingerprint,
        string algorithm,
        List<GroupPin>? knownGroup = null)
    {
        if (_store.IsRevoked(host, port, presentedFingerprint)
            || !KnownHostsParser.IsSupportedKeyType(algorithm))
        {
            return null;
        }

        // Every match counts, plain and hashed: a hashed twin of another key type is a key the
        // host is known by even while a plain entry decides trust.
        var matches = FindStoredEntries(host, port);
        var plainAdditional = _store.FindAdditionalSpellings(host, port);
        var hashedAdditional = HashedAdditionalEntries(host, port);
        if (matches.Count == 0 && plainAdditional.Count == 0 && hashedAdditional.Count == 0)
        {
            return null;
        }

        if (FindConflictFingerprint(host, port, presentedFingerprint, knownGroup) is not null)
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

        foreach (var additional in plainAdditional)
        {
            if (!AddKnownType(known, additional.Entry.Algorithm))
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
    /// <paramref name="host"/> under any spelling, whether or not the token's primary entry still
    /// exists (removing the primary alone leaves them behind). Each is reported with its token key
    /// (<c>token:port</c>).
    /// </summary>
    private List<(string HostPort, HostKeyEntry Entry)> HashedAdditionalEntries(string host, int port)
    {
        var found = new List<(string HostPort, HostKeyEntry Entry)>();
        if (KnownHostsHash.IsHashedToken(host))
        {
            return found;
        }

        var candidates = KnownHostsHash.HashedTexts(host, port);
        foreach (KeyValuePair<string, HostKeyEntry> stored in _store.EnumerateAdditionalEntries())
        {
            int separator = stored.Key.LastIndexOf('|');
            if (separator <= 0
                || !HostKeyFormats.TryParseKey(stored.Key[..separator], out string storedHost, out _)
                || !KnownHostsHash.IsHashedToken(storedHost)
                || !KnownHostsHash.MatchesAny(storedHost, candidates))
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

    /// <summary>The shortest interval between two persisted LastSeen-only refreshes of one trusted host key.</summary>
    internal static readonly TimeSpan LastSeenPersistInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// True when a LastSeen-only refresh must be persisted: the stored time is at least one
    /// interval old, or lies in the future (clock moved back), so it can never stay stuck.
    /// </summary>
    internal static bool IsLastSeenPersistDue(DateTimeOffset stored, DateTimeOffset now)
    {
        var elapsed = now - stored;
        return elapsed < TimeSpan.Zero || elapsed >= LastSeenPersistInterval;
    }

    private bool RefreshAdditionalOrConfirm(
        string compositeKey,
        string algorithm,
        HostKeyEntry additional,
        string presentedFingerprint)
    {
        var now = DateTimeOffset.UtcNow;
        var refreshed = additional with
        {
            LastSeen = now,
            Algorithm = NormalizeAlgorithm(algorithm, additional.Algorithm)
        };

        bool trustChange = (refreshed with { LastSeen = additional.LastSeen }) != additional;

        // Refreshed under the key the pin is stored under, whatever spelling the host was
        // presented with: a presented-spelling key would miss it and could write a second pin.
        // A pure LastSeen move is persisted at most once an hour; otherwise nothing is written.
        if ((trustChange || IsLastSeenPersistDue(additional.LastSeen, now))
            && _store.TryRefreshAdditionalEntryByKey(compositeKey, additional, refreshed))
        {
            return true;
        }

        // Lost the swap: the pin was refreshed, replaced or wiped meanwhile. Trust only what
        // is still stored, and never write anything back.
        var current = _store.TryGetAdditionalByKey(compositeKey);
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

        // A key blob that names another type than the label is refused: nothing is stored.
        if (!WouldImportAccept(host, port, fingerprint, algorithm, publicKeyBase64))
        {
            return;
        }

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

    /// <inheritdoc />
    public bool WouldImportAccept(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        return PublicKeyMatchesAlgorithm(publicKeyBase64, algorithm);
    }

    public HostKeyImportResult TryImportNew(
        string host,
        int port,
        string fingerprint,
        string algorithm,
        DateTimeOffset importedAt,
        string? publicKeyBase64 = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        // A key blob that names another type than the label is refused before anything is read or written.
        if (!PublicKeyMatchesAlgorithm(publicKeyBase64, algorithm))
        {
            return new HostKeyImportResult(HostKeyImportStatus.RefusedKeyTypeMismatch);
        }

        // Never goes through Store(): an import must not take the changed-key path, which forgets
        // every other pin of the host. Anything stored for the host, under any spelling, is a refusal
        // (or "already trusted" when it holds this very key); a revoked key is refused first.
        HostKeyImportResult? decision = DecideImport(host, port, fingerprint, algorithm);
        if (decision is not null)
        {
            return decision;
        }

        var added = new HostKeyEntry(
            fingerprint,
            importedAt,
            importedAt,
            NormalizeAlgorithm(algorithm),
            HostKeySource.ImportedKnownHosts)
        { PublicKeyBase64 = publicKeyBase64 };

        if (_store.TryAddEntry(host, port, added, raiseEvent: true))
        {
            EntryTrusted?.Invoke(HostKeyFormats.MakeKey(host, port), added);
            return new HostKeyImportResult(HostKeyImportStatus.Imported);
        }

        // Lost the race with a concurrent writer: decide again against what it stored.
        var winner = _store.GetEntry(host, port);
        return winner is not null && HostKeyStore.ConstantTimeEquals(winner.Fingerprint, fingerprint)
            ? new HostKeyImportResult(HostKeyImportStatus.AlreadyTrusted)
            : new HostKeyImportResult(HostKeyImportStatus.Refused, winner?.Fingerprint);
    }

    /// <summary>
    /// False when <paramref name="publicKeyBase64"/> is a readable key blob whose own type name differs from
    /// the canonical <paramref name="algorithm"/> (both known): such a pair would store a key under a type
    /// it is not. A missing, unreadable or unknown-type blob is not judged here.
    /// </summary>
    internal static bool PublicKeyMatchesAlgorithm(string? publicKeyBase64, string algorithm)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64) || !KnownHostsParser.IsSupportedKeyType(algorithm))
        {
            return true;
        }

        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(publicKeyBase64);
        }
        catch (FormatException)
        {
            return true;
        }

        var blobType = OpenSshHostKeyTypes.ReadBlobKeyType(blob);
        return blobType is null
            || string.Equals(blobType, KnownHostsParser.CanonicalizeKeyType(algorithm), StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the only thing stored for <paramref name="host"/>:<paramref name="port"/> that holds
    /// <paramref name="fingerprint"/> is a pin under a hashed known_hosts token with no main key
    /// (a pin of that kind never trusts a key by itself, so an import cannot count it as trusted).
    /// Pure check: it takes the very decision <see cref="TryImportNew"/> takes and writes nothing.
    /// </summary>
    public bool IsHeldOnlyByUnattachedHashedPin(string host, int port, string fingerprint, string algorithm)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        // Without a hashed pin that can match the host there is nothing to look at. A hashed token
        // host is never short-circuited: its own token is where such a pin lives.
        if (!KnownHostsHash.IsHashedToken(host) && HashedAdditionalEntries(host, port).Count == 0)
        {
            return false;
        }

        return DecideImport(host, port, fingerprint, algorithm)?.Status
            == HostKeyImportStatus.RefusedUnattachedHashedPin;
    }

    /// <inheritdoc />
    public bool WouldImportBeRefusedAsRevoked(string host, int port, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(fingerprint);

        // A hashed token cannot reveal its port, so the import asks whether the key is revoked on any port.
        return _store.IsRevoked(host, port, fingerprint)
            || (KnownHostsHash.IsHashedToken(host) && _store.IsRevokedForAnyPort(host, fingerprint));
    }

    /// <summary>
    /// The verdict of an import without any write: a revoked key is refused, then whatever is stored
    /// for the host decides. Null when nothing is stored for the host under any spelling.
    /// </summary>
    private HostKeyImportResult? DecideImport(string host, int port, string fingerprint, string algorithm)
    {
        return WouldImportBeRefusedAsRevoked(host, port, fingerprint)
            ? new HostKeyImportResult(HostKeyImportStatus.Refused)
            : DecideImportAgainstStore(host, port, fingerprint, algorithm);
    }

    private HostKeyImportResult? DecideImportAgainstStore(string host, int port, string fingerprint, string algorithm)
    {
        var matches = FindStoredEntries(host, port);
        var plainAdditional = _store.FindAdditionalSpellings(host, port);
        var hashedAdditional = HashedAdditionalEntries(host, port);
        var exactEntries = _store.GetEntries(host, port);

        if (matches.Count == 0 && plainAdditional.Count == 0 && hashedAdditional.Count == 0 && exactEntries.Count == 0)
        {
            return null;
        }

        string? conflicting = FindConflictFingerprint(host, port, fingerprint);
        if (conflicting is null && matches.Count > 0)
        {
            var deciding = DecidingCandidates(matches, host, port);
            var other = deciding.FirstOrDefault(match =>
                !HostKeyStore.ConstantTimeEquals(match.Entry.Fingerprint, fingerprint));
            if (other.Entry is null)
            {
                return new HostKeyImportResult(HostKeyImportStatus.AlreadyTrusted);
            }

            conflicting = other.Entry.Fingerprint;
        }

        if (conflicting is null && matches.Count == 0)
        {
            var presentedType = KnownHostsParser.CanonicalizeKeyType(algorithm);
            var sameType = plainAdditional
                .Where(item => string.Equals(
                    KnownHostsParser.CanonicalizeKeyType(item.Entry.Algorithm),
                    presentedType,
                    StringComparison.Ordinal))
                .Select(static item => item.Entry)
                .ToList();

            // For a hashed token host the pins live under its own token (no primary: matches is
            // empty), which HashedAdditionalEntries never reports for a token host.
            IEnumerable<HostKeyEntry> hashedPins = KnownHostsHash.IsHashedToken(host)
                ? exactEntries
                : hashedAdditional.Select(static item => item.Entry);
            var hashedSameType = hashedPins
                .Where(entry => string.Equals(
                    KnownHostsParser.CanonicalizeKeyType(entry.Algorithm),
                    presentedType,
                    StringComparison.Ordinal))
                .ToList();

            if (sameType.Count > 0 || hashedSameType.Count > 0)
            {
                // The conflict to report is a stored key that differs from the presented one, never
                // the presented key itself: plain pins first, then hashed ones.
                var differing = sameType.Concat(hashedSameType).FirstOrDefault(entry =>
                    !HostKeyStore.ConstantTimeEquals(entry.Fingerprint, fingerprint));
                if (differing is null)
                {
                    // A plain pin of the key type holding the key trusts it (as Verify does); a pin
                    // under a hashed token alone never does.
                    return sameType.Count > 0
                        ? new HostKeyImportResult(HostKeyImportStatus.AlreadyTrusted)
                        : new HostKeyImportResult(HostKeyImportStatus.RefusedUnattachedHashedPin);
                }

                conflicting = differing.Fingerprint;
            }
        }

        if (conflicting is null)
        {
            // Never report the presented key itself as the conflict. A pin under a hashed token can
            // be stored with no usable key type, so it can reach this point holding the very key
            // presented: with no plain pin holding it either, nothing trusts the key.
            conflicting = matches.Select(static item => item.Entry)
                .Concat(plainAdditional.Select(static item => item.Entry))
                .Concat(hashedAdditional.Select(static item => item.Entry))
                .Concat(exactEntries)
                .Select(static entry => entry.Fingerprint)
                .FirstOrDefault(stored => !HostKeyStore.ConstantTimeEquals(stored, fingerprint));
            if (conflicting is null
                && !plainAdditional.Any(item => HostKeyStore.ConstantTimeEquals(item.Entry.Fingerprint, fingerprint)))
            {
                return new HostKeyImportResult(HostKeyImportStatus.RefusedUnattachedHashedPin);
            }
        }

        conflicting ??= matches.Count > 0
            ? matches[0].Entry.Fingerprint
            : (plainAdditional.Count > 0
                ? plainAdditional[0].Entry.Fingerprint
                : (hashedAdditional.Count > 0
                    ? hashedAdditional[0].Entry.Fingerprint
                    : exactEntries[0].Fingerprint));
        return new HostKeyImportResult(HostKeyImportStatus.Refused, conflicting);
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
    /// Writes a durable entry and reconciles it with whatever the store already held for that
    /// host, hashed entries and other spellings of the host name (case, trailing dot, IPv6
    /// spelling) included. A new host is written under the spelling presented; an unchanged
    /// key is refreshed in place under the spelling it is already stored under (never re-keyed).
    /// The previous public key blob is carried over only while the fingerprint is
    /// unchanged: a replaced key gets the caller's blob or none, never the blob of
    /// the key the user just decided against, which the known_hosts export would
    /// otherwise write back out under the new fingerprint.
    /// When the fingerprint changed, or two spellings of the host held disagreeing keys, every
    /// additional-algorithm pin of the host (every spelling, orphans and hashed tokens included)
    /// is forgotten first (as <c>ssh-keygen -R</c> forgets the host), and so is every other
    /// primary: a pin of another key type must not keep vouching for the key the user just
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

        // Accepting while two spellings disagree is a changed key whatever the accepted key
        // equals: the disagreement is cleared by wiping every other pin below.
        bool conflict = FindConflictFingerprint(host, port, fingerprint) is not null;
        bool fingerprintChanged = matches.Count > 0 && (existingIndex < 0 || conflict);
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

        if (matches.Count == 0 || fingerprintChanged)
        {
            // Additional pins can outlive a primary (a primary removed under them, plain or under
            // a hashed token), and a replaced key must not stay vouched for by the pins of
            // another type: replacing the host's key forgets them all, as ssh-keygen -R does, a
            // server still holding the old key must be asked again. Before the new pin is
            // written: a window between the two steps must fail closed.
            _store.RemoveAdditionalAlgorithms(hostPort);
            foreach (string spellingKey in _store.FindAdditionalSpellings(host, port)
                .Select(static hit => hit.HostPort)
                .Distinct(StringComparer.Ordinal)
                .ToList())
            {
                _store.RemoveAdditionalAlgorithms(spellingKey);
            }

            foreach (var (orphanKey, _) in HashedAdditionalEntries(host, port))
            {
                _store.RemoveAdditionalAlgorithms(orphanKey);
            }
        }

        if (fingerprintChanged)
        {
            foreach (var match in matches)
            {
                if (!string.Equals(match.HostPort, hostPort, StringComparison.Ordinal))
                {
                    _store.RemoveAdditionalAlgorithms(match.HostPort);
                }
            }
        }

        // An unchanged key that is already stored under another plain spelling of the host is
        // refreshed where it lives: re-keying it would be a rewrite of stored data.
        bool inPlace = !fingerprintChanged
            && existing is not null
            && !string.Equals(existingHostPort, hostPort, StringComparison.Ordinal)
            && string.Equals(
                HostKeyHostName.CanonicalKeyOfStored(existingHostPort),
                HostKeyHostName.CanonicalKey(host, port),
                StringComparison.Ordinal);
        string writtenKey = inPlace ? existingHostPort : hostPort;

        if (inPlace)
        {
            _store.SetEntry(existingHostPort, entry, raiseEvent: true);
        }
        else
        {
            _store.SetEntry(host, port, entry, raiseEvent: true);
        }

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
            && !inPlace
            && !string.Equals(existingHostPort, hostPort, StringComparison.Ordinal))
        {
            // The plain entry now carries the trust; leaving the hashed one behind
            // would resurrect the old fingerprint as soon as the plain row is removed. Its
            // additional pins go with it so none lingers under the removed token.
            _store.RemoveAdditionalAlgorithms(existingHostPort);
            if (_store.RemoveKey(existingHostPort))
            {
                EntryRemoved?.Invoke(existingHostPort);
            }
        }

        if (fingerprintChanged)
        {
            EntryReplaced?.Invoke(hostPort, existing!, entry);
        }
        else
        {
            EntryTrusted?.Invoke(writtenKey, entry);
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
