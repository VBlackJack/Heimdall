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

using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// What each folder group on the strip shows, worked out from the groups present: the folder
/// name, the folder name with the parents that tell it apart, or the whole path.
/// </summary>
public sealed class SessionTabGroupLabelsTests
{
    private static SessionTabGroupLabelInput Folder(string path, string? custom = null)
    {
        string[] segments = path.Split('/');
        return new SessionTabGroupLabelInput(
            path,
            segments[^1],
            new SessionTabGroupNameInfo(custom, segments, path));
    }

    private static SessionTabGroupLabelInput Tools() =>
        new("/tools", "Tools", null);

    private static string Shown(
        IReadOnlyList<SessionTabGroupLabelInput> groups,
        SessionTabGroupNaming naming,
        string key)
    {
        SessionTabGroupLabel label = SessionTabGroupLabels.Compute(groups, naming)[key];
        return SessionTabGroupLabels.Join(label.Prefix, label.Label);
    }

    [Theory]
    [InlineData(SessionTabGroupNaming.FolderName, "VDM")]
    [InlineData(SessionTabGroupNaming.ParentsWhenAmbiguous, "VDM")]
    [InlineData(SessionTabGroupNaming.FullPath, "Acme / Prod / VDM")]
    public void ThreeLevels_AloneOnTheStrip_ShowWhatTheModeSays(SessionTabGroupNaming naming, string expected)
    {
        Assert.Equal(expected, Shown([Folder("Acme/Prod/VDM")], naming, "Acme/Prod/VDM"));
    }

    [Theory]
    [InlineData(SessionTabGroupNaming.FolderName)]
    [InlineData(SessionTabGroupNaming.ParentsWhenAmbiguous)]
    [InlineData(SessionTabGroupNaming.FullPath)]
    public void RootFolder_HasNoPrefixInAnyMode(SessionTabGroupNaming naming)
    {
        SessionTabGroupLabel label = SessionTabGroupLabels.Compute([Folder("Lab")], naming)["Lab"];

        Assert.Equal(string.Empty, label.Prefix);
        Assert.Equal("Lab", label.Label);
    }

    [Fact]
    public void TwoLevels_FullPath_PutsTheParentInThePrefix()
    {
        SessionTabGroupLabel label = SessionTabGroupLabels.Compute([Folder("Acme/VDM")], SessionTabGroupNaming.FullPath)["Acme/VDM"];

        Assert.Equal("Acme", label.Prefix);
        Assert.Equal("VDM", label.Label);
    }

    [Fact]
    public void FolderName_LeavesTwoFoldersOfTheSameNameAlike()
    {
        SessionTabGroupLabelInput[] groups = [Folder("A/VDM"), Folder("B/VDM")];

        Assert.Equal("VDM", Shown(groups, SessionTabGroupNaming.FolderName, "A/VDM"));
        Assert.Equal("VDM", Shown(groups, SessionTabGroupNaming.FolderName, "B/VDM"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_OnlyTheClashingFoldersTakeAParent()
    {
        SessionTabGroupLabelInput[] groups = [Folder("A/VDM"), Folder("B/VDM"), Folder("C/Web")];

        Assert.Equal("A / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "A/VDM"));
        Assert.Equal("B / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "B/VDM"));
        Assert.Equal("Web", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "C/Web"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_TwoZonesOfOneProject_GoUpToTheParentThatTellsThemApart()
    {
        SessionTabGroupLabelInput[] groups = [Folder("Acme/Prod/VDM"), Folder("Acme/Test/VDM")];

        Assert.Equal("Prod / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "Acme/Prod/VDM"));
        Assert.Equal("Test / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "Acme/Test/VDM"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_ThreeWayClash_ExtendsOnlyAsFarAsNeeded()
    {
        SessionTabGroupLabelInput[] groups =
        [
            Folder("A/X/VDM"),
            Folder("B/X/VDM"),
            Folder("C/VDM"),
        ];

        Assert.Equal("A / X / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "A/X/VDM"));
        Assert.Equal("B / X / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "B/X/VDM"));
        Assert.Equal("C / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "C/VDM"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_AFolderAtTheTopOfTheTreeThatCannotGrow_StaysAsItIs()
    {
        SessionTabGroupLabelInput[] groups = [Folder("VDM"), Folder("A/VDM")];

        Assert.Equal("VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "VDM"));
        Assert.Equal("A / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "A/VDM"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_IsCaseInsensitive()
    {
        SessionTabGroupLabelInput[] groups = [Folder("A/vdm"), Folder("B/VDM")];

        Assert.Equal("A / vdm", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "A/vdm"));
        Assert.Equal("B / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "B/VDM"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_ComparesTheWholeDisplayedText_NotTheLastSegment()
    {
        // "A / VDM" and "B / VDM" differ: the first round settles it, no third level is added.
        SessionTabGroupLabelInput[] groups = [Folder("Z/A/VDM"), Folder("Y/B/VDM")];

        Assert.Equal("A / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "Z/A/VDM"));
        Assert.Equal("B / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "Y/B/VDM"));
    }

    [Theory]
    [InlineData(SessionTabGroupNaming.FolderName)]
    [InlineData(SessionTabGroupNaming.ParentsWhenAmbiguous)]
    [InlineData(SessionTabGroupNaming.FullPath)]
    public void CustomName_AlwaysWins_AndHasNoPrefix(SessionTabGroupNaming naming)
    {
        SessionTabGroupLabelInput[] groups = [Folder("Acme/Prod/VDM", custom: "Acme VDM"), Folder("B/VDM")];

        SessionTabGroupLabel label = SessionTabGroupLabels.Compute(groups, naming)["Acme/Prod/VDM"];

        Assert.Equal(string.Empty, label.Prefix);
        Assert.Equal("Acme VDM", label.Label);
    }

    [Fact]
    public void ParentsWhenAmbiguous_AnAutomaticFolderThatReadsLikeACustomName_TakesAParent()
    {
        SessionTabGroupLabelInput[] groups = [Folder("A/Prod", custom: "VDM"), Folder("B/VDM")];

        Assert.Equal("VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "A/Prod"));
        Assert.Equal("B / VDM", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "B/VDM"));
    }

    [Fact]
    public void ParentsWhenAmbiguous_TwoEqualCustomNames_StayTwoGroupsAndTheRoundsStop()
    {
        SessionTabGroupLabelInput[] groups = [Folder("A/X", custom: "Same"), Folder("B/Y", custom: "Same")];

        Dictionary<string, SessionTabGroupLabel> labels =
            SessionTabGroupLabels.Compute(groups, SessionTabGroupNaming.ParentsWhenAmbiguous);

        Assert.Equal(2, labels.Count);
        Assert.Equal("Same", labels["A/X"].Label);
        Assert.Equal("Same", labels["B/Y"].Label);
    }

    [Fact]
    public void ParentsWhenAmbiguous_ToolsLabelCountsAsTaken()
    {
        SessionTabGroupLabelInput[] groups = [Tools(), Folder("A/Tools")];

        Assert.Equal("Tools", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "/tools"));
        Assert.Equal("A / Tools", Shown(groups, SessionTabGroupNaming.ParentsWhenAmbiguous, "A/Tools"));
    }

    [Theory]
    [InlineData(SessionTabGroupNaming.FolderName)]
    [InlineData(SessionTabGroupNaming.ParentsWhenAmbiguous)]
    [InlineData(SessionTabGroupNaming.FullPath)]
    public void ToolsAndAFolderTheTreeDoesNotHold_KeepTheirLabelInEveryMode(SessionTabGroupNaming naming)
    {
        SessionTabGroupLabelInput[] groups = [Tools(), new SessionTabGroupLabelInput("Gone/Away", "Away", null)];

        Dictionary<string, SessionTabGroupLabel> labels = SessionTabGroupLabels.Compute(groups, naming);

        Assert.Equal(new SessionTabGroupLabel(string.Empty, "Tools"), labels["/tools"]);
        Assert.Equal(new SessionTabGroupLabel(string.Empty, "Away"), labels["Gone/Away"]);
    }

    [Fact]
    public void Keys_AreComparedIgnoringCase()
    {
        Dictionary<string, SessionTabGroupLabel> labels =
            SessionTabGroupLabels.Compute([Folder("Acme/VDM")], SessionTabGroupNaming.FullPath);

        Assert.Equal("Acme", labels["ACME/vdm"].Prefix);
    }

    [Fact]
    public void Compute_NoGroups_GivesAnEmptyResult()
    {
        Assert.Empty(SessionTabGroupLabels.Compute([], SessionTabGroupNaming.ParentsWhenAmbiguous));
    }
}
