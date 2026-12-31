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

using Heimdall.App.Theming;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// The session tree lot of 2026-09-30, seen through the list view model: search tokens and
/// diacritics, selection hidden by a view change, batched selection, health carried across a
/// reload, filtered folder counts and count-aware wording.
/// </summary>
public sealed partial class ServerListSelectionTests
{
    [Fact]
    public async Task Search_EveryWhitespaceTokenMustMatch_AcrossTheJoinedFields()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        fixture.LoadServers(
            fixture.ExpandGroups("Prod", "Lab"),
            CreateServer("web01", "web01", "Prod"),
            CreateServer("web02", "web02", "Lab"),
            CreateServer("db01", "db01", "Prod"));

        fixture.ViewModel.SearchText = "web prod";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);

        AssertVisibleServerIds(fixture.ViewModel, "web01");
    }

    [Fact]
    public async Task Search_FoldsDiacriticsOnBothSides()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        fixture.LoadServers(
            fixture.ExpandGroups("S\u00E9curit\u00E9", "Lab"),
            CreateServer("fw", "Pare-feu", "S\u00E9curit\u00E9"),
            CreateServer("lab", "Lab box", "Lab"));

        fixture.ViewModel.SearchText = "securite";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);
        AssertVisibleServerIds(fixture.ViewModel, "fw");

        fixture.ViewModel.SearchText = "S\u00C9CURIT\u00C9";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);
        AssertVisibleServerIds(fixture.ViewModel, "fw");
    }

    [Fact]
    public async Task SearchHidingTheSelection_ClearingTheSearchRestoresIt()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        fixture.LoadServers(
            fixture.ExpandGroups("ops"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("beta"));

        fixture.ViewModel.SearchText = "Alpha";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);
        Assert.Null(fixture.ViewModel.SelectedServer);
        List<ServerItemViewModel> scrolledTo = [];
        fixture.ViewModel.HiddenSelectionRestored += scrolledTo.Add;

        fixture.ViewModel.SearchText = "";

        Assert.Equal("beta", fixture.ViewModel.SelectedServer?.Id);
        AssertSelection(fixture.ViewModel, "beta");
        Assert.Equal("beta", Assert.Single(scrolledTo).Id);
    }

    [Fact]
    public async Task CollapsingPartOfAMultiSelection_ReExpandingRestoresAllOfIt()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            fixture.ExpandGroups("ops", "lab"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "lab"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("alpha"));
        fixture.ViewModel.ToggleSelection(fixture.ServerById("beta"));

        fixture.CollapseGroup("lab");
        AssertSelection(fixture.ViewModel, "alpha");

        fixture.FolderByPath("lab").IsExpanded = true;

        AssertSelection(fixture.ViewModel, "alpha", "beta");
        Assert.Equal("beta", fixture.ViewModel.SelectedServer?.Id);
    }

    [Fact]
    public async Task SearchHidingTheSelection_ASelectionMadeMeanwhileWins()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        fixture.LoadServers(
            fixture.ExpandGroups("ops"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("beta"));
        fixture.ViewModel.SearchText = "Alpha";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);

        fixture.ViewModel.SelectSingle(fixture.ServerById("alpha"));
        fixture.ViewModel.SearchText = "";

        AssertSelection(fixture.ViewModel, "alpha");
    }

    [Fact]
    public async Task SearchHidingTheSelection_IsNotPersistedAsADeselection()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        AppSettings settings = fixture.ExpandGroups("ops");
        settings.LastSelectedServerId = "beta";
        await fixture.LoadServersAsync(
            settings,
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops"));
        Assert.Equal("beta", fixture.ViewModel.SelectedServer?.Id);

        fixture.ViewModel.SearchText = "Alpha";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);
        Assert.Null(fixture.ViewModel.SelectedServer);
        await fixture.ViewModel.FlushExpandStateForCloseAsync();

        AppSettings saved = await fixture.ConfigManager.LoadSettingsAsync();
        Assert.Equal("beta", saved.LastSelectedServerId);
    }

    [Fact]
    public async Task CollapsingTheFolderOfTheSelection_ReExpandingRestoresIt()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            fixture.ExpandGroups("ops", "lab"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "lab"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("beta"));

        fixture.CollapseGroup("lab");
        Assert.Null(fixture.ViewModel.SelectedServer);

        fixture.FolderByPath("lab").IsExpanded = true;

        Assert.Equal("beta", fixture.ViewModel.SelectedServer?.Id);
        AssertSelection(fixture.ViewModel, "beta");
    }

    [Fact]
    public async Task SelectAllVisible_NotifiesTheCountOnce()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        ServerProfileDto[] servers = Enumerable
            .Range(0, 40)
            .Select(index => CreateServer($"s{index:D2}", $"Server {index:D2}", "ops"))
            .ToArray();
        fixture.LoadServers(fixture.ExpandGroups("ops"), servers);
        fixture.ViewModel.SelectSingle(fixture.ServerById("s00"));
        int countNotifications = 0;
        int collectionNotifications = 0;
        fixture.ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ServerListViewModel.SelectionCountText))
            {
                countNotifications++;
            }
        };
        fixture.ViewModel.SelectedItems.CollectionChanged += (_, _) => collectionNotifications++;

        fixture.ViewModel.SelectAllVisible();

        Assert.Equal(40, fixture.ViewModel.SelectionCount);
        Assert.Equal(1, countNotifications);
        Assert.Equal(1, collectionNotifications);
    }

    [Fact]
    public async Task Reload_CarriesTheHealthVerdictOverByServerId()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        ServerProfileDto alpha = CreateServer("alpha", "Alpha", "ops");
        fixture.LoadServers(fixture.ExpandGroups("ops"), alpha);
        var verdict = new Heimdall.Core.SessionHealth.HealthState(
            Heimdall.Core.SessionHealth.HealthStatus.Up, DateTime.UtcNow, 12, null);
        Assert.True(fixture.ViewModel.ApplyServerHealthChange(
            new Heimdall.App.Services.HealthStateChange("alpha", verdict, 1)));

        fixture.LoadServers(fixture.ExpandGroups("ops"), alpha);

        Assert.Same(verdict, fixture.ServerById("alpha").HealthState);
    }

    [Fact]
    public async Task FilterResultCount_SaysSessionInTheSingularForOne()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        fixture.LoadServers(fixture.ExpandGroups("ops"), CreateServer("alpha", "Alpha", "ops"));

        fixture.ViewModel.SearchText = "Alpha";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);

        Assert.Equal("1 / 1 session", fixture.ViewModel.FilterResultCountText);
    }

    [Fact]
    public async Task MovedStatus_IsWordedFromTheMovedCount_NotFromTheDraggedCount()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            fixture.ExpandGroups("ops"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops"));
        List<ServerItemViewModel> dragged = [fixture.ServerById("alpha"), fixture.ServerById("beta")];
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();

        string oneMoved = MainWindow.FormatMovedToGroupStatus(localizer, dragged, 1, "lab");
        string twoMoved = MainWindow.FormatMovedToGroupStatus(localizer, dragged, 2, "lab");

        Assert.Equal("Moved 1 session to lab", oneMoved);
        Assert.Equal("Moved 2 sessions to lab", twoMoved);
    }

    [Theory]
    [InlineData(DropInsertion.None, 1, "TreeUxDropFolderOne")]
    [InlineData(DropInsertion.None, 3, "TreeUxDropFolder")]
    [InlineData(DropInsertion.Before, 1, "TreeUxDropBeforeOne")]
    [InlineData(DropInsertion.Before, 2, "TreeUxDropBefore")]
    [InlineData(DropInsertion.After, 1, "TreeUxDropAfterOne")]
    [InlineData(DropInsertion.After, 2, "TreeUxDropAfter")]
    public async Task DropFeedbackKey_FollowsTheDraggedCount(DropInsertion insertion, int count, string expected)
    {
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();

        Assert.Equal(expected, MainWindow.ResolveServerDropFeedbackKey(localizer, insertion, count));
    }

    [Theory]
    [InlineData("fr", DropInsertion.None, "TreeUxDropFolderOne")]
    [InlineData("fr", DropInsertion.Before, "TreeUxDropBeforeOne")]
    [InlineData("fr", DropInsertion.After, "TreeUxDropAfterOne")]
    [InlineData("en", DropInsertion.None, "TreeUxDropFolder")]
    [InlineData("en", DropInsertion.Before, "TreeUxDropBefore")]
    [InlineData("en", DropInsertion.After, "TreeUxDropAfter")]
    public async Task DropFeedbackKey_ForZero_TakesTheLanguagesPluralRule(
        string locale,
        DropInsertion insertion,
        string expected)
    {
        LocalizationManager localizer = await LoadLocalizerAsync(locale);

        Assert.Equal(expected, MainWindow.ResolveServerDropFeedbackKey(localizer, insertion, 0));
    }

    [Theory]
    [InlineData("fr", "0 session d\u00E9plac\u00E9e vers lab")]
    [InlineData("en", "Moved 0 sessions to lab")]
    public async Task MovedStatus_ForZero_TakesTheLanguagesPluralRule(string locale, string expected)
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            fixture.ExpandGroups("ops"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops"));
        List<ServerItemViewModel> dragged = [fixture.ServerById("alpha"), fixture.ServerById("beta")];
        LocalizationManager localizer = await LoadLocalizerAsync(locale);

        Assert.Equal(expected, MainWindow.FormatMovedToGroupStatus(localizer, dragged, 0, "lab"));
    }

    [Theory]
    [InlineData("fr", "0 / 0 session")]
    [InlineData("en", "0 / 0 sessions")]
    public async Task FilterResultCount_ForAnEmptyInventory_TakesTheLanguagesPluralRule(string locale, string expected)
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(
            timeProvider: timeProvider,
            locale: locale);
        fixture.LoadServers(fixture.ExpandGroups("ops"));

        fixture.ViewModel.SearchText = "Alpha";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);

        Assert.Equal(expected, fixture.ViewModel.FilterResultCountText);
    }

    [Fact]
    public async Task FolderCountBadge_ShowsVisibleOverTotalUnderAFilterOnly()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        fixture.LoadServers(
            fixture.ExpandGroups("ops", "ops/web"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops/web"),
            CreateServer("gamma", "Gamma", "ops/web"));
        Assert.Equal("3", fixture.FolderByPath("ops").CountBadgeText);

        fixture.ViewModel.SearchText = "Beta";
        timeProvider.Advance(ServerListViewModel.SearchFilterDebounceDelay);

        Assert.Equal("1/3", fixture.FolderByPath("ops").CountBadgeText);
        Assert.Equal("1/2", fixture.FolderByPath("ops/web").CountBadgeText);

        fixture.ViewModel.SearchText = "";

        Assert.Equal("3", fixture.FolderByPath("ops").CountBadgeText);
    }

    [Fact]
    public async Task BulkConnectText_CountsWhatConnectWouldOpen_LikeTheMenu()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(
            fixture.ExpandGroups("ops"),
            CreateServer("alpha", "Alpha", "ops"),
            CreateServer("beta", "Beta", "ops"),
            CreateServer("gamma", "Gamma", "ops"));
        List<string?> changed = [];
        fixture.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        fixture.ViewModel.SelectSingle(fixture.ServerById("alpha"));
        fixture.ViewModel.ToggleSelection(fixture.ServerById("beta"));

        int expected = fixture.ViewModel.GetBulkConnectTargetCount(fixture.ViewModel.SelectedItems);
        Assert.Equal($"Connect selected ({expected})", fixture.ViewModel.BulkConnectText);
        Assert.Contains(nameof(ServerListViewModel.BulkConnectText), changed);
    }

    [Theory]
    [InlineData("LaunchingSsh", "Connecting...")]
    [InlineData("EstablishingTunnel", "Connecting...")]
    [InlineData("Initializing", "Connecting...")]
    [InlineData("Disconnected", "Disconnected")]
    [InlineData("Disconnecting", "Disconnecting...")]
    [InlineData("Error", "Error")]
    [InlineData("Connected", "Connected")]
    public async Task ConnectionState_IsNamedFromTheLocale_NeverByTheEnumName(string state, string expected)
    {
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();
        ServerItemViewModel server = ServerItemViewModel.FromDto(
            CreateServer("alpha", "Alpha", "ops"),
            connectionState: state,
            localizer: localizer);

        Assert.Equal(expected, server.ConnectionStateDisplayName);
        Assert.Equal(expected, server.ConnectionStateTooltip);
        if (server.StatusShowsConnectionState)
        {
            Assert.Contains(expected, server.AccessibleName, StringComparison.Ordinal);
            if (!expected.Contains(state, StringComparison.Ordinal))
            {
                Assert.DoesNotContain(state, server.AccessibleName, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("WINRM", "WinRM")]
    [InlineData("LOCAL", "Local Shell")]
    [InlineData("TELNET", "Telnet")]
    public async Task RowNameAndTooltip_NameTheProtocolAsTheFilterMenuDoes(string type, string expected)
    {
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();
        ServerProfileDto dto = CreateServer("alpha", "Alpha", "ops");
        dto.ConnectionType = type;
        ServerItemViewModel server = ServerItemViewModel.FromDto(dto, localizer: localizer);

        Assert.Equal($"Alpha, protocol {expected}, state {server.ConnectionStateDisplayName}", server.AccessibleName);
        Assert.Contains($"Protocol: {expected}", server.RowTooltipText ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task RowName_OfATool_SaysToolRatherThanTheRawType()
    {
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();
        ServerProfileDto dto = CreateServer("ping", "Ping box", "ops");
        dto.ConnectionType = Heimdall.Core.Configuration.ConnectionTypeCatalog.ToolPrefix + "PING";
        ServerItemViewModel server = ServerItemViewModel.FromDto(dto, localizer: localizer);

        Assert.DoesNotContain("TOOL", server.AccessibleName, StringComparison.Ordinal);
        Assert.StartsWith("Ping box, protocol Tool,", server.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RowTooltip_OpensWithTheFullDisplayName_WhichTheRowMayTrim()
    {
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();
        const string LongName = "a-very-long-session-name-that-the-sidebar-cannot-show-in-full.example.internal";
        ServerItemViewModel server = ServerItemViewModel.FromDto(
            CreateServer("alpha", LongName, "ops"),
            localizer: localizer);
        List<string?> changed = [];
        server.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(LongName, (server.RowTooltipText ?? "").Split(Environment.NewLine)[0]);

        server.DisplayName = "Renamed";

        Assert.Equal("Renamed", (server.RowTooltipText ?? "").Split(Environment.NewLine)[0]);
        Assert.Contains(nameof(ServerItemViewModel.RowTooltipText), changed);
    }

    [Fact]
    public async Task UndoBar_NamesTheChange_AndWithdrawsAfterItsLifetime()
    {
        var timeProvider = new FakeTimeProvider();
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync(timeProvider: timeProvider);
        await fixture.LoadServersAsync(fixture.ExpandGroups("ops"),
            CreateServer("a", "A", "ops"), CreateServer("b", "B", "ops"));

        Assert.True(await fixture.ViewModel.ReorderServersAsync(
            [fixture.ServerById("a")], fixture.ServerById("b"), true));

        Assert.True(fixture.ViewModel.CanUndoTreeOrganization);
        Assert.Equal("Sessions reordered.", fixture.ViewModel.UndoTreeOrganizationText);

        timeProvider.Advance(ServerListViewModel.OrganizationUndoLifetime - TimeSpan.FromSeconds(1));
        Assert.True(fixture.ViewModel.CanUndoTreeOrganization);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.False(fixture.ViewModel.CanUndoTreeOrganization);
    }

    /// <summary>
    /// The undo bar is reworded when the interface language changes while it is offered.
    /// </summary>
    /// <remarks>
    /// Its sentence is read from the localizer and was announced only when a change was recorded,
    /// so a language switch inside the 30 seconds left it in the old language. The list's language
    /// refresh is what the window calls on a switch.
    /// </remarks>
    [Fact]
    public async Task UndoBar_IsRewordedByTheLanguageRefresh()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(fixture.ExpandGroups("ops"),
            CreateServer("a", "A", "ops"), CreateServer("b", "B", "ops"));
        Assert.True(await fixture.ViewModel.ReorderServersAsync(
            [fixture.ServerById("a")], fixture.ServerById("b"), true));
        List<string?> changed = [];
        fixture.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        fixture.ViewModel.RefreshLocalizedState();

        Assert.Contains(nameof(ServerListViewModel.UndoTreeOrganizationText), changed);
    }

    [Fact]
    public async Task ClearOrganizationUndo_WithdrawsTheOffer()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(fixture.ExpandGroups("ops"),
            CreateServer("a", "A", "ops"), CreateServer("b", "B", "ops"));
        Assert.True(await fixture.ViewModel.ReorderServersAsync(
            [fixture.ServerById("a")], fixture.ServerById("b"), true));

        fixture.ViewModel.ClearOrganizationUndo();

        Assert.False(fixture.ViewModel.CanUndoTreeOrganization);
        Assert.False(fixture.ViewModel.UndoTreeOrganizationCommand.CanExecute(null));
    }

    [Fact]
    public async Task SetFavorite_PersistsTheFlag_AndTheRowSaysSo()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(fixture.ExpandGroups("ops"),
            CreateServer("a", "A", "ops"), CreateServer("b", "B", "ops"));
        ServerItemViewModel a = fixture.ServerById("a");

        await fixture.ViewModel.SetFavoriteCommand.ExecuteAsync(new FavoriteChangeRequest([a], true));

        Assert.True(a.IsFavorite);
        Assert.Contains("favorite", a.AccessibleName, StringComparison.Ordinal);
        List<ServerProfileDto> saved = await fixture.ConfigManager.LoadServersAsync();
        Assert.True(saved.Single(row => row.Id == "a").IsFavorite);
        Assert.False(saved.Single(row => row.Id == "b").IsFavorite);

        await fixture.ViewModel.SetFavoriteCommand.ExecuteAsync(new FavoriteChangeRequest([a], false));

        Assert.False(a.IsFavorite);
        Assert.DoesNotContain("favorite", a.AccessibleName, StringComparison.Ordinal);
        Assert.False((await fixture.ConfigManager.LoadServersAsync()).Single(row => row.Id == "a").IsFavorite);
    }

    [Fact]
    public async Task SetFavorite_UnderTheFavoritesFilter_TakesTheRowOutOfTheList()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        ServerProfileDto a = CreateServer("a", "A", "ops");
        a.IsFavorite = true;
        await fixture.LoadServersAsync(fixture.ExpandGroups("ops"), a, CreateServer("b", "B", "ops"));
        fixture.ViewModel.FavoriteFilterEnabled = true;
        AssertVisibleServerIds(fixture.ViewModel, "a");

        await fixture.ViewModel.SetFavoriteCommand.ExecuteAsync(
            new FavoriteChangeRequest([fixture.ServerById("a")], false));

        AssertVisibleServerIds(fixture.ViewModel);
    }

    [Fact]
    public async Task NoFolderDropZone_ShowsOnlyWhileADragIsUnderWay()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        fixture.LoadServers(fixture.ExpandGroups("ops"), CreateServer("a", "A", "ops"));
        List<string?> changed = [];
        fixture.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(fixture.ViewModel.ShowNoGroupDropZone);

        fixture.ViewModel.IsTreeDragInProgress = true;
        Assert.True(fixture.ViewModel.ShowNoGroupDropZone);
        Assert.Contains(nameof(ServerListViewModel.ShowNoGroupDropZone), changed);

        fixture.ViewModel.IsTreeDragInProgress = false;
        Assert.False(fixture.ViewModel.ShowNoGroupDropZone);
    }

    [Theory]
    [InlineData("ops", "alpha.example.com", "ops \u00B7 alpha.example.com")]
    [InlineData("", "alpha.example.com", "alpha.example.com")]
    [InlineData("ops", "", "ops")]
    public async Task SearchContext_LeavesOutAnEmptyHalf_WithoutLeadingSpaces(
        string group,
        string host,
        string expected)
    {
        LocalizationManager localizer = await LoadEnglishLocalizerAsync();
        ServerProfileDto dto = CreateServer("alpha", "Alpha", group);
        dto.RemoteServer = host;

        ServerItemViewModel server = ServerItemViewModel.FromDto(dto, localizer: localizer);

        Assert.Equal(expected, server.SearchContextText);
    }

    private static Task<LocalizationManager> LoadEnglishLocalizerAsync() => LoadLocalizerAsync("en");

    private static async Task<LocalizationManager> LoadLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
