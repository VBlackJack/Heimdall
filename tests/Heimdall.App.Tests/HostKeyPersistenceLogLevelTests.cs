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
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// A connect to a known host rewrites its trusted entry only to refresh the last-seen time. That
/// write is not a trust change: it is logged at Debug, and Info stays for a new pin, a replaced
/// key or a removal.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class HostKeyPersistenceLogLevelTests : IDisposable
{
    private const string Key = "host-a:22";
    private static readonly TimeSpan QuietWindow = TimeSpan.FromMilliseconds(250);

    private readonly string _logDirectory;

    public HostKeyPersistenceLogLevelTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-hostkey-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public async Task ALastSeenOnlyWrite_IsNotLoggedAtInfo()
    {
        HostKeyEntry stored = Entry("SHA256:a", DateTimeOffset.UtcNow.AddDays(-3));
        InMemoryConfigManager config = await SeedAsync(stored);
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        coalescer.Upsert(Key, stored with { LastSeen = DateTimeOffset.UtcNow });
        clock.Advance(QuietWindow);
        await coalescer.LastFlush;

        Assert.Empty(PersistedInfoLines());
        Assert.Equal(stored.Fingerprint, (await config.LoadSettingsAsync()).TrustedHostKeysV2[Key].Fingerprint);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("replace")]
    [InlineData("remove")]
    [InlineData("additional-upsert")]
    [InlineData("additional-remove")]
    [InlineData("gateway-clear")]
    [InlineData("policy")]
    public async Task ARealTrustChange_IsLoggedAtInfo(string kind)
    {
        HostKeyEntry stored = Entry("SHA256:a", DateTimeOffset.UtcNow.AddDays(-3));
        InMemoryConfigManager config = await SeedAsync(stored);
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, QuietWindow);

        switch (kind)
        {
            case "new":
                coalescer.Upsert("host-b:22", Entry("SHA256:b", DateTimeOffset.UtcNow));
                break;
            case "replace":
                coalescer.Upsert(Key, Entry("SHA256:other", DateTimeOffset.UtcNow));
                break;
            case "additional-upsert":
                coalescer.UpsertAdditional(Key + "|ssh-rsa", Entry("SHA256:c", DateTimeOffset.UtcNow));
                break;
            case "additional-remove":
                coalescer.RemoveAdditional(Key + "|ssh-rsa");
                break;
            case "gateway-clear":
                coalescer.ClearGatewayFingerprints(Key);
                break;
            case "policy":
                coalescer.UpdatePolicies([("*.example.test", "SHA256:ca")], []);
                break;
            default:
                coalescer.Remove(Key);
                break;
        }

        clock.Advance(QuietWindow);
        await coalescer.LastFlush;

        Assert.Single(PersistedInfoLines());
    }

    private static HostKeyEntry Entry(string fingerprint, DateTimeOffset lastSeen) =>
        new(fingerprint, lastSeen.AddDays(-30), lastSeen, "ssh-ed25519", HostKeySource.UserConfirmed);

    private static async Task<InMemoryConfigManager> SeedAsync(HostKeyEntry stored)
    {
        InMemoryConfigManager config = new();
        await config.MergeSettingAsync(settings =>
        {
            settings.TrustedHostKeysV2[Key] = stored;
            settings.TrustedHostKeys[Key] = stored.Fingerprint;
        });
        return config;
    }

    private List<string> PersistedInfoLines()
    {
        FileLogger.Flush();
        string log = File.ReadAllText(Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single());
        return log.Split('\n')
            .Where(static line => line.Contains("[INFO]", StringComparison.Ordinal)
                && line.Contains("trusted host key", StringComparison.Ordinal))
            .ToList();
    }
}
