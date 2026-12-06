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

using System.Buffers.Binary;
using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Pins the review fixes of host name normalization: bracketed host keys, the scanner guard and
/// the session trust that settles a spelling conflict.
/// </summary>
public sealed class HostKeyNameReviewFixTests
{
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string FpA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FpB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static readonly DateTimeOffset Old = DateTimeOffset.UtcNow.AddDays(-30);

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;

    public HostKeyNameReviewFixTests()
    {
        _service = new HostKeyTrustService(_store);
    }

    private void StoreAs(string host, string fingerprint)
        => _store.TrustEntry(host, Port, new HostKeyEntry(fingerprint, Old, Old, Ed25519, HostKeySource.ImportedKnownHosts));

    [Fact]
    public void Verify_APinStoredUnderABracketedHost_IsNotAFirstUseUnderTheUnbracketedSpelling()
    {
        StoreAs("[::1]", FpA);

        HostKeyVerifyResult same = _service.Verify("::1", Port, FpA, Ed25519);
        HostKeyVerifyResult other = _service.Verify("::1", Port, FpB, Ed25519);

        Assert.True(same.Trusted);
        Assert.False(same.FirstUse);
        Assert.False(other.Trusted);
        Assert.False(other.FirstUse);
        Assert.Equal(FpA, other.StoredFingerprint);
    }

    [Fact]
    public void FindSpellingConflict_ABracketedAndAnUnbracketedPinWithDifferentKeys_Conflict()
    {
        StoreAs("[::1]", FpA);
        StoreAs("::1", FpB);

        Assert.NotNull(_service.FindSpellingConflict("0:0:0:0:0:0:0:1", Port, null, null));
        Assert.False(_service.Verify("::1", Port, FpB, Ed25519).Trusted);
    }

    [Fact]
    public void FindSpellingConflict_ASessionTrustOfThePresentedKey_SettlesItLikeVerifyDoes()
    {
        StoreAs("WEB01.corp", FpA);
        StoreAs("web01.corp", FpB);
        _service.TrustForSession("web01.corp", Port, FpA, Ed25519);

        Assert.Null(_service.FindSpellingConflict("web01.corp", Port, FpA, Ed25519));
        Assert.True(_service.Verify("web01.corp", Port, FpA, Ed25519).Trusted);
        Assert.NotNull(_service.FindSpellingConflict("web01.corp", Port, null, null));
        Assert.NotNull(_service.FindSpellingConflict("web01.corp", Port, FpB, Ed25519));
    }

    [Fact]
    public void ScanEvaluate_TwoSpellingsDisagree_RefusesAKeyEqualToOneOfThem()
    {
        byte[] key = Blob(Ed25519, 1);
        StoreAs("WEB01.corp", HostKeyFormats.ComputeSha256Fingerprint(key));
        StoreAs("web01.corp", FpB);
        var pins = new ScanHostKeyPins(_service);

        bool accepted = pins.Evaluate("WEB01.corp", Port, Ed25519, key);

        Assert.False(accepted);
        Assert.Equal(ScanHostKeyRefusalReason.StoreMismatch, pins.TryGetRefusal("WEB01.corp", Port)?.Reason);
    }

    private static byte[] Blob(string algorithm, byte seed)
    {
        byte[] name = Encoding.ASCII.GetBytes(algorithm);
        byte[] payload = Enumerable.Repeat(seed, 32).ToArray();
        byte[] blob = new byte[sizeof(uint) + name.Length + sizeof(uint) + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(blob, (uint)name.Length);
        name.CopyTo(blob, sizeof(uint));
        BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(sizeof(uint) + name.Length), (uint)payload.Length);
        payload.CopyTo(blob, (2 * sizeof(uint)) + name.Length);
        return blob;
    }
}
