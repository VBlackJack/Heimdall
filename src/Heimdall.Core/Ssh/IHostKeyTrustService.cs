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

namespace Heimdall.Core.Ssh;

public interface IHostKeyTrustService
{
    HostKeyEntry? GetEntry(string host, int port);

    /// <summary>
    /// Returns the trusted entry for <c>(host, port)</c> matching <paramref name="algorithm"/>,
    /// checking both the primary entry and any additional trusted algorithms.
    /// </summary>
    HostKeyEntry? GetEntry(string host, int port, string algorithm) => GetEntry(host, port);

    HostKeyEntry? GetEffectiveEntry(string host, int port);

    IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries();

    /// <summary>
    /// Returns all trusted entries including additional algorithms stored for the same host and port.
    /// </summary>
    IReadOnlyList<(string HostPort, HostKeyEntry Entry, bool IsAdditional)> GetAllAlgorithmEntries()
        => GetAllEntries().Select(static item => (item.HostPort, item.Entry, false)).ToList();

    HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm);

    void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null);

    /// <summary>
    /// Pure classification (no store write): when <paramref name="host"/>:<paramref name="port"/> is
    /// known, is not revoked for <paramref name="presentedFingerprint"/>, every stored key type is a
    /// recognized one and none is of the presented type, returns the canonical stored key types
    /// ("known host, new key type"). Returns null in every other case, which a caller must read as
    /// a changed or unusable key. The default is null so an implementation that does not know about
    /// the verdict fails closed.
    /// </summary>
    IReadOnlyList<string>? ClassifyNewAlgorithm(string host, int port, string presentedFingerprint, string algorithm) => null;

    /// <summary>
    /// Adds the key of a new key type as an additional entry, never replacing the primary entry.
    /// The host is classified again under the current store state first. Returns false (nothing
    /// written) when the type is no longer new, for example because it was added meanwhile.
    /// The default is false so an implementation that does not know about the verdict fails closed.
    /// </summary>
    bool TrustNewAlgorithm(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null) => false;

    /// <summary>
    /// Pure check (no store write): when the trusted keys stored for <paramref name="host"/>:<paramref name="port"/>
    /// under different spellings of the host name (case, trailing dot, IPv6 spelling) disagree, returns
    /// the fingerprint of the disagreeing key (never the presented one when another is available), else
    /// null. A caller that decides trust without <see cref="Verify"/> must then neither proceed on an
    /// equal stored key nor offer the softer new-key-type prompt: the host is a changed key. The default
    /// is null; <see cref="GetEntry(string, int)"/> never returns null while a conflict exists. Callers
    /// must check this before treating a null stored key as a first use.
    /// </summary>
    string? FindSpellingConflict(string host, int port, string? presentedFingerprint, string? algorithm) => null;

    /// <summary>
    /// Adds <paramref name="host"/>:<paramref name="port"/> as a new host only when nothing is stored
    /// for it under any spelling of the host name (plain or hashed, primary or additional pin), so an
    /// import can never replace or wipe a trusted key. Never goes through the changed-key path.
    /// Returns <see cref="HostKeyImportStatus.Imported"/> after a write,
    /// <see cref="HostKeyImportStatus.AlreadyTrusted"/> when what is stored already holds
    /// <paramref name="fingerprint"/> (nothing written), and <see cref="HostKeyImportStatus.Refused"/> otherwise
    /// (nothing written), with <see cref="HostKeyImportStatus.RefusedUnattachedHashedPin"/> when the only stored
    /// thing holding <paramref name="fingerprint"/> is a pin under a hashed token with no main key. The default
    /// refuses, so an implementation that does not know about the verdict fails closed.
    /// </summary>
    HostKeyImportResult TryImportNew(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null)
        => new(HostKeyImportStatus.Refused, null);

    /// <summary>
    /// Pure check (no store write): true when <see cref="TryImportNew"/> would answer
    /// <see cref="HostKeyImportStatus.RefusedUnattachedHashedPin"/> for this key, so a preview can say so before
    /// anything is imported. The default is false, which is fail-closed because the default
    /// <see cref="TryImportNew"/> refuses every key.
    /// </summary>
    bool IsHeldOnlyByUnattachedHashedPin(string host, int port, string fingerprint, string algorithm) => false;

    /// <summary>
    /// Pure check (no store write): true when <see cref="TryImportNew"/> would refuse this key because it is
    /// revoked (for a hashed token host, revoked on any port), so a preview can say so before anything is
    /// imported. It is the very expression the import takes first, so the preview and the import never
    /// disagree. The default is false, which is fail-closed because the default <see cref="TryImportNew"/>
    /// refuses every key.
    /// </summary>
    bool WouldImportBeRefusedAsRevoked(string host, int port, string fingerprint) => false;

    void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null);

    void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null);

    /// <summary>
    /// Pure check (no store write): true when <see cref="Import"/> would store this entry, false when it
    /// would refuse it and write nothing (a key blob that names another type than the label). A caller
    /// that counts what <see cref="Import"/> replaced asks this first, so a refused entry is never counted
    /// as replaced. The default is true: an implementation that does not know the verdict keeps the
    /// behavior of a caller that assumed <see cref="Import"/> always stores.
    /// </summary>
    bool WouldImportAccept(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null) => true;

    /// <summary>
    /// Registers an additional trusted host key for a different algorithm on the same
    /// <c>(host, port)</c> without replacing the primary entry.
    /// </summary>
    void TrustAdditionalAlgorithm(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null) { }

    /// <summary>Returns all additional algorithm entries keyed by <c>host:port|algorithm</c>.</summary>
    IReadOnlyDictionary<string, HostKeyEntry> GetAllAdditionalEntries()
        => new Dictionary<string, HostKeyEntry>(StringComparer.Ordinal);

    bool Remove(string host, int port);

    /// <summary>
    /// Removes a specific algorithm entry for <c>(host, port)</c>, preserving other algorithms
    /// trusted for the same host when present.
    /// </summary>
    bool RemoveAlgorithm(string host, int port, string algorithm) => Remove(host, port);

    /// <summary>
    /// Loads only the <c>@revoked</c> rules of OpenSSH <c>known_hosts</c> text. A revocation can only
    /// narrow what is trusted, so it may be applied without asking. <c>@cert-authority</c> rules are
    /// never loaded here: a CA widens trust and needs an explicit decision (import dialog or the
    /// Trusted Host Keys editor). Deliberately has no default body: a no-op default would silently
    /// drop revocations.
    /// </summary>
    /// <param name="knownHostsContent">The <c>known_hosts</c> text.</param>
    /// <param name="raiseEvent">Whether a change raises <see cref="PolicyChanged"/> (and so is persisted).</param>
    /// <returns>The number of distinct <c>@cert-authority</c> rules that were ignored.</returns>
    int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent);

    /// <summary>Returns all active <c>@cert-authority</c> rules.</summary>
    IReadOnlyList<(string HostPatterns, string Fingerprint)> GetCertAuthorities() => [];

    /// <summary>Returns all active <c>@revoked</c> rules.</summary>
    IReadOnlyList<(string HostPatterns, string Fingerprint)> GetRevokedKeys() => [];

    /// <summary>Returns true if <paramref name="fingerprint"/> is explicitly revoked for <paramref name="host"/>:<paramref name="port"/>.</summary>
    bool IsRevoked(string host, int port, string fingerprint) => false;

    /// <summary>Registers a trusted OpenSSH <c>@cert-authority</c> rule.</summary>
    void AddCertAuthority(string hostPatterns, string caFingerprint) { }

    /// <summary>Removes a trusted OpenSSH <c>@cert-authority</c> rule.</summary>
    bool RemoveCertAuthority(string hostPatterns, string caFingerprint) => false;

    /// <summary>Registers an OpenSSH <c>@revoked</c> host key or CA rule.</summary>
    void AddRevokedKey(string hostPatterns, string fingerprint) { }

    /// <summary>Removes an OpenSSH <c>@revoked</c> host key or CA rule.</summary>
    bool RemoveRevokedKey(string hostPatterns, string fingerprint) => false;

    event Action<string, HostKeyEntry>? EntryTrusted;

    event Action<string>? EntryRemoved;

    event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced;

    event Action<string, HostKeyEntry>? AdditionalEntryTrusted { add { } remove { } }

    event Action<string>? AdditionalEntryRemoved { add { } remove { } }

    event Action? PolicyChanged { add { } remove { } }
}
