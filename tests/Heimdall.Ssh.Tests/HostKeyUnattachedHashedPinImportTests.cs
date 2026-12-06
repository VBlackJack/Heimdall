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
/// A pin under a hashed known_hosts token with no main key (an unattached hashed pin) never trusts a key
/// on a connection, so an import must not count it as "already trusted": the key is refused with its own
/// status, nothing is written, and no path trusts the key without a connection.
/// </summary>
public sealed class HostKeyUnattachedHashedPinImportTests
{
    private const string Rsa = "ssh-rsa";
    private const string Ed25519 = "ssh-ed25519";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Fact]
    public void ATokenPinAloneHoldingThePresentedKey_IsRefusedAsUnattachedAndNothingIsWritten()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);
        var before = store.GetAllAdditionalEntries();
        var events = 0;
        service.EntryTrusted += (_, _) => events++;
        service.EntryReplaced += (_, _, _) => events++;
        service.EntryRemoved += _ => events++;

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.RefusedUnattachedHashedPin, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
        Assert.Equal(before, store.GetAllAdditionalEntries());
        Assert.Equal(0, events);
        var verdict = service.Verify("localhost", 2222, Fp(1), Rsa);
        Assert.False(verdict.Trusted);
        Assert.False(verdict.FirstUse);
    }

    [Fact]
    public void APlainPinOfTheKeyTypeHoldingTheKeyNextToATokenPin_StaysAlreadyTrusted()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(1), Rsa, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.AlreadyTrusted, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.True(service.Verify("localhost", 2222, Fp(1), Rsa).Trusted);
    }

    [Fact]
    public void APlainPinOfAnotherTypeNextToATokenPinOfTheKeyType_IsStillRefusedAsUnattached()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(5), Ed25519, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.RefusedUnattachedHashedPin, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.False(service.Verify("localhost", 2222, Fp(1), Rsa).Trusted);
    }

    [Fact]
    public void ARsaSha2KeyTypePresented_IsMatchedToTheTokenPinOfSshRsa()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(5), Ed25519, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(1), "rsa-sha2-512", Seen);

        Assert.Equal(HostKeyImportStatus.RefusedUnattachedHashedPin, result.Status);
        Assert.Null(result.ConflictingFingerprint);
    }

    [Fact]
    public void ARevokedKeyHeldByATokenPin_IsRefusedAsRevokedAndIsNotReportedAsUnattached()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);
        store.AddRevokedKey("*", Fp(1));

        var result = service.TryImportNew("localhost", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.False(service.IsHeldOnlyByUnattachedHashedPin("localhost", 2222, Fp(1), Rsa));
    }

    [Fact]
    public void ThePredicate_AnswersTrueOnlyWhenNothingButATokenPinHoldsTheKey_AndWritesNothing()
    {
        var token = HashedTokenOf("[localhost]:2222");

        Assert.False(Predicate(static _ => { }));
        Assert.True(Predicate(store => store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed)));
        Assert.False(Predicate(store => store.TrustAdditionalAlgorithm(token, 22, Fp(2), Rsa, HostKeySource.UserConfirmed)));
        Assert.False(Predicate(store =>
        {
            store.TrustAdditionalAlgorithm("localhost", 2222, Fp(1), Rsa, HostKeySource.UserConfirmed);
            store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);
        }));
        Assert.False(Predicate(store =>
        {
            store.TrustEntry(token, 22, new HostKeyEntry(Fp(1), Seen, Seen, Rsa, HostKeySource.ImportedKnownHosts));
            store.TrustAdditionalAlgorithm(token, 22, Fp(1), Ed25519, HostKeySource.ImportedKnownHosts);
        }));
        Assert.False(Predicate(store =>
        {
            store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);
            store.AddRevokedKey("*", Fp(1));
        }));
        Assert.True(PredicateForHost(
            token,
            22,
            store => store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed)));
        Assert.False(PredicateForHost(
            token,
            22,
            store => store.TrustAdditionalAlgorithm(token, 22, Fp(2), Rsa, HostKeySource.UserConfirmed)));
    }

    [Fact]
    public void ATokenHostWhoseOwnTokenHoldsTheKeyNextToAPinOfAnotherType_IsRefusedAsUnattached()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(token, 22, Fp(2), Ed25519, HostKeySource.UserConfirmed);

        var same = service.TryImportNew(token, 22, Fp(1), Rsa, Seen);
        var other = service.TryImportNew(token, 22, Fp(3), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.RefusedUnattachedHashedPin, same.Status);
        Assert.Null(same.ConflictingFingerprint);
        Assert.Equal(HostKeyImportStatus.Refused, other.Status);
        Assert.Equal(Fp(1), other.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATokenPinLoadedWithoutAKeyType_IsRefusedAsUnattachedAndNeverReportsThePresentedKey(bool tokenHost)
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.LoadAdditionalEntriesFromConfig(
        [
            new KeyValuePair<string, HostKeyEntry>(
                $"{token}:22|{Ed25519}",
                new HostKeyEntry(Fp(1), Seen, Seen, string.Empty, HostKeySource.UserConfirmed))
        ]);

        var result = tokenHost
            ? service.TryImportNew(token, 22, Fp(1), Ed25519, Seen)
            : service.TryImportNew("localhost", 2222, Fp(1), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.RefusedUnattachedHashedPin, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    private static bool Predicate(Action<HostKeyStore> seed) => PredicateForHost("localhost", 2222, seed);

    private static bool PredicateForHost(string host, int port, Action<HostKeyStore> seed)
    {
        var (store, service) = Create();
        seed(store);
        var primaries = store.GetAllEntries();
        var additional = store.GetAllAdditionalEntries();
        var events = 0;
        service.EntryTrusted += (_, _) => events++;
        service.EntryReplaced += (_, _, _) => events++;
        service.EntryRemoved += _ => events++;

        var answer = service.IsHeldOnlyByUnattachedHashedPin(host, port, Fp(1), Rsa);

        Assert.Equal(primaries, store.GetAllEntries());
        Assert.Equal(additional, store.GetAllAdditionalEntries());
        Assert.Equal(0, events);
        return answer;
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
