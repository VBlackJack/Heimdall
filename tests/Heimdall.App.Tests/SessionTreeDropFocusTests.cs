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

using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// A drop rebuilds the rows and dropped keyboard focus to the window. It goes back to the
/// dropped row, or to the moved folder.
/// </summary>
public sealed class SessionTreeDropFocusTests
{
    private const string DropMember =
        "private async void OnTreeViewDrop(object sender, System.Windows.DragEventArgs e)";

    private const string RefocusDropped = "RefocusNearestVisibleRow(payload.Source);";

    [Fact]
    public void AReorderThatWroteGivesFocusBackToTheDroppedRow()
    {
        string drop = Method("MainWindow.TreeInteractions.cs", DropMember);

        SourceStatements.AssertStatementChain(
            drop,
            "if (TryResolveRowInsertion(",
            "if (TreeInteractionState.CanReorderOnto(",
            "if (reordered)",
            RefocusDropped);
    }

    [Fact]
    public void AMoveThatChangedSomethingGivesFocusBackToTheDroppedRow()
    {
        string drop = Method("MainWindow.TreeInteractions.cs", DropMember);

        string fromGuard = SourceStatements.AssertStatementChain(drop, "if (moved <= 0)");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(drop, RefocusDropped),
            "a folder drop does not give focus back to the dropped row");
        Assert.Contains(RefocusDropped, fromGuard, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectingAMovedFolderPutsKeyboardFocusOnIt()
    {
        string select = Method("MainWindow.xaml.cs", "void IContextMenuCallbacks.SelectFolder(string fullPath)");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(select, "RefocusFolderRow(fullPath);"),
            "selecting a folder no longer goes through the focusing path");
    }

    private static string Method(string file, string signature) =>
        ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(
                Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", file))),
            signature);
}
