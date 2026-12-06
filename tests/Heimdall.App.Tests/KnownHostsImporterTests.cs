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
using Heimdall.App.Services.Import;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

public sealed class KnownHostsImporterTests
{
    [Fact]
    public async Task BuildPreview_NewEntry_WhenNotInStore()
    {
        var importer = CreateImporter(out _, out _);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [CreateRawEntry("host", 22, [0x01, 0x02, 0x03])],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.New, row.Status);
    }

    [Fact]
    public async Task BuildPreview_ExistingEntry_WhenFingerprintMatchesStore()
    {
        var importer = CreateImporter(out var config, out _);
        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint([0x01, 0x02, 0x03]);
        config.SetTrustedHostKey(HostKeyFormats.MakeKey("host", 22), fingerprint);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [CreateRawEntry("host", 22, [0x01, 0x02, 0x03])],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Existing, row.Status);
        Assert.Equal(fingerprint, row.ExistingFingerprint);
    }

    [Fact]
    public async Task BuildPreview_ConflictVsStore_WhenDifferentFingerprint()
    {
        var importer = CreateImporter(out var config, out _);
        config.SetTrustedHostKey(
            HostKeyFormats.MakeKey("host", 22),
            HostKeyFormats.ComputeSha256Fingerprint([0x09, 0x09, 0x09]));

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [CreateRawEntry("host", 22, [0x01, 0x02, 0x03])],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.NotNull(row.ExistingFingerprint);
    }

    [Fact]
    public async Task BuildPreview_IntraFileConflict_AllRowsConflict()
    {
        var importer = CreateImporter(out _, out _);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
        [
            CreateRawEntry("host", 22, [0x01, 0x02, 0x03], 1),
            CreateRawEntry("host", 22, [0x04, 0x05, 0x06], 2)
        ],
        []));

        Assert.Equal(2, preview.Rows.Count);
        Assert.All(preview.Rows, row => Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status));
        Assert.Contains(preview.Diagnostics, diagnostic => diagnostic.Code == KnownHostsDiagnosticCode.IntraFileFingerprintConflict);
    }

    [Fact]
    public async Task ImportSelectedAsync_PersistsOnlyNew_AndCallsHostKeyStoreTrust_OncePerImported()
    {
        var importer = CreateImporter(out var config, out var store);
        var existingFingerprint = HostKeyFormats.ComputeSha256Fingerprint([0x09, 0x09, 0x09]);
        config.SetTrustedHostKey(HostKeyFormats.MakeKey("existing", 22), existingFingerprint);

        var newCandidate = new KnownHostsImportCandidate
        {
            Host = "new-host",
            Port = 22,
            Fingerprint = HostKeyFormats.ComputeSha256Fingerprint([0x01, 0x02, 0x03]),
            SourceLineNumber = 1
        };

        var existingCandidate = new KnownHostsImportCandidate
        {
            Host = "existing",
            Port = 22,
            Fingerprint = existingFingerprint,
            SourceLineNumber = 2
        };

        var outcome = await importer.ImportSelectedAsync([newCandidate, existingCandidate]);

        Assert.Equal(1, outcome.Imported);
        Assert.Equal(1, outcome.SkippedExisting);
        Assert.Equal(0, outcome.SkippedConflict);
        Assert.Equal(newCandidate.Fingerprint, store.GetFingerprint("new-host", 22));
        Assert.Equal(HostKeySource.ImportedKnownHosts, store.GetEntry("new-host", 22)?.Source);
    }

    [Fact]
    public async Task ImportSelectedAsync_ImportedEntryPreservesKnownHostsMetadata()
    {
        var importer = CreateImporter(out var config, out var store);
        var keyBytes = new byte[] { 0x0A, 0x0B, 0x0C };
        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [CreateRawEntry("metadata-host", 2222, keyBytes)],
            []));
        var candidate = Assert.Single(preview.Rows).Candidate;

        var outcome = await importer.ImportSelectedAsync([candidate]);

        var entry = store.GetEntry("metadata-host", 2222);
        var settings = await config.LoadSettingsAsync();
        var persisted = settings.TrustedHostKeysV2[HostKeyFormats.MakeKey("metadata-host", 2222)];
        Assert.Equal(1, outcome.Imported);
        Assert.NotNull(entry);
        Assert.Equal(HostKeySource.ImportedKnownHosts, entry.Source);
        Assert.Equal("ssh-ed25519", entry.Algorithm);
        Assert.Equal(Convert.ToBase64String(keyBytes), entry.PublicKeyBase64);
        Assert.Equal(HostKeySource.ImportedKnownHosts, persisted.Source);
        Assert.Equal("ssh-ed25519", persisted.Algorithm);
        Assert.Equal(Convert.ToBase64String(keyBytes), persisted.PublicKeyBase64);
    }

    [Fact]
    public async Task BuildPreview_ConflictVsHashedStoreEntry_WhenDifferentFingerprint()
    {
        KnownHostsImporter importer = CreateImporter(out _, out HostKeyStore store);
        string storedFingerprint = HostKeyFormats.ComputeSha256Fingerprint([0x09, 0x09, 0x09]);
        store.TrustEntry(
            CreateHashedHost("host", [0x01, 0x02, 0x03, 0x04]),
            22,
            new HostKeyEntry(
                storedFingerprint,
                DateTimeOffset.UtcNow.AddDays(-2),
                DateTimeOffset.UtcNow.AddDays(-1),
                "ssh-ed25519",
                HostKeySource.ImportedKnownHosts));

        KnownHostsImportPreview preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [CreateRawEntry("host", 22, [0x01, 0x02, 0x03])],
            []));

        KnownHostsPreviewRow row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.Equal(storedFingerprint, row.ExistingFingerprint);
    }

    [Fact]
    public async Task ImportSelectedAsync_SkipsCandidateConflictingWithHashedStoreEntry()
    {
        KnownHostsImporter importer = CreateImporter(out InMemoryConfigManager config, out HostKeyStore store);
        string storedFingerprint = HostKeyFormats.ComputeSha256Fingerprint([0x09, 0x09, 0x09]);
        store.TrustEntry(
            CreateHashedHost("host", [0x01, 0x02, 0x03, 0x04]),
            22,
            new HostKeyEntry(
                storedFingerprint,
                DateTimeOffset.UtcNow.AddDays(-2),
                DateTimeOffset.UtcNow.AddDays(-1),
                "ssh-ed25519",
                HostKeySource.ImportedKnownHosts));
        byte[] importedKey = [0x01, 0x02, 0x03];
        KnownHostsImportCandidate candidate = new()
        {
            Host = "host",
            Port = 22,
            Fingerprint = HostKeyFormats.ComputeSha256Fingerprint(importedKey),
            Algorithm = "ssh-ed25519",
            PublicKeyBase64 = Convert.ToBase64String(importedKey),
            SourceLineNumber = 1
        };

        KnownHostsImportOutcome outcome = await importer.ImportSelectedAsync([candidate]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Equal(storedFingerprint, new HostKeyTrustService(store).GetEntry("host", 22)?.Fingerprint);
        Assert.False((await config.LoadSettingsAsync()).TrustedHostKeys.ContainsKey("host:22"));
    }

    [Fact]
    public async Task ParseFileAsync_DoesNotMutateTrustPolicies_UntilConfirmedImport()
    {
        var importer = CreateImporter(out var config, out var store);
        var keyBytes = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var keyBase64 = Convert.ToBase64String(keyBytes);

        // A different key for the revocation: a CA that the same file revokes is never importable.
        var revokedKeyBase64 = Convert.ToBase64String(Enumerable.Range(60, 32).Select(i => (byte)i).ToArray());
        var tempFile = Path.Combine(Path.GetTempPath(), $"heimdall-kh-policy-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(
            tempFile,
            $"@cert-authority *.corp.example ssh-ed25519 {keyBase64}\n" +
            $"@revoked bad.corp.example ssh-ed25519 {revokedKeyBase64}\n");

        try
        {
            var parsed = await importer.ParseFileAsync(tempFile);
            var preview = await importer.BuildPreviewAsync(parsed);

            // Preview MUST NOT mutate the live trust store or persisted settings.
            Assert.Empty(store.GetCertAuthorities());
            Assert.Empty(store.GetRevokedKeys());
            Assert.NotNull(preview.PolicyEntries);
            Assert.Single(preview.PolicyEntries!.CertAuthorities);
            Assert.Single(preview.PolicyEntries.RevokedKeys);

            // The user ticks both rules; only ticked rules reach the importer.
            Assert.Equal(2, preview.Rules!.Count);
            var ticked = new KnownHostsPolicyEntries(
                preview.Rules.Where(rule => rule.CertAuthority is not null).Select(rule => rule.CertAuthority!).ToList(),
                preview.Rules.Where(rule => rule.Revoked is not null).Select(rule => rule.Revoked!).ToList());

            // Confirming import applies and persists the policies.
            await importer.ImportSelectedAsync([], ticked);

            Assert.Single(store.GetCertAuthorities());
            Assert.Single(store.GetRevokedKeys());
            var saved = await config.LoadSettingsAsync();
            Assert.Single(saved.TrustedCertAuthorities);
            Assert.Single(saved.RevokedHostKeys);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ImportSelectedAsync_WithOnlyTheRevocationTicked_DoesNotTrustTheCertAuthority()
    {
        var importer = CreateImporter(out var config, out var store);
        var path = Path.Combine(Path.GetTempPath(), $"heimdall-kh-ticked-{Guid.NewGuid():N}");
        var caKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var revokedKey = Convert.ToBase64String(Enumerable.Range(60, 32).Select(i => (byte)i).ToArray());
        await File.WriteAllTextAsync(
            path,
            $"@cert-authority * ssh-ed25519 {caKey}\n@revoked bad.example.com ssh-ed25519 {revokedKey}\n");

        try
        {
            var preview = await importer.BuildPreviewAsync(await importer.ParseFileAsync(path));
            var revoked = preview.Rules!.Single(rule => rule.Kind == KnownHostsRuleKind.Revoked);

            var outcome = await importer.ImportSelectedAsync(
                [],
                new KnownHostsPolicyEntries([], [revoked.Revoked!]));

            Assert.Equal(1, outcome.ImportedRules);
            Assert.Empty(store.GetCertAuthorities());
            Assert.Single(store.GetRevokedKeys());
            var saved = await config.LoadSettingsAsync();
            Assert.Empty(saved.TrustedCertAuthorities);
            Assert.Single(saved.RevokedHostKeys);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task BuildPreviewAsync_FlagsACertAuthorityTheSameFileRevokes_AndRulesAlreadyHeld()
    {
        var importer = CreateImporter(out _, out var store);
        var path = Path.Combine(Path.GetTempPath(), $"heimdall-kh-rules-{Guid.NewGuid():N}");
        var caBlob = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var otherBlob = Enumerable.Range(60, 32).Select(i => (byte)i).ToArray();
        var caKey = Convert.ToBase64String(caBlob);
        var otherKey = Convert.ToBase64String(otherBlob);
        await File.WriteAllTextAsync(
            path,
            $"@cert-authority *.corp ssh-ed25519 {caKey}\n" +
            $"@revoked bad.example.com ssh-ed25519 {caKey}\n" +
            $"@cert-authority *.lab ssh-ed25519 {otherKey}\n" +
            $"@revoked old.example.com ssh-ed25519 {otherKey}\n");
        store.AddRevokedKey("old.example.com", HostKeyFormats.ComputeSha256Fingerprint(otherBlob));

        try
        {
            var preview = await importer.BuildPreviewAsync(await importer.ParseFileAsync(path));

            var rules = preview.Rules!;
            Assert.Equal(KnownHostsRuleStatus.AlsoRevoked, rules.Single(rule => rule.HostPatterns == "*.corp").Status);
            Assert.Equal(KnownHostsRuleStatus.Existing, rules.Single(rule => rule.HostPatterns == "old.example.com").Status);
            Assert.Equal(KnownHostsRuleStatus.New, rules.Single(rule => rule.HostPatterns == "bad.example.com").Status);
            // *.lab shares its key with an @revoked line that names another host: still revoked as a key.
            Assert.Equal(KnownHostsRuleStatus.AlsoRevoked, rules.Single(rule => rule.HostPatterns == "*.lab").Status);
            Assert.Empty(store.GetCertAuthorities());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ImportSelectedAsync_NeverAddsACertAuthorityTheSameSelectionRevokes()
    {
        var importer = CreateImporter(out _, out var store);
        var blob = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(blob);

        var outcome = await importer.ImportSelectedAsync(
            [],
            new KnownHostsPolicyEntries(
                [new KnownHostsCertAuthorityEntry("*", "ssh-ed25519", fingerprint, blob, 1)],
                [new KnownHostsRevokedEntry("*", "ssh-ed25519", fingerprint, 2)]));

        Assert.Empty(store.GetCertAuthorities());
        Assert.Equal(1, outcome.ImportedRules);
    }

    [Fact]
    public async Task ACertAuthorityRevokedInTheStoreForAnotherHost_IsFlaggedAndNeverImported()
    {
        var importer = CreateImporter(out _, out var store);
        var blob = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(blob);
        store.AddRevokedKey("other.example.com", fingerprint);
        var path = Path.Combine(Path.GetTempPath(), $"heimdall-kh-storerev-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(path, $"@cert-authority *.corp ssh-ed25519 {Convert.ToBase64String(blob)}\n");

        try
        {
            var preview = await importer.BuildPreviewAsync(await importer.ParseFileAsync(path));
            var rule = Assert.Single(preview.Rules!);
            Assert.Equal(KnownHostsRuleStatus.AlsoRevoked, rule.Status);

            var outcome = await importer.ImportSelectedAsync(
                [],
                new KnownHostsPolicyEntries(
                    [new KnownHostsCertAuthorityEntry("*.corp", "ssh-ed25519", fingerprint, blob, 1)],
                    []));

            Assert.Empty(store.GetCertAuthorities());
            Assert.Equal(0, outcome.ImportedRules);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreateHashedHost(string host, byte[] salt)
    {
        using System.Security.Cryptography.HMACSHA1 hmac = new(salt);
        byte[] hash = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(host));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    private static KnownHostsImporter CreateImporter(out InMemoryConfigManager config, out HostKeyStore store)
    {
        config = new InMemoryConfigManager();
        store = new HostKeyStore();
        return new KnownHostsImporter(config, store);
    }

    private static KnownHostsRawEntry CreateRawEntry(string host, int port, byte[] keyBytes, int lineNumber = 1)
    {
        return new KnownHostsRawEntry
        {
            Host = host,
            Port = port,
            KeyType = "ssh-ed25519",
            Base64Key = keyBytes,
            SourceLineNumber = lineNumber
        };
    }
}
