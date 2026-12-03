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
/// The SSH session header keeps Reconnect and Disconnect in a panel of their own, docked
/// rightmost, so a narrow header cannot clip them; the icon cluster is the priority panel.
/// </summary>
/// <remarks>
/// At an 800 px window with the SFTP companion the pane header is about 330 px wide, less than the
/// icons and Disconnect together. A DockPanel clips the right end of an unbounded child first, and
/// Disconnect was that end.
/// </remarks>
public sealed class SshSessionHeaderActionsDockTests
{
    private const string ControlsNamespace = "clr-namespace:Heimdall.App.Controls";

    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly XNamespace Controls = ControlsNamespace;

    // The order in which the icons leave the strip, lowest priority first.
    private static readonly string[] DropSequence =
    [
        "PlayCastButton", "RecordCastButton", "HighlightsToggleButton", "HotForwardButton",
        "HealthToggleButton", "SessionInfoButton", "SplitButton", "ElevateButton",
    ];

    // Kills: the dev layout, with the buttons inside the icon cluster or declared after it.
    [Fact]
    public void TheActionsPanelIsTheFirstRightDockedChild_AndHoldsReconnectThenDisconnect()
    {
        XDocument markup = Markup();
        XElement actions = ViewSource.NamedElement(markup, "SessionActionsPanel");
        XElement[] rightDocked = actions.Parent!.Elements()
            .Where(e => (string?)e.Attribute("DockPanel.Dock") == "Right")
            .ToArray();

        Assert.Same(actions, rightDocked[0]);
        Assert.Equal(
            ["ReconnectButton", "DisconnectButton"],
            actions.Elements().Select(e => (string)e.Attribute(Xaml + "Name")!).ToArray());
    }

    // Kills: Disconnect or Reconnect back inside the cluster that the dock clips from its right end.
    [Fact]
    public void NeitherActionIsADescendantOfTheIconCluster()
    {
        XElement cluster = ViewSource.NamedElement(Markup(), "HeaderControls");

        Assert.DoesNotContain(cluster.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == "DisconnectButton");
        Assert.DoesNotContain(cluster.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == "ReconnectButton");
    }

    // A DockPanel stacks right-docked children from the right and Tab follows declaration order,
    // so the actions panel (declared first) would be reached first; TabIndex is honoured only
    // inside a tab group. Kills: the Local scopes missing on the header or on either panel.
    [Fact]
    public void TabStillFollowsTheScreen_ThroughLocalTabGroups()
    {
        XDocument markup = Markup();
        XElement toggle = ViewSource.NamedElement(markup, "BroadcastTargetToggle");
        XElement icons = ViewSource.NamedElement(markup, "HeaderControls");
        XElement actions = ViewSource.NamedElement(markup, "SessionActionsPanel");

        foreach (XElement scope in new[] { toggle.Parent!, icons, actions })
        {
            Assert.Equal("Local", (string?)scope.Attribute("KeyboardNavigation.TabNavigation"));
            Assert.Equal("Local", (string?)scope.Attribute("KeyboardNavigation.ControlTabNavigation"));
        }

        Assert.Equal("DockPanel", toggle.Parent!.Name.LocalName);
        Assert.True(TabIndex(toggle) < TabIndex(icons), "The broadcast toggle must be reached before the icons.");
        Assert.True(TabIndex(icons) < TabIndex(actions), "The icons must be reached before Reconnect and Disconnect.");
    }

    // Kills: a drop order that sheds a more important icon first, or an icon outside any slot.
    [Fact]
    public void TheIconsLeaveInTheNamedPriorityOrder()
    {
        XElement cluster = ViewSource.NamedElement(Markup(), "HeaderControls");
        Assert.Equal("SessionHeaderIconPanel", cluster.Name.LocalName);

        string[] byDropOrder = cluster.Elements()
            .Where(slot => slot.Attribute(Controls + "SessionHeaderIconPanel.DropOrder") is not null)
            .OrderBy(slot => int.Parse((string)slot.Attribute(Controls + "SessionHeaderIconPanel.DropOrder")!, System.Globalization.CultureInfo.InvariantCulture))
            .Select(slot => (string)slot.Elements().Single().Attribute(Xaml + "Name")!)
            .ToArray();

        Assert.Equal(DropSequence, byDropOrder);
    }

    // Kills: the More button outside its flagged slot, or the slot not the last in the cluster.
    [Fact]
    public void TheMoreButtonSitsInTheFlaggedSlot_LastInTheCluster()
    {
        XElement cluster = ViewSource.NamedElement(Markup(), "HeaderControls");
        XElement last = cluster.Elements().Last();

        Assert.Equal("True", (string?)last.Attribute(Controls + "SessionHeaderIconPanel.IsOverflowButton"));
        Assert.Equal("HeaderOverflowButton", (string?)last.Elements().Single().Attribute(Xaml + "Name"));
    }

    private static int TabIndex(XElement element) =>
        int.Parse((string)element.Attribute("KeyboardNavigation.TabIndex")!, System.Globalization.CultureInfo.InvariantCulture);

    private static XDocument Markup() =>
        XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSshView.xaml"));
}
