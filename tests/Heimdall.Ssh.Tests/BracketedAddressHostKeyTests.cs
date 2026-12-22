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
using Heimdall.TestSupport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A profile may name its host as a bracketed IPv6 address. Its pin must survive a restart.
/// </summary>
public sealed class BracketedAddressHostKeyTests : IDisposable
{
    private const string Host = "[2001:db8::1]";
    private const string Ed25519 = "ssh-ed25519";

    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static (HostKeyTrustService Trust, byte[] Key) Trusted(int port)
    {
        byte[] key = TestHostAuthority.NewEd25519HostKey();
        HostKeyTrustService trust = new(new HostKeyStore());
        trust.Trust(
            Host,
            port,
            HostKeyFormats.ComputeSha256Fingerprint(key),
            Ed25519,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(key));
        return (trust, key);
    }

    /// <summary>Loads the persisted keys into a new store, as start-up does.</summary>
    private static HostKeyTrustService Reload(HostKeyTrustService saved)
    {
        HostKeyStore store = new();
        store.LoadEntriesFromConfig(saved.GetAllEntries().Select(pin =>
        {
            HostKeyFormats.ParseStoredKey(pin.HostPort, out string host, out int port);
            return (host, port, (HostKeyEntry?)pin.Entry);
        }));
        return new HostKeyTrustService(store);
    }

    [Theory]
    [InlineData(22)]
    [InlineData(2222)]
    public void AfterAReload_AChangedKeyIsRefused(int port)
    {
        (HostKeyTrustService trust, byte[] key) = Trusted(port);
        HostKeyTrustService reloaded = Reload(trust);

        HostKeyVerifyResult changed = reloaded.Verify(
            Host,
            port,
            HostKeyFormats.ComputeSha256Fingerprint(TestHostAuthority.NewEd25519HostKey()),
            Ed25519);

        Assert.False(changed.Trusted);
        Assert.False(changed.FirstUse);
        Assert.Equal(HostKeyFormats.ComputeSha256Fingerprint(key), changed.StoredFingerprint);
    }

    [Theory]
    [InlineData(22, "2001:db8::1")]
    [InlineData(2222, "[2001:db8::1]:2222")]
    public void Export_WritesTheAddressWithOpenSshBrackets_AndOnlyOnce(int port, string hostField)
    {
        (HostKeyTrustService trust, byte[] key) = Trusted(port);
        KnownHostsExporter exporter = new(Reload(trust));
        string path = Path.Combine(_directory, "known_hosts");

        KnownHostsExportReport first = exporter.ExportFile(path);
        exporter.ExportFile(path);

        Assert.Equal(1, first.Written);
        Assert.Equal(0, first.SkippedWithoutPublicKey);
        Assert.Equal([$"{hostField} {Ed25519} {Convert.ToBase64String(key)}"], File.ReadAllLines(path));
    }
}
