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

namespace Heimdall.App.Tests;

/// <summary>
/// Which saved profiles and gateways a removal of the old key would lock out: those that reach
/// the same server and account with the old key, compared as the connection sees them.
/// </summary>
public sealed class SshKeyRotationOtherUsersTests : IDisposable
{
    private static readonly byte[] OldBlob = Enumerable.Range(1, 40).Select(i => (byte)i).ToArray();
    private static readonly string OldLine = "ssh-ed25519 " + Convert.ToBase64String(OldBlob) + " old";
    private static readonly IReadOnlyDictionary<string, GroupDefaultsDto> NoDefaults =
        new Dictionary<string, GroupDefaultsDto>();

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "heimdall-rot-" + Guid.NewGuid().ToString("N"));

    public SshKeyRotationOtherUsersTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ASameKeyProfileOnAnotherHostIsNotListed()
    {
        string key = KeyPath("old");
        var other = Profile("p2", host: "other.example", key: key);

        Assert.Empty(Profiles(Target(key), key, other));
    }

    [Fact]
    public void ASameKeyProfileOnAnotherPortIsNotListed()
    {
        string key = KeyPath("old");
        var other = Profile("p2", port: 2222, key: key);

        Assert.Empty(Profiles(Target(key), key, other));
    }

    [Fact]
    public void ASameKeyProfileForAnotherAccountIsNotListed()
    {
        string key = KeyPath("old");
        var other = Profile("p2", user: "admin", key: key);

        Assert.Empty(Profiles(Target(key), key, other));
    }

    [Fact]
    public void AProfileOnTheSameServerAndAccountWithTheSameKeyIsListedWithoutItsKeyPath()
    {
        string key = KeyPath("old");
        var other = Profile("p2", key: key);

        SshKeyOtherUser user = Assert.Single(Profiles(Target(key), key, other));

        Assert.Equal("p2", user.Id);
        Assert.Equal("root@host.example:22", user.Endpoint);
        Assert.DoesNotContain(key, user.Endpoint, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTargetItselfIsNeverListed()
    {
        string key = KeyPath("old");
        ServerProfileDto target = Target(key);

        Assert.Empty(Profiles(target, key, target));
    }

    [Fact]
    public void AProfileWithoutAKeyIsNotListed()
    {
        string key = KeyPath("old");
        var other = Profile("p2", key: null);

        Assert.Empty(Profiles(Target(key), key, other));
    }

    [Fact]
    public void HostIsComparedIgnoringCaseAndBracketsAndUserNameIsCaseSensitive()
    {
        string key = KeyPath("old");
        var sameHost = Profile("p2", host: " [HOST.example] ", key: key);
        var otherCaseUser = Profile("p3", user: "ROOT", key: key);

        IReadOnlyList<SshKeyOtherUser> found = Profiles(Target(key), key, sameHost, otherCaseUser);

        Assert.Equal(["p2"], found.Select(u => u.Id).ToArray());
    }

    [Fact]
    public void ADefaultPortProfileMatchesATargetThatNamesPort22()
    {
        string key = KeyPath("old");
        ServerProfileDto target = Target(key);
        target.SshPort = 22;
        var other = Profile("p2", key: key);

        Assert.Single(Profiles(target, key, other));
    }

    [Fact]
    public void ANonNormalizedKeyPathIsNormalizedBeforeTheComparison()
    {
        string key = KeyPath("old");
        string dotted = Path.Combine(_dir, "sub", "..", "OLD");
        var other = Profile("p2", key: dotted);

        Assert.Single(Profiles(Target(key), key, other));
    }

    [Fact]
    public void AKeyInheritedFromTheGroupDefaultIsListed()
    {
        string key = KeyPath("old");
        var other = Profile("p2", key: null);
        other.Group = "prod";
        var defaults = new Dictionary<string, GroupDefaultsDto>
        {
            ["prod"] = new() { SshKeyPath = key }
        };

        IReadOnlyList<SshKeyOtherUser> found = SshKeyRotationOtherUsersMatcher.FindProfiles(
            Target(key), key, OldLine, [other], defaults, isShared: false);

        Assert.Single(found);
    }

    [Fact]
    public void AnInheritedAccountAndPortAreComparedToo()
    {
        string key = KeyPath("old");
        var other = Profile("p2", user: null, port: 0, key: key);
        other.Group = "prod";

        var sameAsTarget = new Dictionary<string, GroupDefaultsDto>
        {
            ["prod"] = new() { SshUsername = "root", SshPort = 22 }
        };
        Assert.Single(SshKeyRotationOtherUsersMatcher.FindProfiles(
            Target(key), key, OldLine, [other], sameAsTarget, isShared: false));

        var otherPort = new Dictionary<string, GroupDefaultsDto>
        {
            ["prod"] = new() { SshUsername = "root", SshPort = 2200 }
        };
        Assert.Empty(SshKeyRotationOtherUsersMatcher.FindProfiles(
            Target(key), key, OldLine, [other], otherPort, isShared: false));
    }

    [Theory]
    [InlineData(" ", "root")]
    [InlineData("host.example", " ")]
    public void ATargetWithoutHostOrAccountIsReportedUnidentifiedNotAsNobody(string host, string user)
    {
        string key = KeyPath("old");
        ServerProfileDto target = Profile("target", host: host, user: user, key: key);
        var other = Profile("p2", host: host, user: user, key: key);

        SshKeyOtherUsers users = SshKeyRotationOtherUsersMatcher.Find(
            target, key, OldLine, [other], [], [], [], NoDefaults);

        Assert.True(users.TargetUnidentified);
        Assert.False(users.Any);
    }

    [Fact]
    public void AKeyAtAnotherPathWithTheSamePublicKeyIsListed()
    {
        string oldKey = KeyPath("old");
        string copy = KeyPath("copy");
        File.WriteAllText(copy + ".pub", OldLine + Environment.NewLine);
        var other = Profile("p2", key: copy);

        Assert.Single(Profiles(Target(oldKey), oldKey, other));
    }

    [Fact]
    public void AKeyAtAnotherPathWithAnotherPublicKeyIsNotListed()
    {
        string oldKey = KeyPath("old");
        string unrelated = KeyPath("unrelated");
        byte[] blob = Enumerable.Range(100, 40).Select(i => (byte)i).ToArray();
        File.WriteAllText(unrelated + ".pub", "ssh-ed25519 " + Convert.ToBase64String(blob));
        var other = Profile("p2", key: unrelated);

        Assert.Empty(Profiles(Target(oldKey), oldKey, other));
    }

    [Fact]
    public void AnAgentKeyPinnedToTheOldKeyIsListed()
    {
        string key = KeyPath("old");
        var other = Profile("p2", key: null);
        other.SshAgentKeyFingerprint = SshAgentKeyFingerprints.Compute(OldBlob);

        Assert.Single(Profiles(Target(key), key, other));
    }

    [Fact]
    public void AGatewayOnTheSameServerAndAccountIsListedAndOnAnotherServerIsNot()
    {
        string key = KeyPath("old");
        var same = new SshGatewayDto { Id = "g1", Name = "Jump", Host = "host.example", Port = 22, User = "root", KeyPath = key };
        var elsewhere = new SshGatewayDto { Id = "g2", Name = "Far", Host = "far.example", Port = 22, User = "root", KeyPath = key };

        IReadOnlyList<SshKeyOtherUser> found = SshKeyRotationOtherUsersMatcher.FindGateways(
            Target(key), key, OldLine, [same, elsewhere], NoDefaults, isShared: false);

        SshKeyOtherUser user = Assert.Single(found);
        Assert.Equal("g1", user.Id);
        Assert.Equal(SshKeyOtherUserKind.Gateway, user.Kind);
    }

    [Fact]
    public void AGatewayOnAnotherPortOrAccountIsNotListed()
    {
        string key = KeyPath("old");
        var port = new SshGatewayDto { Id = "g1", Host = "host.example", Port = 2222, User = "root", KeyPath = key };
        var account = new SshGatewayDto { Id = "g2", Host = "host.example", Port = 22, User = "ops", KeyPath = key };

        Assert.Empty(SshKeyRotationOtherUsersMatcher.FindGateways(
            Target(key), key, OldLine, [port, account], NoDefaults, isShared: false));
    }

    [Fact]
    public void SharedUsersAreFlaggedAndForbidAnUpdate()
    {
        string key = KeyPath("old");
        var local = Profile("p2", key: key);
        var shared = Profile("shared:s:1", key: key);

        SshKeyOtherUsers users = SshKeyRotationOtherUsersMatcher.Find(
            Target(key), key, OldLine, [local], [shared], [], [], NoDefaults);

        Assert.Equal(2, users.Items.Count);
        Assert.False(users.CanUpdate);
        Assert.Equal(["p2"], users.ProfileIds.ToArray());
    }

    [Fact]
    public void LocalUsersOnlyCanBeUpdated()
    {
        string key = KeyPath("old");
        var local = Profile("p2", key: key);

        SshKeyOtherUsers users = SshKeyRotationOtherUsersMatcher.Find(
            Target(key), key, OldLine, [local], [], [], [], NoDefaults);

        Assert.True(users.CanUpdate);
    }

    private IReadOnlyList<SshKeyOtherUser> Profiles(
        ServerProfileDto target,
        string oldKeyPath,
        params ServerProfileDto[] candidates) =>
        SshKeyRotationOtherUsersMatcher.FindProfiles(
            target, oldKeyPath, OldLine, candidates, NoDefaults, isShared: false);

    private string KeyPath(string name) => Path.Combine(_dir, name);

    private static ServerProfileDto Target(string key) =>
        Profile("target", key: key);

    private static ServerProfileDto Profile(
        string id,
        string host = "host.example",
        string? user = "root",
        int port = 0,
        string? key = null)
    {
        var profile = new ServerProfileDto
        {
            Id = id,
            DisplayName = id,
            RemoteServer = host,
            SshUsername = user,
            SshKeyPath = key
        };
        if (port > 0)
        {
            profile.SshPort = port;
        }

        return profile;
    }
}
