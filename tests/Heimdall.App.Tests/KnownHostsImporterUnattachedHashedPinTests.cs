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
using Heimdall.App.Services.Import;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// A key held only by a pin under a hashed token with no main key (an unattached hashed pin) is not "already
/// trusted": the preview shows it as a refused conflict, nothing is written for it, and no import path trusts
/// it without a connection.
/// </summary>
public sealed class KnownHostsImporterUnattachedHashedPinTests
{
    private const string Rsa = "ssh-rsa";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Fact]
    public async Task Preview_APlainRowHeldOnlyByATokenPin_IsARefusedConflictWithNoStoredKeyToShow()
    {
        var (importer, _, store, _) = Create();
        store.TrustAdditionalAlgorithm(HashedTokenOf("localhost"), 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult([Raw("localhost", 22, 1, 1)], []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.True(row.HeldOnlyByUnattachedHashedPin);
        Assert.Null(row.ExistingFingerprint);
        Assert.Null(row.ExistingHostPort);
    }

    [Fact]
    public async Task Import_APlainRowHeldOnlyByATokenPin_IsSkippedAsAConflictAndWritesNothing()
    {
        var (importer, config, store, service) = Create();
        store.TrustAdditionalAlgorithm(HashedTokenOf("localhost"), 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var outcome = await importer.ImportSelectedAsync([Candidate("localhost", 22, 1, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(0, outcome.SkippedExisting);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Empty(store.GetAllEntries());
        Assert.False(service.Verify("localhost", 22, Fp(1), Rsa).Trusted);
        var settings = await config.LoadSettingsAsync();
        Assert.Empty(settings.TrustedHostKeys);
        Assert.Empty(settings.TrustedHostKeysV2);
        Assert.Empty(settings.TrustedHostKeysAdditional);
    }

    [Fact]
    public async Task Import_ATokenPinAppearingAfterTheClassification_IsSkippedAsAConflictAndItsSettingsRowIsWithdrawn()
    {
        var (importer, config, store, service) = Create();
        config.BeforeMergeTrustedHostKeys = () =>
            store.TrustAdditionalAlgorithm(HashedTokenOf("localhost"), 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var outcome = await importer.ImportSelectedAsync([Candidate("localhost", 22, 1, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(0, outcome.SkippedExisting);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Empty(store.GetAllEntries());
        Assert.False(service.Verify("localhost", 22, Fp(1), Rsa).Trusted);
        var settings = await config.LoadSettingsAsync();
        Assert.False(settings.TrustedHostKeys.ContainsKey("localhost:22"));
        Assert.False(settings.TrustedHostKeysV2.ContainsKey("localhost:22"));
        Assert.Empty(settings.TrustedHostKeysAdditional);
    }

    [Fact]
    public async Task Import_AnImplementationThatWouldAddTheKeyTypeAnyway_StillImportsNothingForAnUnattachedHashedPin()
    {
        var config = new InMemoryConfigManager();
        var scripted = new ScriptedTrustService(new HostKeyImportResult(HostKeyImportStatus.RefusedUnattachedHashedPin))
        {
            TrustNewAlgorithmAnswer = true
        };
        var importer = new KnownHostsImporter(config, scripted);

        var outcome = await importer.ImportSelectedAsync([Candidate("localhost", 22, 1, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Equal(0, scripted.TrustNewAlgorithmCalls);
        var settings = await config.LoadSettingsAsync();
        Assert.False(settings.TrustedHostKeys.ContainsKey("localhost:22"));
        Assert.Empty(settings.TrustedHostKeysAdditional);
    }

    [Fact]
    public async Task Preview_AHashedRowWhoseOwnTokenHoldsTheKey_IsARefusedConflictWithNoStoredKeyToShow()
    {
        var (importer, _, store, _) = Create();
        var token = HashedTokenOf("localhost");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult([RawHashed(token, 1, 1)], []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.True(row.HeldOnlyByUnattachedHashedPin);
        Assert.Null(row.ExistingFingerprint);
    }

    [Fact]
    public async Task Preview_AHashedRowWhoseOwnTokenHoldsTheKeyAndAStoredPlainKeyDiffers_IsTheOrdinaryConflict()
    {
        var (importer, config, store, _) = Create();
        var token = HashedTokenOf("localhost");
        await Seed(config, store, "localhost", 22, 2);
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult([RawHashed(token, 1, 1)], []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
        Assert.Equal(Fp(2), row.ExistingFingerprint);
        Assert.False(row.HeldOnlyByUnattachedHashedPin);
    }

    [Fact]
    public async Task Preview_AFlaggedPlainRowWhoseHostIsListedWithAnotherKeyInTheFile_IsTheIntraFileConflictNotTheUnattachedNote()
    {
        var (importer, _, store, _) = Create();
        var token = HashedTokenOf("localhost");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("localhost", 22, 1, 1), RawHashed(token, 2, 2)],
            []));

        Assert.Equal(2, preview.Rows.Count);
        Assert.All(preview.Rows, row =>
        {
            Assert.Equal(KnownHostsCandidateStatus.Conflict, row.Status);
            Assert.False(row.HeldOnlyByUnattachedHashedPin);
        });
        Assert.Contains(preview.Diagnostics, item => item.Code == KnownHostsDiagnosticCode.IntraFileFingerprintConflict);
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

    /// <summary>Seeds a trusted key the way production holds it: in the store and in both settings lists.</summary>
    private static async Task Seed(InMemoryConfigManager config, HostKeyStore store, string host, int port, byte seed)
    {
        var entry = new HostKeyEntry(Fp(seed), Seen, Seen, Rsa, HostKeySource.UserConfirmed);
        store.TrustEntry(host, port, entry);
        var key = HostKeyFormats.MakeKey(host, port);
        config.SetTrustedHostKey(key, Fp(seed));
        await config.MergeSettingAsync(s => s.TrustedHostKeysV2[key] = entry);
    }

    private static KnownHostsRawEntry Raw(string host, int port, byte seed, int line)
        => new()
        {
            Host = host,
            Port = port,
            KeyType = Rsa,
            Base64Key = Blob(seed),
            SourceLineNumber = line
        };

    private static KnownHostsRawEntry RawHashed(string token, byte seed, int line)
        => new()
        {
            Host = token,
            Port = 22,
            IsHashedHost = true,
            KeyType = Rsa,
            Base64Key = Blob(seed),
            SourceLineNumber = line
        };

    private static KnownHostsImportCandidate Candidate(string host, int port, byte seed, int line)
        => new()
        {
            Host = host,
            Port = port,
            Fingerprint = Fp(seed),
            Algorithm = Rsa,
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

    /// <summary>A trust service with no stored key whose import answer is scripted.</summary>
    private sealed class ScriptedTrustService(HostKeyImportResult importAnswer) : IHostKeyTrustService
    {
        public bool TrustNewAlgorithmAnswer { get; init; }

        public int TrustNewAlgorithmCalls { get; private set; }

        public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

        public event Action<string>? EntryRemoved { add { } remove { } }

        public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

        public HostKeyEntry? GetEntry(string host, int port) => null;

        public HostKeyEntry? GetEffectiveEntry(string host, int port) => null;

        public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries() => [];

        public HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm)
            => throw new NotSupportedException();

        public void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null)
            => throw new NotSupportedException();

        public void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null)
            => throw new NotSupportedException();

        public void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null)
            => throw new NotSupportedException();

        public bool Remove(string host, int port) => false;

        public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent) => 0;

        public HostKeyImportResult TryImportNew(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null)
            => importAnswer;

        public bool TrustNewAlgorithm(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null)
        {
            TrustNewAlgorithmCalls++;
            return TrustNewAlgorithmAnswer;
        }
    }
}
