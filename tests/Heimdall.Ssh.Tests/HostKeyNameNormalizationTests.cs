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
/// Pins host name normalization at read time: a stored key is found, trusted, revoked and
/// refreshed under every spelling of its host name, while the stored data itself is never rewritten.
/// </summary>
public sealed class HostKeyNameNormalizationTests
{
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private const string Ecdsa = "ecdsa-sha2-nistp256";
    private const string FpA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FpB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string FpC = "SHA256:CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
    private const string FpRsa = "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";
    private const string FpEcdsa = "SHA256:EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";

    private static readonly DateTimeOffset Old = DateTimeOffset.UtcNow.AddDays(-30);
    private static readonly byte[] SaltOne = [0x01, 0x02, 0x03, 0x04];
    private static readonly byte[] SaltTwo = [0x7A, 0x7B, 0x7C, 0x7D];

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;

    public HostKeyNameNormalizationTests()
    {
        _service = new HostKeyTrustService(_store);
    }

    private static string HashOf(string text, byte[] salt)
    {
        using HMACSHA1 hmac = new(salt);
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    private void StoreAs(string host, string fingerprint, string algorithm, int port = Port)
        => _store.TrustEntry(
            host,
            port,
            new HostKeyEntry(fingerprint, Old, Old, algorithm, HostKeySource.ImportedKnownHosts));

    private void StoreAdditionalAs(string host, string fingerprint, string algorithm, int port = Port)
        => _store.TrustAdditionalAlgorithm(host, port, fingerprint, algorithm, HostKeySource.UserConfirmed);

    private static string[] Sorted(IEnumerable<string> keys) => [.. keys.OrderBy(static k => k, StringComparer.Ordinal)];

    [Theory]
    [InlineData("web01.corp", "WEB01.corp")]
    [InlineData("WEB01.CORP.", "web01.corp")]
    [InlineData("web01.corp", "web01.corp.")]
    [InlineData("::1", "0:0:0:0:0:0:0:1")]
    [InlineData("2001:db8::1", "2001:DB8:0:0:0:0:0:1")]
    [InlineData("10.0.0.1", "::ffff:10.0.0.1")]
    public void Verify_ATrustedKey_IsTrustedUnderEveryOtherSpellingOfItsHost(string stored, string presented)
    {
        StoreAs(stored, FpA, Ed25519);

        HostKeyVerifyResult same = _service.Verify(presented, Port, FpA, Ed25519);
        HostKeyVerifyResult other = _service.Verify(presented, Port, FpB, Ed25519);

        Assert.True(same.Trusted);
        Assert.False(same.FirstUse);
        Assert.Equal(FpA, same.StoredFingerprint);
        Assert.False(other.Trusted);
        Assert.False(other.FirstUse);
        Assert.Equal(FpA, other.StoredFingerprint);
        Assert.Null(other.KnownAlgorithms);
    }

    [Fact]
    public void Verify_ADifferentHost_IsStillAFirstUse()
    {
        StoreAs("web01.corp", FpA, Ed25519);

        HostKeyVerifyResult result = _service.Verify("web02.corp", Port, FpA, Ed25519);

        Assert.True(result.FirstUse);
    }

    [Fact]
    public void GetEntry_IsFoundUnderAnotherSpelling_WithAndWithoutAnAlgorithm()
    {
        StoreAs("web01.corp", FpA, Ed25519);

        Assert.Equal(FpA, _service.GetEntry("WEB01.corp.", Port)?.Fingerprint);
        Assert.Equal(FpA, _service.GetEntry("WEB01.corp.", Port, Ed25519)?.Fingerprint);
        Assert.Equal(FpA, _service.GetEffectiveEntry("Web01.CORP", Port)?.Fingerprint);
    }

    [Fact]
    public void ClassifyNewAlgorithm_AndTrustNewAlgorithm_WorkAcrossSpellings()
    {
        StoreAs("web01.corp", FpA, Ed25519);

        IReadOnlyList<string>? known = _service.ClassifyNewAlgorithm("WEB01.corp.", Port, FpRsa, Rsa);
        bool added = _service.TrustNewAlgorithm("WEB01.corp.", Port, FpRsa, Rsa, HostKeySource.UserConfirmed);

        Assert.Equal([Ed25519], known);
        Assert.True(added);
        Assert.True(_service.Verify("web01.corp", Port, FpRsa, Rsa).Trusted);
        Assert.True(_service.Verify("WEB01.corp", Port, FpA, Ed25519).Trusted);
        Assert.Null(_service.FindSpellingConflict("web01.corp", Port, FpRsa, Rsa));
    }

    [Fact]
    public void Verify_SpellingsHoldingKeysOfOtherTypes_AreOneHost_AndNeverTheSofterNewTypePrompt()
    {
        StoreAs("WEB01.corp", FpRsa, Rsa);
        StoreAs("web01.corp", FpB, Ed25519);

        HostKeyVerifyResult rsaKey = _service.Verify("web01.corp", Port, FpRsa, "rsa-sha2-512");
        HostKeyVerifyResult edKey = _service.Verify("WEB01.corp", Port, FpB, Ed25519);
        HostKeyVerifyResult changedRsa = _service.Verify("web01.corp", Port, FpC, Rsa);
        HostKeyVerifyResult newType = _service.Verify("web01.corp", Port, FpEcdsa, Ecdsa);

        Assert.True(rsaKey.Trusted);
        Assert.True(edKey.Trusted);
        Assert.False(changedRsa.Trusted);
        Assert.False(changedRsa.FirstUse);
        Assert.Null(changedRsa.KnownAlgorithms);
        Assert.Equal([Ed25519, Rsa], newType.KnownAlgorithms);
    }

    [Theory]
    [InlineData("web01.corp", "WEB01.CORP.", 22)]
    [InlineData("WEB01.CORP.", "web01.corp", 22)]
    [InlineData("0:0:0:0:0:0:0:1", "::1", 22)]
    [InlineData("::1", "0:0:0:0:0:0:0:1", 22)]
    [InlineData("[web01.corp]:2222", "WEB01.corp.", 2222)]
    [InlineData("web01.corp,web02.corp", "WEB02.CORP.", 22)]
    public void IsRevoked_ARevocationWrittenUnderOneSpelling_BlocksEveryOtherSpelling(string rule, string host, int port)
    {
        _store.AddRevokedKey(rule, FpA);

        Assert.True(_store.IsRevoked(host, port, FpA));
        Assert.True(_service.IsRevoked(host, port, FpA));
        Assert.False(_store.IsRevoked(host, port, FpB));
    }

    [Fact]
    public void IsRevoked_ADifferentHost_IsNotRevoked()
    {
        _store.AddRevokedKey("web01.corp", FpA);

        Assert.False(_store.IsRevoked("web02.corp.", Port, FpA));
    }

    [Fact]
    public void Verify_ARevokedKeyUnderAnotherSpelling_IsNeverTrusted()
    {
        StoreAs("web01.corp", FpA, Ed25519);
        _store.AddRevokedKey("WEB01.CORP.", FpA);

        HostKeyVerifyResult result = _service.Verify("web01.corp", Port, FpA, Ed25519);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Null(result.StoredFingerprint);
        Assert.Null(_service.ClassifyNewAlgorithm("web01.corp", Port, FpA, Rsa));
    }

    [Fact]
    public void IsRevoked_ANegationPattern_CanNeverLiftARevocationAnotherSpellingMatches()
    {
        _store.AddRevokedKey("*,!web01.corp", FpA);

        // The negation names web01.corp as written, but the wildcard revokes the dotted spelling
        // and the evaluations are OR-ed: a spelling the negation does not name is never exempted.
        Assert.True(_store.IsRevoked("web01.corp.", Port, FpA));
        Assert.True(_store.IsRevoked("WEB01.CORP.", Port, FpA));
        Assert.True(_store.IsRevoked("web02.corp", Port, FpA));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(2222)]
    public void Verify_AHashedKnownHostsLineForTheLowercasedName_MatchesAMixedCaseHost(int port)
    {
        string name = port == 22 ? "web01.corp" : $"[web01.corp]:{port}";
        StoreAs(HashOf(name, SaltOne), FpA, Ed25519, port);

        HostKeyVerifyResult same = _service.Verify("WEB01.corp", port, FpA, Ed25519);
        HostKeyVerifyResult other = _service.Verify("WEB01.corp", port, FpB, Ed25519);

        Assert.True(same.Trusted);
        Assert.False(same.FirstUse);
        Assert.False(other.Trusted);
        Assert.False(other.FirstUse);
        Assert.Equal(FpA, other.StoredFingerprint);
    }

    [Fact]
    public void IsRevoked_AHashedRevocationOfTheLowercasedName_BlocksAMixedCaseHost()
    {
        _store.AddRevokedKey(HashOf("web01.corp", SaltTwo), FpA);

        Assert.True(_store.IsRevoked("WEB01.corp", Port, FpA));
        Assert.True(_store.IsRevoked("Web01.CORP.", Port, FpA));
        Assert.False(_store.IsRevoked("web02.corp", Port, FpA));
    }

    [Fact]
    public void Verify_TwoSpellingsHoldingDifferentKeysOfTheSameType_AreOneChangedKey()
    {
        StoreAs("WEB01.corp", FpA, Ed25519);
        StoreAs("web01.corp", FpB, Ed25519);

        HostKeyVerifyResult first = _service.Verify("WEB01.corp", Port, FpA, Ed25519);
        HostKeyVerifyResult second = _service.Verify("web01.corp", Port, FpB, Ed25519);
        HostKeyVerifyResult third = _service.Verify("web01.corp.", Port, FpC, Ed25519);

        Assert.False(first.Trusted);
        Assert.False(first.FirstUse);
        Assert.Equal(FpB, first.StoredFingerprint);
        Assert.Null(first.KnownAlgorithms);
        Assert.False(second.Trusted);
        Assert.False(second.FirstUse);
        Assert.Equal(FpA, second.StoredFingerprint);
        Assert.False(third.Trusted);
        Assert.False(third.FirstUse);
        Assert.NotNull(third.StoredFingerprint);
        Assert.NotNull(_service.GetEntry("web01.corp", Port));
        Assert.Equal(FpB, _service.FindSpellingConflict("WEB01.corp", Port, FpA, Ed25519));
        Assert.Null(_service.ClassifyNewAlgorithm("web01.corp", Port, FpRsa, Rsa));
        Assert.False(_service.TrustNewAlgorithm("web01.corp", Port, FpRsa, Rsa, HostKeySource.UserConfirmed));
    }

    [Fact]
    public void Verify_TwoSpellingsHoldingTheSameKey_AreNotAConflict()
    {
        StoreAs("WEB01.corp", FpA, Ed25519);
        StoreAs("web01.corp", FpA, Ed25519);

        Assert.Null(_service.FindSpellingConflict("web01.corp", Port, FpA, Ed25519));
        Assert.True(_service.Verify("web01.corp.", Port, FpA, Ed25519).Trusted);
    }

    [Fact]
    public void Verify_ALegacyPinOfAnUnknownTypeCollidingWithAnotherSpelling_IsNeverTrusted()
    {
        StoreAs("WEB01.corp", FpA, "unknown");
        StoreAs("web01.corp", FpB, Ed25519);

        HostKeyVerifyResult result = _service.Verify("web01.corp", Port, FpB, Ed25519);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(FpA, result.StoredFingerprint);
        Assert.Null(result.KnownAlgorithms);
        Assert.Null(_service.ClassifyNewAlgorithm("web01.corp", Port, FpRsa, Rsa));
    }

    [Fact]
    public void Trust_AcceptingWhileTwoSpellingsDisagree_ForgetsEveryOtherPinOfTheHost()
    {
        StoreAs("WEB01.corp", FpA, Ed25519);
        StoreAdditionalAs("WEB01.corp", FpRsa, Rsa);
        StoreAs("web01.corp", FpB, Ed25519);
        StoreAdditionalAs("Web01.corp", FpEcdsa, Ecdsa);
        Assert.NotNull(_service.FindSpellingConflict("web01.corp", Port, FpC, Ed25519));
        List<string> removed = [];
        _service.EntryRemoved += removed.Add;

        _service.Trust("web01.corp", Port, FpC, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal(["web01.corp:22"], Sorted(_store.GetAllEntries().Keys));
        Assert.Empty(_store.GetAllAdditionalEntries());
        Assert.Contains("WEB01.corp:22", removed);
        Assert.True(_service.Verify("WEB01.corp.", Port, FpC, Ed25519).Trusted);
        Assert.False(_service.Verify("web01.corp", Port, FpA, Ed25519).Trusted);
        Assert.False(_service.Verify("web01.corp", Port, FpRsa, Rsa).Trusted);
        Assert.False(_service.Verify("web01.corp", Port, FpEcdsa, Ecdsa).Trusted);
    }

    [Fact]
    public void Trust_AcceptingOneOfTheDisagreeingKeys_StillClearsTheDisagreement()
    {
        StoreAs("WEB01.corp", FpA, Ed25519);
        StoreAs("web01.corp", FpB, Ed25519);

        _service.Trust("WEB01.corp", Port, FpA, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal(["WEB01.corp:22"], Sorted(_store.GetAllEntries().Keys));
        Assert.Null(_service.FindSpellingConflict("web01.corp", Port, FpA, Ed25519));
        HostKeyVerifyResult result = _service.Verify("web01.corp", Port, FpA, Ed25519);
        Assert.True(result.Trusted);
        Assert.False(result.FirstUse);
    }

    [Fact]
    public void Trust_AnUnchangedKeyStoredUnderAnotherSpelling_IsRefreshedWhereItIsStored()
    {
        StoreAs("web01.corp", FpA, Ed25519);
        List<string> removed = [];
        List<string> trusted = [];
        List<string> persisted = [];
        _service.EntryRemoved += removed.Add;
        _service.EntryTrusted += (key, _) => trusted.Add(key);
        _store.HostKeyEvent += (key, _, _) => persisted.Add(key);

        _service.Trust("WEB01.corp", Port, FpA, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal(["web01.corp:22"], Sorted(_store.GetAllEntries().Keys));
        Assert.Empty(removed);
        Assert.Equal(["web01.corp:22"], trusted);
        Assert.Equal(["web01.corp:22"], persisted);
        Assert.Equal(HostKeySource.UserConfirmed, _store.GetEntry("web01.corp", Port)!.Source);
        Assert.True(_store.GetEntry("web01.corp", Port)!.LastSeen > Old);
    }

    [Fact]
    public void TrustForSession_AppliesToEverySpellingOfTheHost_AndIsReplacedByADurableTrust()
    {
        _service.TrustForSession("WEB01.corp", Port, FpA, Ed25519);

        HostKeyVerifyResult result = _service.Verify("web01.corp.", Port, FpA, Ed25519);

        Assert.True(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(FpA, result.StoredFingerprint);
        Assert.NotNull(_store.GetSessionEntry("web01.corp", Port));

        _service.Trust("Web01.CORP", Port, FpB, Ed25519, HostKeySource.UserConfirmed);

        Assert.Null(_store.GetSessionEntry("WEB01.corp", Port));
    }

    [Fact]
    public void Verify_AnAdditionalPinStoredUnderAnotherSpelling_IsRefreshedUnderItsOwnKey()
    {
        StoreAs("WEB01.corp", FpA, Ed25519);
        _store.LoadAdditionalEntriesFromConfig(
        [
            new("WEB01.corp:22|ssh-rsa", new HostKeyEntry(FpRsa, Old, Old, Rsa, HostKeySource.UserConfirmed)),
        ]);
        string[] additionalBefore = Sorted(_store.GetAllAdditionalEntries().Keys);
        List<string> refreshed = [];
        _store.AdditionalKeyTrusted += (key, _) => refreshed.Add(key);

        HostKeyVerifyResult result = _service.Verify("web01.corp", Port, FpRsa, "rsa-sha2-512");

        Assert.True(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(additionalBefore, Sorted(_store.GetAllAdditionalEntries().Keys));
        Assert.Equal(["WEB01.corp:22|ssh-rsa"], refreshed);
        Assert.Equal(FpRsa, _service.GetEntry("web01.corp", Port, Rsa)?.Fingerprint);
    }

    [Fact]
    public void Verify_AnAdditionalPinWithNoPrimaryLeft_TrustsUnderAnotherSpelling()
    {
        StoreAdditionalAs("WEB01.corp", FpRsa, Rsa);

        HostKeyVerifyResult result = _service.Verify("web01.corp.", Port, FpRsa, Rsa);

        Assert.True(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(["WEB01.corp:22|ssh-rsa"], Sorted(_store.GetAllAdditionalEntries().Keys));
    }

    [Fact]
    public void LoadFromConfig_DoesNotSeedAGatewayHostThatIsStoredUnderAnotherSpelling()
    {
        StoreAs("jump.corp", FpA, Ed25519);

        _store.LoadFromConfig(
        [
            ("JUMP.corp", Port, "SHA256:gatewayOne"),
            ("jump.corp.", Port, "SHA256:gatewayTwo"),
            ("other.corp", Port, "SHA256:gatewayThree"),
            ("New.corp", Port, "SHA256:gatewayFour"),
            ("new.CORP", Port, "SHA256:gatewayFive"),
        ]);

        Assert.Equal(
            ["New.corp:22", "jump.corp:22", "other.corp:22"],
            Sorted(_store.GetAllEntries().Keys));
        Assert.Equal(FpA, _service.GetEntry("JUMP.corp", Port)?.Fingerprint);
    }

    [Fact]
    public void Lookups_NeverRewriteTheStoredData()
    {
        StoreAs("WEB01.corp", FpA, Ed25519);
        StoreAs("web01.corp.", FpRsa, Rsa);
        StoreAdditionalAs("Web01.corp", FpEcdsa, Ecdsa);
        string[] keysBefore = Sorted(_store.GetAllEntries().Keys);
        string[] additionalBefore = Sorted(_store.GetAllAdditionalEntries().Keys);
        List<string> events = [];
        _store.HostKeyEvent += (key, _, _) => events.Add($"persist {key}");
        _store.KeyRemoved += key => events.Add($"removed {key}");
        _store.AdditionalKeyTrusted += (key, _) => events.Add($"additional {key}");
        _store.AdditionalKeyRemoved += key => events.Add($"additional-removed {key}");
        _service.EntryTrusted += (key, _) => events.Add($"trusted {key}");
        _service.EntryRemoved += key => events.Add($"entry-removed {key}");
        _service.EntryReplaced += (key, _, _) => events.Add($"replaced {key}");

        foreach (string spelling in new[] { "web01.corp", "WEB01.CORP.", "Web01.Corp" })
        {
            Assert.NotNull(_service.GetEntry(spelling, Port));
            Assert.NotNull(_service.GetEntry(spelling, Port, Rsa));
            Assert.NotNull(_service.GetEffectiveEntry(spelling, Port));
            Assert.Null(_service.FindSpellingConflict(spelling, Port, FpA, Ed25519));
            Assert.Null(_service.ClassifyNewAlgorithm(spelling, Port, FpC, Ed25519));
            Assert.False(_service.IsRevoked(spelling, Port, FpA));
        }

        Assert.Empty(events);
        Assert.Equal(keysBefore, Sorted(_store.GetAllEntries().Keys));
        Assert.Equal(additionalBefore, Sorted(_store.GetAllAdditionalEntries().Keys));

        // A verification refreshes LastSeen, and only ever under the key the entry is stored under.
        Assert.True(_service.Verify("web01.corp", Port, FpA, Ed25519).Trusted);
        Assert.True(_service.Verify("WEB01.CORP.", Port, FpRsa, Rsa).Trusted);
        Assert.True(_service.Verify("web01.corp", Port, FpEcdsa, Ecdsa).Trusted);

        Assert.Equal(keysBefore, Sorted(_store.GetAllEntries().Keys));
        Assert.Equal(additionalBefore, Sorted(_store.GetAllAdditionalEntries().Keys));
        Assert.All(events, e => Assert.Matches(@"^(persist (WEB01\.corp|web01\.corp\.):22|additional Web01\.corp:22\|ecdsa-sha2-nistp256)$", e));
    }

    [Fact]
    public void Verify_ATokenOrphanPin_NeverTrustsByItself()
    {
        string token = HashOf("host.example.com", SaltOne);
        _store.LoadAdditionalEntriesFromConfig(
        [
            new KeyValuePair<string, HostKeyEntry>(
                $"{token}:22|{Rsa}",
                new HostKeyEntry(FpRsa, Old, Old, Rsa, HostKeySource.ImportedKnownHosts)),
        ]);

        HostKeyVerifyResult result = _service.Verify("host.example.com", Port, FpRsa, Rsa);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
    }

    [Fact]
    public void Trust_AChangedKey_ForgetsTheHashedTokenPinsOfThatHostEvenWhileAPrimaryExists()
    {
        string token = HashOf("host.example.com", SaltOne);
        StoreAs("host.example.com", FpA, Ed25519);
        _store.LoadAdditionalEntriesFromConfig(
        [
            new KeyValuePair<string, HostKeyEntry>(
                $"{token}:22|{Rsa}",
                new HostKeyEntry(FpRsa, Old, Old, Rsa, HostKeySource.ImportedKnownHosts)),
        ]);

        _service.Trust("host.example.com", Port, FpB, Ed25519, HostKeySource.UserConfirmed);

        Assert.Empty(_store.GetAllAdditionalEntries());
        Assert.NotNull(_service.ClassifyNewAlgorithm("host.example.com", Port, FpRsa, Rsa));
    }

    [Fact]
    public void Trust_AChangedKey_SparesTheTokenPinsOfOtherHostsAndOtherPorts()
    {
        string otherHost = HashOf("other.example", SaltOne);
        string otherPort = HashOf("[host.example.com]:2222", SaltTwo);
        StoreAs("host.example.com", FpA, Ed25519);
        _store.LoadAdditionalEntriesFromConfig(
        [
            new KeyValuePair<string, HostKeyEntry>(
                $"{otherHost}:22|{Rsa}",
                new HostKeyEntry(FpRsa, Old, Old, Rsa, HostKeySource.ImportedKnownHosts)),
            new KeyValuePair<string, HostKeyEntry>(
                $"{otherPort}:2222|{Rsa}",
                new HostKeyEntry(FpRsa, Old, Old, Rsa, HostKeySource.ImportedKnownHosts)),
        ]);

        _service.Trust("host.example.com", Port, FpB, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal(
            Sorted([$"{otherHost}:22|{Rsa}", $"{otherPort}:2222|{Rsa}"]),
            Sorted(_store.GetAllAdditionalEntries().Keys));
    }

    [Fact]
    public void Trust_AHashedPrimaryMovingToPlain_TakesItsAdditionalPinsWithIt()
    {
        string token = HashOf("host.example.com", SaltOne);
        StoreAs(token, FpA, Ed25519);
        _store.LoadAdditionalEntriesFromConfig(
        [
            new KeyValuePair<string, HostKeyEntry>(
                $"{token}:22|{Rsa}",
                new HostKeyEntry(FpRsa, Old, Old, Rsa, HostKeySource.ImportedKnownHosts)),
        ]);

        _service.Trust("host.example.com", Port, FpA, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal(["host.example.com:22"], Sorted(_store.GetAllEntries().Keys));
        Assert.Empty(_store.GetAllAdditionalEntries());
    }

    [Fact]
    public void EnumerateAdditionalEntries_IsALiveViewNotACopy()
    {
        IEnumerable<KeyValuePair<string, HostKeyEntry>> view = _store.EnumerateAdditionalEntries();
        Assert.Empty(view);

        StoreAdditionalAs("host.example.com", FpRsa, Rsa);

        Assert.Equal(["host.example.com:22|ssh-rsa"], view.Select(static pair => pair.Key).ToArray());
    }
}
