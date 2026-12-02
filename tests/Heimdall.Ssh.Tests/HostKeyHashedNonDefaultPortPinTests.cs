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
/// A pin imported from a hashed known_hosts line is stored under the token and the placeholder port 22;
/// the hash itself covers the real "[host]:port", so the pin must trust that port only.
/// </summary>
public class HostKeyHashedNonDefaultPortPinTests
{
    private const string Host = "host.example.com";
    private const string Ed25519 = "ssh-ed25519";
    private const string FpHashed = "SHA256:HHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHHH";
    private const string FpPlain = "SHA256:PPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPP";

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;

    public HostKeyHashedNonDefaultPortPinTests()
    {
        _service = new HostKeyTrustService(_store);
    }

    [Fact]
    public void AHashedPinOfAnotherPort_IsTrustedForThatPort_AndNotForPort22()
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(TokenOf($"[{Host}]:2222"), 22, new HostKeyEntry(FpHashed, now, now, Ed25519, HostKeySource.ImportedKnownHosts));

        var onTheHashedPort = _service.Verify(Host, 2222, FpHashed, Ed25519);
        Assert.True(onTheHashedPort.Trusted);
        Assert.False(onTheHashedPort.FirstUse);
        Assert.Equal(FpHashed, _service.GetEntry(Host, 2222)?.Fingerprint);
        Assert.Null(_service.GetEntry(Host, 22));
        var onPort22 = _service.Verify(Host, 22, FpHashed, Ed25519);
        Assert.True(onPort22.FirstUse);
        Assert.Null(onPort22.StoredFingerprint);
    }

    [Fact]
    public void APlainPin22_IsUnaffectedByAHashedPinOfAnotherPort()
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Host, 22, new HostKeyEntry(FpPlain, now, now, Ed25519, HostKeySource.UserConfirmed));
        _store.TrustEntry(TokenOf($"[{Host}]:2222"), 22, new HostKeyEntry(FpHashed, now, now, Ed25519, HostKeySource.ImportedKnownHosts));

        Assert.Equal(FpPlain, _service.GetEntry(Host, 22)?.Fingerprint);
        Assert.True(_service.Verify(Host, 22, FpPlain, Ed25519).Trusted);
        Assert.False(_service.Verify(Host, 22, FpHashed, Ed25519).Trusted);
        Assert.Equal(FpHashed, _service.GetEntry(Host, 2222)?.Fingerprint);
    }

    private static string TokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }
}
