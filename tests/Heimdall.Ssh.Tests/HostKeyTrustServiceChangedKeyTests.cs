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

public class HostKeyTrustServiceChangedKeyTests
{
    private const string Host = "host.example.com";
    private const int Port = 22;
    private const string Ecdsa = "ecdsa-sha2-nistp256";
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private const string FpEcdsa = "SHA256:EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";
    private const string FpEd25519 = "SHA256:OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO";
    private const string FpRsa = "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";
    private const string FpNew = "SHA256:NNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNN";

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;

    public HostKeyTrustServiceChangedKeyTests()
    {
        _service = new HostKeyTrustService(_store);
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Host, Port, new HostKeyEntry(FpEcdsa, now, now, Ecdsa, HostKeySource.UserConfirmed));
        _store.TrustAdditionalAlgorithm(Host, Port, FpEd25519, Ed25519, HostKeySource.UserConfirmed);
        _store.TrustAdditionalAlgorithm(Host, Port, FpRsa, Rsa, HostKeySource.UserConfirmed);
    }

    [Fact]
    public void Trust_ChangedPrimary_ForgetsEveryOtherAlgorithmPinOfThatHostAndPort()
    {
        _store.TrustAdditionalAlgorithm(Host, 2222, "SHA256:OtherPort", Rsa, HostKeySource.UserConfirmed);
        _store.TrustAdditionalAlgorithm("other.example.com", Port, "SHA256:OtherHost", Rsa, HostKeySource.UserConfirmed);
        Assert.True(_service.Verify(Host, Port, FpEd25519, Ed25519).Trusted);

        _service.Trust(Host, Port, FpNew, Ed25519, HostKeySource.UserConfirmed);

        var oldEd25519 = _service.Verify(Host, Port, FpEd25519, Ed25519);
        Assert.False(oldEd25519.Trusted);
        Assert.False(oldEd25519.FirstUse);
        Assert.False(_service.Verify(Host, Port, FpRsa, "rsa-sha2-512").Trusted);
        Assert.True(_service.Verify(Host, Port, FpNew, Ed25519).Trusted);
        Assert.NotNull(_store.GetAdditionalEntry(Host, 2222, Rsa));
        Assert.NotNull(_store.GetAdditionalEntry("other.example.com", Port, Rsa));
    }

    [Fact]
    public void Trust_ChangedPrimary_RaisesAdditionalKeyRemovedForEachWipedPin()
    {
        var removed = new List<string>();
        _store.AdditionalKeyRemoved += removed.Add;

        _service.Trust(Host, Port, FpNew, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal(
            [$"{Host}:{Port}|{Ed25519}", $"{Host}:{Port}|{Rsa}"],
            removed.OrderBy(static k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Trust_UnchangedPrimary_KeepsTheAdditionalPins()
    {
        var removed = new List<string>();
        _store.AdditionalKeyRemoved += removed.Add;

        _service.Trust(Host, Port, FpEcdsa, Ecdsa, HostKeySource.UserConfirmed);

        Assert.Empty(removed);
        Assert.NotNull(_store.GetAdditionalEntry(Host, Port, Ed25519));
        Assert.NotNull(_store.GetAdditionalEntry(Host, Port, Rsa));
        Assert.True(_service.Verify(Host, Port, FpEd25519, Ed25519).Trusted);
    }

    [Fact]
    public void Trust_ChangedPrimary_WipesPinsBeforeTheNewPrimaryIsWritten()
    {
        bool pinsGoneAtWrite = false;
        _store.HostKeyEvent += (_, fingerprint, _) =>
        {
            if (fingerprint == FpNew)
            {
                pinsGoneAtWrite = _store.GetAdditionalEntry(Host, Port, Ed25519) is null
                    && _store.GetAdditionalEntry(Host, Port, Rsa) is null;
            }
        };

        _service.Trust(Host, Port, FpNew, Ed25519, HostKeySource.UserConfirmed);

        Assert.True(pinsGoneAtWrite);
    }

    [Fact]
    public void Trust_ChangedPrimary_WipesPinsAndHashedTwinsBeforeTheReplacementEventFires()
    {
        byte[] salt = [0x01, 0x02, 0x03, 0x04];
        using var hmac = new System.Security.Cryptography.HMACSHA1(salt);
        string token = $"|1|{Convert.ToBase64String(salt)}|"
            + Convert.ToBase64String(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes("twin.example.com")));
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry("twin.example.com", Port, new HostKeyEntry(FpEcdsa, now, now, Ecdsa, HostKeySource.UserConfirmed));
        _store.TrustEntry(token, Port, new HostKeyEntry(FpRsa, now, now, Rsa, HostKeySource.ImportedKnownHosts));
        _store.TrustAdditionalAlgorithm("twin.example.com", Port, FpEd25519, Ed25519, HostKeySource.UserConfirmed);
        bool allGoneAtReplacement = false;
        _service.EntryReplaced += (key, _, _) =>
        {
            if (key.StartsWith("twin.example.com", StringComparison.Ordinal))
            {
                allGoneAtReplacement = _store.GetAdditionalEntry("twin.example.com", Port, Ed25519) is null
                    && !_store.GetAllEntries().ContainsKey($"{token}:{Port}");
            }
        };

        _service.Trust("twin.example.com", Port, FpNew, Ed25519, HostKeySource.UserConfirmed);

        Assert.True(allGoneAtReplacement);
    }
}
