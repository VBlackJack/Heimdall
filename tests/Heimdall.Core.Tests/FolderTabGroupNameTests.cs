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

using System.Text.Json;
using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests;

/// <summary>
/// The name a folder is given for the session tab strip: what may be typed, how a stored value is
/// made safe to draw, and that it stays a property of the folder alone.
/// </summary>
public sealed class FolderTabGroupNameTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankName_IsValidAndMeansNoName(string? requested)
    {
        Assert.Equal(FolderTabGroupNameStatus.Saved, FolderTabGroupName.Validate(requested, out string? normalized));
        Assert.Null(normalized);
    }

    [Fact]
    public void Validate_TrimsTheName()
    {
        Assert.Equal(FolderTabGroupNameStatus.Saved, FolderTabGroupName.Validate("  Acme VDM \t", out string? normalized));
        Assert.Equal("Acme VDM", normalized);
    }

    [Theory]
    [InlineData("two\nlines")]
    [InlineData("bell\u0007")]
    [InlineData("tab\tinside")]
    public void Validate_ControlCharacter_IsRefused(string requested)
    {
        Assert.Equal(FolderTabGroupNameStatus.InvalidName, FolderTabGroupName.Validate(requested, out string? normalized));
        Assert.Null(normalized);
    }

    [Theory]
    [InlineData("a\u200db")]
    [InlineData("a\u200cb")]
    [InlineData("a\u202eb")]
    [InlineData("a\u2066b")]
    [InlineData("a\u200bb")]
    public void Validate_InvisibleOrBidiCharacter_IsRefused_SoCleanNeverChangesAStoredName(string requested)
    {
        Assert.Equal(FolderTabGroupNameStatus.InvalidName, FolderTabGroupName.Validate(requested, out string? normalized));
        Assert.Null(normalized);
    }

    [Theory]
    [InlineData("Acme VDM")]
    [InlineData("Bureau distant \u00e9t\u00e9")]
    public void Prefill_AValidStoredName_SurvivesOkUnchanged(string stored)
    {
        string prefill = FolderTabGroupName.Prefill(stored);

        Assert.Equal(stored, prefill);
        Assert.Equal(FolderTabGroupNameStatus.Saved, FolderTabGroupName.Validate(prefill, out string? normalized));
        Assert.Equal(stored, normalized);
        Assert.Equal(stored, FolderTabGroupName.Clean(normalized));
    }

    [Theory]
    [InlineData("a\u200db")]
    [InlineData("a\u202eb")]
    [InlineData("two\nlines")]
    public void Prefill_AHandEditedNameThatIsRefused_IsEmptyNeverEscaped(string stored)
    {
        string prefill = FolderTabGroupName.Prefill(stored);

        Assert.Equal(string.Empty, prefill);
        Assert.Equal(FolderTabGroupNameStatus.Saved, FolderTabGroupName.Validate(prefill, out _));
    }

    [Fact]
    public void Prefill_AnOverLongStoredName_IsEmptyNotCutWithAnEllipsis()
    {
        string prefill = FolderTabGroupName.Prefill(new string('x', FolderTabGroupName.MaxLength + 40));

        Assert.Equal(string.Empty, prefill);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Prefill_NoStoredName_IsEmpty(string? stored)
    {
        Assert.Equal(string.Empty, FolderTabGroupName.Prefill(stored));
    }

    [Fact]
    public void Validate_LengthIsBoundedByTheConstant()
    {
        Assert.Equal(
            FolderTabGroupNameStatus.Saved,
            FolderTabGroupName.Validate(new string('x', FolderTabGroupName.MaxLength), out _));
        Assert.Equal(
            FolderTabGroupNameStatus.NameTooLong,
            FolderTabGroupName.Validate(new string('x', FolderTabGroupName.MaxLength + 1), out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t ")]
    public void Clean_NothingReadable_IsNull(string? stored)
    {
        Assert.Null(FolderTabGroupName.Clean(stored));
    }

    [Fact]
    public void Clean_ControlAndBidiCharacters_AreShownEscapedNotDrawn()
    {
        string clean = FolderTabGroupName.Clean("a\nb\u202ec")!;

        Assert.DoesNotContain('\n', clean);
        Assert.DoesNotContain('\u202e', clean);
        Assert.StartsWith("a", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_AValueFarTooLong_IsCut()
    {
        string clean = FolderTabGroupName.Clean(new string('x', 10_000))!;

        Assert.True(clean.Length <= FolderTabGroupName.MaxLength + 3);
    }

    [Fact]
    public void Clean_AnOrdinaryName_IsKeptAsWritten()
    {
        Assert.Equal("Bureau \u00e0 distance", FolderTabGroupName.Clean(" Bureau \u00e0 distance "));
    }

    [Fact]
    public void TabGroupName_IsNotResolvedOntoAServer_NorInheritedBySubFolders()
    {
        GroupDefaultsDto defaults = new() { TabGroupName = "Ops", SshUsername = "deploy" };
        Dictionary<string, GroupDefaultsDto> all = new() { ["ops"] = defaults };
        ServerProfileDto server = new() { Group = "ops/sub" };

        GroupDefaultsDto resolved = GroupDefaultsDto.Resolve("ops/sub", all);
        GroupDefaultsDto.ApplyInherited(server, all);

        Assert.Null(resolved.TabGroupName);
        Assert.Equal("deploy", server.SshUsername);
    }

    [Fact]
    public void TabGroupName_RoundTripsWithTheFolderProperties()
    {
        GroupDefaultsDto original = new() { TabGroupName = "Acme VDM", Color = "#112233" };

        GroupDefaultsDto? copy = JsonSerializer.Deserialize<GroupDefaultsDto>(JsonSerializer.Serialize(original));

        Assert.Equal("Acme VDM", copy!.TabGroupName);
        Assert.Equal("#112233", copy.Color);
    }

    [Fact]
    public void DefaultSettings_ShowTheFolderName_AsBefore()
    {
        Assert.Equal(SessionTabGroupNaming.FolderName, new AppSettings().SessionTabGroupNaming);
    }

    [Fact]
    public void SessionTabGroupNaming_IsWrittenByName_AndReadByNameOrNumber()
    {
        AppSettings settings = new() { SessionTabGroupNaming = SessionTabGroupNaming.ParentsWhenAmbiguous };

        string json = JsonSerializer.Serialize(settings);

        Assert.Contains("\"ParentsWhenAmbiguous\"", json, StringComparison.Ordinal);
        Assert.Equal(
            SessionTabGroupNaming.FullPath,
            JsonSerializer.Deserialize<AppSettings>(json.Replace("\"ParentsWhenAmbiguous\"", "\"fullpath\"", StringComparison.Ordinal))!
                .SessionTabGroupNaming);
        Assert.Equal(
            SessionTabGroupNaming.FullPath,
            JsonSerializer.Deserialize<AppSettings>(json.Replace("\"ParentsWhenAmbiguous\"", "2", StringComparison.Ordinal))!
                .SessionTabGroupNaming);
    }
}
