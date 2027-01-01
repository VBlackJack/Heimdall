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
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The wiring of the sessions tree's selection handler. Its two helpers are tested on their own and
/// the desktop tests drive copies of the handler, so this is what holds the real one.
/// </summary>
public sealed class SessionTreeSelectionHandlerSourceTests
{
    private const string Signature =
        "private void OnTreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)";

    /// <summary>The blanked handler with each run of white space made one space, so that a
    /// statement written over several lines is read as one.</summary>
    private static string Handler() => Regex.Replace(
        SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "MainWindow.TreeInteractions.cs"),
            Signature),
        @"\s+",
        " ");

    [Fact]
    public void TheTreeRaisesItsSelectionChangesIntoTheHandler()
    {
        Assert.Equal(
            "OnTreeViewSelectedItemChanged",
            (string?)ViewSource.NamedElement(
                System.Xml.Linq.XDocument.Load(
                    Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml")),
                "SessionTreeView").Attribute("SelectedItemChanged"));
    }

    [Fact]
    public void TheMultiSelectionIsKeptForASuppressedSyncOrAHeldModifier_AndTheFlagIsSpent()
    {
        string handler = Handler();

        SourceStatements.AssertStatementChain(
            handler,
            "var preserveMultiSelection = _treeState.SuppressSelectedItemSync "
                + "|| (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.None;");
        SourceStatements.AssertStatementChain(handler, "_treeState.SuppressSelectedItemSync = false;");
    }

    [Fact]
    public void TheNativeSelectionIsTakenOffTheRowTheHelperNames()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "if (sender is TreeView treeView && ShouldClearNativeSelection("
                + "preserveMultiSelection, e.NewValue, vm.ServerList.SelectedItems.Contains))",
            "if (container is not null)",
            "ClearNativeSelection(container, e.NewValue);");
    }

    [Fact]
    public void ASessionIsSelectedAloneOnlyWhenTheSelectionIsNotKept()
    {
        SourceStatements.AssertStatementChain(
            Handler(),
            "if (!preserveMultiSelection && e.NewValue is ServerItemViewModel server)",
            "vm.ServerList.SelectSingle(server);");
    }
}
