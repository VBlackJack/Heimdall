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
/// Pins that the two grouped command lists stay virtualized: WPF turns virtualization off for a
/// grouped list unless it is asked for, and then builds a row for every command of the library.
/// </summary>
public sealed class CommandLibraryVirtualizationMarkupTests
{
    [Theory]
    [InlineData("Views/Tools/CommandLibraryView.xaml", "ActionList")]
    [InlineData("MainWindow.xaml", "PaletteResultsList")]
    public void TheGroupedList_IsVirtualizedWhenGrouping(string file, string listName)
    {
        XDocument markup = XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", file));

        XElement list = ViewSource.NamedElement(markup, listName);

        Assert.Equal("True", (string?)list.Attribute("VirtualizingPanel.IsVirtualizingWhenGrouping"));
        // Item scrolling would jump a whole group at a time.
        Assert.Equal("Pixel", (string?)list.Attribute("VirtualizingPanel.ScrollUnit"));
    }
}
