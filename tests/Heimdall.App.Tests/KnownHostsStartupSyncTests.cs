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

using System.IO;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

public sealed class KnownHostsStartupSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-startup-sync",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void LoadRevokedRulesAtStartup_LoadsTheRevocation_AndNeverTheCertAuthority()
    {
        var caKey = Key(1);
        var revokedKey = Key(50);
        var path = WriteKnownHosts(
            $"@cert-authority *.corp.example ssh-ed25519 {Convert.ToBase64String(caKey)}\r\n" +
            $"@revoked bad.example.com ssh-ed25519 {Convert.ToBase64String(revokedKey)}\r\n");
        var store = new HostKeyStore();
        var raised = 0;
        store.PolicyChanged += () => raised++;

        var ignored = KnownHostsStartupSync.LoadRevokedRulesAtStartup(new HostKeyTrustService(store), path);

        Assert.Equal(1, ignored);
        Assert.Empty(store.GetCertAuthorities());
        Assert.False(store.IsTrustedCertAuthority("web.corp.example", 22, HostKeyFormats.ComputeSha256Fingerprint(caKey)));
        Assert.True(store.IsRevoked("bad.example.com", 22, HostKeyFormats.ComputeSha256Fingerprint(revokedKey)));
        Assert.Equal(0, raised);
    }

    [Fact]
    public void LoadRevokedRulesAtStartup_MissingFile_DoesNothing()
    {
        var store = new HostKeyStore();

        var ignored = KnownHostsStartupSync.LoadRevokedRulesAtStartup(
            new HostKeyTrustService(store),
            Path.Combine(_root, "absent"));

        Assert.Equal(0, ignored);
        Assert.Empty(store.GetRevokedKeys());
    }

    [Fact]
    public async Task ACertAuthorityInKnownHosts_IsNotFrozenIntoSettings_WhenALaterRevocationPersistsThePolicies()
    {
        var path = WriteKnownHosts(
            $"@cert-authority * ssh-ed25519 {Convert.ToBase64String(Key(1))}\n" +
            $"@revoked bad.example.com ssh-ed25519 {Convert.ToBase64String(Key(50))}\n");
        var store = new HostKeyStore();
        var config = new InMemoryConfigManager();
        using var coalescer = new Heimdall.App.Services.HostKeyPersistenceCoalescer(config);
        store.PolicyChanged += () => coalescer.UpdatePolicies(store.GetCertAuthorities(), store.GetRevokedKeys());

        KnownHostsStartupSync.LoadRevokedRulesAtStartup(new HostKeyTrustService(store), path);
        store.AddRevokedKey("later.example.com", "SHA256:0123456789abcdef0123456789abcdef0123456789a");
        await coalescer.FlushAsync();

        var settings = await config.LoadSettingsAsync();
        Assert.Empty(settings.TrustedCertAuthorities);
        Assert.Equal(2, settings.RevokedHostKeys.Count);
    }

    [Fact]
    public void LoadRevokedRulesAtStartup_AnyNonFatalFailure_IsSwallowedAndReturnsZero()
    {
        var path = WriteKnownHosts($"@revoked bad.example.com ssh-ed25519 {Convert.ToBase64String(Key(50))}\n");

        var ignored = KnownHostsStartupSync.LoadRevokedRulesAtStartup(new ThrowingTrustService(), path);

        Assert.Equal(0, ignored);
    }

    private sealed class ThrowingTrustService : IHostKeyTrustService
    {
        public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

        public event Action<string>? EntryRemoved { add { } remove { } }

        public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

        public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent)
            => throw new InvalidOperationException("simulated failure");

        public HostKeyEntry? GetEntry(string host, int port) => null;

        public HostKeyEntry? GetEffectiveEntry(string host, int port) => null;

        public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries() => [];

        public HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm)
            => throw new NotSupportedException();

        public void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null)
            => throw new NotSupportedException();

        public void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null)
            => throw new NotSupportedException();

        public void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null)
            => throw new NotSupportedException();

        public bool Remove(string host, int port) => false;
    }

    private string WriteKnownHosts(string content)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "known_hosts");
        File.WriteAllText(path, content);
        return path;
    }

    private static byte[] Key(int first) => Enumerable.Range(first, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void StartIfEnabled_DefaultFalse_DoesNotScheduleImport()
    {
        var scheduled = 0;
        var sync = new KnownHostsStartupSync(
            _ => throw new InvalidOperationException("import should not run"),
            _ => scheduled++);

        var started = sync.StartIfEnabled(new AppSettings());

        Assert.False(started);
        Assert.Equal(0, scheduled);
    }

    [Fact]
    public void StartIfEnabled_True_SchedulesImportWithoutRunningInline()
    {
        var importCalled = false;
        Action? captured = null;
        var sync = new KnownHostsStartupSync(
            path =>
            {
                importCalled = true;
                Assert.Equal("mem://known_hosts", path);
                return new KnownHostsImportReport(Imported: 1, Matched: 0, Conflicts: []);
            },
            action => captured = action);

        var started = sync.StartIfEnabled(
            new AppSettings { SyncKnownHostsAtStartup = true },
            "mem://known_hosts");

        Assert.True(started);
        Assert.NotNull(captured);
        Assert.False(importCalled);
        captured!();
        Assert.True(importCalled);
    }

    [Fact]
    public void StartIfEnabled_ImportThrows_DoesNotPropagateToCaller()
    {
        var sync = new KnownHostsStartupSync(
            _ => throw new IOException("simulated import failure"),
            action => action());

        var started = sync.StartIfEnabled(new AppSettings { SyncKnownHostsAtStartup = true });

        Assert.True(started);
    }
}
