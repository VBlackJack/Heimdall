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

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;

namespace Heimdall.App.UiTests;

/// <summary>
/// Guards arrow navigation in the session tree from a focused row that does not carry WPF's
/// native selection flag: every folder, and a session left by a multi-selection gesture. WPF
/// starts navigation from the flagged row only and otherwise jumps to the first row.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class SessionTreeArrowNavigationTests
{
    [Fact]
    public Task Down_FromAnOpenFolder_GoesToItsFirstSession() => OnTree(context =>
    {
        context.FocusFolder(context.Middle);

        context.Press(Key.Down);

        context.AssertFocused(context.Middle.Servers[0]);
    });

    [Fact]
    public Task Down_FromAClosedFolder_GoesToTheNextRow() => OnTree(context =>
    {
        context.FocusFolder(context.Closed);

        context.Press(Key.Down);

        context.AssertFocused(context.Last);
    });

    [Fact]
    public Task Up_FromAFolder_GoesToTheRowAboveIt() => OnTree(context =>
    {
        context.FocusFolder(context.Middle);

        context.Press(Key.Up);

        context.AssertFocused(context.First.Servers[^1]);
    });

    [Fact]
    public Task Down_FromASessionLeftByAMultiSelectionGesture_GoesToTheNextSession() => OnTree(context =>
    {
        ServerItemViewModel anchor = context.Middle.Servers[0];
        ServerItemViewModel extended = context.Middle.Servers[1];
        context.Selected.Add(anchor);
        context.Selected.Add(extended);
        TreeViewItem row = context.RowOf(extended);
        MainWindow.SynchronizeNativeTreeSelection(context.State, row);
        SessionTreeHarness.PumpDispatcher();
        context.AssertStartingRow(row);

        context.Press(Key.Down);

        context.AssertFocused(context.Middle.Servers[2]);
        Assert.Same(context.Middle.Servers[2], Assert.Single(context.Selected));
    });

    /// <summary>
    /// A guard, not a red test: WPF's jump to the first row lands on this very row.
    /// </summary>
    [Fact]
    public Task Up_OnTheFirstRow_KeepsTheFocusThere() => OnTree(context =>
    {
        context.FocusFolder(context.First);

        context.Press(Key.Up);

        context.AssertFocused(context.First);
        Assert.False(context.RowOf(context.First).IsSelected);
    });

    [Fact]
    public Task LeavingAFolder_LeavesNoFolderNativelySelected() => OnTree(context =>
    {
        context.FocusFolder(context.Middle);

        context.Press(Key.Down);
        context.Press(Key.Up);
        context.Press(Key.Up);

        context.AssertFocused(context.First.Servers[^1]);
        Assert.All(
            context.Folders,
            folder => Assert.False(context.RowOf(folder).IsSelected, folder.Name + " is natively selected"));
    });

    [Fact]
    public Task PageDown_FromAnOpenFolder_GoesToARowFurtherDown() => OnTree(context =>
    {
        context.FocusFolder(context.Middle);

        context.Press(Key.PageDown);

        Assert.True(
            context.FocusedRowIndex() > context.RowIndex(context.Middle),
            "PageDown landed on " + SessionTreeHarness.Describe(SessionTreeHarness.FocusedItem()));
    });

    [Fact]
    public Task PageDown_FromAClosedFolder_GoesToARowFurtherDown() => OnTree(context =>
    {
        context.FocusFolder(context.Closed);

        context.Press(Key.PageDown);

        Assert.True(
            context.FocusedRowIndex() > context.RowIndex(context.Closed),
            "PageDown landed on " + SessionTreeHarness.Describe(SessionTreeHarness.FocusedItem()));
    });

    /// <summary>The tree is taller than a page, so one page up cannot reach the first row.</summary>
    [Fact]
    public Task PageUp_FromAFolder_GoesToARowFurtherUp() => OnTree(context =>
    {
        context.FocusFolder(context.Last);

        context.Press(Key.PageUp);

        int landed = context.FocusedRowIndex();
        Assert.True(
            landed > 0 && landed < context.RowIndex(context.Last),
            "PageUp landed on " + SessionTreeHarness.Describe(SessionTreeHarness.FocusedItem()));
    });

    private static Task OnTree(Action<SessionTreeHarness> test) =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, test);
}
