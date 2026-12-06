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

namespace Heimdall.App.Tests;

/// <summary>
/// The re-check a rotation save does inside the configuration lock: a confirmed user moves, a user
/// that appeared since the question is flagged and left on the old key, a missing target changes nothing.
/// </summary>
public sealed class SshKeyRotationSavesTests
{
    private static readonly string OldKey = Path.Combine(Path.GetTempPath(), "heimdall-saves", "old");
    private static readonly string NewKey = Path.Combine(Path.GetTempPath(), "heimdall-saves", "new");
    private static readonly IReadOnlyDictionary<string, GroupDefaultsDto> NoDefaults =
        new Dictionary<string, GroupDefaultsDto>();

    [Fact]
    public void AConfirmedUserMovesToTheNewKeyAndIsReported()
    {
        List<ServerProfileDto> inventory = [Profile("target"), Profile("p2")];

        ProfileSaveResult result = Move(inventory, confirmed: ["p2"], removalPlanned: true);

        Assert.True(result.Saved);
        Assert.False(result.UnconfirmedUsers);
        Assert.Equal(1, result.OthersMoved);
        Assert.Equal(["p2"], result.MovedProfileIds);
        Assert.All(inventory, p => Assert.Equal(NewKey, p.SshKeyPath));
        Assert.All(inventory, p => Assert.Equal("enc", p.SshKeyPassphraseEncrypted));
    }

    [Fact]
    public void AnUnconfirmedNewMatchIsFlaggedAndKeepsTheOldKey()
    {
        List<ServerProfileDto> inventory = [Profile("target"), Profile("p2"), Profile("p3")];

        ProfileSaveResult result = Move(inventory, confirmed: ["p2"], removalPlanned: true);

        Assert.True(result.Saved);
        Assert.True(result.UnconfirmedUsers);
        Assert.Equal(["p2"], result.MovedProfileIds);
        Assert.Equal(NewKey, inventory[0].SshKeyPath);
        Assert.Equal(NewKey, inventory[1].SshKeyPath);
        Assert.Equal(OldKey, inventory[2].SshKeyPath);
    }

    [Fact]
    public void AMissingTargetChangesNothing()
    {
        List<ServerProfileDto> inventory = [Profile("p2")];

        ProfileSaveResult result = Move(inventory, confirmed: ["p2"], removalPlanned: true);

        Assert.False(result.Saved);
        Assert.Equal(0, result.OthersMoved);
        Assert.Equal(OldKey, inventory[0].SshKeyPath);
    }

    [Fact]
    public void WithoutAnyRemovalAndAnyConfirmationOnlyTheTargetMoves()
    {
        List<ServerProfileDto> inventory = [Profile("target"), Profile("p2")];

        ProfileSaveResult result = Move(inventory, confirmed: [], removalPlanned: false);

        Assert.True(result.Saved);
        Assert.False(result.UnconfirmedUsers);
        Assert.Equal(NewKey, inventory[0].SshKeyPath);
        Assert.Equal(OldKey, inventory[1].SshKeyPath);
    }

    [Fact]
    public void AConfirmedGatewayMovesAndAnUnconfirmedOneIsFlagged()
    {
        var settings = new AppSettings
        {
            SshGateways =
            [
                Gateway("g1"),
                Gateway("g2")
            ]
        };

        GatewaySaveResult result = SshKeyRotationSaves.MoveConfirmedGateways(
            settings,
            Profile("target"),
            OldKey,
            null,
            new HashSet<string> { "g1" },
            NewKey,
            "enc");

        Assert.True(result.Saved);
        Assert.Equal(1, result.Moved);
        Assert.True(result.UnconfirmedUsers);
        Assert.Equal(NewKey, settings.SshGateways[0].KeyPath);
        Assert.Equal(OldKey, settings.SshGateways[1].KeyPath);
    }

    private static ProfileSaveResult Move(
        List<ServerProfileDto> inventory,
        string[] confirmed,
        bool removalPlanned) =>
        SshKeyRotationSaves.MoveConfirmedProfiles(
            inventory,
            "target",
            OldKey,
            null,
            new HashSet<string>(confirmed, StringComparer.Ordinal),
            removalPlanned,
            NoDefaults,
            NewKey,
            "enc");

    private static ServerProfileDto Profile(string id) => new()
    {
        Id = id,
        DisplayName = id,
        RemoteServer = "host.example",
        SshUsername = "root",
        SshKeyPath = OldKey
    };

    private static SshGatewayDto Gateway(string id) => new()
    {
        Id = id,
        Name = id,
        Host = "host.example",
        Port = 22,
        User = "root",
        KeyPath = OldKey
    };
}
