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

using System.IO;
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Services.Import;

/// <summary>
/// Reads, classifies, and imports trusted SSH host fingerprints from known_hosts.
/// </summary>
public sealed class KnownHostsImporter
{
    private const string UnknownAlgorithm = "unknown";

    /// <summary>
    /// The most hashes the comparison of the hashed entries of a file with the plain ones may compute
    /// (one HMAC per spelling of each plain host and each hashed entry): past it the hashed rows are refused.
    /// </summary>
    private const long HashedCrossCheckBudget = 4_000_000;

    private readonly IConfigManager _config;
    private readonly IHostKeyTrustService _hostKeyTrustService;

    [ActivatorUtilitiesConstructor]
    public KnownHostsImporter(IConfigManager config, IHostKeyTrustService hostKeyTrustService)
    {
        _config = config;
        _hostKeyTrustService = hostKeyTrustService;
    }

    public KnownHostsImporter(IConfigManager config, HostKeyStore hostKeyStore)
        : this(config, new HostKeyTrustService(hostKeyStore))
    {
    }

    public async Task<KnownHostsParseResult> ParseFileAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return await Task.Run(() => ParseFileStreaming(filePath), ct).ConfigureAwait(false);
    }

    private static KnownHostsParseResult ParseFileStreaming(string filePath)
    {
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length > KnownHostsParser.MaxFileSizeBytes)
            {
                FileLogger.Warn(
                    $"known_hosts import refused: file '{filePath}' exceeds {KnownHostsParser.MaxFileSizeBytes} bytes ({fileInfo.Length} bytes).");

                return new KnownHostsParseResult(
                    Entries: [],
                    Diagnostics:
                    [
                        new KnownHostsImportDiagnostic(
                            KnownHostsDiagnosticLevel.Warning,
                            SourceLineNumber: 0,
                            Code: KnownHostsDiagnosticCode.FileTooLarge,
                            Context: $"{fileInfo.Length} bytes")
                    ]);
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var content = reader.ReadToEnd();
            return KnownHostsParser.Parse(content);
        }
        catch (IOException ex)
        {
            FileLogger.Warn($"known_hosts import skipped: I/O error reading '{filePath}': {ex.GetType().Name} 0x{ex.HResult:X8}");
            return EmptyResultWithReadError(ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            FileLogger.Warn($"known_hosts import skipped: access denied to '{filePath}': {ex.GetType().Name} 0x{ex.HResult:X8}");
            return EmptyResultWithReadError(ex);
        }
        catch (DecoderFallbackException ex)
        {
            FileLogger.Warn($"known_hosts import skipped: decoding error in '{filePath}': {ex.GetType().Name} 0x{ex.HResult:X8}");
            return EmptyResultWithReadError(ex);
        }
    }

    private static KnownHostsParseResult EmptyResultWithReadError(Exception ex)
    {
        return new KnownHostsParseResult(
            Entries: [],
            Diagnostics:
            [
                new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    SourceLineNumber: 0,
                    Code: KnownHostsDiagnosticCode.FileReadError,
                    Context: ex.Message)
            ]);
    }

    public async Task<KnownHostsImportPreview> BuildPreviewAsync(
        KnownHostsParseResult parseResult,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        ct.ThrowIfCancellationRequested();
        var settings = await _config.LoadSettingsAsync().ConfigureAwait(false);
        var diagnostics = parseResult.Diagnostics.ToList();

        var candidates = parseResult.Entries
            .Select(entry => new KnownHostsImportCandidate
            {
                Host = entry.Host,
                Port = entry.Port,
                Fingerprint = HostKeyFormats.ComputeSha256Fingerprint(entry.Base64Key),
                Algorithm = entry.KeyType,
                PublicKeyBase64 = Convert.ToBase64String(entry.Base64Key),
                SourceLineNumber = entry.SourceLineNumber
            })
            .ToList();

        var classification = Classify(candidates, settings, diagnostics);
        var rows = classification.Decisions
            .Select(decision => new KnownHostsPreviewRow(
                decision.Candidate,
                decision.Status,
                decision.ExistingFingerprint,
                decision.ExistingHostPort,
                decision.BudgetRefused,
                decision.HeldOnlyByUnattachedHashedPin))
            .ToList();

        return new KnownHostsImportPreview(
            rows,
            diagnostics,
            parseResult.PolicyEntries,
            BuildRuleRows(parseResult.PolicyEntries));
    }

    /// <summary>
    /// The one classifier of the preview and of the import. A host is one host whatever its spelling
    /// (case, trailing dot, IPv6 form): candidates are grouped by the canonical host and key type, a host
    /// listed with two different keys of the same type is a conflict, and so is a host whose stored keys
    /// (every spelling, additional pins included) hold another key of a conflicting type. Hashed entries
    /// are compared with the plain ones through their hash.
    /// </summary>
    private Classification Classify(
        IReadOnlyList<KnownHostsImportCandidate> candidates,
        AppSettings settings,
        List<KnownHostsImportDiagnostic> diagnostics)
    {
        var storedPlain = BuildStoredPlain(settings);
        var decisions = new List<Decision>();

        var groups = candidates
            .Select((candidate, index) => new IndexedCandidate(index, candidate))
            .GroupBy(
                item => (
                    HostKey: HostKeyHostName.CanonicalKey(item.Candidate.Host, item.Candidate.Port),
                    Algorithm: KnownHostsParser.CanonicalizeKeyType(item.Candidate.Algorithm)),
                EqualityComparer<(string HostKey, string Algorithm)>.Default);

        foreach (var group in groups)
        {
            var ordered = group.OrderBy(item => item.Index).ToList();
            var distinctFingerprints = ordered
                .Select(item => item.Candidate.Fingerprint)
                .Distinct(StringComparer.Ordinal)
                .Count();

            if (distinctFingerprints == 1)
            {
                var primary = ordered[0].Candidate;
                foreach (var duplicate in ordered.Skip(1))
                {
                    diagnostics.Add(new KnownHostsImportDiagnostic(
                        KnownHostsDiagnosticLevel.Info,
                        duplicate.Candidate.SourceLineNumber,
                        KnownHostsDiagnosticCode.DuplicateFingerprintInSourceMerged));
                }

                decisions.Add(new Decision(primary, group.Key.HostKey, group.Key.Algorithm));
                continue;
            }

            diagnostics.Add(new KnownHostsImportDiagnostic(
                KnownHostsDiagnosticLevel.Warning,
                ordered[0].Candidate.SourceLineNumber,
                KnownHostsDiagnosticCode.IntraFileFingerprintConflict,
                DescribeCandidates(ordered.Select(item => item.Candidate))));

            foreach (var item in ordered)
            {
                decisions.Add(new Decision(item.Candidate, group.Key.HostKey, group.Key.Algorithm)
                {
                    Status = KnownHostsCandidateStatus.Conflict
                });
            }
        }

        MarkConflictsAcrossKeyTypes(decisions, diagnostics);

        foreach (var decision in decisions.Where(item => item.Status != KnownHostsCandidateStatus.Conflict))
        {
            if (decision.IsHashed)
            {
                ResolveHashedAgainstStore(decision, settings);
            }
            else
            {
                ResolvePlainAgainstStore(decision, storedPlain);
            }
        }

        CrossCheckHashed(decisions, storedPlain, diagnostics);

        // A row still new is asked the import's own revoked check (one rule: the trust service answers it),
        // so a key the import would refuse as revoked is never offered as new.
        foreach (var decision in decisions.Where(static decision =>
                     !decision.Dropped
                     && !decision.BudgetRefused
                     && decision.Status == KnownHostsCandidateStatus.New))
        {
            if (_hostKeyTrustService.WouldImportBeRefusedAsRevoked(
                    decision.Candidate.Host,
                    decision.Candidate.Port,
                    decision.Candidate.Fingerprint))
            {
                decision.Status = KnownHostsCandidateStatus.Revoked;
            }
        }

        // A hashed row is judged only now: the comparison with the plain entries above has the last word on
        // a row it refuses or merges, and only a row still new is looked at for an unattached hashed pin.
        foreach (var decision in decisions.Where(static decision =>
                     decision.IsHashed
                     && !decision.Dropped
                     && !decision.BudgetRefused
                     && decision.Status == KnownHostsCandidateStatus.New))
        {
            MarkIfHeldOnlyByUnattachedHashedPin(decision);
        }

        decisions.RemoveAll(static decision => decision.Dropped);
        return new Classification(decisions, storedPlain);
    }

    /// <summary>
    /// Two different keys listed for one host under key types that cannot be told apart (an unknown or
    /// unsupported type against any other) are a conflict, whichever way the host is spelled.
    /// </summary>
    private static void MarkConflictsAcrossKeyTypes(List<Decision> decisions, List<KnownHostsImportDiagnostic> diagnostics)
    {
        foreach (var hostGroup in decisions.GroupBy(static decision => decision.CanonicalHost, StringComparer.Ordinal))
        {
            var members = hostGroup.ToList();
            if (members.Count < 2)
            {
                continue;
            }

            var newlyConflicting = new List<Decision>();
            for (var i = 0; i < members.Count; i++)
            {
                for (var j = i + 1; j < members.Count; j++)
                {
                    var first = members[i];
                    var second = members[j];
                    if (string.Equals(first.Candidate.Fingerprint, second.Candidate.Fingerprint, StringComparison.Ordinal)
                        || !KnownHostsParser.KeyTypesConflict(first.Algorithm, second.Algorithm))
                    {
                        continue;
                    }

                    foreach (var member in new[] { first, second })
                    {
                        if (member.Status != KnownHostsCandidateStatus.Conflict)
                        {
                            member.Status = KnownHostsCandidateStatus.Conflict;
                            newlyConflicting.Add(member);
                        }
                    }
                }
            }

            if (newlyConflicting.Count > 0)
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    newlyConflicting.Min(static decision => decision.Candidate.SourceLineNumber),
                    KnownHostsDiagnosticCode.IntraFileFingerprintConflict,
                    DescribeCandidates(members.Select(static decision => decision.Candidate))));
            }
        }
    }

    private static string DescribeCandidates(IEnumerable<KnownHostsImportCandidate> candidates)
    {
        var list = candidates.ToList();
        var spellings = list
            .Select(static candidate => HostKeyFormats.MakeKey(candidate.Host, candidate.Port))
            .Distinct(StringComparer.Ordinal);
        var lines = list
            .Select(static candidate => candidate.SourceLineNumber)
            .Distinct()
            .OrderBy(static line => line);
        return $"{string.Join(", ", spellings)} ({string.Join(", ", lines)})";
    }

    /// <summary>
    /// Every plain trusted key (primaries, additional pins and orphans, store and settings) by the
    /// canonical host it belongs to. A settings entry of the legacy fingerprint-only list counts, as a key
    /// of unknown type, only while neither the metadata list nor the store holds the same host key.
    /// </summary>
    private Dictionary<string, List<StoredPin>> BuildStoredPlain(AppSettings settings)
    {
        var pins = new Dictionary<string, List<StoredPin>>(StringComparer.Ordinal);
        var storePrimaryKeys = new HashSet<string>(StringComparer.Ordinal);

        void Add(string hostPort, string fingerprint, string? algorithm)
        {
            if (string.IsNullOrWhiteSpace(fingerprint) || IsHashedStoredKey(hostPort))
            {
                return;
            }

            var canonical = HostKeyHostName.CanonicalKeyOfStored(hostPort);
            if (!pins.TryGetValue(canonical, out var list))
            {
                list = [];
                pins[canonical] = list;
            }

            var pin = new StoredPin(
                hostPort,
                fingerprint,
                string.IsNullOrWhiteSpace(algorithm) ? UnknownAlgorithm : KnownHostsParser.CanonicalizeKeyType(algorithm));
            if (!list.Contains(pin))
            {
                list.Add(pin);
            }
        }

        foreach (var (hostPort, entry, isAdditional) in _hostKeyTrustService.GetAllAlgorithmEntries())
        {
            if (!isAdditional)
            {
                storePrimaryKeys.Add(hostPort);
            }

            Add(hostPort, entry.Fingerprint, entry.Algorithm);
        }

        foreach (var (hostPort, entry) in settings.TrustedHostKeysV2)
        {
            Add(hostPort, entry.Fingerprint, entry.Algorithm);
        }

        foreach (var (compositeKey, entry) in settings.TrustedHostKeysAdditional)
        {
            var separator = compositeKey.LastIndexOf('|');
            if (separator > 0)
            {
                Add(compositeKey[..separator], entry.Fingerprint, entry.Algorithm);
            }
        }

        foreach (var (hostPort, fingerprint) in settings.TrustedHostKeys)
        {
            if (!settings.TrustedHostKeysV2.ContainsKey(hostPort) && !storePrimaryKeys.Contains(hostPort))
            {
                Add(hostPort, fingerprint, UnknownAlgorithm);
            }
        }

        return pins;
    }

    private static bool IsHashedStoredKey(string hostPort)
        => HostKeyFormats.TryParseKey(hostPort, out var host, out _) && KnownHostsHash.IsHashedToken(host);

    /// <summary>
    /// Decides a plain candidate against the stored keys of its host under every spelling: another key of a
    /// conflicting type is a conflict (whatever spelling it is stored under), so is a host whose stored
    /// spellings disagree among themselves, the same key is already trusted, anything else is new.
    /// </summary>
    private void ResolvePlainAgainstStore(Decision decision, Dictionary<string, List<StoredPin>> storedPlain)
    {
        var candidate = decision.Candidate;
        var exactKey = HostKeyFormats.MakeKey(candidate.Host, candidate.Port);

        if (storedPlain.TryGetValue(decision.CanonicalHost, out var pins))
        {
            var ordered = pins
                .OrderBy(pin => string.Equals(pin.HostPort, exactKey, StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(static pin => pin.HostPort, StringComparer.Ordinal)
                .ToList();

            var conflicting = ordered.FirstOrDefault(pin =>
                !string.Equals(pin.Fingerprint, candidate.Fingerprint, StringComparison.Ordinal)
                && KnownHostsParser.KeyTypesConflict(pin.Algorithm, decision.Algorithm));
            if (conflicting is not null)
            {
                MarkConflict(decision, conflicting.Fingerprint, conflicting.HostPort, exactKey);
                return;
            }

            var disagreeing = _hostKeyTrustService.FindSpellingConflict(
                candidate.Host,
                candidate.Port,
                candidate.Fingerprint,
                decision.Algorithm);
            if (disagreeing is not null)
            {
                var holder = ordered.FirstOrDefault(pin =>
                    string.Equals(pin.Fingerprint, disagreeing, StringComparison.Ordinal));
                MarkConflict(decision, disagreeing, holder?.HostPort, exactKey);
                return;
            }

            if (ordered.Any(pin => string.Equals(pin.Fingerprint, candidate.Fingerprint, StringComparison.Ordinal)))
            {
                decision.Status = KnownHostsCandidateStatus.Existing;
                decision.ExistingFingerprint = candidate.Fingerprint;
                return;
            }
        }

        // A hashed known_hosts entry of the store that stands for this host (the settings never hold it).
        var hashedEntry = string.IsNullOrWhiteSpace(decision.Algorithm)
            ? _hostKeyTrustService.GetEntry(candidate.Host, candidate.Port)
            : _hostKeyTrustService.GetEntry(candidate.Host, candidate.Port, decision.Algorithm);
        if (hashedEntry is not null)
        {
            if (string.Equals(hashedEntry.Fingerprint, candidate.Fingerprint, StringComparison.Ordinal))
            {
                decision.Status = KnownHostsCandidateStatus.Existing;
                decision.ExistingFingerprint = hashedEntry.Fingerprint;
            }
            else
            {
                MarkConflict(decision, hashedEntry.Fingerprint, null, exactKey);
            }

            return;
        }

        MarkIfHeldOnlyByUnattachedHashedPin(decision);
    }

    /// <summary>
    /// A key that only a pin under a hashed token with no main key holds is not trusted, so it is neither
    /// "already trusted" nor new: it is a refused conflict with no stored key to show, to be confirmed on the
    /// first connection. Nothing is written for it.
    /// </summary>
    private void MarkIfHeldOnlyByUnattachedHashedPin(Decision decision)
    {
        var candidate = decision.Candidate;
        if (!_hostKeyTrustService.IsHeldOnlyByUnattachedHashedPin(
                candidate.Host,
                candidate.Port,
                candidate.Fingerprint,
                candidate.Algorithm))
        {
            return;
        }

        decision.Status = KnownHostsCandidateStatus.Conflict;
        decision.ExistingFingerprint = null;
        decision.ExistingHostPort = null;
        decision.HeldOnlyByUnattachedHashedPin = true;
    }

    private void ResolveHashedAgainstStore(Decision decision, AppSettings settings)
    {
        var candidate = decision.Candidate;
        var stored = ResolveStoredFingerprint(settings, candidate.Host, candidate.Port, decision.Algorithm);
        if (stored is null)
        {
            return;
        }

        if (string.Equals(stored, candidate.Fingerprint, StringComparison.Ordinal))
        {
            decision.Status = KnownHostsCandidateStatus.Existing;
            decision.ExistingFingerprint = stored;
        }
        else
        {
            MarkConflict(decision, stored, null, HostKeyFormats.MakeKey(candidate.Host, candidate.Port));
        }
    }

    private static void MarkConflict(Decision decision, string existingFingerprint, string? existingHostPort, string exactKey)
    {
        decision.Status = KnownHostsCandidateStatus.Conflict;
        decision.HeldOnlyByUnattachedHashedPin = false;
        decision.ExistingFingerprint = existingFingerprint;
        decision.ExistingHostPort = existingHostPort is not null
            && !string.Equals(existingHostPort, exactKey, StringComparison.Ordinal)
                ? existingHostPort
                : null;
    }

    private static bool StoredTargetIsRelevant(List<StoredPin> pins, Decision hashedDecision)
        => pins.Any(pin =>
            !string.Equals(pin.Fingerprint, hashedDecision.Candidate.Fingerprint, StringComparison.Ordinal)
            && KnownHostsParser.KeyTypesConflict(pin.Algorithm, hashedDecision.Algorithm));

    /// <summary>
    /// A hashed entry names its host only through a hash, so it is compared with the plain entries (of the
    /// file and of the store) by hashing each plain host the way OpenSSH does. Two different keys for one
    /// host are a conflict, the same key twice is merged into the plain entry. Bounded: past
    /// <see cref="HashedCrossCheckBudget"/> hashes the hashed rows are not compared and are refused.
    /// </summary>
    private static void CrossCheckHashed(
        List<Decision> decisions,
        Dictionary<string, List<StoredPin>> storedPlain,
        List<KnownHostsImportDiagnostic> diagnostics)
    {
        var hashed = decisions
            .Where(static decision => decision.IsHashed && decision.Status == KnownHostsCandidateStatus.New)
            .ToList();
        if (hashed.Count == 0)
        {
            return;
        }

        var textCache = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> TextsOf(string host, int port)
        {
            var key = HostKeyFormats.MakeKey(host, port);
            if (!textCache.TryGetValue(key, out var texts))
            {
                texts = KnownHostsHash.HashedTexts(host, port);
                textCache[key] = texts;
            }

            return texts;
        }

        var inFileTargets = decisions
            .Where(static decision => !decision.IsHashed)
            .Select(decision => (Decision: decision, TextCount: TextsOf(decision.Candidate.Host, decision.Candidate.Port).Count))
            .ToList();
        var storedTargets = new List<(string Host, int Port, List<StoredPin> Pins, int TextCount)>();
        foreach (var (canonicalKey, pins) in storedPlain)
        {
            if (HostKeyFormats.TryParseKey(canonicalKey, out var storedHost, out var storedPort))
            {
                storedTargets.Add((storedHost, storedPort, pins, TextsOf(storedHost, storedPort).Count));
            }
        }

        // First pass: how many hashes the comparison would take, without building the pairs. It stops as soon as
        // the budget is exceeded, so the cost of this pass is bounded too.
        long estimate = 0;
        var overBudget = false;
        foreach (var hashedDecision in hashed)
        {
            foreach (var target in inFileTargets)
            {
                if (KnownHostsParser.KeyTypesConflict(target.Decision.Algorithm, hashedDecision.Algorithm))
                {
                    estimate += target.TextCount;
                    if (estimate > HashedCrossCheckBudget)
                    {
                        overBudget = true;
                        break;
                    }
                }
            }

            if (overBudget)
            {
                break;
            }

            foreach (var target in storedTargets)
            {
                if (StoredTargetIsRelevant(target.Pins, hashedDecision))
                {
                    estimate += target.TextCount;
                    if (estimate > HashedCrossCheckBudget)
                    {
                        overBudget = true;
                        break;
                    }
                }
            }

            if (overBudget)
            {
                break;
            }
        }

        if (overBudget)
        {
            diagnostics.Add(new KnownHostsImportDiagnostic(
                KnownHostsDiagnosticLevel.Warning,
                SourceLineNumber: 0,
                KnownHostsDiagnosticCode.HashedCrossCheckSkipped,
                HashedCrossCheckBudget.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            foreach (var hashedDecision in hashed)
            {
                hashedDecision.Status = KnownHostsCandidateStatus.Conflict;
                hashedDecision.HeldOnlyByUnattachedHashedPin = false;
                hashedDecision.BudgetRefused = true;
            }

            return;
        }

        var pairs = new List<(Decision Hashed, Decision? InFile, (string Host, int Port, List<StoredPin> Pins)? Stored)>();
        foreach (var hashedDecision in hashed)
        {
            foreach (var target in inFileTargets)
            {
                if (KnownHostsParser.KeyTypesConflict(target.Decision.Algorithm, hashedDecision.Algorithm))
                {
                    pairs.Add((hashedDecision, target.Decision, null));
                }
            }

            foreach (var target in storedTargets)
            {
                if (StoredTargetIsRelevant(target.Pins, hashedDecision))
                {
                    pairs.Add((hashedDecision, null, (target.Host, target.Port, target.Pins)));
                }
            }
        }

        foreach (var (hashedDecision, inFile, stored) in pairs)
        {
            if (hashedDecision.Dropped || hashedDecision.Status != KnownHostsCandidateStatus.New)
            {
                continue;
            }

            var token = hashedDecision.Candidate.Host;
            if (inFile is not null)
            {
                if (!KnownHostsHash.MatchesAny(token, TextsOf(inFile.Candidate.Host, inFile.Candidate.Port)))
                {
                    continue;
                }

                if (string.Equals(inFile.Candidate.Fingerprint, hashedDecision.Candidate.Fingerprint, StringComparison.Ordinal))
                {
                    hashedDecision.Dropped = true;
                    diagnostics.Add(new KnownHostsImportDiagnostic(
                        KnownHostsDiagnosticLevel.Info,
                        hashedDecision.Candidate.SourceLineNumber,
                        KnownHostsDiagnosticCode.DuplicateFingerprintInSourceMerged));
                    continue;
                }

                hashedDecision.Status = KnownHostsCandidateStatus.Conflict;
                hashedDecision.HeldOnlyByUnattachedHashedPin = false;
                inFile.Status = KnownHostsCandidateStatus.Conflict;
                inFile.HeldOnlyByUnattachedHashedPin = false;
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    Math.Min(hashedDecision.Candidate.SourceLineNumber, inFile.Candidate.SourceLineNumber),
                    KnownHostsDiagnosticCode.IntraFileFingerprintConflict,
                    DescribeCandidates([inFile.Candidate, hashedDecision.Candidate])));
                continue;
            }

            if (stored is { } storedTarget
                && KnownHostsHash.MatchesAny(token, TextsOf(storedTarget.Host, storedTarget.Port)))
            {
                var pin = storedTarget.Pins.First(pin =>
                    !string.Equals(pin.Fingerprint, hashedDecision.Candidate.Fingerprint, StringComparison.Ordinal)
                    && KnownHostsParser.KeyTypesConflict(pin.Algorithm, hashedDecision.Algorithm));
                hashedDecision.Status = KnownHostsCandidateStatus.Conflict;
                hashedDecision.HeldOnlyByUnattachedHashedPin = false;
                hashedDecision.ExistingFingerprint = pin.Fingerprint;
                hashedDecision.ExistingHostPort = pin.HostPort;
            }
        }
    }

    /// <summary>
    /// Lists the rules of the file for the import dialog. Nothing is applied here: each row is a
    /// decision the user takes. A CA that the same file also revokes is flagged and cannot be chosen.
    /// </summary>
    private List<KnownHostsPreviewRule> BuildRuleRows(KnownHostsPolicyEntries? policyEntries)
    {
        var rules = new List<KnownHostsPreviewRule>();
        if (policyEntries is null)
        {
            return rules;
        }

        var storedCertAuthorities = _hostKeyTrustService.GetCertAuthorities()
            .Select(static r => RuleKey(r.HostPatterns, r.Fingerprint))
            .ToHashSet(StringComparer.Ordinal);
        var storedRevoked = _hostKeyTrustService.GetRevokedKeys()
            .Select(static r => RuleKey(r.HostPatterns, r.Fingerprint))
            .ToHashSet(StringComparer.Ordinal);
        var revokedFingerprints = policyEntries.RevokedKeys
            .Select(static r => r.Fingerprint.Trim())
            .Concat(_hostKeyTrustService.GetRevokedKeys().Select(static r => r.Fingerprint.Trim()))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var ca in policyEntries.CertAuthorities)
        {
            var status = storedCertAuthorities.Contains(RuleKey(ca.HostPatterns, ca.CaFingerprint))
                ? KnownHostsRuleStatus.Existing
                : revokedFingerprints.Contains(ca.CaFingerprint.Trim())
                    ? KnownHostsRuleStatus.AlsoRevoked
                    : KnownHostsRuleStatus.New;
            rules.Add(new KnownHostsPreviewRule(
                KnownHostsRuleKind.CertAuthority,
                ca.HostPatterns,
                ca.KeyType,
                ca.CaFingerprint,
                ca.SourceLineNumber,
                status,
                ca,
                null));
        }

        foreach (var revoked in policyEntries.RevokedKeys)
        {
            var status = storedRevoked.Contains(RuleKey(revoked.HostPatterns, revoked.Fingerprint))
                ? KnownHostsRuleStatus.Existing
                : KnownHostsRuleStatus.New;
            rules.Add(new KnownHostsPreviewRule(
                KnownHostsRuleKind.Revoked,
                revoked.HostPatterns,
                revoked.KeyType,
                revoked.Fingerprint,
                revoked.SourceLineNumber,
                status,
                null,
                revoked));
        }

        return rules;
    }

    private static string RuleKey(string hostPatterns, string fingerprint)
        => $"{hostPatterns.Trim()}|{fingerprint.Trim()}";

    public Task<KnownHostsImportOutcome> ImportSelectedAsync(
        IReadOnlyList<KnownHostsImportCandidate> selected,
        CancellationToken ct = default)
        => ImportSelectedAsync(selected, policyEntries: null, ct);

    public async Task<KnownHostsImportOutcome> ImportSelectedAsync(
        IReadOnlyList<KnownHostsImportCandidate> selected,
        KnownHostsPolicyEntries? policyEntries,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selected);

        ct.ThrowIfCancellationRequested();
        var settings = await _config.LoadSettingsAsync().ConfigureAwait(false);
        var classification = Classify(selected, settings, []);

        var toPersistPrimary = new List<(string Key, KnownHostsImportCandidate Candidate)>();
        var toPersistAdditional = new List<(string CompositeKey, KnownHostsImportCandidate Candidate)>();
        var claimedPrimaryHosts = new HashSet<string>(StringComparer.Ordinal);
        var skippedExisting = 0;
        var skippedConflict = 0;

        foreach (var decision in classification.Decisions)
        {
            if (decision.Status == KnownHostsCandidateStatus.Existing)
            {
                skippedExisting++;
                continue;
            }

            // A Revoked row reaches this count only when a revocation is added between the preview and the import, because the dialog never lets one be ticked.
            if (decision.Status is KnownHostsCandidateStatus.Conflict or KnownHostsCandidateStatus.Revoked)
            {
                skippedConflict++;
                continue;
            }

            var candidate = decision.Candidate;

            // Every persisted key is the one the store writes: the spelling of the candidate.
            var hostPortKey = HostKeyFormats.MakeKey(candidate.Host, candidate.Port);
            bool hostAlreadyHasPrimary = claimedPrimaryHosts.Contains(decision.CanonicalHost)
                || classification.StoredPlain.ContainsKey(decision.CanonicalHost)
                || settings.TrustedHostKeys.ContainsKey(hostPortKey)
                || _hostKeyTrustService.GetEntry(candidate.Host, candidate.Port) is not null;

            if (hostAlreadyHasPrimary && !string.IsNullOrWhiteSpace(decision.Algorithm))
            {
                toPersistAdditional.Add(($"{hostPortKey}|{decision.Algorithm}", candidate));
            }
            else
            {
                claimedPrimaryHosts.Add(decision.CanonicalHost);
                toPersistPrimary.Add((hostPortKey, candidate));
            }
        }

        var importedRules = 0;
        var imported = 0;
        var additionalToSave = new List<(string CompositeKey, HostKeyEntry Entry)>();
        if (toPersistPrimary.Count > 0)
        {
            await _config.MergeTrustedHostKeysAsync(
                    toPersistPrimary.Select(item => new KeyValuePair<string, string>(item.Key, item.Candidate.Fingerprint)))
                .ConfigureAwait(false);

            var refreshedSettings = await _config.LoadSettingsAsync().ConfigureAwait(false);
            var importedEntries = new List<(string Key, KnownHostsImportCandidate Candidate, DateTimeOffset ImportedAt)>();
            var rollbacks = new List<(string Key, string Fingerprint)>();
            foreach (var item in toPersistPrimary)
            {
                if (!refreshedSettings.TrustedHostKeys.TryGetValue(item.Key, out var storedFingerprint))
                {
                    continue;
                }

                if (!string.Equals(storedFingerprint, item.Candidate.Fingerprint, StringComparison.Ordinal))
                {
                    skippedConflict++;
                    continue;
                }

                var importedAt = DateTimeOffset.UtcNow;
                var result = _hostKeyTrustService.TryImportNew(
                    item.Candidate.Host,
                    item.Candidate.Port,
                    item.Candidate.Fingerprint,
                    item.Candidate.Algorithm,
                    importedAt,
                    item.Candidate.PublicKeyBase64);

                if (result.Status == HostKeyImportStatus.Imported)
                {
                    importedEntries.Add((item.Key, item.Candidate, importedAt));
                    imported++;
                    continue;
                }

                if (result.Status == HostKeyImportStatus.AlreadyTrusted)
                {
                    skippedExisting++;

                    // A concurrent trust of this very key under this very spelling owns the settings row.
                    if (!StoreHoldsKey(item.Key, item.Candidate.Fingerprint))
                    {
                        rollbacks.Add((item.Key, item.Candidate.Fingerprint));
                    }

                    continue;
                }

                // The store holds something for the host that the settings did not show (an additional
                // pin under a hashed token, a key written meanwhile): the row just merged is withdrawn, and
                // a key of a new type is still a legitimate additional pin.
                rollbacks.Add((item.Key, item.Candidate.Fingerprint));
                if (result.Status == HostKeyImportStatus.RefusedKeyTypeMismatch)
                {
                    // The key blob names another type than the label: never trusted, not even as a new key type.
                    skippedConflict++;
                    continue;
                }

                if (result.Status == HostKeyImportStatus.RefusedUnattachedHashedPin)
                {
                    // A pin under a hashed token with no main key appeared after the classification: it
                    // never trusts the key, and no connection confirmed it, so it is not trusted as a new
                    // key type either.
                    skippedConflict++;
                    continue;
                }

                var canonicalAlgo = KnownHostsParser.CanonicalizeKeyType(item.Candidate.Algorithm);
                if (_hostKeyTrustService.TrustNewAlgorithm(
                        item.Candidate.Host,
                        item.Candidate.Port,
                        item.Candidate.Fingerprint,
                        canonicalAlgo,
                        HostKeySource.ImportedKnownHosts,
                        item.Candidate.PublicKeyBase64))
                {
                    additionalToSave.Add((
                        $"{item.Key}|{canonicalAlgo}",
                        new HostKeyEntry(
                            item.Candidate.Fingerprint,
                            importedAt,
                            importedAt,
                            canonicalAlgo,
                            HostKeySource.ImportedKnownHosts)
                        {
                            PublicKeyBase64 = item.Candidate.PublicKeyBase64
                        }));
                    imported++;
                }
                else
                {
                    skippedConflict++;
                }
            }

            if (rollbacks.Count > 0)
            {
                // A concurrent writer may have put this very key under this very spelling meanwhile: its settings row stays.
                var heldKeys = rollbacks
                    .Where(item => StoreHoldsKey(item.Key, item.Fingerprint))
                    .ToHashSet();
                await _config.MergeSettingAsync(s =>
                {
                    foreach (var (key, fingerprint) in rollbacks)
                    {
                        if (heldKeys.Contains((key, fingerprint)))
                        {
                            continue;
                        }

                        if (s.TrustedHostKeysV2.TryGetValue(key, out var v2)
                            && string.Equals(v2.Fingerprint, fingerprint, StringComparison.Ordinal))
                        {
                            s.TrustedHostKeysV2.Remove(key);
                        }

                        if (s.TrustedHostKeys.TryGetValue(key, out var v1)
                            && string.Equals(v1, fingerprint, StringComparison.Ordinal))
                        {
                            s.TrustedHostKeys.Remove(key);
                        }
                    }
                }).ConfigureAwait(false);
            }

            if (importedEntries.Count > 0)
            {
                await _config.MergeSettingAsync(s =>
                {
                    foreach (var item in importedEntries)
                    {
                        s.TrustedHostKeysV2[item.Key] = new HostKeyEntry(
                            item.Candidate.Fingerprint,
                            item.ImportedAt,
                            item.ImportedAt,
                            item.Candidate.Algorithm,
                            HostKeySource.ImportedKnownHosts)
                        {
                            PublicKeyBase64 = item.Candidate.PublicKeyBase64
                        };
                        s.TrustedHostKeys[item.Key] = item.Candidate.Fingerprint;
                    }
                }).ConfigureAwait(false);
            }
        }

        if (toPersistAdditional.Count > 0)
        {
            var importedAt = DateTimeOffset.UtcNow;
            foreach (var item in toPersistAdditional)
            {
                var canonicalAlgo = KnownHostsParser.CanonicalizeKeyType(item.Candidate.Algorithm);

                // Re-classified under the current store: a key that is no longer new, a revoked key or a host
                // whose spellings disagree is refused, and nothing is written for it.
                if (!_hostKeyTrustService.TrustNewAlgorithm(
                        item.Candidate.Host,
                        item.Candidate.Port,
                        item.Candidate.Fingerprint,
                        canonicalAlgo,
                        HostKeySource.ImportedKnownHosts,
                        item.Candidate.PublicKeyBase64))
                {
                    skippedConflict++;
                    continue;
                }

                additionalToSave.Add((
                    item.CompositeKey,
                    new HostKeyEntry(
                        item.Candidate.Fingerprint,
                        importedAt,
                        importedAt,
                        canonicalAlgo,
                        HostKeySource.ImportedKnownHosts)
                    {
                        PublicKeyBase64 = item.Candidate.PublicKeyBase64
                    }));
                imported++;
            }
        }

        if (additionalToSave.Count > 0)
        {
            await _config.MergeSettingAsync(s =>
            {
                foreach (var (compositeKey, entry) in additionalToSave)
                {
                    s.TrustedHostKeysAdditional[compositeKey] = entry;
                }
            }).ConfigureAwait(false);
        }

        if (policyEntries is not null
            && (policyEntries.CertAuthorities.Count > 0 || policyEntries.RevokedKeys.Count > 0))
        {
            var knownCertAuthorities = _hostKeyTrustService.GetCertAuthorities()
                .Select(static r => RuleKey(r.HostPatterns, r.Fingerprint))
                .ToHashSet(StringComparer.Ordinal);
            var knownRevoked = _hostKeyTrustService.GetRevokedKeys()
                .Select(static r => RuleKey(r.HostPatterns, r.Fingerprint))
                .ToHashSet(StringComparer.Ordinal);
            // Ticked revocations go in first, so the CA check below sees them as well as every revocation that
            // was already in the store (possibly scoped to another host).
            foreach (var revoked in policyEntries.RevokedKeys)
            {
                _hostKeyTrustService.AddRevokedKey(revoked.HostPatterns, revoked.Fingerprint);
                if (knownRevoked.Add(RuleKey(revoked.HostPatterns, revoked.Fingerprint)))
                {
                    importedRules++;
                }
            }

            var revokedFingerprints = _hostKeyTrustService.GetRevokedKeys()
                .Select(static r => r.Fingerprint.Trim())
                .ToHashSet(StringComparer.Ordinal);

            foreach (var ca in policyEntries.CertAuthorities)
            {
                // Defence in depth: the dialog does not offer a CA whose fingerprint is revoked.
                if (revokedFingerprints.Contains(ca.CaFingerprint.Trim()))
                {
                    continue;
                }

                _hostKeyTrustService.AddCertAuthority(ca.HostPatterns, ca.CaFingerprint);
                if (knownCertAuthorities.Add(RuleKey(ca.HostPatterns, ca.CaFingerprint)))
                {
                    importedRules++;
                }
            }

            var caRules = _hostKeyTrustService.GetCertAuthorities()
                .Select(static r => new KnownHostsPolicyRuleDto(r.HostPatterns, r.Fingerprint))
                .ToList();
            var revokedRules = _hostKeyTrustService.GetRevokedKeys()
                .Select(static r => new KnownHostsPolicyRuleDto(r.HostPatterns, r.Fingerprint))
                .ToList();

            await _config.MergeSettingAsync(s =>
            {
                s.TrustedCertAuthorities = caRules;
                s.RevokedHostKeys = revokedRules;
            }).ConfigureAwait(false);
        }

        return new KnownHostsImportOutcome(imported, skippedExisting, skippedConflict, importedRules);
    }

    /// <summary>
    /// Resolves the fingerprint currently trusted for a host. The settings dictionary
    /// only answers an exact <c>host:port</c> lookup; the trust service also matches
    /// hashed known_hosts entries, which would otherwise let a plain import shadow a
    /// hashed one without a conflict.
    /// </summary>
    private string? ResolveStoredFingerprint(
        AppSettings settings,
        string host,
        int port,
        string? algorithm = null)
    {
        var hostPortKey = HostKeyFormats.MakeKey(host, port);
        var canonicalAlgo = KnownHostsParser.CanonicalizeKeyType(algorithm);

        if (!string.IsNullOrWhiteSpace(canonicalAlgo))
        {
            if (settings.TrustedHostKeysV2.TryGetValue(hostPortKey, out var v2Entry))
            {
                var storedAlgo = KnownHostsParser.CanonicalizeKeyType(v2Entry.Algorithm);
                if (string.Equals(storedAlgo, canonicalAlgo, StringComparison.Ordinal)
                    || string.Equals(storedAlgo, "unknown", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(storedAlgo))
                {
                    return v2Entry.Fingerprint;
                }

                if (settings.TrustedHostKeysAdditional.TryGetValue($"{hostPortKey}|{canonicalAlgo}", out var addEntry))
                {
                    return addEntry.Fingerprint;
                }

                return _hostKeyTrustService.GetEntry(host, port, canonicalAlgo)?.Fingerprint;
            }
        }

        if (settings.TrustedHostKeys.TryGetValue(hostPortKey, out var storedFingerprint))
        {
            return storedFingerprint;
        }

        return string.IsNullOrWhiteSpace(canonicalAlgo)
            ? _hostKeyTrustService.GetEntry(host, port)?.Fingerprint
            : _hostKeyTrustService.GetEntry(host, port, canonicalAlgo)?.Fingerprint;
    }

    /// <summary>Whether the store holds <paramref name="fingerprint"/> under exactly the key <paramref name="hostPortKey"/>.</summary>
    private bool StoreHoldsKey(string hostPortKey, string fingerprint)
        => _hostKeyTrustService.GetAllEntries().Any(item =>
            string.Equals(item.HostPort, hostPortKey, StringComparison.Ordinal)
            && string.Equals(item.Entry.Fingerprint, fingerprint, StringComparison.Ordinal));

    private sealed record IndexedCandidate(int Index, KnownHostsImportCandidate Candidate);

    private sealed record StoredPin(string HostPort, string Fingerprint, string Algorithm);

    private sealed record Classification(
        List<Decision> Decisions,
        Dictionary<string, List<StoredPin>> StoredPlain);

    /// <summary>The verdict on one candidate (or on the several lines of the file that carry the same key).</summary>
    private sealed class Decision(KnownHostsImportCandidate candidate, string canonicalHost, string algorithm)
    {
        public KnownHostsImportCandidate Candidate { get; } = candidate;

        /// <summary>The canonical <c>host:port</c> key of the host (a hashed token stays verbatim).</summary>
        public string CanonicalHost { get; } = canonicalHost;

        /// <summary>The canonical key type of the candidate.</summary>
        public string Algorithm { get; } = algorithm;

        public bool IsHashed { get; } = KnownHostsHash.IsHashedToken(candidate.Host);

        public KnownHostsCandidateStatus Status { get; set; } = KnownHostsCandidateStatus.New;

        public string? ExistingFingerprint { get; set; }

        public string? ExistingHostPort { get; set; }

        public bool Dropped { get; set; }

        /// <summary>True when the hashed comparison was skipped for lack of budget.</summary>
        public bool BudgetRefused { get; set; }

        /// <summary>True when only a pin under a hashed token with no main key holds the key (refused as a conflict).</summary>
        public bool HeldOnlyByUnattachedHashedPin { get; set; }
    }
}

/// <summary>The kind of policy rule a known_hosts line carries.</summary>
public enum KnownHostsRuleKind
{
    CertAuthority,
    Revoked
}

/// <summary>How a policy rule of the file relates to what Heimdall already holds.</summary>
public enum KnownHostsRuleStatus
{
    New,
    Existing,

    /// <summary>A <c>@cert-authority</c> rule whose key the same file also revokes.</summary>
    AlsoRevoked
}

/// <summary>
/// One <c>@cert-authority</c> or <c>@revoked</c> line offered to the user by the import dialog.
/// Exactly one of <see cref="CertAuthority"/> and <see cref="Revoked"/> is set, matching <see cref="Kind"/>.
/// </summary>
public sealed record KnownHostsPreviewRule(
    KnownHostsRuleKind Kind,
    string HostPatterns,
    string KeyType,
    string Fingerprint,
    int SourceLineNumber,
    KnownHostsRuleStatus Status,
    KnownHostsCertAuthorityEntry? CertAuthority,
    KnownHostsRevokedEntry? Revoked);

public enum KnownHostsCandidateStatus
{
    New,
    Existing,
    Conflict,

    /// <summary>The key is revoked: the import refuses it (the same check the import itself takes), so it is not selectable.</summary>
    Revoked
}

/// <param name="ExistingHostPort">
/// For a conflict with a key stored under another spelling of the host, that stored <c>host:port</c> key; else null.
/// </param>
/// <param name="HashedCrossCheckSkipped">True for a hashed row refused because the hashed comparison was over budget.</param>
/// <param name="HeldOnlyByUnattachedHashedPin">
/// True for a conflict row whose key is held only by a pin under a hashed token with no main key: there is no
/// stored key to show, and the key is confirmed on the first connection.
/// </param>
public sealed record KnownHostsPreviewRow(
    KnownHostsImportCandidate Candidate,
    KnownHostsCandidateStatus Status,
    string? ExistingFingerprint,
    string? ExistingHostPort = null,
    bool HashedCrossCheckSkipped = false,
    bool HeldOnlyByUnattachedHashedPin = false);

public sealed record KnownHostsImportPreview(
    IReadOnlyList<KnownHostsPreviewRow> Rows,
    IReadOnlyList<KnownHostsImportDiagnostic> Diagnostics,
    KnownHostsPolicyEntries? PolicyEntries = null,
    IReadOnlyList<KnownHostsPreviewRule>? Rules = null);

/// <param name="Imported">Host keys added.</param>
/// <param name="SkippedExisting">Host keys already trusted with the same fingerprint.</param>
/// <param name="SkippedConflict">Host keys that conflict with a stored or another imported key.</param>
/// <param name="ImportedRules">Policy rules (<c>@cert-authority</c> and <c>@revoked</c>) newly added.</param>
public sealed record KnownHostsImportOutcome(
    int Imported,
    int SkippedExisting,
    int SkippedConflict,
    int ImportedRules = 0);
