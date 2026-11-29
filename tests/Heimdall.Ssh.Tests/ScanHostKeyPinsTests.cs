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
/// A scan decides on a host key during key exchange from the trust store (read only) and from the
/// keys the scan pinned itself; a key that contradicts the store is refused before any credential.
/// </summary>
public class ScanHostKeyPinsTests
{
    private const string Host = "scan.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private const string RsaSha512 = "rsa-sha2-512";

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _trust;

    public ScanHostKeyPinsTests()
    {
        _trust = new HostKeyTrustService(_store);
    }

    [Fact]
    public void UnknownHost_IsPinnedForTheScan_AndItsFingerprintIsRecorded()
    {
        var pins = new ScanHostKeyPins(_trust);
        byte[] key = Blob(Ed25519, 1);

        Assert.True(pins.Evaluate(Host, Port, Ed25519, key));

        ScanHostKeyRecord? recorded = pins.Recorded(Host, Port);
        Assert.NotNull(recorded);
        Assert.Equal(Fingerprint(key), recorded.Fingerprint);
        Assert.Equal(Ed25519, recorded.Algorithm);
        Assert.Null(pins.TryGetRefusal(Host, Port));
    }

    [Fact]
    public void SecondConnection_WithTheSameKey_IsAccepted()
    {
        var pins = new ScanHostKeyPins(_trust);
        byte[] key = Blob(Ed25519, 1);

        Assert.True(pins.Evaluate(Host, Port, Ed25519, key));
        Assert.True(pins.Evaluate(Host, Port, Ed25519, key));
        Assert.Null(pins.TryGetRefusal(Host, Port));
    }

    [Fact]
    public void SecondConnection_WithAnotherKey_IsRefusedAsAPinMismatch()
    {
        var pins = new ScanHostKeyPins(_trust);
        Assert.True(pins.Evaluate(Host, Port, Ed25519, Blob(Ed25519, 1)));
        byte[] other = Blob(Ed25519, 2);

        Assert.False(pins.Evaluate(Host, Port, Ed25519, other));

        ScanHostKeyRefusal? refusal = pins.TryGetRefusal(Host, Port);
        Assert.NotNull(refusal);
        Assert.Equal(ScanHostKeyRefusalReason.PinMismatch, refusal.Reason);
        Assert.Equal(Fingerprint(other), refusal.Fingerprint);
    }

    [Fact]
    public void PinsOfOneHostPort_DoNotConstrainAnotherHostPort()
    {
        var pins = new ScanHostKeyPins(_trust);
        Assert.True(pins.Evaluate(Host, Port, Ed25519, Blob(Ed25519, 1)));

        Assert.True(pins.Evaluate(Host, 2222, Ed25519, Blob(Ed25519, 2)));
        Assert.True(pins.Evaluate("other.example.com", Port, Ed25519, Blob(Ed25519, 3)));
    }

    [Fact]
    public void StoredKeyOfTheSameType_WithAnotherFingerprint_IsRefusedBeforeAnyPin()
    {
        byte[] stored = Blob(Ed25519, 1);
        Trust(Ed25519, stored);
        var pins = new ScanHostKeyPins(_trust);
        byte[] presented = Blob(Ed25519, 2);

        Assert.False(pins.Evaluate(Host, Port, Ed25519, presented));

        ScanHostKeyRefusal? refusal = pins.TryGetRefusal(Host, Port);
        Assert.NotNull(refusal);
        Assert.Equal(ScanHostKeyRefusalReason.StoreMismatch, refusal.Reason);
        Assert.Null(pins.Recorded(Host, Port));
    }

    [Fact]
    public void StoredKeyOfTheSameType_ComparedThroughTheRsaSignatureAlias_IsRefused()
    {
        Trust(Rsa, Blob(Rsa, 1));
        var pins = new ScanHostKeyPins(_trust);

        Assert.False(pins.Evaluate(Host, Port, RsaSha512, Blob(Rsa, 2)));
        Assert.Equal(ScanHostKeyRefusalReason.StoreMismatch, pins.TryGetRefusal(Host, Port)?.Reason);
    }

    [Fact]
    public void StoredKey_WithTheSameFingerprint_IsAccepted_AndRecorded()
    {
        byte[] stored = Blob(Ed25519, 1);
        Trust(Ed25519, stored);
        var pins = new ScanHostKeyPins(_trust);

        Assert.True(pins.Evaluate(Host, Port, Ed25519, stored));
        Assert.Equal(Fingerprint(stored), pins.Recorded(Host, Port)?.Fingerprint);
    }

    [Fact]
    public void StoredLegacyEntryOfUnknownType_WithAnotherFingerprint_IsRefused()
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Host, Port, new HostKeyEntry(Fingerprint(Blob(Ed25519, 1)), now, now, "unknown", HostKeySource.UserConfirmed));
        var pins = new ScanHostKeyPins(_trust);

        Assert.False(pins.Evaluate(Host, Port, Ed25519, Blob(Ed25519, 2)));
        Assert.Equal(ScanHostKeyRefusalReason.StoreMismatch, pins.TryGetRefusal(Host, Port)?.Reason);
    }

    [Fact]
    public void NewKeyType_ForAKnownHost_IsPinnedNotRefused()
    {
        Trust(Ed25519, Blob(Ed25519, 1));
        var pins = new ScanHostKeyPins(_trust);
        byte[] rsa = Blob(Rsa, 2);

        Assert.True(pins.Evaluate(Host, Port, RsaSha512, rsa));

        Assert.Null(pins.TryGetRefusal(Host, Port));
        Assert.Equal(Fingerprint(rsa), pins.Recorded(Host, Port)?.Fingerprint);
    }

    [Fact]
    public void RevokedKey_IsRefusedEvenWhenTheStoreHoldsNothingForTheHost()
    {
        byte[] key = Blob(Ed25519, 1);
        _trust.AddRevokedKey(Host, Fingerprint(key));
        var pins = new ScanHostKeyPins(_trust);

        Assert.False(pins.Evaluate(Host, Port, Ed25519, key));

        Assert.Equal(ScanHostKeyRefusalReason.Revoked, pins.TryGetRefusal(Host, Port)?.Reason);
        Assert.Null(pins.Recorded(Host, Port));
    }

    [Fact]
    public void RevokedKey_IsRefusedEvenWhenTheStoreAlsoTrustsIt()
    {
        byte[] key = Blob(Ed25519, 1);
        Trust(Ed25519, key);
        _trust.AddRevokedKey(Host, Fingerprint(key));
        var pins = new ScanHostKeyPins(_trust);

        Assert.False(pins.Evaluate(Host, Port, Ed25519, key));
        Assert.Equal(ScanHostKeyRefusalReason.Revoked, pins.TryGetRefusal(Host, Port)?.Reason);
    }

    [Fact]
    public void WithoutATrustStore_OnlyTheScanPinIsEnforced()
    {
        var pins = new ScanHostKeyPins(null);

        Assert.True(pins.Evaluate(Host, Port, Ed25519, Blob(Ed25519, 1)));
        Assert.False(pins.Evaluate(Host, Port, Ed25519, Blob(Ed25519, 2)));
    }

    [Fact]
    public void TheTrustStore_IsNeverWritten_WhateverTheScanSees()
    {
        DateTimeOffset longAgo = DateTimeOffset.UtcNow.AddDays(-30);
        byte[] stored = Blob(Ed25519, 1);
        _store.TrustEntry(Host, Port, new HostKeyEntry(Fingerprint(stored), longAgo, longAgo, Ed25519, HostKeySource.UserConfirmed));
        int events = 0;
        _trust.EntryTrusted += (_, _) => events++;
        _trust.EntryReplaced += (_, _, _) => events++;
        _trust.EntryRemoved += _ => events++;
        _trust.AdditionalEntryTrusted += (_, _) => events++;
        _store.HostKeyEvent += (_, _, _) => events++;
        var pins = new ScanHostKeyPins(_trust);

        pins.Evaluate(Host, Port, Ed25519, stored);
        pins.Evaluate(Host, Port, Ed25519, Blob(Ed25519, 2));
        pins.Evaluate(Host, Port, RsaSha512, Blob(Rsa, 3));
        pins.Evaluate("new.example.com", Port, Ed25519, Blob(Ed25519, 4));

        Assert.Equal(0, events);
        HostKeyEntry? after = _trust.GetEntry(Host, Port);
        Assert.NotNull(after);
        Assert.Equal(longAgo, after.LastSeen);
        Assert.Equal(Fingerprint(stored), after.Fingerprint);
        Assert.Null(_trust.GetEntry(Host, Port, RsaSha512));
        Assert.Null(_trust.GetEntry("new.example.com", Port));
        Assert.Single(_trust.GetAllEntries());
    }

    private void Trust(string algorithm, byte[] key)
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Host, Port, new HostKeyEntry(Fingerprint(key), now, now, algorithm, HostKeySource.UserConfirmed));
    }

    private static string Fingerprint(byte[] key) => HostKeyFormats.ComputeSha256Fingerprint(key);

    /// <summary>Builds a key blob of the given type; <paramref name="seed"/> makes the key distinct.</summary>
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
