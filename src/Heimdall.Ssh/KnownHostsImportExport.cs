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
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh;

/// <summary>
/// A known_hosts line whose key differs from the stored one. The imported public
/// key blob travels with the conflict so a "replace" decision can store the key
/// it actually refers to instead of inheriting the rejected blob.
/// </summary>
public sealed record KnownHostsImportConflict(
    string Host,
    int Port,
    string ExistingFingerprint,
    string ImportedFingerprint,
    string Algorithm,
    int SourceLineNumber,
    string? ImportedPublicKeyBase64 = null);

/// <param name="Imported">Host keys added to the trust store.</param>
/// <param name="Matched">Host keys that were already trusted with the same fingerprint.</param>
/// <param name="Conflicts">Host keys whose fingerprint differs from the stored one.</param>
/// <param name="IgnoredCertAuthorities">
/// <c>@cert-authority</c> rules present in the file and not imported: a CA is trusted only after an
/// explicit decision in the import dialog.
/// </param>
/// <param name="UnattachedHashedPins">
/// Host keys not imported because the only stored thing holding them is a pin under a hashed token
/// with no main key: they are neither trusted nor a conflict, and are confirmed on the first connection.
/// </param>
/// <param name="RefusedKeyTypeLabelMismatches">
/// Lines refused because their key-type label does not match the type their key blob names: they are
/// neither imported nor a conflict.
/// </param>
/// <param name="RefusedRevoked">
/// Keys not imported because the key is revoked: there is no stored key to replace, so they are neither
/// imported nor a conflict.
/// </param>
public sealed record KnownHostsImportReport(
    int Imported,
    int Matched,
    IReadOnlyList<KnownHostsImportConflict> Conflicts,
    int IgnoredCertAuthorities = 0,
    int UnattachedHashedPins = 0,
    int RefusedKeyTypeLabelMismatches = 0,
    int RefusedRevoked = 0);

public sealed record KnownHostsExportReport(
    int Written,
    int Preserved,
    int SkippedWithoutPublicKey,
    int SkippedConflicting = 0);

public sealed class KnownHostsImporter(IHostKeyTrustService trustService)
{
    private readonly IHostKeyTrustService _trustService = trustService;

    /// <summary>
    /// Imports the host keys and the <c>@revoked</c> rules of a known_hosts file without asking.
    /// <c>@cert-authority</c> rules are not imported (they are counted in the report).
    /// </summary>
    public KnownHostsImportReport ImportFile(string? path = null, DateTimeOffset? importedAt = null)
    {
        path ??= GetDefaultKnownHostsPath();
        if (!File.Exists(path))
        {
            return new KnownHostsImportReport(0, 0, []);
        }

        KnownHostsParseResult parseResult;
        var ignoredCertAuthorities = 0;
        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length > KnownHostsParser.MaxFileSizeBytes)
            {
                FileLogger.Warn(
                    $"known_hosts import refused: file '{path}' exceeds {KnownHostsParser.MaxFileSizeBytes} bytes ({fileInfo.Length} bytes).");
                return new KnownHostsImportReport(0, 0, []);
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var content = reader.ReadToEnd();
            parseResult = KnownHostsParser.Parse(content);
            ignoredCertAuthorities = _trustService.LoadRevokedFromKnownHosts(content, raiseEvent: true);
        }
        catch (IOException ex)
        {
            FileLogger.Warn($"known_hosts import skipped: I/O error reading '{path}' ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return new KnownHostsImportReport(0, 0, []);
        }
        catch (UnauthorizedAccessException ex)
        {
            FileLogger.Warn($"known_hosts import skipped: access denied to '{path}' ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return new KnownHostsImportReport(0, 0, []);
        }
        catch (DecoderFallbackException ex)
        {
            FileLogger.Warn($"known_hosts import skipped: decoding error in '{path}' ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return new KnownHostsImportReport(0, 0, []);
        }

        return Import(parseResult, importedAt ?? DateTimeOffset.UtcNow) with
        {
            IgnoredCertAuthorities = ignoredCertAuthorities
        };
    }

    public KnownHostsImportReport Import(KnownHostsParseResult parseResult, DateTimeOffset importedAt)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        var imported = 0;
        var matched = 0;
        var unattachedHashedPins = 0;
        var conflicts = new List<KnownHostsImportConflict>();
        var importedPrimaryHosts = new HashSet<string>(StringComparer.Ordinal);
        var refusedKeyTypeLabelMismatches = 0;
        var refusedRevoked = 0;

        foreach (var diagnostic in parseResult.Diagnostics)
        {
            LogDiagnostic(diagnostic);
            if (diagnostic.Code == KnownHostsDiagnosticCode.KeyTypeLabelMismatch)
            {
                refusedKeyTypeLabelMismatches++;
            }
        }

        foreach (var entry in parseResult.Entries)
        {
            var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(entry.Base64Key);
            var canonicalHostKey = HostKeyHostName.CanonicalKey(entry.Host, entry.Port);
            var publicKey = Convert.ToBase64String(entry.Base64Key);
            var existing = _trustService.GetEntry(entry.Host, entry.Port);
            if (existing is null)
            {
                // A new host is added only when nothing is stored for it under any spelling: an import
                // never replaces (or wipes the pins of) a key another spelling already holds.
                var result = _trustService.TryImportNew(
                    entry.Host,
                    entry.Port,
                    fingerprint,
                    entry.KeyType,
                    importedAt,
                    publicKey);
                if (result.Status == HostKeyImportStatus.Imported)
                {
                    importedPrimaryHosts.Add(canonicalHostKey);
                    imported++;
                    continue;
                }

                if (result.Status == HostKeyImportStatus.AlreadyTrusted)
                {
                    matched++;
                    continue;
                }

                if (result.Status == HostKeyImportStatus.RefusedKeyTypeMismatch)
                {
                    // The key blob names another type than the label: refused like a mislabelled line the
                    // parser drops, neither imported nor a conflict nor a revoked key.
                    refusedKeyTypeLabelMismatches++;
                    FileLogger.Warn($"known_hosts import refused a key whose type label does not match its key (line {entry.SourceLineNumber})");
                    continue;
                }

                if (result.Status == HostKeyImportStatus.RefusedUnattachedHashedPin)
                {
                    // Held only by a pin under a hashed token with no main key: not trusted, so neither
                    // matched nor a conflict (there is no stored key to keep or replace). Confirmed on the
                    // first connection.
                    unattachedHashedPins++;
                    FileLogger.Info($"known_hosts import left a key to its first connection: only an unattached hashed pin holds it (line {entry.SourceLineNumber})");
                    continue;
                }

                // Only additional pins (or a hashed token's pins) are stored: a new key type of that host is
                // still a legitimate addition, anything else is a conflict.
                if (_trustService.TrustNewAlgorithm(
                        entry.Host,
                        entry.Port,
                        fingerprint,
                        KnownHostsParser.CanonicalizeKeyType(entry.KeyType),
                        HostKeySource.ImportedKnownHosts,
                        publicKey))
                {
                    imported++;
                    continue;
                }

                if (result.ConflictingFingerprint is null)
                {
                    // Refused for another reason than a stored key: the key is revoked. There is no stored key
                    // to replace, so it is neither imported nor offered as a conflict.
                    refusedRevoked++;
                    FileLogger.Warn($"known_hosts import skipped a revoked key (line {entry.SourceLineNumber})");
                    continue;
                }

                AddConflict(conflicts, entry, result.ConflictingFingerprint, fingerprint);
                continue;
            }

            // A key blob that names another type than its label is refused, not offered as a conflict.
            if (!HostKeyTrustService.PublicKeyMatchesAlgorithm(publicKey, entry.KeyType))
            {
                refusedKeyTypeLabelMismatches++;
                FileLogger.Warn($"known_hosts import refused a key whose type label does not match its key (line {entry.SourceLineNumber})");
                continue;
            }

            // Two spellings of the host holding disagreeing keys are a changed key whatever the file says.
            var spellingConflict = _trustService.FindSpellingConflict(entry.Host, entry.Port, fingerprint, entry.KeyType);
            if (spellingConflict is not null)
            {
                AddConflict(conflicts, entry, spellingConflict, fingerprint);
                continue;
            }

            if (string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                _trustService.Verify(entry.Host, entry.Port, fingerprint, entry.KeyType);
                matched++;
                FileLogger.Info($"known_hosts import matched an existing trust entry (line {entry.SourceLineNumber})");
                continue;
            }

            // A server in known_hosts often lists multiple distinct algorithms (e.g. ssh-ed25519 + ssh-rsa).
            // When the host was imported in this batch (or already holds an additional slot for this algorithm),
            // store distinct algorithms in the multi-algorithm slot instead of flagging a self-conflict.
            var existingAlgorithm = KnownHostsParser.CanonicalizeKeyType(existing.Algorithm);
            var incomingAlgorithm = KnownHostsParser.CanonicalizeKeyType(entry.KeyType);
            if (!string.IsNullOrWhiteSpace(existingAlgorithm)
                && !string.Equals(existingAlgorithm, "unknown", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(existingAlgorithm, incomingAlgorithm, StringComparison.Ordinal))
            {
                var additionalExisting = _trustService.GetEntry(entry.Host, entry.Port, incomingAlgorithm);
                if (additionalExisting is not null
                    && string.Equals(additionalExisting.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    _trustService.Verify(entry.Host, entry.Port, fingerprint, entry.KeyType);
                    matched++;
                    continue;
                }

                if (additionalExisting is null
                    && importedPrimaryHosts.Contains(canonicalHostKey)
                    && _trustService.TrustNewAlgorithm(
                        entry.Host,
                        entry.Port,
                        fingerprint,
                        incomingAlgorithm,
                        HostKeySource.ImportedKnownHosts,
                        publicKey))
                {
                    imported++;
                    continue;
                }
            }

            AddConflict(conflicts, entry, existing.Fingerprint, fingerprint);
        }

        return new KnownHostsImportReport(
            imported,
            matched,
            conflicts,
            UnattachedHashedPins: unattachedHashedPins,
            RefusedKeyTypeLabelMismatches: refusedKeyTypeLabelMismatches,
            RefusedRevoked: refusedRevoked);
    }

    private static void AddConflict(
        List<KnownHostsImportConflict> conflicts,
        KnownHostsRawEntry entry,
        string existingFingerprint,
        string importedFingerprint)
    {
        // A stored key equal to the imported one is no conflict: offering it for replacement would let
        // a "replace" decision trust a key no connection has confirmed.
        if (string.Equals(existingFingerprint, importedFingerprint, StringComparison.Ordinal))
        {
            FileLogger.Info($"known_hosts import skipped a conflict row (line {entry.SourceLineNumber}): the stored key is the imported key");
            return;
        }

        conflicts.Add(new KnownHostsImportConflict(
            entry.Host,
            entry.Port,
            existingFingerprint,
            importedFingerprint,
            entry.KeyType,
            entry.SourceLineNumber,
            Convert.ToBase64String(entry.Base64Key)));
        FileLogger.Warn($"known_hosts import found a conflicting key (line {entry.SourceLineNumber})");
    }

    public static string GetDefaultKnownHostsPath()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, ".ssh", "known_hosts");
    }

    private static void LogDiagnostic(KnownHostsImportDiagnostic diagnostic)
    {
        // The context of an unsupported host pattern is the host token itself: never logged.
        var message = $"known_hosts line {diagnostic.SourceLineNumber}: {diagnostic.Code}"
            + (diagnostic.Context is null || diagnostic.Code == KnownHostsDiagnosticCode.UnsupportedHostPattern
                ? string.Empty
                : $" ({diagnostic.Context})");

        if (diagnostic.Level == KnownHostsDiagnosticLevel.Warning)
        {
            FileLogger.Warn(message);
        }
        else
        {
            FileLogger.Info(message);
        }
    }
}

public sealed class KnownHostsExporter(
    IHostKeyTrustService trustService,
    Action<string, string>? writeAllText = null)
{
    private readonly IHostKeyTrustService _trustService = trustService;
    // OpenSSH reads known_hosts byte for byte and does not strip a UTF-8 BOM, so a
    // preamble would make the first line fail to match its host on every ssh call.
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Action<string, string> _writeAllText = writeAllText ?? ((path, content) => File.WriteAllText(path, content, Utf8NoBom));

    public KnownHostsExportReport ExportFile(string? path = null)
    {
        path ??= KnownHostsImporter.GetDefaultKnownHostsPath();
        // Known, accepted TOCTOU: an external writer appending to this
        // OpenSSH-format interop file between the read and the atomic rewrite
        // can be lost. Heimdall's trust store is the source of truth; this file
        // is only an export convenience.
        var existingLines = File.Exists(path)
            ? File.ReadAllLines(path, Encoding.UTF8).ToList()
            : [];

        Dictionary<string, List<string>> writableEntries = CollectExportLines(
            out HashSet<(string Key, string Fingerprint)> writtenPins,
            out List<(string Key, string Fingerprint)> unwritablePins,
            out int skipped,
            out int conflicting);
        HashSet<(string Key, string Fingerprint)> approvedUnwritable = [.. unwritablePins];
        approvedUnwritable.ExceptWith(writtenPins);
        HashSet<(string Key, string Fingerprint)> keptInFile = [];

        var written = new HashSet<string>(StringComparer.Ordinal);
        int writtenCount = 0;
        var output = new List<string>();
        var preserved = 0;

        foreach (var line in existingLines)
        {
            // A line is rewritten only when every host token on it is a managed host.
            // A line that also names hosts Heimdall does not manage is kept verbatim so
            // those hosts survive the export; the managed entries are appended below.
            IReadOnlyList<string> managedKeys = FindFullyManagedHostKeys(line, writableEntries);
            if (managedKeys.Count == 0)
            {
                Keep(line, KnownHostsParser.Parse(line).Entries);
                continue;
            }

            IReadOnlyList<KnownHostsRawEntry> entries = KnownHostsParser.Parse(line).Entries;
            List<KnownHostsRawEntry> retained = entries
                .Where((entry, index) => IsRetained(entry, managedKeys[index]))
                .ToList();
            if (retained.Count == entries.Count)
            {
                Keep(line, entries);
                continue;
            }

            foreach (string matchedKey in managedKeys)
            {
                WriteHost(matchedKey);
            }

            // A line shared with a rewritten host is split: the others keep their key.
            foreach (KnownHostsRawEntry entry in retained)
            {
                Keep(ExportLine(entry.Host, entry.Port, entry.KeyType, Convert.ToBase64String(entry.Base64Key)), [entry]);
            }
        }

        foreach (string key in writableEntries.Keys.Order(StringComparer.Ordinal))
        {
            WriteHost(key);
        }

        // A key the file already holds is not missing from it.
        skipped -= unwritablePins.Count(keptInFile.Contains);
        WriteAtomic(path, string.Join(Environment.NewLine, output) + Environment.NewLine);
        return new KnownHostsExportReport(writtenCount, preserved, skipped, conflicting);

        void Keep(string line, IReadOnlyList<KnownHostsRawEntry> entries)
        {
            output.Add(line);
            preserved++;
            foreach (KnownHostsRawEntry entry in entries)
            {
                keptInFile.Add((HostKeyFormats.MakeKey(entry.Host, entry.Port), Fingerprint(entry)));
            }
        }

        // An existing line of a managed host stays when the export has nothing to put in its
        // place and the key is not revoked, or when it holds an approved key that cannot be written.
        bool IsRetained(KnownHostsRawEntry entry, string key)
        {
            string fingerprint = Fingerprint(entry);
            return writableEntries[key].Count == 0
                ? !_trustService.IsRevoked(entry.Host, entry.Port, fingerprint)
                : approvedUnwritable.Contains((key, fingerprint));
        }

        static string Fingerprint(KnownHostsRawEntry entry)
            => HostKeyFormats.ComputeSha256Fingerprint(entry.Base64Key);

        void WriteHost(string key)
        {
            if (written.Add(key))
            {
                output.AddRange(writableEntries[key]);
                writtenCount += writableEntries[key].Count;
            }
        }
    }

    /// <summary>
    /// Every approved key as known_hosts lines, grouped by the host field of the line, which is
    /// what an existing line is matched on: a pin filed under a bracketed address and one filed
    /// under the bare address share it. One line per key type, the primary pin first in line for
    /// it, ordered by type so that two exports of the same store give the same file.
    /// </summary>
    private Dictionary<string, List<string>> CollectExportLines(
        out HashSet<(string Key, string Fingerprint)> writtenPins,
        out List<(string Key, string Fingerprint)> unwritablePins,
        out int skipped,
        out int conflicting)
    {
        writtenPins = [];
        unwritablePins = [];
        skipped = 0;
        conflicting = 0;
        Dictionary<string, SortedDictionary<string, (string Line, string Fingerprint)>> hosts =
            new(StringComparer.Ordinal);
        foreach ((string hostPort, HostKeyEntry entry, bool _) in _trustService.GetAllAlgorithmEntries()
            .OrderBy(static pin => pin.IsAdditional)
            .ThenBy(static pin => pin.HostPort, StringComparer.Ordinal))
        {
            if (!TryExportLine(hostPort, entry, out string key, out string line))
            {
                skipped++;
                if (TryReadExportHost(hostPort, out string pinHost, out int pinPort))
                {
                    string pinKey = HostKeyFormats.MakeKey(pinHost, pinPort);
                    if (!_trustService.IsRevoked(pinHost, pinPort, entry.Fingerprint))
                    {
                        unwritablePins.Add((pinKey, entry.Fingerprint));
                    }
                    else if (!hosts.ContainsKey(pinKey))
                    {
                        // Its line must go even when the host has no key to write.
                        hosts[pinKey] = new(StringComparer.Ordinal);
                    }
                }

                continue;
            }

            // The host is managed even when nothing is written for it, so that its old lines go.
            if (!hosts.TryGetValue(key, out SortedDictionary<string, (string Line, string Fingerprint)>? byType))
            {
                hosts[key] = byType = new(StringComparer.Ordinal);
            }

            // A revoked key is no longer approved: ssh must not be told to accept it.
            TryReadExportHost(hostPort, out string host, out int port);
            if (_trustService.IsRevoked(host, port, entry.Fingerprint))
            {
                continue;
            }

            if (!byType.TryAdd(KnownHostsParser.CanonicalizeKeyType(entry.Algorithm), (line, entry.Fingerprint))
                && !string.Equals(
                    byType[KnownHostsParser.CanonicalizeKeyType(entry.Algorithm)].Fingerprint,
                    entry.Fingerprint,
                    StringComparison.Ordinal))
            {
                conflicting++;
            }
        }

        writtenPins = hosts
            .SelectMany(static pair => pair.Value.Values.Select(written => (pair.Key, written.Fingerprint)))
            .ToHashSet();
        return hosts.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value.Values.Select(static written => written.Line).ToList(),
            StringComparer.Ordinal);
    }

    private void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = Path.Combine(directory ?? string.Empty, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        _writeAllText(temp, content);

        if (File.Exists(path))
        {
            File.Replace(temp, path, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temp, path);
        }
    }

    /// <summary>
    /// Returns the managed <c>host:port</c> keys of a known_hosts line when every host token
    /// on the line maps to a managed entry, and an empty list otherwise. The parser emits one
    /// entry per clear or hashed token and a diagnostic per token it cannot represent, so a
    /// line with any diagnostic, any hashed token or any unmanaged host is not fully managed.
    /// </summary>
    private static IReadOnlyList<string> FindFullyManagedHostKeys(
        string line,
        IReadOnlyDictionary<string, List<string>> entries)
    {
        KnownHostsParseResult parsed = KnownHostsParser.Parse(line);
        if (parsed.Diagnostics.Count > 0 || parsed.Entries.Count == 0)
        {
            return [];
        }

        List<string> keys = new List<string>(parsed.Entries.Count);
        foreach (KnownHostsRawEntry entry in parsed.Entries)
        {
            if (entry.IsHashedHost)
            {
                return [];
            }

            string key = HostKeyFormats.MakeKey(entry.Host, entry.Port);
            if (!entries.ContainsKey(key))
            {
                return [];
            }

            keys.Add(key);
        }

        return keys;
    }

    private static bool TryExportLine(string hostPort, HostKeyEntry entry, out string key, out string line)
    {
        key = string.Empty;
        line = string.Empty;
        if (string.IsNullOrWhiteSpace(entry.PublicKeyBase64)
            || !TryReadExportHost(hostPort, out string host, out int port)
            || host.StartsWith("|1|", StringComparison.Ordinal))
        {
            return false;
        }

        key = HostKeyFormats.MakeKey(host, port);
        line = ExportLine(host, port, entry.Algorithm, entry.PublicKeyBase64);
        return true;
    }

    private static string ExportLine(string host, int port, string algorithm, string publicKeyBase64)
    {
        string hostField = port == 22 ? host : $"[{host}]:{port}";
        return $"{hostField} {algorithm} {publicKeyBase64}";
    }

    /// <summary>
    /// The bare host and port of a stored key. A host name that was itself bracketed gives
    /// <c>[[address]]:port</c>, which OpenSSH would not read back with its own brackets kept.
    /// </summary>
    private static bool TryReadExportHost(string hostPort, out string host, out int port)
    {
        if (!hostPort.StartsWith("[[", StringComparison.Ordinal))
        {
            return HostKeyFormats.TryParseKey(hostPort, out host, out port);
        }

        HostKeyFormats.ParseStoredKey(hostPort, out host, out port);
        if (host.Length < 2 || host[0] != '[' || host[^1] != ']')
        {
            // A damaged key: TryParseKey keeps reading it as it always has.
            return HostKeyFormats.TryParseKey(hostPort, out host, out port);
        }

        host = host[1..^1];
        return port is >= 1 and <= 65535;
    }
}
