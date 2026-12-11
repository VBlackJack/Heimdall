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

using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The parent folders drawn before a folder's name, on the folder chip and on the folder header:
/// they fold away when there are none, take the label's brush in every state, and leave the
/// label's own block as it was.
/// </summary>
public sealed class SessionTabGroupPrefixMarkupTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument MainWindow() =>
        XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml"));

    private static XDocument CommonControls() =>
        XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Themes", "CommonControls.xaml"));

    private static XElement Named(XDocument document, string name) =>
        Assert.Single(document.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == name);

    private static List<XElement> TextBlocksOf(XElement owner) =>
        owner.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();

    private static XElement TextBlockBoundTo(XElement owner, string textBinding) =>
        Assert.Single(TextBlocksOf(owner), e => (string?)e.Attribute("Text") == textBinding);

    private static XElement Separator(XElement owner) =>
        Assert.Single(
            TextBlocksOf(owner),
            e => (string?)e.Attribute("Text") == "{StaticResource SessionTabGroupPrefixSeparator}");

    private static string? SetterValue(XElement style, string property) =>
        (string?)style.Elements().SingleOrDefault(
            e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == property)?.Attribute("Value");

    private static XElement StyleOf(XElement textBlock) =>
        Assert.Single(textBlock.Descendants(), e => e.Name.LocalName == "Style");

    [Fact]
    public void Header_PrefixAndSeparator_FoldAwayWhenThereIsNoPrefix_AndSitBeforeTheLabel()
    {
        XElement header = Named(MainWindow(), "Mw_SessionTabGroupHeader");
        XElement prefix = TextBlockBoundTo(header, "{Binding Prefix}");
        XElement separator = Separator(header);
        XElement label = TextBlockBoundTo(header, "{Binding Label}");

        Assert.StartsWith("{Binding HasPrefix", (string?)prefix.Attribute("Visibility"), StringComparison.Ordinal);
        Assert.StartsWith("{Binding HasPrefix", (string?)separator.Attribute("Visibility"), StringComparison.Ordinal);
        Assert.Equal("CharacterEllipsis", (string?)prefix.Attribute("TextTrimming"));
        Assert.Equal("{StaticResource SessionTabGroupPrefixMaxWidth}", (string?)prefix.Attribute("MaxWidth"));
        Assert.Null(label.Attribute("Visibility"));

        List<XElement> blocks = TextBlocksOf(header);
        Assert.True(blocks.IndexOf(prefix) < blocks.IndexOf(separator));
        Assert.True(blocks.IndexOf(separator) < blocks.IndexOf(label));
    }

    [Fact]
    public void Header_PrefixTakesTheLabelsBrushInEveryState_WithoutSettingAWeight()
    {
        XElement header = Named(MainWindow(), "Mw_SessionTabGroupHeader");
        XElement label = TextBlockBoundTo(header, "{Binding Label}");

        foreach (XElement block in new[] { TextBlockBoundTo(header, "{Binding Prefix}"), Separator(header) })
        {
            XElement style = StyleOf(block);
            Assert.Equal(SetterValue(StyleOf(label), "Foreground"), SetterValue(style, "Foreground"));
            Assert.DoesNotContain(style.Descendants(), e => (string?)e.Attribute("Property") == "FontWeight");
            Assert.Null(block.Attribute("FontWeight"));
            XElement shown = Assert.Single(
                style.Descendants(),
                e => e.Name.LocalName == "DataTrigger" && (string?)e.Attribute("Binding") == "{Binding IsShown}");
            Assert.Equal("{DynamicResource TextOnAccentBrush}", SetterValue(shown, "Foreground"));
        }
    }

    [Fact]
    public void Header_TheLabelBlock_IsUnchanged()
    {
        XElement label = TextBlockBoundTo(Named(MainWindow(), "Mw_SessionTabGroupHeader"), "{Binding Label}");

        Assert.Equal(
            ["FontSize", "MaxWidth", "Text", "TextTrimming", "VerticalAlignment"],
            label.Attributes().Select(a => a.Name.LocalName).Order(StringComparer.Ordinal));
        Assert.Equal("{StaticResource SessionTabGroupLabelMaxWidth}", (string?)label.Attribute("MaxWidth"));
        XElement style = StyleOf(label);
        Assert.Equal("Normal", SetterValue(style, "FontWeight"));
        Assert.Equal("{DynamicResource TextSecondaryBrush}", SetterValue(style, "Foreground"));
    }

    [Fact]
    public void Chip_PrefixAndSeparator_FoldAwayWhenThereIsNoPrefix_AndSitBeforeTheLabel()
    {
        XElement chip = Named(MainWindow(), "Mw_SessionTabGroupChip");
        XElement prefix = TextBlockBoundTo(chip, "{Binding TabGroupPrefix}");
        XElement separator = Separator(chip);
        XElement label = TextBlockBoundTo(chip, "{Binding TabGroupLabel}");

        Assert.StartsWith("{Binding HasTabGroupPrefix", (string?)prefix.Attribute("Visibility"), StringComparison.Ordinal);
        Assert.StartsWith("{Binding HasTabGroupPrefix", (string?)separator.Attribute("Visibility"), StringComparison.Ordinal);
        Assert.Equal("CharacterEllipsis", (string?)prefix.Attribute("TextTrimming"));
        Assert.Equal("{StaticResource SessionTabGroupPrefixMaxWidth}", (string?)prefix.Attribute("MaxWidth"));
        Assert.Null(label.Attribute("Visibility"));

        List<XElement> blocks = TextBlocksOf(chip);
        Assert.True(blocks.IndexOf(prefix) < blocks.IndexOf(separator));
        Assert.True(blocks.IndexOf(separator) < blocks.IndexOf(label));
    }

    [Fact]
    public void Chip_PrefixTakesTheLabelsBrush_WithoutSettingAWeight()
    {
        XElement chip = Named(MainWindow(), "Mw_SessionTabGroupChip");
        XElement label = TextBlockBoundTo(chip, "{Binding TabGroupLabel}");

        foreach (XElement block in new[] { TextBlockBoundTo(chip, "{Binding TabGroupPrefix}"), Separator(chip) })
        {
            Assert.Equal((string?)label.Attribute("Foreground"), (string?)block.Attribute("Foreground"));
            Assert.Null(block.Attribute("FontWeight"));
        }
    }

    [Fact]
    public void Chip_TheLabelBlock_IsUnchanged()
    {
        XElement label = TextBlockBoundTo(Named(MainWindow(), "Mw_SessionTabGroupChip"), "{Binding TabGroupLabel}");

        Assert.Equal(
            ["FontSize", "FontWeight", "Foreground", "MaxWidth", "Text", "TextTrimming", "VerticalAlignment"],
            label.Attributes().Select(a => a.Name.LocalName).Order(StringComparer.Ordinal));
        Assert.Equal("SemiBold", (string?)label.Attribute("FontWeight"));
        Assert.Equal("{DynamicResource TextPrimaryBrush}", (string?)label.Attribute("Foreground"));
        Assert.Equal("{StaticResource SessionTabGroupLabelMaxWidth}", (string?)label.Attribute("MaxWidth"));
    }

    [Fact]
    public void PrefixWidthAndSeparator_AreNamedResources()
    {
        XDocument common = CommonControls();
        XElement width = Assert.Single(
            common.Descendants(), e => (string?)e.Attribute(Xaml + "Key") == "SessionTabGroupPrefixMaxWidth");
        XElement separator = Assert.Single(
            common.Descendants(), e => (string?)e.Attribute(Xaml + "Key") == "SessionTabGroupPrefixSeparator");

        Assert.True(double.Parse(width.Value, CultureInfo.InvariantCulture) > 0);
        Assert.Equal(" / ", separator.Value);
    }
}
