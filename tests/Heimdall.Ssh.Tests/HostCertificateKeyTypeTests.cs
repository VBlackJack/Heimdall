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
using Heimdall.TestSupport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A certificate algorithm name says how the server proved its key, not what type the key is.
/// </summary>
public sealed class HostCertificateKeyTypeTests
{
    private const string Host = "web01.corp.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Ed25519Certificate = "ssh-ed25519-cert-v01@openssh.com";
    private const string RsaCertificate = "rsa-sha2-512-cert-v01@openssh.com";

    private static byte[] Ed25519Key() => TestHostAuthority.NewEd25519HostKey();

    private static byte[] RsaKey() => Convert.FromBase64String(
        SshKeyPairGenerator.Generate(SshKeyAlgorithm.Rsa2048, comment: string.Empty).PublicKeyOpenSsh.Split(' ')[1]);

    private static string Fingerprint(byte[] key) => HostKeyFormats.ComputeSha256Fingerprint(key);

    [Theory]
    [InlineData(Ed25519Certificate, false, Ed25519)]
    [InlineData(RsaCertificate, true, "ssh-rsa")]
    [InlineData("rsa-sha2-512", true, "rsa-sha2-512")]
    [InlineData(Ed25519, false, Ed25519)]
    public void ExtractKeyAlgorithm_TakesTheTypeFromTheKeyForCertificateNamesOnly(
        string name,
        bool rsa,
        string expected)
        => Assert.Equal(expected, SshConnectionFactory.ExtractKeyAlgorithm(name, rsa ? RsaKey() : Ed25519Key()));

    [Fact]
    public void KnownAdditionalKeyBehindACertificate_IsNotReportedAsChanged()
    {
        byte[] ed25519 = Ed25519Key();
        byte[] rsa = RsaKey();
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(Host, Port, Fingerprint(ed25519), Ed25519, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(Host, Port, Fingerprint(rsa), "ssh-rsa", HostKeySource.UserConfirmed);

        HostKeyVerifyResult result = trust.Verify(
            Host,
            Port,
            Fingerprint(rsa),
            SshConnectionFactory.ExtractKeyAlgorithm(RsaCertificate, rsa));

        Assert.True(result.Trusted);
    }

    [Fact]
    public void PrimaryKeyBehindACertificate_KeepsItsTypeAndStillExports()
    {
        byte[] key = Ed25519Key();
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(Host, Port, Fingerprint(key), Ed25519, HostKeySource.UserConfirmed, Convert.ToBase64String(key));

        trust.Verify(Host, Port, Fingerprint(key), SshConnectionFactory.ExtractKeyAlgorithm(Ed25519Certificate, key));

        Assert.Equal(Ed25519, store.GetEntry(Host, Port)?.Algorithm);
    }

    private static HostKeyEntry Relabelled(byte[] key, string? blob = null, string? fingerprint = null)
        => new(
            fingerprint ?? Fingerprint(key),
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            Ed25519Certificate,
            HostKeySource.UserConfirmed)
        {
            PublicKeyBase64 = blob ?? Convert.ToBase64String(key),
        };

    private static HostKeyEntry Pin(byte[] key, string type)
        => new(Fingerprint(key), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, type, HostKeySource.UserConfirmed);

    private static HostKeyStore Load(
        HostKeyEntry entry,
        IEnumerable<(string host, int port, HostKeyEntry? entry)>? others = null,
        IReadOnlyDictionary<string, HostKeyEntry>? additional = null)
    {
        HostKeyStore store = new();
        store.LoadEntriesFromConfig([(Host, Port, entry), .. others ?? []]);
        store.LoadAdditionalEntriesFromConfig(additional);
        return store;
    }

    [Fact]
    public void Load_RepairsARelabelledPrimary_WithoutTouchingItsFingerprint()
    {
        byte[] key = Ed25519Key();

        HostKeyStore store = Load(
            Relabelled(key),
            additional: new Dictionary<string, HostKeyEntry>
            {
                [$"{Host}:{Port}|ssh-rsa"] = Pin(RsaKey(), "ssh-rsa"),
            });

        Assert.Equal(Ed25519, store.GetEntry(Host, Port)?.Algorithm);
        Assert.Equal(Fingerprint(key), store.GetEntry(Host, Port)?.Fingerprint);
    }

    [Fact]
    public void Load_RepairsAnRsaEntryLabelledWithItsSignatureCertificateName()
    {
        byte[] key = RsaKey();

        HostKeyStore store = Load(Relabelled(key) with { Algorithm = RsaCertificate });

        Assert.Equal("ssh-rsa", store.GetEntry(Host, Port)?.Algorithm);
    }

    [Fact]
    public void EntryThatCannotBeRepaired_StillRefusesAnotherKeyOfItsTypeInAScan()
    {
        HostKeyStore store = Load(Relabelled(Ed25519Key()) with { PublicKeyBase64 = null });
        ScanHostKeyPins pins = new(new HostKeyTrustService(store));

        Assert.False(pins.Evaluate(Host, Port, Ed25519, Ed25519Key()));
    }

    public enum Blocker
    {
        NoBlob,
        UnreadableBlob,
        BlobOfAnotherType,
        FingerprintOfAnotherKey,
        OtherSpellingHoldsAnotherKey,
        AdditionalPinHoldsAnotherKey,
        HashedPinHoldsAnotherKey,
        PinOfUnknownTypeHoldsAnotherKey,
    }

    [Theory]
    [InlineData(Blocker.NoBlob)]
    [InlineData(Blocker.UnreadableBlob)]
    [InlineData(Blocker.BlobOfAnotherType)]
    [InlineData(Blocker.FingerprintOfAnotherKey)]
    [InlineData(Blocker.OtherSpellingHoldsAnotherKey)]
    [InlineData(Blocker.AdditionalPinHoldsAnotherKey)]
    [InlineData(Blocker.HashedPinHoldsAnotherKey)]
    [InlineData(Blocker.PinOfUnknownTypeHoldsAnotherKey)]
    public void Load_LeavesTheEntryAsItIs_WhenARepairConditionDoesNotHold(Blocker blocker)
    {
        byte[] key = Ed25519Key();
        byte[] other = Ed25519Key();
        HostKeyEntry entry = Relabelled(key);
        List<(string host, int port, HostKeyEntry? entry)> others = [];
        Dictionary<string, HostKeyEntry> additional = [];
        switch (blocker)
        {
            case Blocker.NoBlob:
                entry = entry with { PublicKeyBase64 = null };
                break;
            case Blocker.UnreadableBlob:
                entry = entry with { PublicKeyBase64 = "not base64!" };
                break;
            case Blocker.BlobOfAnotherType:
                entry = Relabelled(RsaKey());
                break;
            case Blocker.FingerprintOfAnotherKey:
                entry = Relabelled(key, fingerprint: Fingerprint(other));
                break;
            case Blocker.OtherSpellingHoldsAnotherKey:
                others.Add((Host.ToUpperInvariant(), Port, Pin(other, Ed25519)));
                break;
            case Blocker.AdditionalPinHoldsAnotherKey:
                additional[$"{Host}.:{Port}|{Ed25519}"] = Pin(other, Ed25519);
                break;
            case Blocker.HashedPinHoldsAnotherKey:
                others.Add((HashedToken(Host), Port, Pin(other, Ed25519)));
                break;
            case Blocker.PinOfUnknownTypeHoldsAnotherKey:
                others.Add((Host.ToUpperInvariant(), Port, Pin(other, "unknown")));
                break;
        }

        HostKeyStore store = Load(entry, others, additional);

        Assert.Equal(entry.Algorithm, store.GetEntry(Host, Port)?.Algorithm);
    }

    private static string HashedToken(string host)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(20);
        using HMACSHA1 hmac = new(salt);
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(host)))}";
    }
}
