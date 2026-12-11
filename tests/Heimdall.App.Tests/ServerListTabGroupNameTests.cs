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
/// The name a folder carries on the session tab strip: read from the settings by the tree node's
/// own path, written without leaving an empty entry behind, never inherited by a sub-folder.
/// </summary>
public sealed partial class ServerListSelectionTests
{
    [Fact]
    public async Task ResolveTabGroupName_NestedFolder_ReturnsTheNodeNamesAndThePath()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(fixture.ExpandGroups("Acme"), CreateServer("a", "A", "Acme/Prod/VDM"));

        SessionTabGroupNameInfo info = fixture.ViewModel.ResolveTabGroupName("Acme/Prod/VDM")!;

        Assert.Equal(["Acme", "Prod", "VDM"], info.Segments);
        Assert.Equal("Acme/Prod/VDM", info.DisplayPath);
        Assert.Null(info.CustomName);
    }

    [Fact]
    public async Task ResolveTabGroupName_FindsTheFolderIgnoringCase_AndKeepsTheTreeSpelling()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        AppSettings settings = fixture.ExpandGroups();
        settings.GroupDefaults["Acme/VDM"] = new GroupDefaultsDto { TabGroupName = "Desktops" };
        fixture.LoadServers(settings, CreateServer("a", "A", "Acme/VDM"));

        SessionTabGroupNameInfo info = fixture.ViewModel.ResolveTabGroupName("ACME/vdm")!;

        Assert.Equal("Acme/VDM", info.DisplayPath);
        Assert.Equal("Desktops", info.CustomName);
    }

    [Fact]
    public async Task ResolveTabGroupName_ANameIsNotInheritedByASubFolder()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        AppSettings settings = fixture.ExpandGroups();
        settings.GroupDefaults["Acme"] = new GroupDefaultsDto { TabGroupName = "Whole customer" };
        fixture.LoadServers(settings, CreateServer("a", "A", "Acme/VDM"));

        Assert.Equal("Whole customer", fixture.ViewModel.ResolveTabGroupName("Acme")!.CustomName);
        Assert.Null(fixture.ViewModel.ResolveTabGroupName("Acme/VDM")!.CustomName);
    }

    [Fact]
    public async Task ResolveTabGroupName_AHandEditedValue_IsMadeSafeToDraw()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        AppSettings settings = fixture.ExpandGroups();
        settings.GroupDefaults["Acme"] = new GroupDefaultsDto { TabGroupName = "Line\nbreak\u202eand bidi" };
        settings.GroupDefaults["Globo"] = new GroupDefaultsDto { TabGroupName = new string('x', 500) };
        settings.GroupDefaults["Blank"] = new GroupDefaultsDto { TabGroupName = "   " };
        fixture.LoadServers(
            settings,
            CreateServer("a", "A", "Acme"),
            CreateServer("g", "G", "Globo"),
            CreateServer("b", "B", "Blank"));

        string acme = fixture.ViewModel.ResolveTabGroupName("Acme")!.CustomName!;
        string globo = fixture.ViewModel.ResolveTabGroupName("Globo")!.CustomName!;

        Assert.DoesNotContain('\n', acme);
        Assert.DoesNotContain('\u202e', acme);
        Assert.True(globo.Length <= FolderTabGroupName.MaxLength + 3);
        Assert.Null(fixture.ViewModel.ResolveTabGroupName("Blank")!.CustomName);
    }

    [Fact]
    public async Task ResolveTabGroupName_UnknownKeyOrNoFolder_ReturnsNull()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(fixture.ExpandGroups(), CreateServer("a", "A", "Acme"), CreateServer("loose", "L", ""));

        Assert.Null(fixture.ViewModel.ResolveTabGroupName("Missing"));
        Assert.Null(fixture.ViewModel.ResolveTabGroupName(ConnectionViewModel.ToolsTabGroupKey));
        Assert.Null(fixture.ViewModel.ResolveTabGroupName(""));
        Assert.Null(fixture.ViewModel.ResolveTabGroupName("Acme/Missing"));
    }

    [Fact]
    public async Task ResolveTabGroupName_APrefixOfAnotherFolderName_IsNotTakenForItsParent()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            fixture.ExpandGroups(),
            CreateServer("a", "A", "Acme/VDM"),
            CreateServer("b", "B", "Acme2/VDM"));

        Assert.Equal(["Acme2", "VDM"], fixture.ViewModel.ResolveTabGroupName("Acme2/VDM")!.Segments);
    }

    [Fact]
    public async Task SetFolderTabGroupNameAsync_StoresTheTrimmedName_AndTheTabsCanReadItAtOnce()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(fixture.ExpandGroups("ops"), CreateServer("a", "A", "ops"));
        string? seen = null;
        fixture.ViewModel.FolderLayoutChanged += () => seen ??= fixture.ViewModel.ResolveTabGroupName("ops")?.CustomName;

        FolderTabGroupNameStatus status = await fixture.ViewModel.SetFolderTabGroupNameAsync("ops", "  Operations  ");

        Assert.Equal(FolderTabGroupNameStatus.Saved, status);
        Assert.Equal("Operations", (await fixture.ConfigManager.LoadSettingsAsync()).GroupDefaults["ops"].TabGroupName);
        Assert.Equal("Operations", seen);
    }

    [Fact]
    public async Task SetFolderTabGroupNameAsync_ClearingAFolderWithoutAnEntry_CreatesNoEntry()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(fixture.ExpandGroups("ops"), CreateServer("a", "A", "ops"));

        FolderTabGroupNameStatus status = await fixture.ViewModel.SetFolderTabGroupNameAsync("ops", "  ");

        Assert.Equal(FolderTabGroupNameStatus.Saved, status);
        Assert.Empty((await fixture.ConfigManager.LoadSettingsAsync()).GroupDefaults);
    }

    [Fact]
    public async Task SetFolderTabGroupNameAsync_Clearing_RemovesTheNameAndKeepsTheOtherProperties()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        AppSettings settings = fixture.ExpandGroups("ops");
        settings.GroupDefaults["ops"] = new GroupDefaultsDto { TabGroupName = "Ops", Color = "#112233", SshUsername = "deploy" };
        await fixture.LoadServersAsync(settings, CreateServer("a", "A", "ops"));

        await fixture.ViewModel.SetFolderTabGroupNameAsync("ops", null);

        GroupDefaultsDto stored = (await fixture.ConfigManager.LoadSettingsAsync()).GroupDefaults["ops"];
        Assert.Null(stored.TabGroupName);
        Assert.Equal("#112233", stored.Color);
        Assert.Equal("deploy", stored.SshUsername);
    }

    [Fact]
    public async Task SetFolderTabGroupNameAsync_AnInvalidOrTooLongName_IsRefusedAndWritesNothing()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(fixture.ExpandGroups("ops"), CreateServer("a", "A", "ops"));

        Assert.Equal(
            FolderTabGroupNameStatus.InvalidName,
            await fixture.ViewModel.SetFolderTabGroupNameAsync("ops", "bad\u0001name"));
        Assert.Equal(
            FolderTabGroupNameStatus.NameTooLong,
            await fixture.ViewModel.SetFolderTabGroupNameAsync("ops", new string('x', FolderTabGroupName.MaxLength + 1)));
        Assert.Equal(
            FolderTabGroupNameStatus.Saved,
            await fixture.ViewModel.SetFolderTabGroupNameAsync("ops", new string('x', FolderTabGroupName.MaxLength)));
    }
}
