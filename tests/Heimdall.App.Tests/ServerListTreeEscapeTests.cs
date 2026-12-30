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

using System.Runtime.ExceptionServices;
using System.Windows.Controls;

using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// What Escape in the sessions tree does to the list: one session left selected, or the search
/// cleared and the rows back at once.
/// </summary>
public sealed partial class ServerListSelectionTests
{
    [Fact]
    public async Task Escape_ReducesAMultiSelectionToThePrimarySession()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(
            fixture.ExpandGroups("ops"),
            CreateServer("a", "A", "ops"),
            CreateServer("b", "B", "ops"),
            CreateServer("c", "C", "ops"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("a"));
        fixture.ViewModel.ToggleSelection(fixture.ServerById("b"));
        fixture.ViewModel.ToggleSelection(fixture.ServerById("c"));
        ServerItemViewModel primary = Assert.IsType<ServerItemViewModel>(fixture.ViewModel.SelectedServer);

        bool handled = MainWindow.ApplyTreeEscape(
            new TreeInteractionState(),
            fixture.ViewModel,
            MainWindow.TreeEscapeAction.ReduceSelection,
            focusedRow: null,
            refocusRow: _ => Assert.Fail("reducing the selection must not move focus"));

        Assert.True(handled);
        AssertSelection(fixture.ViewModel, primary.Id);
    }

    [Fact]
    public async Task Escape_ClearingTheSearchBringsTheRowsBackAtOnce()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(
            fixture.ExpandGroups("ops"),
            CreateServer("a", "Alpha", "ops"),
            CreateServer("b", "Bravo", "ops"),
            CreateServer("c", "Charlie", "ops"));
        fixture.ViewModel.SearchText = "Bravo";
        fixture.ViewModel.ApplyPendingSearchNow();
        Assert.Single(FolderByPath(fixture.ViewModel, "ops").Servers);

        bool handled = MainWindow.ApplyTreeEscape(
            new TreeInteractionState(),
            fixture.ViewModel,
            MainWindow.TreeEscapeAction.ClearSearch,
            focusedRow: null,
            refocusRow: _ => Assert.Fail("no row had focus"));

        Assert.True(handled);
        Assert.Equal("", fixture.ViewModel.SearchText);
        Assert.Equal(3, FolderByPath(fixture.ViewModel, "ops").Servers.Count);
    }

    /// <summary>
    /// The focus sits on a folder while the search hides the selected session. Clearing brings the
    /// session back, and the view is told before the focus is asked for, which is what lets the
    /// request be served after the restore.
    /// </summary>
    [Fact]
    public async Task Escape_ClearingTheSearchAsksForTheFocusBackAfterTheSelectionIsRestored()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(
            fixture.ExpandGroups("ops", "lab"),
            CreateServer("a", "Alpha", "ops"),
            CreateServer("x", "Xray", "lab"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("a"));
        fixture.ViewModel.SearchText = "Xray";
        fixture.ViewModel.ApplyPendingSearchNow();
        Assert.Null(fixture.ViewModel.SelectedServer);
        FolderViewModel folder = FolderByPath(fixture.ViewModel, "lab");
        List<object> steps = [];
        fixture.ViewModel.HiddenSelectionRestored += restored => steps.Add(restored);

        RunOnStaThread(() => MainWindow.ApplyTreeEscape(
            new TreeInteractionState(),
            fixture.ViewModel,
            MainWindow.TreeEscapeAction.ClearSearch,
            new TreeViewItem { DataContext = folder },
            node => steps.Add(node)));

        Assert.Equal([fixture.ServerById("a"), folder], steps);
    }

    /// <summary>
    /// The focused row is not the primary selection, so keeping it cannot be mistaken for keeping
    /// the primary.
    /// </summary>
    [Fact]
    public async Task Escape_OnAFocusedSelectedRowKeepsThatSessionAndSelectsItsRow()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(
            fixture.ExpandGroups("ops"),
            CreateServer("a", "A", "ops"),
            CreateServer("b", "B", "ops"),
            CreateServer("c", "C", "ops"));
        fixture.ViewModel.SelectSingle(fixture.ServerById("a"));
        fixture.ViewModel.ToggleSelection(fixture.ServerById("b"));
        fixture.ViewModel.ToggleSelection(fixture.ServerById("c"));
        ServerItemViewModel focused = fixture.ServerById("a");
        Assert.NotSame(focused, fixture.ViewModel.SelectedServer);
        bool rowSelected = false;

        RunOnStaThread(() =>
        {
            TreeViewItem row = new() { DataContext = focused };
            MainWindow.ApplyTreeEscape(
                new TreeInteractionState(),
                fixture.ViewModel,
                MainWindow.TreeEscapeAction.ReduceSelection,
                row,
                _ => Assert.Fail("reducing the selection must not move focus"));
            rowSelected = row.IsSelected;
        });

        AssertSelection(fixture.ViewModel, "a");
        Assert.True(rowSelected, "the row's own selected flag did not follow");
    }

    [Fact]
    public async Task Escape_ClearingTheSearchLeavesTheOtherFiltersOn()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        ServerProfileDto alpha = CreateServer("a", "Alpha", "ops");
        ServerProfileDto bravo = CreateServer("b", "Bravo", "ops");
        alpha.IsFavorite = true;
        bravo.IsFavorite = true;
        await fixture.LoadServersAsync(
            fixture.ExpandGroups("ops"),
            alpha,
            bravo,
            CreateServer("c", "Charlie", "ops"));
        fixture.ViewModel.FavoriteFilterEnabled = true;
        fixture.ViewModel.SearchText = "Bravo";
        fixture.ViewModel.ApplyPendingSearchNow();

        MainWindow.ApplyTreeEscape(
            new TreeInteractionState(),
            fixture.ViewModel,
            MainWindow.TreeEscapeAction.ClearSearch,
            focusedRow: null,
            refocusRow: _ => Assert.Fail("no row had focus"));

        Assert.True(fixture.ViewModel.FavoriteFilterEnabled);
        Assert.Equal(["a", "b"], FolderByPath(fixture.ViewModel, "ops").Servers.Select(server => server.Id));
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Fact]
    public async Task Escape_WithNothingToDismissIsNotConsumed()
    {
        await using ServerListSelectionFixture fixture = await ServerListSelectionFixture.CreateAsync();
        await fixture.LoadServersAsync(fixture.ExpandGroups("ops"), CreateServer("a", "A", "ops"));

        Assert.False(MainWindow.ApplyTreeEscape(
            new TreeInteractionState(),
            fixture.ViewModel,
            MainWindow.TreeEscapeAction.None,
            focusedRow: null,
            refocusRow: _ => Assert.Fail("nothing to refocus")));
    }
}
