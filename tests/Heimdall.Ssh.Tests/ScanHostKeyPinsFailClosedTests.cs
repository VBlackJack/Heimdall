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

/// <summary>A refusal sticks for the rest of the scan, and a check that fails refuses the host.</summary>
public class ScanHostKeyPinsFailClosedTests
{
    private const string Host = "scan.example.com";
    private const int Port = 22;

    [Fact]
    public void ARefusal_Sticks_EvenForAKeyTypeTheStoreDoesNotHold()
    {
        var store = new HostKeyStore();
        var trust = new HostKeyTrustService(store);
        byte[] stored = Blob("ssh-ed25519", 1);
        var now = DateTimeOffset.UtcNow;
        store.TrustEntry(Host, Port, new HostKeyEntry(HostKeyFormats.ComputeSha256Fingerprint(stored), now, now, "ssh-ed25519", HostKeySource.UserConfirmed));
        var pins = new ScanHostKeyPins(trust);

        Assert.False(pins.Evaluate(Host, Port, "ssh-ed25519", Blob("ssh-ed25519", 2)));
        Assert.False(pins.Evaluate(Host, Port, "rsa-sha2-512", Blob("ssh-rsa", 3)));

        Assert.Equal(ScanHostKeyRefusalReason.StoreMismatch, pins.TryGetRefusal(Host, Port)?.Reason);
        Assert.Single(pins.Refusals);
    }

    [Fact]
    public void ACheckThatThrows_RefusesTheHost_AndRecordsCheckFailed()
    {
        var pins = new ScanHostKeyPins(new ThrowingTrustService());

        bool trusted = pins.Evaluate(Host, Port, "ssh-ed25519", Blob("ssh-ed25519", 1));

        Assert.False(trusted);
        Assert.Equal(ScanHostKeyRefusalReason.CheckFailed, pins.TryGetRefusal(Host, Port)?.Reason);
        Assert.Null(pins.Recorded(Host, Port));
    }

    [Fact]
    public void AfterACheckFailure_TheHostStaysRefused()
    {
        var pins = new ScanHostKeyPins(new ThrowingTrustService());
        pins.Evaluate(Host, Port, "ssh-ed25519", Blob("ssh-ed25519", 1));

        Assert.False(pins.Evaluate(Host, Port, "ssh-ed25519", Blob("ssh-ed25519", 1)));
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

file sealed class ThrowingTrustService : IHostKeyTrustService
{
    public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

    public event Action<string>? EntryRemoved { add { } remove { } }

    public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

    public bool IsRevoked(string host, int port, string fingerprint) => throw new InvalidOperationException("store unavailable");

    public HostKeyEntry? GetEntry(string host, int port) => throw new InvalidOperationException("store unavailable");

    public HostKeyEntry? GetEffectiveEntry(string host, int port) => null;

    public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries() => [];

    public HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm) => throw new NotSupportedException();

    public void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null) => throw new NotSupportedException();

    public void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null) => throw new NotSupportedException();

    public void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null) => throw new NotSupportedException();

    public bool Remove(string host, int port) => false;

    public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent) => 0;
}
