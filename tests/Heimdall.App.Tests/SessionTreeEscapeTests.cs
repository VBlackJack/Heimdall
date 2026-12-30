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
using System.Windows.Input;

using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// Escape in the sessions tree reduces a multi-selection, else clears the search, else is left to
/// the shell.
/// </summary>
public sealed class SessionTreeEscapeTests
{
    private const string KeyMember =
        "private async void OnSessionTreeViewPreviewKeyDown(object sender, KeyEventArgs e)";

    [Theory]
    [InlineData(Key.Escape, ModifierKeys.None, false, false, 3, false, "ReduceSelection")]
    [InlineData(Key.Escape, ModifierKeys.None, false, false, 2, true, "ReduceSelection")]
    [InlineData(Key.Escape, ModifierKeys.None, false, false, 1, true, "ClearSearch")]
    [InlineData(Key.Escape, ModifierKeys.None, false, false, 0, true, "ClearSearch")]
    [InlineData(Key.Escape, ModifierKeys.None, false, false, 1, false, "None")]
    [InlineData(Key.Escape, ModifierKeys.None, false, false, 0, false, "None")]
    [InlineData(Key.Escape, ModifierKeys.None, true, false, 3, true, "None")]
    [InlineData(Key.Escape, ModifierKeys.Shift, false, false, 3, true, "None")]
    [InlineData(Key.Escape, ModifierKeys.Control, false, false, 3, true, "None")]
    [InlineData(Key.Escape, ModifierKeys.Alt, false, false, 3, true, "None")]
    [InlineData(Key.Enter, ModifierKeys.None, false, false, 3, true, "None")]
    [InlineData(Key.Escape, ModifierKeys.None, false, true, 3, true, "None")]
    [InlineData(Key.Escape, ModifierKeys.None, false, true, 1, true, "None")]
    public void EscapeResolvesToOneAction(
        Key key,
        ModifierKeys modifiers,
        bool fromRenameEditor,
        bool isRepeat,
        int selectionCount,
        bool hasSearchText,
        string expected)
    {
        Assert.Equal(
            Enum.Parse<MainWindow.TreeEscapeAction>(expected),
            MainWindow.ResolveTreeEscape(key, modifiers, fromRenameEditor, isRepeat, selectionCount, hasSearchText));
    }

    [Fact]
    public void TheFocusedRowSurvivesWhenItIsSelectedElseThePrimaryElseTheFirst()
    {
        ServerItemViewModel first = CreateServer("first");
        ServerItemViewModel primary = CreateServer("primary");
        ServerItemViewModel focused = CreateServer("focused");
        ServerItemViewModel outside = CreateServer("outside");
        List<ServerItemViewModel> selected = [first, primary, focused];

        Assert.Same(focused, MainWindow.ResolveTreeEscapeSurvivor(focused, primary, selected));
        Assert.Same(primary, MainWindow.ResolveTreeEscapeSurvivor(outside, primary, selected));
        Assert.Same(primary, MainWindow.ResolveTreeEscapeSurvivor(new FolderViewModel(), primary, selected));
        Assert.Same(first, MainWindow.ResolveTreeEscapeSurvivor(null, null, selected));
    }

    [Fact]
    public void TheTreeKeyHandlerResolvesAndAppliesEscape()
    {
        string handler = ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(Path.Combine(
                ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.TreeInteractions.cs"))),
            KeyMember);

        string branch = SourceStatements.AssertStatementChain(handler, "if (e.Key == Key.Escape");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                branch,
                "bool fromRenameEditor = IsInlineRenameEditorSource(e.OriginalSource as DependencyObject);"),
            "Escape no longer asks whether the rename editor raised it");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                branch,
                "TreeEscapeAction escape = ResolveTreeEscape(e.Key, modifiers, fromRenameEditor, e.IsRepeat, list.SelectionCount, hasSearchText);"),
            "Escape is no longer resolved in the tree");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                branch,
                "e.Handled = ApplyTreeEscape(_treeState, list, escape, focusedRow, RefocusNearestVisibleRow);"),
            "the resolved Escape action is no longer applied");
    }

    private static ServerItemViewModel CreateServer(string id) =>
        ServerItemViewModel.FromDto(new ServerProfileDto
        {
            Id = id,
            DisplayName = id,
            RemoteServer = $"{id}.example.test",
            ConnectionType = "SSH"
        });
}
