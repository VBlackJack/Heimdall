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
using System.Xml;
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// History row action buttons in <c>CommandLibraryView.xaml</c> must stay focusable so
/// keyboard users can reach Replay and Copy via Tab instead of relying on double-click.
/// </summary>
public sealed class CommandLibraryHistoryButtonFocusGuardTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly string[] GuardedCommands =
    [
        "ReplayHistoryEntryCommand",
        "CopyHistoryEntryCommand",
    ];

    [Fact]
    public void HistoryActionButtons_AreNotMarkedUnfocusable()
    {
        XDocument markup = LoadCommandLibraryView();
        List<XElement> guardedButtons = GuardedHistoryButtons(markup).ToList();

        Assert.Equal(2, guardedButtons.Count);
        Assert.Empty(
            UnfocusableHistoryButtons(markup)
                .Select(e => $"{e.Name.LocalName} at line {((IXmlLineInfo)e).LineNumber}"));
    }

    [Fact]
    public void HistoryActionButtons_CopyPrecedesReplayInReadingOrder()
    {
        XDocument markup = LoadCommandLibraryView();
        List<XElement> guardedButtons = GuardedHistoryButtons(markup).ToList();

        Assert.Equal(2, guardedButtons.Count);
        Assert.Contains("CopyHistoryEntryCommand", guardedButtons[0].Attribute("Command")?.Value ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("ReplayHistoryEntryCommand", guardedButtons[1].Attribute("Command")?.Value ?? string.Empty, StringComparison.Ordinal);

        XElement? container = guardedButtons[0].Parent;
        Assert.NotNull(container);
        Assert.Same(container, guardedButtons[1].Parent);
        Assert.Equal(Presentation + "StackPanel", container.Name);
        Assert.Equal("Horizontal", container.Attribute("Orientation")?.Value);
        Assert.Equal("Right", container.Attribute("DockPanel.Dock")?.Value);
    }

    /// <summary>Positive control: the scan detects an unfocusable guarded button.</summary>
    [Fact]
    public void TheScan_FindsUnfocusableHistoryButton()
    {
        XDocument inline = XDocument.Parse(
            $"<DockPanel xmlns=\"{Presentation}\">"
            + "<Button Command=\"{Binding DataContext.ReplayHistoryEntryCommand}\" Focusable=\"False\"/>"
            + "<Button Command=\"{Binding DataContext.CopyHistoryEntryCommand}\" Focusable=\"False\"/>"
            + "<Button Command=\"{Binding DataContext.CopyHistoryEntryCommand}\"/>"
            + "</DockPanel>");

        Assert.Equal(2, UnfocusableHistoryButtons(inline).Count());
    }

    private static XDocument LoadCommandLibraryView()
    {
        return XDocument.Load(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "CommandLibraryView.xaml"),
            LoadOptions.SetLineInfo);
    }

    private static IEnumerable<XElement> GuardedHistoryButtons(XDocument markup)
    {
        return markup
            .Descendants(Presentation + "Button")
            .Where(button =>
            {
                string? command = button.Attribute("Command")?.Value;
                return !string.IsNullOrEmpty(command)
                    && GuardedCommands.Any(name => command.Contains(name, StringComparison.Ordinal));
            });
    }

    private static IEnumerable<XElement> UnfocusableHistoryButtons(XDocument markup)
    {
        return GuardedHistoryButtons(markup)
            .Where(button =>
            {
                string? focusable = button.Attribute("Focusable")?.Value;
                return string.Equals(focusable, "False", StringComparison.OrdinalIgnoreCase);
            });
    }
}
