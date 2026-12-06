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

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Heimdall.App.Services.Import;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// A host listed under two spellings (case, trailing dot) in a known_hosts file is one host: the import
/// must never replace a trusted key, wipe a pin or write a second key for it.
/// </summary>
public sealed class KnownHostsImportSpellingTests
{
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private static readonly TimeSpan BudgetTestTimeLimit = TimeSpan.FromSeconds(20);
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Fact]
    public async Task Preview_TwoSpellingsOfOneHostWithDifferentKeys_AreBothConflicts()
    {
        var (importer, _, _, _) = Create();

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("localhost", 2222, Ed25519, 1, 3), Raw("LOCALHOST.", 2222, Ed25519, 2, 7)],
            []));

        Assert.Equal(2, preview.Rows.Count);
        Assert.All(preview.Rows, row => Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status));
        var diagnostic = Assert.Single(
            preview.Diagnostics,
            item => item.Code == KnownHostsDiagnosticCode.IntraFileFingerprintConflict);
        Assert.Contains("localhost:2222", diagnostic.Context, StringComparison.Ordinal);
        Assert.Contains("LOCALHOST.:2222", diagnostic.Context, StringComparison.Ordinal);
        Assert.Contains("3", diagnostic.Context, StringComparison.Ordinal);
        Assert.Contains("7", diagnostic.Context, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_TwoSpellingsOfOneHostWithDifferentKeys_WritesNothingAndRemovesNothing()
    {
        var (importer, config, store, service) = Create();
        var removed = 0;
        service.EntryRemoved += _ => removed++;

        var outcome = await importer.ImportSelectedAsync(
        [
            Candidate("localhost", 2222, Ed25519, 1, 3),
            Candidate("LOCALHOST.", 2222, Ed25519, 2, 7)
        ]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(2, outcome.SkippedConflict);
        Assert.Empty(store.GetAllEntries());
        Assert.Equal(0, removed);
        var settings = await config.LoadSettingsAsync();
        Assert.Empty(settings.TrustedHostKeys);
        Assert.Empty(settings.TrustedHostKeysV2);
    }

    [Fact]
    public async Task Import_AKeyStoredMeanwhileUnderAnotherSpelling_IsNeverReplacedNorKeptInTheSettings()
    {
        var (importer, config, store, _) = Create();
        config.BeforeMergeTrustedHostKeys = () => store.TrustEntry("localhost", 2222, Entry(1, Ed25519));

        var outcome = await importer.ImportSelectedAsync([Candidate("LOCALHOST.", 2222, Ed25519, 2, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(0, outcome.SkippedExisting);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Equal(Fp(1), store.GetFingerprint("localhost", 2222));
        Assert.Null(store.GetEntry("LOCALHOST.", 2222));
        var settings = await config.LoadSettingsAsync();
        Assert.False(settings.TrustedHostKeys.ContainsKey("LOCALHOST.:2222"));
        Assert.False(settings.TrustedHostKeysV2.ContainsKey("LOCALHOST.:2222"));
    }

    [Fact]
    public async Task Import_AKeyTrustedMeanwhileUnderTheSameSpelling_KeepsItsSettingsRowAndCountsAsExisting()
    {
        var (importer, config, store, _) = Create();
        config.BeforeMergeTrustedHostKeys = () =>
        {
            store.TrustEntry("LOCALHOST.", 2222, Entry(2, Ed25519));
            config.SetTrustedHostKey("LOCALHOST.:2222", Fp(2));
        };

        var outcome = await importer.ImportSelectedAsync([Candidate("LOCALHOST.", 2222, Ed25519, 2, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedExisting);
        Assert.Equal(0, outcome.SkippedConflict);
        var settings = await config.LoadSettingsAsync();
        Assert.Equal(Fp(2), settings.TrustedHostKeys["LOCALHOST.:2222"]);
    }

    [Fact]
    public async Task Preview_AHostStoredUnderTwoDisagreeingSpellings_IsAConflictWhicheverKeyTheFileHolds()
    {
        var (importer, config, store, _) = Create();
        await Seed(config, store, "WEB01.corp", 22, 1, Rsa);
        await Seed(config, store, "web01.corp", 22, 2, Rsa);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("web01.corp.", 22, Rsa, 1, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.NotNull(row.ExistingFingerprint);
    }

    [Fact]
    public async Task Preview_AHostStoredUnderDisagreeingSpellings_IsAConflictEvenForAnotherKeyType()
    {
        var (importer, config, store, _) = Create();
        await Seed(config, store, "WEB01", 22, 1, Rsa);
        await Seed(config, store, "web01", 22, 2, Rsa);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("web01.", 22, Ed25519, 3, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.NotNull(row.ExistingFingerprint);
    }

    [Fact]
    public async Task Import_TwoKeyTypesOfOneHostUnderTwoSpellings_AreBothTrusted()
    {
        var (importer, _, store, service) = Create();
        var removed = 0;
        service.EntryRemoved += _ => removed++;

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("localhost", 2222, Rsa, 1, 1), Raw("LOCALHOST.", 2222, Ed25519, 2, 2)],
            []));
        Assert.All(preview.Rows, row => Assert.Equal(KnownHostsCandidateStatus.New, row.Status));

        var outcome = await importer.ImportSelectedAsync(preview.Rows.Select(row => row.Candidate).ToList());

        Assert.Equal(2, outcome.Imported);
        Assert.Equal(0, outcome.SkippedConflict);
        Assert.Equal(0, removed);
        Assert.True(service.Verify("localhost", 2222, Fp(1), Rsa).Trusted);
        Assert.True(service.Verify("LOCALHOST.", 2222, Fp(2), Ed25519).Trusted);
        Assert.Equal(Fp(1), store.GetFingerprint("localhost", 2222));
    }

    [Fact]
    public async Task Import_ANewKeyTypeUnderAnotherSpelling_IsAnAdditionalPinAndTheStoredKeyIsKept()
    {
        var (importer, config, store, service) = Create();
        await Seed(config, store, "localhost", 2222, 1, Rsa);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("LOCALHOST.", 2222, Ed25519, 2, 1)],
            []));
        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.New, row.Status);

        var outcome = await importer.ImportSelectedAsync([row.Candidate]);

        Assert.Equal(1, outcome.Imported);
        Assert.Equal(0, outcome.SkippedConflict);
        Assert.Equal(Fp(1), store.GetFingerprint("localhost", 2222));
        Assert.Null(store.GetEntry("LOCALHOST.", 2222));
        var settings = await config.LoadSettingsAsync();
        Assert.True(settings.TrustedHostKeysAdditional.ContainsKey("LOCALHOST.:2222|ssh-ed25519"));
        Assert.True(service.Verify("LOCALHOST.", 2222, Fp(2), Ed25519).Trusted);
        Assert.True(service.Verify("localhost", 2222, Fp(1), Rsa).Trusted);
    }

    [Fact]
    public async Task Import_WithOnlyAnOrphanAdditionalPinStored_ImportsAnotherTypeAsAnAdditionalPinAndKeepsTheOrphan()
    {
        var (importer, config, store, _) = Create();
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(1), Rsa, HostKeySource.UserConfirmed);
        await config.MergeSettingAsync(s => s.TrustedHostKeysAdditional["localhost:2222|ssh-rsa"] = Entry(1, Rsa));

        var outcome = await importer.ImportSelectedAsync([Candidate("LOCALHOST.", 2222, Ed25519, 2, 1)]);

        Assert.Equal(1, outcome.Imported);
        Assert.Equal(0, outcome.SkippedConflict);
        Assert.Empty(store.GetAllEntries());
        Assert.Equal(Fp(1), store.GetAdditionalEntry("localhost", 2222, Rsa)?.Fingerprint);
        Assert.Equal(Fp(2), store.GetAdditionalEntry("LOCALHOST.", 2222, Ed25519)?.Fingerprint);
        var settings = await config.LoadSettingsAsync();
        Assert.Empty(settings.TrustedHostKeys);
        Assert.Empty(settings.TrustedHostKeysV2);
        Assert.True(settings.TrustedHostKeysAdditional.ContainsKey("LOCALHOST.:2222|ssh-ed25519"));
    }

    [Fact]
    public async Task Preview_ARowOfTheSameFileThatHashesToAPlainHostWithAnotherKey_BothRowsConflict()
    {
        foreach (var hashedFirst in new[] { true, false })
        {
            var (importer, _, store, _) = Create();
            var hashed = RawHashed(HashedTokenOf("[localhost]:2222"), Ed25519, 1, 1);
            var plain = Raw("LOCALHOST.", 2222, Ed25519, 2, 2);

            var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
                hashedFirst ? [hashed, plain] : [plain, hashed],
                []));

            Assert.Equal(2, preview.Rows.Count);
            Assert.All(preview.Rows, row => Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status));

            var outcome = await importer.ImportSelectedAsync(
                preview.Rows.Select(row => row.Candidate).ToList());

            Assert.Equal(0, outcome.Imported);
            Assert.Equal(2, outcome.SkippedConflict);
            Assert.Empty(store.GetAllEntries());
        }
    }

    [Fact]
    public async Task Preview_AHashedAndAPlainRowWithTheSameKey_AreNotAConflict()
    {
        var (importer, _, _, _) = Create();

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [RawHashed(HashedTokenOf("[localhost]:2222"), Ed25519, 1, 1), Raw("LOCALHOST.", 2222, Ed25519, 1, 2)],
            []));

        Assert.DoesNotContain(preview.Rows, row => row.Status == KnownHostsCandidateStatus.Conflict);
    }

    [Fact]
    public async Task Import_AHashedAndAPlainRowWithTheSameKey_AreMergedIntoTheOnePlainEntry()
    {
        foreach (var hashedFirst in new[] { true, false })
        {
            var (importer, _, store, service) = Create();
            var hashed = RawHashed(HashedTokenOf("[localhost]:2222"), Ed25519, 1, 1);
            var plain = Raw("LOCALHOST.", 2222, Ed25519, 1, 2);

            var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
                hashedFirst ? [hashed, plain] : [plain, hashed],
                []));

            var row = Assert.Single(preview.Rows);
            Assert.Equal(KnownHostsCandidateStatus.New, row.Status);
            Assert.Equal("LOCALHOST.", row.Candidate.Host);
            Assert.Contains(
                preview.Diagnostics,
                item => item.Code == KnownHostsDiagnosticCode.DuplicateFingerprintInSourceMerged
                    && item.Level == KnownHostsDiagnosticLevel.Info);

            var outcome = await importer.ImportSelectedAsync([row.Candidate]);

            Assert.Equal(1, outcome.Imported);
            Assert.Equal(0, outcome.SkippedConflict);
            Assert.Single(store.GetAllEntries());
            Assert.True(service.Verify("LOCALHOST.", 2222, Fp(1), Ed25519).Trusted);
        }
    }

    [Fact]
    public async Task Reimport_OfTheSameFile_IsIdempotentAndRaisesNoEvent()
    {
        var (importer, _, store, service) = Create();
        var candidates = new[]
        {
            Candidate("localhost", 2222, Rsa, 1, 1),
            Candidate("LOCALHOST.", 2222, Ed25519, 2, 2)
        };
        var first = await importer.ImportSelectedAsync(candidates);
        Assert.Equal(2, first.Imported);

        var events = new List<string>();
        service.EntryTrusted += (key, _) => events.Add("trusted " + key);
        service.EntryReplaced += (key, _, _) => events.Add("replaced " + key);
        service.EntryRemoved += key => events.Add("removed " + key);
        service.AdditionalEntryTrusted += (key, _) => events.Add("additional " + key);
        store.HostKeyEvent += (key, _, _) => events.Add("hostkey " + key);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("localhost", 2222, Rsa, 1, 1), Raw("LOCALHOST.", 2222, Ed25519, 2, 2)],
            []));
        Assert.All(preview.Rows, row => Assert.Equal(KnownHostsCandidateStatus.Existing, row.Status));

        var second = await importer.ImportSelectedAsync(candidates);

        Assert.Equal(0, second.Imported);
        Assert.Equal(2, second.SkippedExisting);
        Assert.Equal(0, second.SkippedConflict);
        Assert.Empty(events);
    }

    [Fact]
    public async Task Import_TheSameKeyUnderTwoSpellings_IsOneRowAndOneEntry()
    {
        var (importer, _, store, _) = Create();

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("localhost", 2222, Ed25519, 1, 1), Raw("LOCALHOST.", 2222, Ed25519, 1, 2)],
            []));
        var row = Assert.Single(preview.Rows);
        Assert.Equal("localhost", row.Candidate.Host);

        var outcome = await importer.ImportSelectedAsync([row.Candidate]);

        Assert.Equal(1, outcome.Imported);
        Assert.Single(store.GetAllEntries());
    }

    [Fact]
    public async Task Preview_AKeyOfAnotherTypeUnderTheAdditionalPinsOfAnotherSpelling_IsAConflictWithThatPin()
    {
        var (importer, config, store, _) = Create();
        await Seed(config, store, "localhost", 2222, 1, Rsa);
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(2), Ed25519, HostKeySource.UserConfirmed);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("LOCALHOST.", 2222, Ed25519, 3, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.Equal(Fp(2), row.ExistingFingerprint);
        Assert.Equal("localhost:2222", row.ExistingHostPort);
    }

    [Fact]
    public async Task Preview_AnAdditionalPinOnlyInTheSettings_IsAConflictWithAnotherSpelling()
    {
        var (importer, config, store, _) = Create();
        await Seed(config, store, "localhost", 2222, 1, Rsa);
        await config.MergeSettingAsync(s => s.TrustedHostKeysAdditional["localhost:2222|ssh-ed25519"] = Entry(2, Ed25519));

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("LOCALHOST.", 2222, Ed25519, 3, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.Equal(Fp(2), row.ExistingFingerprint);
    }

    [Fact]
    public async Task Preview_AKeyOfAnUnknownTypeOnlyInTheLegacySettings_IsAConflictWithAnotherSpelling()
    {
        var (importer, config, _, _) = Create();
        config.SetTrustedHostKey("localhost:2222", Fp(1));

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("LOCALHOST.", 2222, Ed25519, 2, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.Equal(Fp(1), row.ExistingFingerprint);
    }

    [Fact]
    public async Task Import_ARevokedKeyAsAnAdditionalPinUnderAnotherSpelling_IsNotWritten()
    {
        var (importer, config, store, _) = Create();
        await Seed(config, store, "localhost", 2222, 1, Rsa);
        store.AddRevokedKey("*", Fp(2));

        var outcome = await importer.ImportSelectedAsync([Candidate("LOCALHOST.", 2222, Ed25519, 2, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Null(store.GetAdditionalEntry("LOCALHOST.", 2222, Ed25519));
        var settings = await config.LoadSettingsAsync();
        Assert.Empty(settings.TrustedHostKeysAdditional);
    }

    [Fact]
    public async Task Import_ARevokedKeyAsANewHost_IsNotWrittenAndItsSettingsRowIsWithdrawn()
    {
        var (importer, config, store, _) = Create();
        store.AddRevokedKey("*", Fp(2));

        var outcome = await importer.ImportSelectedAsync([Candidate("newhost", 22, Ed25519, 2, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Empty(store.GetAllEntries());
        var settings = await config.LoadSettingsAsync();
        Assert.False(settings.TrustedHostKeys.ContainsKey("newhost:22"));
        Assert.False(settings.TrustedHostKeysV2.ContainsKey("newhost:22"));
    }

    [Fact]
    public async Task Import_PersistsTheKeyUnderTheSpellingTheStoreUses()
    {
        var (importer, config, store, _) = Create();

        var outcome = await importer.ImportSelectedAsync([Candidate("LOCALHOST.", 2222, Ed25519, 1, 1)]);

        Assert.Equal(1, outcome.Imported);
        var settings = await config.LoadSettingsAsync();
        var storeKey = Assert.Single(store.GetAllEntries()).Key;
        Assert.Equal(HostKeyFormats.MakeKey("LOCALHOST.", 2222), storeKey);
        Assert.True(settings.TrustedHostKeysV2.ContainsKey(storeKey));
        Assert.True(settings.TrustedHostKeys.ContainsKey(storeKey));
    }

    [Fact]
    public async Task Preview_ADisagreementWithAHashedRowOfTheStoreIsNotMissed_ForAHostStoredPlain()
    {
        var (importer, config, store, _) = Create();
        await Seed(config, store, "localhost", 2222, 1, Ed25519);
        var token = HashedTokenOf("[localhost]:2222");

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [RawHashed(token, Ed25519, 2, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.Equal(Fp(1), row.ExistingFingerprint);

        var outcome = await importer.ImportSelectedAsync([row.Candidate]);

        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Equal(0, outcome.Imported);
        Assert.Null(store.GetEntry(token, 22));
    }

    [Fact]
    public async Task Preview_TooManyHashedComparisons_RefusesTheHashedRowsWithAWarningInBoundedTime()
    {
        const int count = 2100;
        var (importer, _, _, _) = Create();
        var entries = new List<KnownHostsRawEntry>(count * 2);
        for (var i = 0; i < count; i++)
        {
            entries.Add(RawKey($"plain{i}.corp", 22, Ed25519, [(byte)(i % 251), (byte)(i / 251), 1, 7], i + 1));
            entries.Add(RawHashedKey(HashedTokenOf($"other{i}.corp"), Ed25519, [(byte)(i % 251), (byte)(i / 251), 2, 9], count + i + 1));
        }

        var watch = Stopwatch.StartNew();
        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(entries, []));
        watch.Stop();

        Assert.Contains(preview.Diagnostics, item => item.Code == KnownHostsDiagnosticCode.HashedCrossCheckSkipped
            && item.Level == KnownHostsDiagnosticLevel.Warning);
        var hashedRows = preview.Rows.Where(row => KnownHostsHash.IsHashedToken(row.Candidate.Host)).ToList();
        Assert.Equal(count, hashedRows.Count);
        Assert.All(hashedRows, row => Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status));
        Assert.All(
            preview.Rows.Where(row => !KnownHostsHash.IsHashedToken(row.Candidate.Host)),
            row => Assert.Equal(KnownHostsCandidateStatus.New, row.Status));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Preview_AVeryLargeMixedFile_StopsCountingAtTheBudgetAndRefusesEveryHashedRow()
    {
        const int count = 40000;
        var (importer, _, _, _) = Create();
        var entries = new List<KnownHostsRawEntry>(count * 2);
        for (var i = 0; i < count; i++)
        {
            entries.Add(RawKey($"plain{i}.corp", 22, Ed25519, [(byte)(i % 251), (byte)((i / 251) % 251), (byte)(i / 63001), 1], i + 1));
            entries.Add(RawHashedKey(HashedTokenOf($"other{i}.corp"), Ed25519, [(byte)(i % 251), (byte)((i / 251) % 251), (byte)(i / 63001), 2], count + i + 1));
        }

        var watch = Stopwatch.StartNew();
        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(entries, []));
        watch.Stop();

        Assert.Contains(preview.Diagnostics, item => item.Code == KnownHostsDiagnosticCode.HashedCrossCheckSkipped);
        var hashedRows = preview.Rows.Where(row => KnownHostsHash.IsHashedToken(row.Candidate.Host)).ToList();
        Assert.Equal(count, hashedRows.Count);
        Assert.All(hashedRows, row =>
        {
            Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
            Assert.True(row.HashedCrossCheckSkipped);
        });
        Assert.True(watch.Elapsed < BudgetTestTimeLimit, $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Import_ARowWhoseSettingsKeyAConcurrentWriterOwns_IsNotWithdrawnWhenAnotherSpellingDisagrees()
    {
        var (importer, config, store, _) = Create();
        config.BeforeMergeTrustedHostKeys = () =>
        {
            store.TrustEntry("localhost", 2222, Entry(1, Ed25519));
            store.TrustEntry("LOCALHOST.", 2222, Entry(2, Ed25519));
            config.SetTrustedHostKey("LOCALHOST.:2222", Fp(2));
        };

        var outcome = await importer.ImportSelectedAsync([Candidate("LOCALHOST.", 2222, Ed25519, 2, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedConflict);
        var settings = await config.LoadSettingsAsync();
        Assert.Equal(Fp(2), settings.TrustedHostKeys["LOCALHOST.:2222"]);
    }

    private static (KnownHostsImporter Importer, InMemoryConfigManager Config, HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var config = new InMemoryConfigManager();
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);
        return (new KnownHostsImporter(config, service), config, store, service);
    }

    private static byte[] Blob(byte seed) => [seed, seed, (byte)(seed + 1)];

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint(Blob(seed));

    private static HostKeyEntry Entry(byte seed, string algorithm)
        => new(Fp(seed), Seen, Seen, algorithm, HostKeySource.UserConfirmed);

    /// <summary>Seeds a trusted key the way production holds it: in the store and in both settings lists.</summary>
    private static async Task Seed(InMemoryConfigManager config, HostKeyStore store, string host, int port, byte seed, string algorithm)
    {
        store.TrustEntry(host, port, Entry(seed, algorithm));
        var key = HostKeyFormats.MakeKey(host, port);
        config.SetTrustedHostKey(key, Fp(seed));
        await config.MergeSettingAsync(s => s.TrustedHostKeysV2[key] = Entry(seed, algorithm));
    }

    private static KnownHostsRawEntry Raw(string host, int port, string keyType, byte seed, int line)
        => RawKey(host, port, keyType, Blob(seed), line);

    private static KnownHostsRawEntry RawKey(string host, int port, string keyType, byte[] blob, int line)
        => new()
        {
            Host = host,
            Port = port,
            KeyType = keyType,
            Base64Key = blob,
            SourceLineNumber = line
        };

    private static KnownHostsRawEntry RawHashed(string token, string keyType, byte seed, int line)
        => RawHashedKey(token, keyType, Blob(seed), line);

    private static KnownHostsRawEntry RawHashedKey(string token, string keyType, byte[] blob, int line)
        => new()
        {
            Host = token,
            Port = 22,
            IsHashedHost = true,
            KeyType = keyType,
            Base64Key = blob,
            SourceLineNumber = line
        };

    private static KnownHostsImportCandidate Candidate(string host, int port, string keyType, byte seed, int line)
        => new()
        {
            Host = host,
            Port = port,
            Fingerprint = Fp(seed),
            Algorithm = keyType,
            PublicKeyBase64 = Convert.ToBase64String(Blob(seed)),
            SourceLineNumber = line
        };

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }
}
