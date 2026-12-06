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

using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

public class HostKeyTrustServiceHashedMultiTypeTests
{
    private const string Host = "host.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Ecdsa = "ecdsa-sha2-nistp256";
    private const string FpA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FpB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string FpNew = "SHA256:NNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNN";
    private const string FpOther = "SHA256:XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX";

    private static readonly byte[] SaltOne = [0x01, 0x02, 0x03, 0x04];
    private static readonly byte[] SaltTwo = [0x7A, 0x7B, 0x7C, 0x7D];

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;

    public HostKeyTrustServiceHashedMultiTypeTests()
    {
        _service = new HostKeyTrustService(_store);
    }

    private static string CreateHashedHost(string host, byte[] salt)
    {
        using System.Security.Cryptography.HMACSHA1 hmac = new(salt);
        byte[] hash = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(host));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    private void AddHashed(string token, string fingerprint, string algorithm)
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(token, Port, new HostKeyEntry(fingerprint, now, now, algorithm, HostKeySource.ImportedKnownHosts));
    }

    [Fact]
    public void Verify_HostHashedUnderTwoKeyTypes_TrustsTheKeyOfEitherType()
    {
        AddHashed(CreateHashedHost(Host, SaltOne), FpA, Ed25519);
        AddHashed(CreateHashedHost(Host, SaltTwo), FpB, Ecdsa);

        var ed25519 = _service.Verify(Host, Port, FpA, Ed25519);
        var ecdsa = _service.Verify(Host, Port, FpB, Ecdsa);

        Assert.True(ed25519.Trusted);
        Assert.False(ed25519.FirstUse);
        Assert.True(ecdsa.Trusted);
        Assert.False(ecdsa.FirstUse);
    }

    [Fact]
    public void Verify_HostHashedUnderTwoKeyTypes_ReportsTheStoredKeyOfThePresentedType()
    {
        AddHashed(CreateHashedHost(Host, SaltOne), FpA, Ed25519);
        AddHashed(CreateHashedHost(Host, SaltTwo), FpB, Ecdsa);

        var ecdsa = _service.Verify(Host, Port, FpOther, Ecdsa);
        var ed25519 = _service.Verify(Host, Port, FpOther, Ed25519);

        Assert.False(ecdsa.Trusted);
        Assert.Equal(FpB, ecdsa.StoredFingerprint);
        Assert.False(ed25519.Trusted);
        Assert.Equal(FpA, ed25519.StoredFingerprint);
    }

    [Fact]
    public void GetEntry_WithAnAlgorithm_PrefersTheHashedEntryOfThatAlgorithm()
    {
        AddHashed(CreateHashedHost(Host, SaltOne), FpA, Ed25519);
        AddHashed(CreateHashedHost(Host, SaltTwo), FpB, Ecdsa);

        Assert.Equal(FpA, _service.GetEntry(Host, Port, Ed25519)?.Fingerprint);
        Assert.Equal(FpB, _service.GetEntry(Host, Port, Ecdsa)?.Fingerprint);
    }

    [Fact]
    public void Trust_ChangedKeyAgainstTwoHashedEntries_RemovesBothTwins()
    {
        string tokenA = CreateHashedHost(Host, SaltOne);
        string tokenB = CreateHashedHost(Host, SaltTwo);
        AddHashed(tokenA, FpA, Ed25519);
        AddHashed(tokenB, FpB, Ecdsa);
        var keyRemoved = new List<string>();
        _store.KeyRemoved += keyRemoved.Add;

        _service.Trust(Host, Port, FpNew, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal([$"{Host}:{Port}"], _store.GetAllEntries().Keys.ToArray());
        Assert.Equal(
            new[] { $"{tokenA}:{Port}", $"{tokenB}:{Port}" }.OrderBy(static k => k, StringComparer.Ordinal).ToArray(),
            keyRemoved.OrderBy(static k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Trust_UnchangedKeyOfOneHashedTwin_LeavesTheOtherTypeTrusted()
    {
        AddHashed(CreateHashedHost(Host, SaltOne), FpA, Ed25519);
        string tokenB = CreateHashedHost(Host, SaltTwo);
        AddHashed(tokenB, FpB, Ecdsa);

        _service.Trust(Host, Port, FpA, Ed25519, HostKeySource.UserConfirmed);

        // The other twin is kept (not forgotten); the plain entry now decides trust alone.
        Assert.True(_store.GetAllEntries().ContainsKey($"{tokenB}:{Port}"));
        Assert.True(_service.Verify(Host, Port, FpA, Ed25519).Trusted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Trust_OfTheKeyAHashedTwinAlreadyHolds_IsAnUnchangedTrustWhateverTheTwinOrder(bool trustedTwinSortsFirst)
    {
        string first = CreateHashedHost(Host, SaltOne);
        string second = CreateHashedHost(Host, SaltTwo);
        bool firstIsLow = string.CompareOrdinal(first, second) < 0;
        string low = firstIsLow ? first : second;
        string high = firstIsLow ? second : first;
        AddHashed(trustedTwinSortsFirst ? low : high, FpA, Ed25519);
        AddHashed(trustedTwinSortsFirst ? high : low, FpB, Ecdsa);
        _store.TrustAdditionalAlgorithm(Host, Port, FpOther, "ssh-rsa", HostKeySource.UserConfirmed);
        var trusted = new List<string>();
        var replaced = new List<string>();
        _service.EntryTrusted += (key, _) => trusted.Add(key);
        _service.EntryReplaced += (key, _, _) => replaced.Add(key);

        _service.Trust(Host, Port, FpA, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal([$"{Host}:{Port}"], trusted);
        Assert.Empty(replaced);
        Assert.NotNull(_store.GetAdditionalEntry(Host, Port, "ssh-rsa"));
        Assert.Equal(2, _store.GetAllEntries().Count);
    }
}
