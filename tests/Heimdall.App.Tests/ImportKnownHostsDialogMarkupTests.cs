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
/// The known_hosts import preview must keep a long host name and a long note readable: the host
/// is trimmed and its full text sits in a tooltip, the note wraps, and the select-all box is off
/// when no row can be ticked.
/// </summary>
public sealed class ImportKnownHostsDialogMarkupTests
{
    [Fact]
    public void TheHostColumn_TrimsALongNameAndShowsItInFullInATooltip()
    {
        XElement style = ElementStyleOfColumn("{Binding Host, Mode=OneWay}");

        Assert.Equal("CharacterEllipsis", SetterValue(style, "TextTrimming"));
        Assert.Equal("{Binding Host}", SetterValue(style, "ToolTip"));
    }

    [Fact]
    public void TheNotesColumn_WrapsALongNoteAndShowsItInFullInATooltip()
    {
        XElement style = ElementStyleOfColumn("{Binding Notes, Mode=OneWay}");

        Assert.Equal("Wrap", SetterValue(style, "TextWrapping"));
        Assert.Equal("{Binding Notes}", SetterValue(style, "ToolTip"));
    }

    [Fact]
    public void TheSelectAllBox_IsEnabledOnlyWhenARowCanBeTicked()
    {
        XElement box = Assert.Single(
            Markup().Descendants(),
            e => e.Name.LocalName == "CheckBox"
                && (string?)e.Attribute("IsChecked") == "{Binding AllSelected, Mode=TwoWay}");

        Assert.Equal("{Binding HasSelectableItems, Mode=OneWay}", (string?)box.Attribute("IsEnabled"));
    }

    private static XElement ElementStyleOfColumn(string binding)
    {
        XElement column = Assert.Single(
            Markup().Descendants(),
            e => e.Name.LocalName == "DataGridTextColumn"
                && (string?)e.Attribute("Binding") == binding);

        XElement elementStyle = Assert.Single(
            column.Elements(),
            e => e.Name.LocalName == "DataGridTextColumn.ElementStyle");
        return Assert.Single(elementStyle.Descendants(), e => e.Name.LocalName == "Style");
    }

    private static string? SetterValue(XElement style, string property) =>
        style.Elements()
            .Where(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == property)
            .Select(e => (string?)e.Attribute("Value"))
            .SingleOrDefault();

    private static XDocument Markup() => XDocument.Load(Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Dialogs", "ImportKnownHostsDialog.xaml"));
}
