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
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The startup-sync and Settings known_hosts importer never counts a key held only by an unattached hashed
/// pin as matched or as a conflict: it is counted on its own, nothing is trusted, and no Keep or Replace row
/// can later trust it without a connection.
/// </summary>
public sealed class KnownHostsImportUnattachedHashedPinTests
{
    private const string Rsa = "ssh-rsa";
    private static readonly DateTimeOffset ImportedAt = DateTimeOffset.Parse("2026-11-29T10:00:00Z");

    [Fact]
    public void APlainRowWhoseKeyIsHeldOnlyByATokenPin_IsCountedApartAndNotTrusted()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("localhost");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(Parse($"localhost {Rsa} {Key(1)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Equal(0, report.Matched);
        Assert.Empty(report.Conflicts);
        Assert.Equal(1, report.UnattachedHashedPins);
        Assert.Empty(store.GetAllEntries());
        Assert.False(service.Verify("localhost", 22, Fp(1), Rsa).Trusted);
    }

    [Fact]
    public void AHashedRowWhoseOwnTokenHoldsTheKey_IsCountedApartAndOffersNoReplaceRow()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("localhost");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(Parse($"{token} {Rsa} {Key(1)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Equal(0, report.Matched);
        Assert.Empty(report.Conflicts);
        Assert.Equal(1, report.UnattachedHashedPins);
        Assert.Empty(store.GetAllEntries());
        Assert.False(service.Verify("localhost", 22, Fp(1), Rsa).Trusted);
    }

    [Fact]
    public void AnImplementationThatAddsAKeyTypeWhateverItRefused_StillImportsNothingForAnUnattachedHashedPin()
    {
        var scripted = new ScriptedTrustService(new HostKeyImportResult(HostKeyImportStatus.RefusedUnattachedHashedPin))
        {
            TrustNewAlgorithmAnswer = true
        };

        var report = new KnownHostsImporter(scripted).Import(Parse($"localhost {Rsa} {Key(1)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Equal(1, report.UnattachedHashedPins);
        Assert.Equal(0, scripted.TrustNewAlgorithmCalls);
    }

    [Fact]
    public void ARefusalThatNamesTheImportedKeyAsTheStoredOne_IsNeverOfferedAsAReplaceRow()
    {
        var scripted = new ScriptedTrustService(new HostKeyImportResult(HostKeyImportStatus.Refused, Fp(1)));

        var report = new KnownHostsImporter(scripted).Import(Parse($"localhost {Rsa} {Key(1)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Empty(report.Conflicts);
    }

    [Fact]
    public void ARefusalThatNamesAnotherKey_IsStillAConflict()
    {
        var scripted = new ScriptedTrustService(new HostKeyImportResult(HostKeyImportStatus.Refused, Fp(2)));

        var report = new KnownHostsImporter(scripted).Import(Parse($"localhost {Rsa} {Key(1)}"), ImportedAt);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(Fp(2), conflict.ExistingFingerprint);
        Assert.Equal(Fp(1), conflict.ImportedFingerprint);
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

    private static KnownHostsParseResult Parse(string content) => KnownHostsParser.Parse(content);

    private static byte[] Blob(byte seed) => [seed, seed, (byte)(seed + 1)];

    private static string Key(byte seed) => Convert.ToBase64String(Blob(seed));

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint(Blob(seed));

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
