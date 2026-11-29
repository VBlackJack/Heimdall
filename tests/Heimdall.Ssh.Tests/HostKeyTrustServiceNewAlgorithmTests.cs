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

/// <summary>
/// Pins the "known host, new key type" verdict: a host trusted under one key type that presents
/// a key of another type is asked to add it, while a different key of a type it already holds is
/// still a changed key.
/// </summary>
public class HostKeyTrustServiceNewAlgorithmTests
{
    private const string Host = "host.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Ecdsa = "ecdsa-sha2-nistp256";
    private const string Rsa = "ssh-rsa";
    private const string FpEd25519 = "SHA256:OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO";
    private const string FpEcdsa = "SHA256:EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";
    private const string FpRsa = "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";
    private const string FpOther = "SHA256:XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX";

    private static readonly byte[] SaltOne = [0x01, 0x02, 0x03, 0x04];
    private static readonly byte[] SaltTwo = [0x7A, 0x7B, 0x7C, 0x7D];

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;

    public HostKeyTrustServiceNewAlgorithmTests()
    {
        _service = new HostKeyTrustService(_store);
    }

    private void Pin(string algorithm, string fingerprint)
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Host, Port, new HostKeyEntry(fingerprint, now, now, algorithm, HostKeySource.UserConfirmed));
    }

    [Fact]
    public void Verify_PinnedEd25519_PresentedRsaSha2_IsANewAlgorithmListingEd25519()
    {
        Pin(Ed25519, FpEd25519);

        var result = _service.Verify(Host, Port, FpRsa, "rsa-sha2-512");

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(FpEd25519, result.StoredFingerprint);
        Assert.True(result.IsNewAlgorithm);
        Assert.Equal([Ed25519], result.KnownAlgorithms);
    }

    [Fact]
    public void Verify_PinnedEd25519_PresentedOtherEd25519Key_IsAChangedKey()
    {
        Pin(Ed25519, FpEd25519);

        var result = _service.Verify(Host, Port, FpOther, Ed25519);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.False(result.IsNewAlgorithm);
        Assert.Null(result.KnownAlgorithms);
    }

    [Fact]
    public void Verify_PinnedRsa_PresentedOtherKeyUnderRsaSha2_IsAChangedKey()
    {
        Pin(Rsa, FpRsa);

        var result = _service.Verify(Host, Port, FpOther, "rsa-sha2-512");

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_AdditionalEntryOfThePresentedType_WithAnotherKey_IsAChangedKey()
    {
        Pin(Ed25519, FpEd25519);
        _store.TrustAdditionalAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);

        var result = _service.Verify(Host, Port, FpOther, "rsa-sha2-256");

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_EntryWithAnUnknownAlgorithm_IsAChangedKey()
    {
        Pin("unknown", FpEd25519);

        var result = _service.Verify(Host, Port, FpRsa, Rsa);

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_EntryWithAnUnrecognizedAlgorithm_IsAChangedKey()
    {
        Pin("ssh-future-key", FpEd25519);

        var result = _service.Verify(Host, Port, FpRsa, Rsa);

        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_CertificateTypePresented_IsAChangedKey()
    {
        Pin(Ed25519, FpEd25519);

        var result = _service.Verify(Host, Port, FpRsa, "ssh-ed25519-cert-v01@openssh.com");

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_RevokedPresentedKey_IsNotANewAlgorithm()
    {
        Pin(Ed25519, FpEd25519);
        _store.AddRevokedKey(Host, FpRsa);

        var result = _service.Verify(Host, Port, FpRsa, Rsa);

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
        Assert.Null(result.StoredFingerprint);
    }

    [Fact]
    public void Verify_SessionOnlyHost_IsNotANewAlgorithm()
    {
        _store.TrustForSession(Host, Port, FpEd25519, Ed25519);

        var result = _service.Verify(Host, Port, FpRsa, Rsa);

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_HostHashedUnderTwoTypes_PresentedThirdType_ListsBothKnownTypes()
    {
        AddHashed(CreateHashedHost(Host, SaltOne), FpEd25519, Ed25519);
        AddHashed(CreateHashedHost(Host, SaltTwo), FpEcdsa, Ecdsa);

        var result = _service.Verify(Host, Port, FpRsa, Rsa);

        Assert.True(result.IsNewAlgorithm);
        Assert.Equal([Ecdsa, Ed25519], result.KnownAlgorithms);
    }

    [Fact]
    public void Verify_PlainEd25519WithAHashedRsaTwin_PresentedAnotherRsaKey_IsNotANewAlgorithm()
    {
        Pin(Ed25519, FpEd25519);
        AddHashed(CreateHashedHost(Host, SaltOne), FpRsa, Rsa);

        var result = _service.Verify(Host, Port, FpOther, "rsa-sha2-512");

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
        Assert.False(_service.TrustNewAlgorithm(Host, Port, FpOther, "rsa-sha2-512", HostKeySource.UserConfirmed));
        Assert.Null(_store.GetAdditionalEntry(Host, Port, Rsa));
    }

    [Fact]
    public void Verify_PlainEd25519WithAHashedRsaTwin_PresentedEcdsa_ListsBothTypes()
    {
        Pin(Ed25519, FpEd25519);
        AddHashed(CreateHashedHost(Host, SaltOne), FpRsa, Rsa);

        var result = _service.Verify(Host, Port, FpEcdsa, Ecdsa);

        Assert.True(result.IsNewAlgorithm);
        Assert.Equal([Rsa, Ed25519], result.KnownAlgorithms!.OrderByDescending(static t => t, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Verify_StoredRsa_SessionTrustedEd25519_PresentedAnotherEd25519Key_IsNotANewAlgorithm()
    {
        Pin(Rsa, FpRsa);
        _store.TrustForSession(Host, Port, FpEd25519, Ed25519);

        var result = _service.Verify(Host, Port, FpOther, Ed25519);

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_AdditionalEntryOutlivingARemovedHashedPrimary_StillDecidesTrust()
    {
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        Assert.True(_service.TrustNewAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed));
        Assert.True(_service.Remove(token, Port));

        var other = _service.Verify(Host, Port, FpOther, Rsa);
        var same = _service.Verify(Host, Port, FpRsa, Rsa);

        Assert.False(other.Trusted);
        Assert.False(other.FirstUse);
        Assert.Equal(FpRsa, other.StoredFingerprint);
        Assert.False(other.IsNewAlgorithm);
        Assert.True(same.Trusted);
        Assert.False(same.FirstUse);
    }

    [Fact]
    public void Verify_OrphanedAdditionalEntry_PresentedAnotherType_IsANewAlgorithm()
    {
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        Assert.True(_service.TrustNewAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed));
        Assert.True(_service.Remove(token, Port));

        var result = _service.Verify(Host, Port, FpEcdsa, Ecdsa);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(FpRsa, result.StoredFingerprint);
        Assert.Equal([Rsa], result.KnownAlgorithms);
    }

    [Fact]
    public void Trust_ReplacingAnOrphanedAdditionalKey_ForgetsTheOldPin()
    {
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        Assert.True(_service.TrustNewAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed));
        Assert.True(_service.Remove(token, Port));

        _service.Trust(Host, Port, FpOther, Rsa, HostKeySource.UserConfirmed);

        Assert.Null(_store.GetAdditionalEntry(Host, Port, Rsa));
        Assert.False(_service.Verify(Host, Port, FpRsa, Rsa).Trusted);
        Assert.True(_service.Verify(Host, Port, FpOther, Rsa).Trusted);
    }

    [Fact]
    public void Trust_ReplacingAnOrphanedHashedTokenAdditionalKey_ForgetsTheOldPin()
    {
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        _store.TrustAdditionalAlgorithm(token, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);
        Assert.True(_store.RemoveKey($"{token}:{Port}"));

        _service.Trust(Host, Port, FpOther, Ed25519, HostKeySource.UserConfirmed);

        Assert.Null(_store.GetAdditionalEntry(token, Port, Rsa));
    }

    [Fact]
    public void Verify_AdditionalEntryUnderAHashedTokenWhosePrimaryWasRemoved_StillDecidesTrust()
    {
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        _store.TrustAdditionalAlgorithm(token, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);
        Assert.True(_store.RemoveKey($"{token}:{Port}"));

        var sameType = _service.Verify(Host, Port, FpOther, Rsa);
        var otherType = _service.Verify(Host, Port, FpEcdsa, Ecdsa);

        Assert.False(sameType.Trusted);
        Assert.False(sameType.FirstUse);
        Assert.False(sameType.IsNewAlgorithm);
        Assert.False(otherType.Trusted);
        Assert.False(otherType.FirstUse);
        Assert.Equal([Rsa], otherType.KnownAlgorithms);
    }

    [Fact]
    public void Verify_OrphanedAdditionalEntry_WithASessionEntry_IsStillNotFirstUse()
    {
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        Assert.True(_service.TrustNewAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed));
        Assert.True(_service.Remove(token, Port));
        _store.TrustForSession(Host, Port, FpEcdsa, Ecdsa);

        var result = _service.Verify(Host, Port, FpOther, Rsa);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.False(result.IsNewAlgorithm);
        Assert.Equal(FpRsa, result.StoredFingerprint);
    }

    [Fact]
    public void Verify_StoredRsa_SessionEntryOfAnUnsupportedType_IsNotANewAlgorithm()
    {
        Pin(Rsa, FpRsa);
        _store.TrustForSession(Host, Port, FpEd25519, "ssh-future-key");

        var result = _service.Verify(Host, Port, FpEcdsa, Ecdsa);

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void Verify_PlainEd25519_HashedTokenHoldingAnAdditionalRsa_PresentedAnotherRsaKey_IsNotANewAlgorithm()
    {
        Pin(Ed25519, FpEd25519);
        string token = CreateHashedHost(Host, SaltOne);
        AddHashed(token, FpEd25519, Ed25519);
        _store.TrustAdditionalAlgorithm(token, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);

        var result = _service.Verify(Host, Port, FpOther, Rsa);

        Assert.False(result.Trusted);
        Assert.False(result.IsNewAlgorithm);
    }

    [Fact]
    public void ClassifyNewAlgorithm_IsPure_AndWritesNothing()
    {
        Pin(Ed25519, FpEd25519);
        var raised = new List<string>();
        _store.AdditionalKeyTrusted += (key, _) => raised.Add(key);

        var known = _service.ClassifyNewAlgorithm(Host, Port, FpRsa, Rsa);

        Assert.Equal([Ed25519], known);
        Assert.Empty(raised);
        Assert.Null(_store.GetAdditionalEntry(Host, Port, Rsa));
    }

    [Fact]
    public void TrustNewAlgorithm_KeepsThePrimaryAndTheOtherAdditionalEntries()
    {
        Pin(Ed25519, FpEd25519);
        _store.TrustAdditionalAlgorithm(Host, Port, FpEcdsa, Ecdsa, HostKeySource.UserConfirmed);
        var removed = new List<string>();
        _store.AdditionalKeyRemoved += removed.Add;

        bool added = _service.TrustNewAlgorithm(Host, Port, FpRsa, "rsa-sha2-512", HostKeySource.UserConfirmed);

        Assert.True(added);
        Assert.Empty(removed);
        Assert.Equal(FpEd25519, _store.GetEntry(Host, Port)!.Fingerprint);
        Assert.Equal(FpEcdsa, _store.GetAdditionalEntry(Host, Port, Ecdsa)!.Fingerprint);
        Assert.Equal(FpRsa, _store.GetAdditionalEntry(Host, Port, Rsa)!.Fingerprint);
        Assert.True(_service.Verify(Host, Port, FpRsa, Rsa).Trusted);
        Assert.True(_service.Verify(Host, Port, FpEd25519, Ed25519).Trusted);
    }

    [Fact]
    public void TrustNewAlgorithm_RefusesWhenTheTypeIsAlreadyHeld()
    {
        Pin(Ed25519, FpEd25519);
        _store.TrustAdditionalAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);

        bool added = _service.TrustNewAlgorithm(Host, Port, FpOther, Rsa, HostKeySource.UserConfirmed);

        Assert.False(added);
        Assert.Equal(FpRsa, _store.GetAdditionalEntry(Host, Port, Rsa)!.Fingerprint);
    }

    [Fact]
    public void TrustNewAlgorithm_RefusesARevokedKey()
    {
        Pin(Ed25519, FpEd25519);
        _store.AddRevokedKey(Host, FpRsa);

        bool added = _service.TrustNewAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);

        Assert.False(added);
        Assert.Null(_store.GetAdditionalEntry(Host, Port, Rsa));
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
}
