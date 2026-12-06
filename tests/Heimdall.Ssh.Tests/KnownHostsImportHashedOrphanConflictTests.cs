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
/// A known_hosts row that conflicts with an orphan pin of the same key type held under a hashed token
/// is reported with the stored key on one side and the incoming key on the other, never one key twice.
/// </summary>
public sealed class KnownHostsImportHashedOrphanConflictTests
{
    private const string Rsa = "ssh-rsa";
    private static readonly DateTimeOffset ImportedAt = DateTimeOffset.Parse("2026-12-03T10:00:00Z");

    [Fact]
    public void AHashedRowConflictingWithAnOrphanPinOfTheSameType_ReportsTheStoredAndTheIncomingFingerprint()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("localhost");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(
            KnownHostsParser.Parse($"{token} {Rsa} {Key(2)}"), ImportedAt);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(Fp(1), conflict.ExistingFingerprint);
        Assert.Equal(Fp(2), conflict.ImportedFingerprint);
        Assert.NotEqual(conflict.ExistingFingerprint, conflict.ImportedFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void APlainRowConflictingWithAHashedOrphanPinOfTheSameType_ReportsTheStoredAndTheIncomingFingerprint()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("localhost");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(
            KnownHostsParser.Parse($"localhost {Rsa} {Key(2)}"), ImportedAt);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(Fp(1), conflict.ExistingFingerprint);
        Assert.Equal(Fp(2), conflict.ImportedFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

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
}
