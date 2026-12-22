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
using Heimdall.TestSupport;

namespace Heimdall.Sftp.Tests;

public sealed class SftpHostCertificateRulesTests
{
    private const string Host = "files.corp.example.com";
    private const int Port = 22;

    [Fact]
    public void PinSelectedWithoutAProbe_StillAppliesTheCertificateRulesOnConnect()
    {
        TestHostAuthority authority = new();
        byte[] hostKey = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = new();
        new HostKeyTrustService(store).Trust(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(hostKey),
            "ssh-ed25519",
            HostKeySource.UserConfirmed);
        store.AddRevokedKey(Host, authority.Fingerprint);

        PinnedFingerprintVerifier? selected = SftpBrowser.TrySelectPinnedHostKeyVerifier(
            new SshConnectionParams
            {
                Host = Host,
                Port = Port,
                Username = "ops",
                SkipHostKeyProbeIfTrusted = true,
            },
            store);

        Assert.NotNull(selected);
        Assert.NotNull(selected.CertificateRules);
        Assert.Equal(
            HostCertificateDecision.Revoked,
            selected.CertificateRules.Evaluate(authority.Certify(hostKey, Host), hostKey, Host, Port));
    }
}
