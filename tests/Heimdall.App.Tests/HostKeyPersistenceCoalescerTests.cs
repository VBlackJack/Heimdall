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
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins finding B-12 of the SSH audit of 2026-09-06 on the App side: a known_hosts
/// sync raised one persistence event per line and each event was a full settings
/// write. Changes within a quiet window are written once, last change per key winning.
/// </summary>
public sealed class HostKeyPersistenceCoalescerTests
{
    private static readonly TimeSpan QuietWindow = TimeSpan.FromMilliseconds(250);

    [Fact]
    public async Task ManyChangesWithinTheQuietWindow_AreWrittenInOneMerge()
    {
        CountingConfigManager config = new();
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        for (int i = 0; i < 500; i++)
        {
            coalescer.Upsert($"host-{i}:22", Entry($"SHA256:{i}"));
        }

        Assert.Equal(0, config.MergeCount);
        clock.Advance(QuietWindow);
        await coalescer.LastFlush;

        Assert.Equal(1, config.MergeCount);
        AppSettings settings = await config.LoadSettingsAsync();
        Assert.Equal(500, settings.TrustedHostKeysV2.Count);
        Assert.Equal("SHA256:7", settings.TrustedHostKeys["host-7:22"]);
    }

    [Fact]
    public async Task EveryChangeRestartsTheQuietWindow()
    {
        CountingConfigManager config = new();
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Upsert("a:22", Entry("SHA256:a"));
        clock.Advance(QuietWindow / 2);
        coalescer.Upsert("b:22", Entry("SHA256:b"));
        clock.Advance(QuietWindow / 2);

        Assert.Equal(0, config.MergeCount);
        clock.Advance(QuietWindow / 2);
        await coalescer.LastFlush;

        Assert.Equal(1, config.MergeCount);
        Assert.Equal(2, (await config.LoadSettingsAsync()).TrustedHostKeysV2.Count);
    }

    [Fact]
    public async Task ARemovalAfterAnUpsertOfTheSameKey_Wins()
    {
        CountingConfigManager config = new();
        config.SetTrustedHostKey("gone:22", "SHA256:old");
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Upsert("gone:22", Entry("SHA256:new"));
        coalescer.Remove("gone:22");
        coalescer.UpsertFingerprint("legacy:22", "SHA256:legacy");
        clock.Advance(QuietWindow);
        await coalescer.LastFlush;

        AppSettings settings = await config.LoadSettingsAsync();
        Assert.False(settings.TrustedHostKeys.ContainsKey("gone:22"));
        Assert.False(settings.TrustedHostKeysV2.ContainsKey("gone:22"));
        Assert.Equal("SHA256:legacy", settings.TrustedHostKeys["legacy:22"]);
    }

    [Fact]
    public async Task FlushAsync_WritesWithoutWaitingForTheQuietWindow()
    {
        CountingConfigManager config = new();
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Upsert("now:22", Entry("SHA256:now"));
        await coalescer.FlushAsync();

        Assert.Equal(1, config.MergeCount);
        Assert.True((await config.LoadSettingsAsync()).TrustedHostKeysV2.ContainsKey("now:22"));
    }

    [Fact]
    public async Task ALegacyFingerprint_NeverOverwritesAnExistingEntry()
    {
        CountingConfigManager config = new();
        config.SetTrustedHostKey("kept:22", "SHA256:kept");
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.UpsertFingerprint("kept:22", "SHA256:other");
        await coalescer.FlushAsync();

        Assert.Equal("SHA256:kept", (await config.LoadSettingsAsync()).TrustedHostKeys["kept:22"]);
    }

    /// <remarks>
    /// Dispose ended with a fire-and-forget flush, and the container disposed the
    /// coalescer during the exit's container disposal: a trust change enqueued in the
    /// last quiet window was written by a task nobody awaited, and could be lost with
    /// the process. The asynchronous disposal owns the write.
    /// </remarks>
    [Fact]
    public async Task DisposeAsync_DoesNotReturnBeforeThePendingChangeIsWritten()
    {
        CountingConfigManager config = new();
        TaskCompletionSource gate = new();
        config.BeforeMerge = () => gate.Task;
        FakeTimeProvider clock = new();
        HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);
        coalescer.Upsert("late:22", Entry("SHA256:late"));

        ValueTask disposal = coalescer.DisposeAsync();

        // The write is held at the gate, so a disposal that awaited it cannot be done yet.
        Assert.False(disposal.IsCompleted, "DisposeAsync returned before the pending write finished");
        gate.SetResult();
        await disposal;

        Assert.Equal(1, config.MergeCount);
        Assert.Equal("SHA256:late", (await config.LoadSettingsAsync()).TrustedHostKeys["late:22"]);
    }

    [Fact]
    public async Task UpdatePolicies_PersistsCertAuthoritiesAndRevokedKeysInBatch()
    {
        CountingConfigManager config = new();
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.UpdatePolicies(
            [("*.corp.example", "SHA256:caFp1")],
            [("compromised.example", "SHA256:revokedFp1")]);
        await coalescer.FlushAsync();

        var settings = await config.LoadSettingsAsync();
        Assert.Single(settings.TrustedCertAuthorities);
        Assert.Equal("*.corp.example", settings.TrustedCertAuthorities[0].HostPatterns);
        Assert.Equal("SHA256:caFp1", settings.TrustedCertAuthorities[0].Fingerprint);
        Assert.Single(settings.RevokedHostKeys);
        Assert.Equal("compromised.example", settings.RevokedHostKeys[0].HostPatterns);
        Assert.Equal("SHA256:revokedFp1", settings.RevokedHostKeys[0].Fingerprint);
    }

    [Fact]
    public async Task UpsertAdditionalAndRemoveAdditional_PersistsMultiAlgorithmKeys()
    {
        CountingConfigManager config = new();
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Upsert("dual:22", Entry("SHA256:ed"));
        coalescer.UpsertAdditional("dual:22|ssh-rsa", Entry("SHA256:rsa") with { Algorithm = "ssh-rsa" });
        await coalescer.FlushAsync();

        var saved = await config.LoadSettingsAsync();
        Assert.Equal("SHA256:ed", saved.TrustedHostKeysV2["dual:22"].Fingerprint);
        Assert.Equal("SHA256:rsa", saved.TrustedHostKeysAdditional["dual:22|ssh-rsa"].Fingerprint);

        coalescer.RemoveAdditional("dual:22|ssh-rsa");
        await coalescer.FlushAsync();

        var afterRemove = await config.LoadSettingsAsync();
        Assert.False(afterRemove.TrustedHostKeysAdditional.ContainsKey("dual:22|ssh-rsa"));
        Assert.True(afterRemove.TrustedHostKeysV2.ContainsKey("dual:22"));
    }

    private static HostKeyEntry Entry(string fingerprint) =>
        new(fingerprint, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "ssh-ed25519", HostKeySource.ImportedKnownHosts);

    /// <summary>Counts the merges an in-memory config manager receives.</summary>
    // A removal that could not be saved must not be forgotten: the removed key would be trusted
    // again at the next start.
    [Fact]
    public async Task ARemovalThatCouldNotBeSaved_IsWrittenByTheExitFlush()
    {
        CountingConfigManager config = new();
        config.SetTrustedHostKey("gone:22", "SHA256:old");
        config.BeforeMerge = () => throw new IOException("held");
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Remove("gone:22");
        clock.Advance(QuietWindow);
        await coalescer.LastFlush;
        config.BeforeMerge = null;
        await coalescer.FlushAsync();

        Assert.False((await config.LoadSettingsAsync()).TrustedHostKeys.ContainsKey("gone:22"));
    }

    [Fact]
    public async Task AFailedWrite_IsRetriedOnATimer_UnderTheNewerChanges_AndSaidOnce()
    {
        CountingConfigManager config = new();
        config.SetTrustedHostKey("gone:22", "SHA256:old");
        config.BeforeMerge = () => throw new IOException("held");
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);
        int told = 0;
        coalescer.RemovalNotSaved += () => told++;

        coalescer.Remove("gone:22");
        coalescer.Upsert("back:22", Entry("SHA256:first"));
        clock.Advance(QuietWindow);
        await coalescer.LastFlush;
        clock.Advance(HostKeyPersistenceCoalescer.FirstRetryDelay);
        await coalescer.LastFlush;
        Assert.Equal(1, told);

        config.BeforeMerge = null;
        coalescer.Remove("back:22");
        clock.Advance(QuietWindow);
        await coalescer.LastFlush;

        AppSettings settings = await config.LoadSettingsAsync();
        Assert.False(settings.TrustedHostKeys.ContainsKey("gone:22"));
        Assert.False(settings.TrustedHostKeysV2.ContainsKey("back:22"));
        Assert.Equal(1, config.MergeCount);
    }

    [Fact]
    public async Task AWriteThatKeepsFailing_StopsBeingRetriedOnATimer()
    {
        CountingConfigManager config = new();
        int attempts = 0;
        config.BeforeMerge = () =>
        {
            attempts++;
            throw new IOException("held");
        };
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Remove("gone:22");
        clock.Advance(QuietWindow);
        for (int retry = 0; retry <= HostKeyPersistenceCoalescer.MaxTimedRetries; retry++)
        {
            await coalescer.LastFlush;
            clock.Advance(HostKeyPersistenceCoalescer.FirstRetryDelay * (1 << retry));
        }

        await coalescer.LastFlush;
        Assert.Equal(1 + HostKeyPersistenceCoalescer.MaxTimedRetries, attempts);
    }

    // A certificate authority vouches for many hosts: one that stays on disk after its removal
    // is trusted again at the next start, whether or not any key is revoked.
    [Fact]
    public async Task ARemovedCertAuthorityThatCouldNotBeSaved_IsSaid()
    {
        Assert.Equal(1, await WarningsAfterAFailedPolicyWriteAsync([Ca("one")], [], [], []));
    }

    [Fact]
    public async Task AnAddedRevocationThatCouldNotBeSaved_IsSaid()
    {
        Assert.Equal(1, await WarningsAfterAFailedPolicyWriteAsync([], [Revoked("one")], [], [Revoked("one"), Revoked("two")]));
    }

    [Fact]
    public async Task AnAddedCertAuthorityThatCouldNotBeSaved_IsNotSaidAsARemoval()
    {
        Assert.Equal(0, await WarningsAfterAFailedPolicyWriteAsync([], [Revoked("one")], [Ca("one")], [Revoked("one")]));
    }

    [Fact]
    public async Task ALiftedRevocationThatCouldNotBeSaved_IsNotSaidAsARemoval()
    {
        Assert.Equal(0, await WarningsAfterAFailedPolicyWriteAsync([], [Revoked("one"), Revoked("two")], [], [Revoked("two")]));
    }

    // The rules loaded at startup raise no change event: the first removal of the run is
    // compared with them.
    [Fact]
    public async Task ARemovedCertAuthorityLoadedAtStartup_ThatCouldNotBeSaved_IsSaid()
    {
        CountingConfigManager config = new();
        config.BeforeMerge = () => throw new IOException("held");
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);
        int told = 0;
        coalescer.RemovalNotSaved += () => told++;
        HostKeyStore store = new();
        (string patterns, string fingerprint) = Ca("one");
        store.LoadPoliciesFromConfig([new KnownHostsPolicyRuleDto(patterns, fingerprint)], []);
        coalescer.WatchPolicies(store);

        Assert.True(store.RemoveCertAuthority(patterns, fingerprint));
        await coalescer.FlushAsync();

        Assert.Equal(1, told);
    }

    private static (string, string) Ca(string name) => ($"*.{name}.example", $"SHA256:ca-{name}");

    private static (string, string) Revoked(string name) => ($"{name}.example", $"SHA256:revoked-{name}");

    /// <summary>Saves one policy snapshot, fails to save the next one, and counts the warnings.</summary>
    private static async Task<int> WarningsAfterAFailedPolicyWriteAsync(
        (string, string)[] savedCertAuthorities,
        (string, string)[] savedRevoked,
        (string, string)[] certAuthorities,
        (string, string)[] revoked)
    {
        CountingConfigManager config = new();
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);
        int told = 0;
        coalescer.RemovalNotSaved += () => told++;

        coalescer.UpdatePolicies(savedCertAuthorities, savedRevoked);
        await coalescer.FlushAsync();
        config.BeforeMerge = () => throw new IOException("held");
        coalescer.UpdatePolicies(certAuthorities, revoked);
        await coalescer.FlushAsync();

        return told;
    }

    private sealed class CountingConfigManager : IConfigManager
    {
        private readonly InMemoryConfigManager _inner = new();
        private int _mergeCount;

        public int MergeCount => Volatile.Read(ref _mergeCount);

        /// <summary>Awaited before every merge, so a test can hold a write open.</summary>
        public Func<Task>? BeforeMerge { get; set; }

        public string ConfigPath => _inner.ConfigPath;

        public string SettingsPath => _inner.SettingsPath;

        public string ServersPath => _inner.ServersPath;

        public event Action<AppSettings>? SettingsChanged
        {
            add => _inner.SettingsChanged += value;
            remove => _inner.SettingsChanged -= value;
        }

        public void SetTrustedHostKey(string key, string fingerprint) => _inner.SetTrustedHostKey(key, fingerprint);

        public Task InitializeAsync() => _inner.InitializeAsync();

        public Task<AppSettings> LoadSettingsAsync() => _inner.LoadSettingsAsync();

        public Task SaveSettingsAsync(AppSettings settings) => _inner.SaveSettingsAsync(settings);

        public Task<bool> MergeHostKeyAsync(string hostPortKey, string fingerprint) => _inner.MergeHostKeyAsync(hostPortKey, fingerprint);

        public Task<int> MergeTrustedHostKeysAsync(IEnumerable<KeyValuePair<string, string>> entries) => _inner.MergeTrustedHostKeysAsync(entries);

        public async Task MergeSettingAsync(Action<AppSettings> mutate)
        {
            if (BeforeMerge is not null)
            {
                await BeforeMerge();
            }

            Interlocked.Increment(ref _mergeCount);
            await _inner.MergeSettingAsync(mutate);
        }

        public Task<List<ServerProfileDto>> LoadServersAsync() => _inner.LoadServersAsync();

        public Task<TResult> MutateServersAsync<TResult>(Func<List<ServerProfileDto>, TResult> mutate) => _inner.MutateServersAsync(mutate);

        public Task SaveServersAsync(List<ServerProfileDto> servers) => _inner.SaveServersAsync(servers);
    }
}
