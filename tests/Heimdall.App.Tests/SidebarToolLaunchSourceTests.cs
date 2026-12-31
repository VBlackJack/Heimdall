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
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The sidebar Tools list opens a tool on a click or on Enter. Arrow keys only select, and the
/// same tool can be clicked again once it has been opened.
/// </summary>
/// <remarks>
/// The handlers live in the main window, which no test can build, so the statements are read.
/// </remarks>
public sealed class SidebarToolLaunchSourceTests
{
    private const string SelectionHandler =
        "private async void OnSidebarToolsSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)";

    [Fact]
    public void ASelectionMadeWithTheArrowKeys_DoesNotOpenTheTool()
    {
        const string KeyboardTest = "if (IsSidebarSelectionByKeyboardBrowsing()) return;";
        const string Launch = "await vm.Sidebar.LaunchToolAsync(item);";
        string tryScope = SourceStatements.AssertStatementChain(Body(SelectionHandler), "try");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(tryScope, KeyboardTest));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(tryScope, Launch));
        Assert.True(
            tryScope.IndexOf(KeyboardTest, StringComparison.Ordinal)
                < tryScope.IndexOf(Launch, StringComparison.Ordinal));
    }

    [Fact]
    public void TheSelectionIsDroppedAfterALaunch_SoTheSameToolCanBeClickedAgain()
    {
        const string Launch = "await vm.Sidebar.LaunchToolAsync(item);";
        const string Drop = "ClearSidebarToolSelection(item);";
        string tryScope = SourceStatements.AssertStatementChain(Body(SelectionHandler), "try");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(tryScope, Launch));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(tryScope, Drop));

        // The guard above drops it too, when it cancels the launch: the one after it is meant.
        Assert.True(
            tryScope.LastIndexOf(Drop, StringComparison.Ordinal)
                > tryScope.IndexOf(Launch, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("PreviewKeyDown", "OnSidebarToolsPreviewKeyDown")]
    [InlineData("PreviewMouseLeftButtonDown", "OnSidebarToolsLeftButtonDown")]
    public void TheTree_OpensASelectedLeaf_OnEnterAndOnClick(string eventName, string handler)
    {
        XDocument markup = XDocument.Load(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml"));
        XElement tree = markup.Descendants().Single(element => element.Attributes().Any(
            attribute => attribute.Name.LocalName == "Name" && attribute.Value == "SidebarToolsTreeView"));

        Assert.Equal(handler, tree.Attribute(eventName)?.Value);
    }

    private static string Body(string signature)
    {
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml.cs"));
        return ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(source), signature);
    }
}
