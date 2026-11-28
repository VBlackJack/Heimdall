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

public sealed class SshFleetRevocationGroupingTests
{
    private static readonly TimeSpan OverlapWindow = TimeSpan.FromMilliseconds(60);

    [Theory]
    [InlineData("Host.Example", "host.example")]
    [InlineData("host.example.", "host.example")]
    [InlineData("HOST.EXAMPLE.", "host.example")]
    [InlineData("[2001:DB8::1]", "2001:db8::1")]
    [InlineData("2001:0db8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
    [InlineData("::ffff:10.0.0.5", "10.0.0.5")]
    [InlineData(" 10.0.0.5 ", "10.0.0.5")]
    public void HostGroupKey_NormalizesCaseTrailingDotBracketsAndIpForms(string host, string expectedHost)
    {
        Assert.Equal($"{expectedHost}:22", SshFleetAuthorizedKeysService.HostGroupKey(host, 22));
    }

    [Fact]
    public void HostGroupKey_SeparatesPortsAndIgnoresTheUser()
    {
        var a = Target("s1", "host.example", 22, user: "alice");
        var b = Target("s2", "HOST.example.", 22, user: "bob");
        var c = Target("s3", "host.example", 2222, user: "alice");

        Assert.Equal(SshFleetAuthorizedKeysService.HostGroupKey(a), SshFleetAuthorizedKeysService.HostGroupKey(b));
        Assert.NotEqual(SshFleetAuthorizedKeysService.HostGroupKey(a), SshFleetAuthorizedKeysService.HostGroupKey(c));
    }

    [Fact]
    public void HostGroupKey_UsesTheLogicalEndpointWhenTunnelled()
    {
        var tunnelled = new SshFleetAuthorizedKeysTarget(
            "s1",
            "Tunnelled",
            new SshConnectionParams { Host = "127.0.0.1", Port = 50123, LogicalHost = "Prod.Example", LogicalPort = 22, Username = "ops" });

        Assert.Equal("prod.example:22", SshFleetAuthorizedKeysService.HostGroupKey(tunnelled));
    }

    [Fact]
    public async Task RevokeSelectedAsync_SameRemoteHostBehindDifferentProfiles_NeverOverlaps()
    {
        var keyOne = SshAuthorizedKeysService.ParseLines(NewKeyLine("one"))[0];
        var keyTwo = SshAuthorizedKeysService.ParseLines(NewKeyLine("two"))[0];
        var keyThree = SshAuthorizedKeysService.ParseLines(NewKeyLine("three"))[0];

        // Four profiles, one remote host spelled four ways; plus an unrelated host that may overlap with it.
        var sameHostA = Target("p1", "Web.Example", 22, "alice");
        var sameHostB = Target("p2", "web.example.", 22, "bob");
        var sameHostC = Target("p3", "WEB.EXAMPLE", 22, "carol");
        var other = Target("p4", "db.example", 22, "alice");

        var tracker = new OverlapTracker();
        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(sameHostA, keyOne), (sameHostB, keyTwo), (sameHostC, keyThree), (other, keyOne)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            maxConcurrency: 4,
            revokeRunner: (target, entry, _, _) => tracker.RunAsync(SshFleetAuthorizedKeysService.HostGroupKey(target)));

        Assert.Equal(4, results.Count);
        Assert.All(results, static r => Assert.True(r.Mutation.Success));
        Assert.Equal(1, tracker.MaxConcurrentForKey("web.example:22"));
        Assert.Equal(3, tracker.CallsForKey("web.example:22"));
        Assert.Equal(1, tracker.CallsForKey("db.example:22"));
    }

    [Fact]
    public async Task RevokeSelectedAsync_SameLineForDifferentUsersOrProfilesOnOneHost_RunsEachSequentially()
    {
        // Replaces a test that pinned a defect: it asserted one call for alice and bob on the same host, which
        // left the second profile's file untouched while reporting success.
        var entry = SshAuthorizedKeysService.ParseLines(NewKeyLine("dup"))[0];
        var alice = Target("p1", "web.example", 22, "alice");
        var root = Target("p2", "WEB.example.", 22, "root");

        var tracker = new OverlapTracker();
        var seen = new List<string>();
        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(alice, entry), (root, entry)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            revokeRunner: (target, _, _, _) =>
            {
                lock (seen)
                {
                    seen.Add(target.ServerId);
                }

                return tracker.RunAsync(SshFleetAuthorizedKeysService.HostGroupKey(target));
            });

        Assert.Equal(2, results.Count);
        Assert.Equal(["p1", "p2"], seen.OrderBy(static s => s, StringComparer.Ordinal));
        Assert.Equal(2, tracker.CallsForKey("web.example:22"));
        Assert.Equal(1, tracker.MaxConcurrentForKey("web.example:22"));
        Assert.Equal("p1", results[0].ServerId);
        Assert.Equal("p2", results[1].ServerId);
    }

    [Fact]
    public async Task RevokeSelectedAsync_FailureForOneProfile_IsNotCopiedOntoAnotherProfileOnTheSameHost()
    {
        var entry = SshAuthorizedKeysService.ParseLines(NewKeyLine("dup"))[0];
        var first = Target("p1", "10.0.0.5", 22, "ops");
        var second = Target("p2", "10.0.0.5", 22, "ops");

        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(first, entry), (second, entry)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            revokeRunner: (target, _, _, _) => Task.FromResult(target.ServerId == "p1"
                ? new SshAuthorizedKeysMutationResult(false, ErrorMessage: "down", ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
                : new SshAuthorizedKeysMutationResult(true)));

        Assert.False(results[0].Mutation.Success);
        Assert.True(results[1].Mutation.Success);
    }

    [Fact]
    public async Task RevokeSelectedAsync_IdenticalProfileAndLineSelections_RunOnceAndShareTheOutcome()
    {
        var entry = SshAuthorizedKeysService.ParseLines(NewKeyLine("dup"))[0];
        var target = Target("p1", "web.example", 22, "alice");

        int calls = 0;
        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(target, entry), (target, entry)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            revokeRunner: (_, _, _, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new SshAuthorizedKeysMutationResult(
                    false,
                    ErrorMessage: "gone",
                    ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound));
            });

        Assert.Equal(1, calls);
        Assert.Equal(2, results.Count);
        Assert.All(results, static r => Assert.Equal(SshAuthorizedKeysErrorCode.KeyNotFound, r.Mutation.ErrorCode));
    }

    [Fact]
    public async Task RevokeSelectedAsync_SameHostDifferentLines_AreBothRunSequentially()
    {
        var one = SshAuthorizedKeysService.ParseLines(NewKeyLine("a"))[0];
        var two = SshAuthorizedKeysService.ParseLines(NewKeyLine("b"))[0];
        var target = Target("p1", "web.example", 22, "alice");

        int calls = 0;
        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(target, one), (target, two)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            revokeRunner: (_, _, _, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new SshAuthorizedKeysMutationResult(true));
            });

        Assert.Equal(2, calls);
        Assert.All(results, static r => Assert.True(r.Mutation.Success));
    }

    private static SshFleetAuthorizedKeysTarget Target(string id, string host, int port, string user)
        => new(id, id, new SshConnectionParams { Host = host, Port = port, Username = user });

    private static string NewKeyLine(string comment)
        => SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh;

    private sealed class OverlapTracker
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, int> _active = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _max = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);

        public int MaxConcurrentForKey(string key)
        {
            lock (_gate)
            {
                return _max.GetValueOrDefault(key);
            }
        }

        public int CallsForKey(string key)
        {
            lock (_gate)
            {
                return _calls.GetValueOrDefault(key);
            }
        }

        public async Task<SshAuthorizedKeysMutationResult> RunAsync(string key)
        {
            lock (_gate)
            {
                int active = _active.GetValueOrDefault(key) + 1;
                _active[key] = active;
                _max[key] = Math.Max(_max.GetValueOrDefault(key), active);
                _calls[key] = _calls.GetValueOrDefault(key) + 1;
            }

            await Task.Delay(OverlapWindow).ConfigureAwait(false);

            lock (_gate)
            {
                _active[key]--;
            }

            return new SshAuthorizedKeysMutationResult(true);
        }
    }

    private sealed class RejectingVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
            => Task.FromResult(HostKeyDecision.Reject);
    }
}
