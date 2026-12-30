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
/// Both tree row templates read the hover on the row's own parts, never on the item, which
/// contains its whole subtree.
/// </summary>
public sealed class SessionTreeHoverTriggerTests
{
    private static readonly XNamespace s_presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace s_xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("MainWindow.xaml")]
    [InlineData("Themes/CommonControls.xaml")]
    public void TheRowHoverIsReadOnTheRowsOwnParts(string file)
    {
        XElement triggers = RowTemplateTriggers(file);
        List<XElement> all = triggers.Elements().ToList();
        List<XElement> hover = all
            .Where(trigger => (string?)trigger.Attribute("Property") == "IsMouseOver")
            .ToList();

        Assert.Equal(
            ["Expander", "SelectionBorder"],
            hover.Select(trigger => (string?)trigger.Attribute("SourceName")).Order(StringComparer.Ordinal));
        foreach (XElement trigger in hover)
        {
            XElement setter = Assert.Single(trigger.Elements(s_presentation + "Setter"));
            Assert.Equal("SelectionBorder", (string?)setter.Attribute("TargetName"));
            Assert.Equal("Background", (string?)setter.Attribute("Property"));
            Assert.Equal("{DynamicResource HighlightBrush}", (string?)setter.Attribute("Value"));
        }

        // A later trigger wins: the selection and the drop target have to stay after the hover.
        int lastHover = hover.Max(all.IndexOf);
        Assert.True(lastHover < all.FindIndex(trigger => (string?)trigger.Attribute("Property") == "IsSelected"));
        Assert.True(lastHover < all.FindIndex(trigger =>
            (string?)trigger.Attribute("Property") == "theming:DropTargetVisualState.IsDropTarget"));
    }

    /// <summary>The triggers of the only tree row template of a markup file.</summary>
    private static XElement RowTemplateTriggers(string file)
    {
        XDocument markup = XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", file));
        XElement template = Assert.Single(
            markup.Descendants(s_presentation + "ControlTemplate"),
            candidate => (string?)candidate.Attribute("TargetType") == "{x:Type TreeViewItem}"
                && candidate.Descendants(s_presentation + "Border")
                    .Any(border => (string?)border.Attribute(s_xaml + "Name") == "SelectionBorder")
                && candidate.Descendants(s_presentation + "ItemsPresenter")
                    .Any(presenter => (string?)presenter.Attribute(s_xaml + "Name") == "ItemsHost")
                && (file != "MainWindow.xaml" || IsSessionTreeTemplate(candidate)));

        return Assert.Single(template.Elements(s_presentation + "ControlTemplate.Triggers"));
    }

    private static bool IsSessionTreeTemplate(XElement template) =>
        template.Ancestors().Any(ancestor =>
            (string?)ancestor.Attribute(s_xaml + "Name") == "SessionTreeView");
}
