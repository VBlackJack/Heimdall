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

using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// <see cref="IHostKeyTrustService.WouldImportAccept"/> gives the verdict <see cref="HostKeyTrustService.Import"/>
/// takes, and a refusal writes nothing.
/// </summary>
public sealed class HostKeyTrustServiceWouldImportAcceptTests
{
    [Fact]
    public void AKeyBlobOfAnotherTypeThanItsLabel_IsNotAccepted_AndImportStoresNothing()
    {
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);
        var blob = Blob("ssh-ed25519");
        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(blob);
        var key = Convert.ToBase64String(blob);

        Assert.False(service.WouldImportAccept("host.test", 22, fingerprint, "ssh-rsa", key));
        service.Import("host.test", 22, fingerprint, "ssh-rsa", DateTimeOffset.UtcNow, key);

        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void AKeyBlobOfItsLabelsType_AndAMissingBlob_AreAccepted()
    {
        var service = new HostKeyTrustService(new HostKeyStore());
        var blob = Blob("ssh-ed25519");
        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(blob);

        Assert.True(service.WouldImportAccept("host.test", 22, fingerprint, "ssh-ed25519", Convert.ToBase64String(blob)));
        Assert.True(service.WouldImportAccept("host.test", 22, fingerprint, "ssh-ed25519"));
    }

    private static byte[] Blob(string type)
    {
        var name = Encoding.ASCII.GetBytes(type);
        return [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, 4];
    }
}
