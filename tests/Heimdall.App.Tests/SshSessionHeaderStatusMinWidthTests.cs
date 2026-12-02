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
/// The SSH session header keeps its connection status readable when the window is narrow.
/// </summary>
/// <remarks>
/// The status shared the leftover width with the title and endpoint by star share only, so at an
/// 800 px window it fell to a few pixels and "Connected" could not be read. Its column now has a
/// minimum width taken from a shared token.
/// </remarks>
public sealed class SshSessionHeaderStatusMinWidthTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    // Kills: the status column back to a bare star share (no MinWidth).
    [Fact]
    public void TheStatusColumnHasAMinimumWidthFromTheSharedToken()
    {
        string root = ViewSource.RepoRoot();
        XElement status = ViewSource.NamedElement(Markup(root), "StatusTextBlock");
        XElement[] columns = status.Parent!
            .Elements(Presentation + "Grid.ColumnDefinitions")
            .Elements(Presentation + "ColumnDefinition")
            .ToArray();
        int index = int.Parse((string?)status.Attribute("Grid.Column") ?? "0", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(
            "{StaticResource SessionHeaderStatusMinWidth}",
            (string?)columns[index].Attribute("MinWidth"));
        Assert.Contains(
            "x:Key=\"SessionHeaderStatusMinWidth\"",
            File.ReadAllText(Path.Combine(root, "src", "Heimdall.App", "Themes", "CommonControls.xaml")));
    }

    private static XDocument Markup(string root) =>
        XDocument.Load(Path.Combine(root, "src", "Heimdall.App", "Views", "EmbeddedSshView.xaml"));
}
