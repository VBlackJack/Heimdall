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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// What a folder group shows on the session tab strip when two folders can share a name: the
/// labels follow the other groups present, the naming mode and the names given to folders.
/// </summary>
public sealed class ConnectionViewModelTabGroupNamingTests
{
    private const string AcmeVdm = "Acme/VDM";
    private const string GloboVdm = "Globo/VDM";
    private const string Tools = "TOOL:PING";

    private readonly Dictionary<string, string> _folderByProfile = new(StringComparer.Ordinal)
    {
        ["acme-1"] = AcmeVdm,
        ["acme-2"] = AcmeVdm,
        ["globo-1"] = GloboVdm,
        ["web-1"] = "Acme/Web",
    };

    private readonly Dictionary<string, string> _customNames = new(StringComparer.OrdinalIgnoreCase);

    private LocalizationManager _localizer = null!;

    private async Task<ConnectionViewModel> CreateAsync(
        SessionTabGroupNaming naming = SessionTabGroupNaming.FolderName,
        bool ownRow = false,
        string locale = "en")
    {
        _localizer = new LocalizationManager();
        await _localizer.LoadAsync(Path.Combine(ViewSource.RepoRoot(), "locales"), locale);
        ConnectionViewModel sut = new(
            _localizer,
            new ConnectionViewModelCloseTests.TrackingDialogService(true),
            new ConnectionViewModelCloseTests.TrackingSplitService(),
            new PaneCloseArbiter(),
            new SessionWindowService(static (_, _) => { }))
        {
            SessionTabGroupNaming = naming,
            GroupTabsByFolder = true,
            TabGroupsOnOwnRow = ownRow,
        };
        sut.TabGroupResolver = profileId => _folderByProfile.TryGetValue(profileId, out string? folder)
            ? new SessionTabGroupInfo(folder, folder.Split('/')[^1], string.Empty)
            : null;
        sut.TabGroupNameResolver = key => _folderByProfile.ContainsValue(key)
            ? new SessionTabGroupNameInfo(
                _customNames.GetValueOrDefault(key),
                key.Split('/'),
                key)
            : null;
        return sut;
    }

    private static SessionTabViewModel Open(ConnectionViewModel sut, string profileId)
        => sut.AddSession(profileId, profileId, "SSH");

    [Fact]
    public async Task DefaultMode_ShowsTheFolderName_AsItAlwaysDid()
    {
        ConnectionViewModel sut = await CreateAsync();

        SessionTabViewModel acme = Open(sut, "acme-1");
        SessionTabViewModel globo = Open(sut, "globo-1");

        Assert.Equal("VDM", acme.TabGroupLabel);
        Assert.Equal("VDM", globo.TabGroupLabel);
        Assert.Equal(string.Empty, acme.TabGroupPrefix);
        Assert.False(acme.HasTabGroupPrefix);
        Assert.Equal(AcmeVdm, acme.TabGroupFolderText);
        Assert.Equal("Tabs of folder Acme/VDM, expanded", acme.TabGroupAccessibleName);
    }

    [Fact]
    public async Task ParentsWhenAmbiguous_OpeningTheOtherFolderLengthensBothLabels_ClosingItShortensThem()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.ParentsWhenAmbiguous);
        SessionTabViewModel acme = Open(sut, "acme-1");
        Assert.Equal("VDM", acme.TabGroupDisplayText);

        SessionTabViewModel globo = Open(sut, "globo-1");

        Assert.Equal("Acme", acme.TabGroupPrefix);
        Assert.Equal("VDM", acme.TabGroupLabel);
        Assert.Equal("Acme / VDM", acme.TabGroupDisplayText);
        Assert.Equal("Globo / VDM", globo.TabGroupDisplayText);

        sut.ActiveSessions.Remove(globo);

        Assert.Equal("VDM", acme.TabGroupDisplayText);
        Assert.False(acme.HasTabGroupPrefix);
    }

    [Fact]
    public async Task ParentsWhenAmbiguous_EveryTabOfAGroupCarriesTheSameLabel()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.ParentsWhenAmbiguous);
        SessionTabViewModel acme1 = Open(sut, "acme-1");
        Open(sut, "globo-1");
        SessionTabViewModel acme2 = Open(sut, "acme-2");

        Assert.Equal("Acme / VDM", acme1.TabGroupDisplayText);
        Assert.Equal("Acme / VDM", acme2.TabGroupDisplayText);
    }

    [Fact]
    public async Task ChangingTheMode_RelabelsTheOpenTabs()
    {
        ConnectionViewModel sut = await CreateAsync();
        SessionTabViewModel acme = Open(sut, "acme-1");
        Open(sut, "globo-1");

        sut.SessionTabGroupNaming = SessionTabGroupNaming.FullPath;
        Assert.Equal("Acme / VDM", acme.TabGroupDisplayText);

        sut.SessionTabGroupNaming = SessionTabGroupNaming.ParentsWhenAmbiguous;
        Assert.Equal("Acme / VDM", acme.TabGroupDisplayText);

        sut.SessionTabGroupNaming = SessionTabGroupNaming.FolderName;
        Assert.Equal("VDM", acme.TabGroupDisplayText);
    }

    [Fact]
    public async Task ASameKeyReassignment_KeepsTheName()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.FullPath);
        SessionTabViewModel late = sut.AddSession("session-scoped-id", "late", "SSH");
        Open(sut, "globo-1");

        late.OriginalServerId = "acme-1";
        Assert.Equal("Acme / VDM", late.TabGroupDisplayText);

        // The profile lookup id is announced again with the folder unchanged.
        late.OriginalServerId = "acme-1";
        late.ServerId = "session-scoped-id-2";

        Assert.Equal(AcmeVdm, late.TabGroupKey);
        Assert.Equal("Acme / VDM", late.TabGroupDisplayText);
    }

    [Fact]
    public async Task ACustomName_WinsAndHasNoPrefix_AndTheAnnouncedNameReadsNameThenPath()
    {
        _customNames[AcmeVdm] = "Acme desktops";
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.FullPath);
        SessionTabViewModel acme = Open(sut, "acme-1");
        SessionTabViewModel globo = Open(sut, "globo-1");

        Assert.Equal("Acme desktops", acme.TabGroupLabel);
        Assert.Equal(string.Empty, acme.TabGroupPrefix);
        Assert.Equal("Acme desktops (Acme/VDM)", acme.TabGroupFolderText);
        Assert.Equal("Tabs of folder Acme desktops (Acme/VDM), expanded", acme.TabGroupAccessibleName);
        Assert.Equal("Globo / VDM", globo.TabGroupDisplayText);
        Assert.Equal("Tabs of folder Globo/VDM, expanded", globo.TabGroupAccessibleName);
    }

    [Fact]
    public async Task TwoFoldersWithTheSameCustomName_StayTwoGroups()
    {
        _customNames[AcmeVdm] = "Desktops";
        _customNames[GloboVdm] = "Desktops";
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.ParentsWhenAmbiguous, ownRow: true);

        Open(sut, "acme-1");
        Open(sut, "globo-1");

        Assert.Equal(2, sut.TabGroupHeaders.Count);
        Assert.All(sut.TabGroupHeaders, header => Assert.Equal("Desktops", header.Label));
    }

    [Fact]
    public async Task ToolsGroup_KeepsItsLabel_WhateverTheMode()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.FullPath);
        SessionTabViewModel tool = sut.AddSession(Tools, Tools, Tools);

        Assert.Equal(ConnectionViewModel.ToolsTabGroupKey, tool.TabGroupKey);
        Assert.Equal("Tools", tool.TabGroupLabel);
        Assert.Equal(string.Empty, tool.TabGroupPrefix);
        Assert.StartsWith("Tool tabs, expanded", tool.TabGroupAccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TabWithoutAGroup_HasAnEmptyPrefix()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.FullPath);

        SessionTabViewModel loose = Open(sut, "no-folder");

        Assert.False(loose.HasTabGroup);
        Assert.Equal(string.Empty, loose.TabGroupPrefix);
        Assert.Equal(string.Empty, loose.TabGroupDisplayText);
    }

    [Fact]
    public async Task OwnRow_TheHeaderCarriesThePrefixAndTheLabel()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.ParentsWhenAmbiguous, ownRow: true);
        Open(sut, "acme-1");
        Open(sut, "globo-1");
        Open(sut, "web-1");

        SessionTabGroupHeaderViewModel acme = sut.TabGroupHeaders.Single(header => header.Key == AcmeVdm);
        SessionTabGroupHeaderViewModel web = sut.TabGroupHeaders.Single(header => header.Key == "Acme/Web");

        Assert.Equal("Acme", acme.Prefix);
        Assert.Equal("VDM", acme.Label);
        Assert.True(acme.HasPrefix);
        Assert.Equal(string.Empty, web.Prefix);
        Assert.Equal("Web", web.Label);
        Assert.False(web.HasPrefix);
    }

    [Fact]
    public async Task OwnRow_AnAttentionChange_KeepsTheNameShownOnTheHeader()
    {
        _customNames[AcmeVdm] = "Acme desktops";
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.FolderName, ownRow: true);
        SessionTabViewModel acme = Open(sut, "acme-1");
        Open(sut, "globo-1");
        SessionTabGroupHeaderViewModel header = sut.TabGroupHeaders.Single(h => h.Key == AcmeVdm);
        Assert.Equal("Folder Acme desktops (Acme/VDM), 1 tab, hidden; select to show it", header.AccessibleName);

        acme.Status = "Failed";

        Assert.Equal(
            "Folder Acme desktops (Acme/VDM), 1 tab, hidden; it failed, select to show it",
            header.AccessibleName);
    }

    [Fact]
    public async Task OwnRow_AFolderWithoutACustomName_ReadsItsPathAsBefore()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.ParentsWhenAmbiguous, ownRow: true);
        Open(sut, "acme-1");
        Open(sut, "globo-1");

        Assert.Equal(
            "Folder Acme/VDM, 1 tab, hidden; select to show it",
            sut.TabGroupHeaders.Single(h => h.Key == AcmeVdm).AccessibleName);
    }

    [Fact]
    public async Task ASharedFolderInfo_IsAnnouncedWithItsSourceAndTheMark()
    {
        ConnectionViewModel sut = await CreateAsync();
        const string sharedKey = ServerListViewModel.SharedFolderKeyPrefix + "src/Prod";
        sut.TabGroupResolver = profileId => profileId == "shared-1"
            ? new SessionTabGroupInfo(sharedKey, "Prod", string.Empty)
            : null;
        sut.TabGroupNameResolver = key => key == sharedKey
            ? new SessionTabGroupNameInfo(null, ["Team", "Prod"], "Team/Prod (shared)")
            : null;

        SessionTabViewModel shared = Open(sut, "shared-1");

        Assert.StartsWith("Tabs of folder Team/Prod (shared), expanded", shared.TabGroupAccessibleName, StringComparison.Ordinal);
        Assert.DoesNotContain(ServerListViewModel.SharedFolderKeyPrefix, shared.TabGroupAccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangingTheLanguage_RewordsTheAnnouncedNameWithoutLosingTheCustomName()
    {
        _customNames[AcmeVdm] = "Acme desktops";
        ConnectionViewModel sut = await CreateAsync();
        SessionTabViewModel acme = Open(sut, "acme-1");
        Open(sut, "globo-1");

        await _localizer.LoadAsync(Path.Combine(ViewSource.RepoRoot(), "locales"), "fr");
        sut.RefreshLocalizedText();

        Assert.Equal("Acme desktops", acme.TabGroupLabel);
        Assert.StartsWith("Onglets du dossier Acme desktops (Acme/VDM)", acme.TabGroupAccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplacingTheNameResolver_RelabelsTheTabs()
    {
        ConnectionViewModel sut = await CreateAsync();
        SessionTabViewModel acme = Open(sut, "acme-1");
        Assert.Equal("VDM", acme.TabGroupLabel);

        _customNames[AcmeVdm] = "Renamed";
        sut.TabGroupNameResolver = sut.TabGroupNameResolver;

        Assert.Equal("Renamed", acme.TabGroupLabel);
    }

    [Fact]
    public async Task AFolderTheNameResolverDoesNotKnow_KeepsTheLabelTheGroupResolverGave()
    {
        ConnectionViewModel sut = await CreateAsync(SessionTabGroupNaming.FullPath);
        sut.TabGroupNameResolver = static _ => null;

        SessionTabViewModel acme = Open(sut, "acme-1");

        Assert.Equal("VDM", acme.TabGroupLabel);
        Assert.Equal(string.Empty, acme.TabGroupPrefix);
        Assert.Equal(AcmeVdm, acme.TabGroupFolderText);
    }
}
