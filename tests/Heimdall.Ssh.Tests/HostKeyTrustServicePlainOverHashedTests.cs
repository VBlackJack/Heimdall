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

public class HostKeyTrustServicePlainOverHashedTests
{
    private const string Host = "host.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private const string FpPlain = "SHA256:PPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPP";
    private const string FpOld = "SHA256:OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO";
    private const string FpPin = "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;
    private readonly string _hashedToken;

    public HostKeyTrustServicePlainOverHashedTests()
    {
        _service = new HostKeyTrustService(_store);
        byte[] salt = [0x01, 0x02, 0x03, 0x04];
        using var hmac = new System.Security.Cryptography.HMACSHA1(salt);
        byte[] hash = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Host));
        _hashedToken = $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Host, Port, new HostKeyEntry(FpPlain, now, now, Ed25519, HostKeySource.UserConfirmed));
        _store.TrustEntry(_hashedToken, Port, new HostKeyEntry(FpOld, now, now, Ed25519, HostKeySource.ImportedKnownHosts));
    }

    [Fact]
    public void Verify_PlainEntryPresent_IgnoresTheHashedTwin()
    {
        var result = _service.Verify(Host, Port, FpOld, Ed25519);

        Assert.False(result.Trusted);
        Assert.False(result.FirstUse);
        Assert.Equal(FpPlain, result.StoredFingerprint);
    }

    [Fact]
    public void Trust_OfTheKeyOfAHashedTwinWhileAPlainEntryDiffers_IsAChangedAccept()
    {
        _store.TrustAdditionalAlgorithm(Host, Port, FpPin, Rsa, HostKeySource.UserConfirmed);
        var trusted = new List<string>();
        var replaced = new List<string>();
        var keyRemoved = new List<string>();
        _service.EntryTrusted += (key, _) => trusted.Add(key);
        _service.EntryReplaced += (key, _, _) => replaced.Add(key);
        _store.KeyRemoved += keyRemoved.Add;

        _service.Trust(Host, Port, FpOld, Ed25519, HostKeySource.UserConfirmed);

        Assert.Equal([$"{Host}:{Port}"], replaced);
        Assert.Empty(trusted);
        Assert.Null(_store.GetAdditionalEntry(Host, Port, Rsa));
        Assert.Equal([$"{_hashedToken}:{Port}"], keyRemoved);
        Assert.Equal([$"{Host}:{Port}"], _store.GetAllEntries().Keys.ToArray());
        Assert.Equal(FpOld, _store.GetFingerprint(Host, Port));
    }
}
