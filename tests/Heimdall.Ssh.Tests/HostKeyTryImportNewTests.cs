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
/// <see cref="HostKeyTrustService.TryImportNew"/> adds a host only when nothing is stored for it, under
/// any spelling and in any form (primary, additional pin, hashed token), and never takes the changed-key path.
/// </summary>
public sealed class HostKeyTryImportNewTests
{
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Fact]
    public void ARefusalWhenAnotherSpellingHoldsAPrimaryKey_WritesNothing()
    {
        var (store, service) = Create();
        store.TrustEntry("localhost", 2222, Entry(1, Rsa));

        var result = service.TryImportNew("LOCALHOST.", 2222, Fp(2), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Equal(Fp(1), result.ConflictingFingerprint);
        Assert.Null(store.GetEntry("LOCALHOST.", 2222));
        Assert.Equal(Fp(1), Assert.Single(store.GetAllEntries()).Value.Fingerprint);
    }

    [Fact]
    public void ARefusalWhenOnlyAPlainOrphanPinIsStored_KeepsTheOrphan()
    {
        var (store, service) = Create();
        store.TrustAdditionalAlgorithm("localhost", 2222, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("LOCALHOST.", 2222, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Equal(Fp(1), result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
        Assert.Equal(Fp(1), store.GetAdditionalEntry("localhost", 2222, Rsa)?.Fingerprint);
    }

    [Fact]
    public void ARefusalWhenOnlyAHashedOrphanPinIsStored_KeepsTheOrphan()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew("localhost", 2222, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Equal(Fp(1), result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
        Assert.NotNull(store.GetAdditionalEntry(token, 22, Rsa));
    }

    [Fact]
    public void ARefusalWhenAHashedPrimaryIsStored_WritesNothing()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustEntry(token, 22, Entry(1, Rsa));

        var result = service.TryImportNew("localhost", 2222, Fp(2), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Equal(Fp(1), result.ConflictingFingerprint);
        Assert.Single(store.GetAllEntries());
    }

    [Fact]
    public void ARefusalWhenAnAdditionalPinSitsUnderTheExactHashedKey_WritesNothing()
    {
        var (store, service) = Create();
        var token = HashedTokenOf("[localhost]:2222");
        store.TrustAdditionalAlgorithm(token, 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void ARevokedKey_IsRefusedWithoutAConflictingFingerprint()
    {
        var (store, service) = Create();
        store.AddRevokedKey("*", Fp(2));

        var result = service.TryImportNew("newhost", 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void TheSameKeyAlreadyStoredUnderAnotherSpelling_IsAlreadyTrustedAndRaisesNothing()
    {
        var (store, service) = Create();
        store.TrustEntry("localhost", 2222, Entry(1, Rsa));
        var events = Subscribe(store, service);

        var result = service.TryImportNew("LOCALHOST.", 2222, Fp(1), Rsa, Seen);

        Assert.Equal(HostKeyImportStatus.AlreadyTrusted, result.Status);
        Assert.Empty(events);
        Assert.Single(store.GetAllEntries());
        Assert.Null(store.GetEntry("LOCALHOST.", 2222));
    }

    [Fact]
    public void AnUnknownHost_IsWrittenAsAPrimaryAndRaisesOnlyEntryTrusted()
    {
        var (store, service) = Create();
        var events = Subscribe(store, service);
        var blob = Convert.ToBase64String(new byte[] { 9, 8, 7 });

        var result = service.TryImportNew("newhost", 2222, Fp(1), Ed25519, Seen, blob);

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        var entry = store.GetEntry("newhost", 2222);
        Assert.NotNull(entry);
        Assert.Equal(Fp(1), entry.Fingerprint);
        Assert.Equal(Ed25519, entry.Algorithm);
        Assert.Equal(HostKeySource.ImportedKnownHosts, entry.Source);
        Assert.Equal(Seen, entry.FirstSeen);
        Assert.Equal(blob, entry.PublicKeyBase64);
        Assert.Equal(["hostkey newhost:2222", "trusted newhost:2222"], events);
    }

    [Fact]
    public void AnEmptyAlgorithm_IsAcceptedAndStoredAsUnknown()
    {
        var (store, service) = Create();

        var result = service.TryImportNew("newhost", 22, Fp(1), string.Empty, Seen);

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
        Assert.Equal("unknown", store.GetEntry("newhost", 22)?.Algorithm);
    }

    private static List<string> Subscribe(HostKeyStore store, HostKeyTrustService service)
    {
        var events = new List<string>();
        service.EntryTrusted += (key, _) => events.Add("trusted " + key);
        service.EntryReplaced += (key, _, _) => events.Add("replaced " + key);
        service.EntryRemoved += key => events.Add("removed " + key);
        service.AdditionalEntryTrusted += (key, _) => events.Add("additional " + key);
        store.HostKeyEvent += (key, _, _) => events.Add("hostkey " + key);
        return events;
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint([seed, seed, (byte)(seed + 1)]);

    private static HostKeyEntry Entry(byte seed, string algorithm)
        => new(Fp(seed), Seen, Seen, algorithm, HostKeySource.UserConfirmed);

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }
}
