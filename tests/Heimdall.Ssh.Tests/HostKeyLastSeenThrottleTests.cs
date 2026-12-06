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

/// <summary>
/// Pins the LastSeen throttle: a refresh that only moves LastSeen is persisted at most once an
/// hour per host key, while any change of what is trusted is persisted at once.
/// </summary>
public sealed class HostKeyLastSeenThrottleTests
{
    private const string Host = "web01.corp";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private const string FpA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FpB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string AdditionalKey = "web01.corp:22|ssh-rsa";

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _service;
    private readonly List<string> _persisted = [];
    private readonly List<string> _additionalPersisted = [];

    public HostKeyLastSeenThrottleTests()
    {
        _service = new HostKeyTrustService(_store);
        _store.HostKeyEvent += (key, _, _) => _persisted.Add(key);
        _store.AdditionalKeyTrusted += (key, _) => _additionalPersisted.Add(key);
    }

    private static DateTimeOffset Ago(TimeSpan age) => DateTimeOffset.UtcNow - age;

    private void Seed(TimeSpan age, string algorithm = Ed25519, string fingerprint = FpA)
    {
        DateTimeOffset lastSeen = Ago(age);
        _store.TrustEntry(
            Host,
            Port,
            new HostKeyEntry(fingerprint, lastSeen.AddDays(-10), lastSeen, algorithm, HostKeySource.UserConfirmed));
        _persisted.Clear();
    }

    private void SeedAdditional(TimeSpan age, out DateTimeOffset firstSeen, out DateTimeOffset lastSeen)
    {
        lastSeen = Ago(age);
        firstSeen = lastSeen.AddDays(-10);
        _store.LoadAdditionalEntriesFromConfig(
        [
            new(AdditionalKey, new HostKeyEntry(FpB, firstSeen, lastSeen, Rsa, HostKeySource.UserConfirmed)),
        ]);
        _additionalPersisted.Clear();
    }

    [Fact]
    public void Verify_ALastSeenFiveMinutesOld_IsNotPersistedAndNotReplaced()
    {
        Seed(TimeSpan.FromMinutes(5));
        DateTimeOffset seeded = _store.GetEntry(Host, Port)!.LastSeen;

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpA, Ed25519);

        Assert.True(result.Trusted);
        Assert.Empty(_persisted);
        Assert.Equal(seeded, _store.GetEntry(Host, Port)!.LastSeen);
    }

    [Fact]
    public void Verify_ALastSeenTwoHoursOld_IsPersistedOnce()
    {
        Seed(TimeSpan.FromHours(2));
        DateTimeOffset seeded = _store.GetEntry(Host, Port)!.LastSeen;

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpA, Ed25519);

        Assert.True(result.Trusted);
        Assert.Single(_persisted);
        Assert.True(_store.GetEntry(Host, Port)!.LastSeen > seeded);
    }

    [Theory]
    [InlineData("unknown", Ed25519)]
    [InlineData("rsa-sha2-512", Rsa)]
    public void Verify_AChangedAlgorithm_IsPersistedEvenWhenLastSeenIsRecent(string stored, string presented)
    {
        Seed(TimeSpan.FromMinutes(5), stored);

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpA, presented);

        Assert.True(result.Trusted);
        Assert.Single(_persisted);
    }

    [Fact]
    public void Verify_ALastSeenInTheFuture_IsPersistedAndNeverStaysAhead()
    {
        Seed(TimeSpan.FromDays(-1));

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpA, Ed25519);

        Assert.True(result.Trusted);
        Assert.Single(_persisted);
        Assert.True(_store.GetEntry(Host, Port)!.LastSeen <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public void IsLastSeenPersistDue_HonoursTheInterval_AtItsBoundaryAndForAClockMovedBack()
    {
        DateTimeOffset stored = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

        Assert.True(HostKeyTrustService.IsLastSeenPersistDue(stored, stored + HostKeyTrustService.LastSeenPersistInterval));
        Assert.False(HostKeyTrustService.IsLastSeenPersistDue(stored, stored + HostKeyTrustService.LastSeenPersistInterval - TimeSpan.FromTicks(1)));
        Assert.True(HostKeyTrustService.IsLastSeenPersistDue(stored, stored - TimeSpan.FromTicks(1)));
        Assert.Equal(TimeSpan.FromHours(1), HostKeyTrustService.LastSeenPersistInterval);
    }

    [Fact]
    public void Verify_ASessionTrustOnAStoredHost_IsDroppedByANonPersistedRefresh()
    {
        Seed(TimeSpan.FromMinutes(5));
        _service.TrustForSession(Host, Port, FpB, Ed25519);
        Assert.NotNull(_store.GetSessionEntry(Host, Port));

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpA, Ed25519);

        Assert.True(result.Trusted);
        Assert.Null(_store.GetSessionEntry(Host, Port));
        Assert.Empty(_persisted);
    }

    [Fact]
    public void TryTouchEntry_WithAStaleExpectedEntry_FailsAndKeepsTheSessionTrust()
    {
        Seed(TimeSpan.FromMinutes(5));
        string key = HostKeyFormats.MakeKey(Host, Port);
        HostKeyEntry stale = _store.TryGetEntryByKey(key)! with { Fingerprint = FpB };
        _service.TrustForSession(Host, Port, FpB, Ed25519);

        bool touched = _store.TryTouchEntry(key, stale);

        Assert.False(touched);
        Assert.NotNull(_store.GetSessionEntry(Host, Port));
        Assert.Empty(_persisted);
    }

    [Fact]
    public void Verify_AnAdditionalPinFiveMinutesOld_IsNotPersistedAndKeepsItsFirstSeen()
    {
        SeedAdditional(TimeSpan.FromMinutes(5), out DateTimeOffset firstSeen, out DateTimeOffset lastSeen);

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpB, Rsa);

        Assert.True(result.Trusted);
        Assert.Empty(_additionalPersisted);
        HostKeyEntry stored = _store.TryGetAdditionalByKey(AdditionalKey)!;
        Assert.Equal(firstSeen, stored.FirstSeen);
        Assert.Equal(lastSeen, stored.LastSeen);
    }

    [Fact]
    public void Verify_AnAdditionalPinTwoHoursOld_IsPersistedOnceAndKeepsItsFirstSeen()
    {
        SeedAdditional(TimeSpan.FromHours(2), out DateTimeOffset firstSeen, out DateTimeOffset lastSeen);

        HostKeyVerifyResult result = _service.Verify(Host, Port, FpB, Rsa);

        Assert.True(result.Trusted);
        Assert.Single(_additionalPersisted);
        HostKeyEntry stored = _store.TryGetAdditionalByKey(AdditionalKey)!;
        Assert.Equal(firstSeen, stored.FirstSeen);
        Assert.True(stored.LastSeen > lastSeen);
    }
}
