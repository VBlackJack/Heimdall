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
/// When an import is refused because the store holds other pins of the host, the fingerprint it
/// reports as "already stored" is a key that really differs from the presented one, never the
/// presented key itself.
/// </summary>
public sealed class HostKeyTryImportNewConflictTests
{
    private const string Rsa = "ssh-rsa";
    private const string Ed25519 = "ssh-ed25519";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Fact]
    public void APlainOrphanOfThePresentedKeyAndAHashedOrphanOfAnotherKey_ReportTheHashedOneAsTheConflict()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(1), Rsa, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(2), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Equal(Fp(2), result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void APlainOrphanOfAnotherKeyIsReportedBeforeAHashedOne()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(3), Rsa, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(2), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Equal(Fp(3), result.ConflictingFingerprint);
    }

    [Fact]
    public void AHashedOrphanOfThePresentedKeyAlone_IsRefusedAsUnattachedHashedPin()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.RefusedUnattachedHashedPin, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
        Assert.False(service.Verify("localhost", 2222, Fp(1), Rsa).Trusted);
    }

    [Fact]
    public void APlainOrphanOfThePresentedKeyAndAHashedOrphanOfAnotherKeyType_IsAlreadyTrusted()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(1), Rsa, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(2), Ed25519, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.AlreadyTrusted, result.Status);
        Assert.Null(result.ConflictingFingerprint);
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint([seed, seed, (byte)(seed + 1)]);

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }
}
