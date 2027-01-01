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
using System.Reflection;
using System.Windows.Data;
using System.Xml.Linq;
using Heimdall.App.Converters;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

/// <summary>
/// A loose palette match must not hide the quick-connect offer: matches found in a name come
/// first, then the connect rows, then everything found only in a secondary field.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private const string BareHost = "nas";
    private const string SshOfferId = "adhoc-ssh-nas";
    private const string RdpOfferId = "adhoc-rdp-nas";
    private const int PaletteMatchLimit = 20;
    private const int ConnectOfferCount = 2;

    [Theory]
    [InlineData("Reports the network adapter status")]
    [InlineData("Mounts the nas share")]
    public void Palette_MatchInASecondaryField_ComesAfterTheConnectOffers(string description)
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        SetSnippets(palette, Snippet("Disk usage", description));

        palette.SearchText = BareHost;

        Assert.Equal(
            [SshOfferId, RdpOfferId],
            palette.Results.Take(ConnectOfferCount).Select(row => row.Id));
        Assert.Contains(palette.Results.Skip(ConnectOfferCount), row => row.DisplayName == "Disk usage");
    }

    [Fact]
    public void Palette_MatchInAName_ComesBeforeTheConnectOffers()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        ActionModel tagged = Snippet("Share list", string.Empty);
        tagged.Tags = ["nas"];
        SetSnippets(palette, Snippet("Disk usage", "Mounts the nas share"), tagged, Snippet("Check the nas", string.Empty));

        palette.SearchText = BareHost;

        Assert.Equal(
            ["Check the nas", "Share list"],
            palette.Results.Take(2).Select(row => row.DisplayName).Order(StringComparer.Ordinal));
        Assert.Equal([SshOfferId, RdpOfferId], palette.Results.Skip(2).Take(ConnectOfferCount).Select(row => row.Id));
        Assert.Contains(palette.Results.Skip(2 + ConnectOfferCount), row => row.DisplayName == "Disk usage");
    }

    [Theory]
    [InlineData("Mounts the nas share")]
    [InlineData("nas runbook")]
    public void Palette_MoreMatchesThanTheLimit_StillOffersToConnect(string description)
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        bool strong = description.StartsWith(BareHost, StringComparison.Ordinal);
        SetSnippets(
            palette,
            [.. Enumerable.Range(0, PaletteMatchLimit + 5).Select(
                index => Snippet(strong ? $"nas {index}" : $"Disk {index}", description))]);

        palette.SearchText = BareHost;

        Assert.Equal(PaletteMatchLimit + ConnectOfferCount, palette.Results.Count);
        Assert.Contains(palette.Results, row => row.Id == SshOfferId);
        Assert.Contains(palette.Results, row => row.Id == RdpOfferId);
    }

    [Fact]
    public void Palette_UserAtHostWithALooseMatch_OffersTheConnectionFirst()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        SetSnippets(palette, Snippet("Disk usage", "Run it as root@nas"));

        palette.SearchText = "root@nas";

        Assert.Equal(2, palette.Results.Count);
        Assert.True(palette.Results[0].IsTypedDestination);
        Assert.Equal("Disk usage", palette.Results[1].DisplayName);
    }

    // In split mode a typed row opens a new tab instead of splitting, so it stays the last resort.
    [Fact]
    public void Palette_InSplitMode_OffersNoConnectionWhileSomethingElseMatches()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        palette.OpenSplit(AddExistingSession(harness), SplitOrientation.Vertical);
        SetSnippets(palette, Snippet("Disk usage", "Mounts the nas share"));

        palette.SearchText = BareHost;

        Assert.DoesNotContain(palette.Results, row => row.IsTypedDestination);
    }

    // The list is drawn grouped, and a group gathers its rows wherever they sit in the results.
    [Fact]
    public void Palette_AsDrawnInGroups_KeepsLooseMatchesAfterTheConnectOffers()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        SetSnippets(palette, Snippet("Disk usage", "Mounts the nas share"), Snippet("Check the nas", string.Empty));

        palette.SearchText = BareHost;

        List<ServerItemViewModel> drawn = AsDrawn(palette);
        Assert.Equal("Check the nas", drawn[0].DisplayName);
        Assert.Equal([SshOfferId, RdpOfferId], drawn.Skip(1).Take(ConnectOfferCount).Select(row => row.Id));
        Assert.Equal("Disk usage", drawn[1 + ConnectOfferCount].DisplayName);
    }

    // The library is read on a pool thread, so it can land after the user has moved in the list.
    [Fact]
    public async Task Palette_WhenTheLibraryLands_KeepsTheSelectedRow()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        TaskCompletionSource<IEnumerable<ActionModel>> read = HoldTheLibraryRead(palette);
        palette.IsOpen = true;
        Task refresh = RefreshSnippetCache(palette);

        palette.SearchText = BareHost;
        palette.SelectedItem = palette.Results.Single(row => row.Id == RdpOfferId);
        read.SetResult([Snippet("Check the nas", string.Empty)]);
        await refresh;

        Assert.Equal("Check the nas", palette.Results[0].DisplayName);
        Assert.Equal(RdpOfferId, palette.SelectedItem?.Id);
        Assert.Contains(palette.SelectedItem!, palette.Results);
    }

    // The user@host row is built anew at each ranking, under a new identifier.
    [Fact]
    public async Task Palette_WhenTheLibraryLands_KeepsTheSelectedUserAtHostRow()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        TaskCompletionSource<IEnumerable<ActionModel>> read = HoldTheLibraryRead(palette);
        palette.IsOpen = true;
        Task refresh = RefreshSnippetCache(palette);

        palette.SearchText = "root@nas";
        read.SetResult([Snippet("Log in as root@nas", string.Empty)]);
        await refresh;

        Assert.Equal("Log in as root@nas", palette.Results[0].DisplayName);
        Assert.True(palette.SelectedItem?.IsTypedDestination);
        Assert.Contains(palette.SelectedItem!, palette.Results);
    }

    private static List<ServerItemViewModel> AsDrawn(CommandPaletteViewModel palette)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string grouping = (string)XDocument
            .Load(Path.Combine(ViewSource.RepoRoot(), "src/Heimdall.App/MainWindow.xaml"))
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "PaletteResultsView")
            .Descendants()
            .Single(element => element.Name.LocalName == "PropertyGroupDescription")
            .Attribute("PropertyName")!;
        ListCollectionView view = new(palette.Results);
        view.GroupDescriptions.Add(new PropertyGroupDescription(grouping, new PaletteGroupHeaderConverter()));
        return view.Cast<ServerItemViewModel>().ToList();
    }

    private static Task RefreshSnippetCache(CommandPaletteViewModel palette)
        => (Task)typeof(CommandPaletteViewModel)
            .GetMethod("RefreshSnippetCacheAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(palette, null)!;

    // The harness library answers at once; this one answers when the test says so.
    private static TaskCompletionSource<IEnumerable<ActionModel>> HoldTheLibraryRead(CommandPaletteViewModel palette)
    {
        TaskCompletionSource<IEnumerable<ActionModel>> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ServiceCollection services = new();
        services.AddScoped(_ =>
        {
            IActionService actions =
                DispatchProxy.Create<IActionService, CommandPaletteSnippetLoadTests.ReadingActionService>();
            ((CommandPaletteSnippetLoadTests.ReadingActionService)(object)actions).Read = () => read.Task;
            return actions;
        });
        typeof(CommandPaletteViewModel)
            .GetField("_scopeFactory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(palette, services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
        return read;
    }

    private static ActionModel Snippet(string title, string description)
        => new() { Title = title, Description = description, Category = "Disk" };

    // The cache is filled from the library when the palette opens; these tests name its content.
    private static void SetSnippets(CommandPaletteViewModel palette, params ActionModel[] actions)
        => typeof(CommandPaletteViewModel)
            .GetField("_cachedSnippets", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(palette, actions);
}
