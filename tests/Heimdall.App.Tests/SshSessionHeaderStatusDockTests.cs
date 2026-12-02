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
/// The SSH session header docks its connection status next to the buttons, outside the grid
/// whose columns share the leftover width.
/// </summary>
/// <remarks>
/// The status shared the leftover width with the title and endpoint by star share only, so at an
/// 800 px window it fell to a few pixels and "Connected" could not be read. A minimum width on
/// its column was tried and pushed the buttons out of the window, because a grid is arranged at
/// no less than its desired width. The status now sits in its own element, docked to the right.
/// </remarks>
public sealed class SshSessionHeaderStatusDockTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    // Kills: the status moved back into the title's star-share grid.
    [Fact]
    public void TheStatusIsDockedRight_AfterTheButtons_AndBeforeTheTextGrid()
    {
        XDocument markup = Markup();
        XElement status = ViewSource.NamedElement(markup, "StatusTextBlock");
        XElement title = ViewSource.NamedElement(markup, "SessionTitleText");
        XElement statusHost = status.Parent!;
        XElement textGrid = title.Parent!;
        XElement[] dock = textGrid.Parent!.Elements().ToArray();

        Assert.NotSame(textGrid, statusHost);
        Assert.Equal("Right", (string?)statusHost.Attribute("DockPanel.Dock"));
        int controls = Array.FindIndex(dock, e => (string?)e.Attribute(Xaml + "Name") == "HeaderControls");
        Assert.True(controls >= 0);
        Assert.True(controls < Array.IndexOf(dock, statusHost));
        Assert.True(Array.IndexOf(dock, statusHost) < Array.IndexOf(dock, textGrid));
    }

    // Kills: the status column made Auto or fixed, which cannot shrink to leave the buttons in view.
    [Fact]
    public void TheStatusSitsInAStarColumnOfItsOwnGrid()
    {
        XElement status = ViewSource.NamedElement(Markup(), "StatusTextBlock");
        XElement[] columns = status.Parent!
            .Elements(Presentation + "Grid.ColumnDefinitions")
            .Elements(Presentation + "ColumnDefinition")
            .ToArray();
        int column = int.Parse((string?)status.Attribute("Grid.Column") ?? "0", System.Globalization.CultureInfo.InvariantCulture);

        string width = (string?)columns[column].Attribute("Width") ?? "*";
        Assert.True(width.EndsWith('*'), $"The status sits in a column of width '{width}', which cannot shrink");
    }

    // Kills: a hard MinWidth on any header column, which can push the buttons out of the window.
    [Fact]
    public void NoHeaderColumnCarriesAMinWidth()
    {
        XElement title = ViewSource.NamedElement(Markup(), "SessionTitleText");
        XElement dockPanel = title.Parent!.Parent!;

        Assert.DoesNotContain(
            dockPanel.Descendants(Presentation + "ColumnDefinition"),
            c => c.Attribute("MinWidth") is not null);
    }

    private static XDocument Markup() =>
        XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSshView.xaml"));
}
