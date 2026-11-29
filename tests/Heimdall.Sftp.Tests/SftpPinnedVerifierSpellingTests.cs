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
using Heimdall.Ssh;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// Pins that the SFTP "skip the probe when trusted" shortcut never trusts a single spelling of a host
/// whose other spellings hold keys: only a full verification may decide then.
/// </summary>
public sealed class SftpPinnedVerifierSpellingTests
{
    private const string FpA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FpB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static readonly DateTimeOffset Old = DateTimeOffset.UtcNow.AddDays(-30);

    private static SshConnectionParams Params(string host) => new()
    {
        Host = host,
        Port = 22,
        Username = "ops",
        SkipHostKeyProbeIfTrusted = true
    };

    [Fact]
    public void TwoSpellingsHoldingKeys_NeverSkipTheFullVerification()
    {
        HostKeyStore store = new();
        store.TrustEntry("web01.corp", 22, new HostKeyEntry(FpA, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));
        store.TrustEntry("WEB01.corp", 22, new HostKeyEntry(FpB, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));

        Assert.Null(SftpBrowser.TrySelectPinnedHostKeyVerifier(Params("web01.corp"), store));
        Assert.Null(SftpBrowser.TrySelectPinnedHostKeyVerifier(Params("WEB01.corp"), store));
    }

    [Fact]
    public void OneSpellingHoldingAKey_StillSkipsTheProbeForThatExactSpelling()
    {
        HostKeyStore store = new();
        store.TrustEntry("web01.corp", 22, new HostKeyEntry(FpA, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));

        PinnedFingerprintVerifier? selected = SftpBrowser.TrySelectPinnedHostKeyVerifier(Params("web01.corp"), store);

        Assert.NotNull(selected);
    }
}
