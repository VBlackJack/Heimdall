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
/// What the two tunnel grids say about the state of a tunnel. WPF gives the last matching trigger
/// the last word, and a listed tunnel that is reconnecting is also not alive.
/// </summary>
public sealed class TunnelStateMarkupTests
{
    private const string ReconnectingValue = "{x:Static ssh:TunnelLifecycleState.Reconnecting}";

    [Fact]
    public void TheReconnectingMarkWinsOverTheInterruptedOne()
    {
        List<XElement> styles = MainWindow().Descendants()
            .Where(e => e.Name.LocalName == "Style")
            .Where(e => Triggers(e).Any(t => Binds(t, "{Binding IsAlive}", "False")))
            .Where(e => Triggers(e).Any(t => Binds(t, "{Binding State}", ReconnectingValue)))
            .ToList();

        // The tunnel panel and the Tunnels page.
        Assert.Equal(2, styles.Count);
        Assert.All(styles, style =>
        {
            List<XElement> triggers = Triggers(style).ToList();
            Assert.True(
                triggers.FindIndex(t => Binds(t, "{Binding State}", ReconnectingValue))
                    > triggers.FindIndex(t => Binds(t, "{Binding IsAlive}", "False")),
                "The IsAlive trigger hides the Reconnecting one.");
        });
    }

    /// <summary>
    /// The state is an enum with English names, so the State column says it through the locale
    /// keys of the mark in the same row, chosen on the state alone.
    /// </summary>
    [Fact]
    public void TheStateColumnSaysEachStateInTheUsersLanguage()
    {
        XElement column = ViewSource.NamedElement(MainWindow(), "Mw_TunnelsColState");

        Assert.Equal("DataGridTemplateColumn", column.Name.LocalName);
        Assert.Equal("State", (string?)column.Attribute("SortMemberPath"));
        Assert.Equal("{Binding State}", (string?)column.Attribute("ClipboardContentBinding"));

        Assert.Equal(StateWords, StateSetters(StyleIn(column, "DataGridTemplateColumn.CellTemplate"), "Text"));
    }

    /// <summary>
    /// A template column gives UI Automation no text for its cell: WPF then names it after the
    /// row object. The cell style says the state, over the themed cell style of the grid.
    /// </summary>
    [Fact]
    public void TheStateCellIsNamedWithTheStateForAScreenReader()
    {
        XElement column = ViewSource.NamedElement(MainWindow(), "Mw_TunnelsColState");

        XElement style = StyleIn(column, "DataGridTemplateColumn.CellStyle");

        Assert.Equal("{x:Type DataGridCell}", (string?)style.Attribute("TargetType"));
        Assert.Equal("{StaticResource ThemedDataGridCellStyle}", (string?)style.Attribute("BasedOn"));
        Assert.Equal(StateWords, StateSetters(style, "AutomationProperties.Name"));
    }

    private static (string?, string?, string?)[] StateWords =>
    [
        ("{Binding State}", "{x:Static ssh:TunnelLifecycleState.Active}", "{loc:Translate TunnelStatusActive}"),
        ("{Binding State}", ReconnectingValue, "{loc:Translate TunnelStatusReconnecting}"),
        ("{Binding State}", "{x:Static ssh:TunnelLifecycleState.Degraded}", "{loc:Translate TunnelStatusInterrupted}"),
    ];

    private static XElement StyleIn(XElement column, string propertyElement) =>
        Assert.Single(
            column.Elements().Where(e => e.Name.LocalName == propertyElement).Descendants(),
            e => e.Name.LocalName == "Style");

    private static IEnumerable<(string?, string?, string?)> StateSetters(XElement style, string property) =>
        Triggers(style).Select(trigger => (
            (string?)trigger.Attribute("Binding"),
            (string?)trigger.Attribute("Value"),
            (string?)Assert.Single(trigger.Elements(), setter => (string?)setter.Attribute("Property") == property)
                .Attribute("Value")));

    private static IEnumerable<XElement> Triggers(XElement style) =>
        style.Elements()
            .Where(e => e.Name.LocalName == "Style.Triggers")
            .Elements();

    private static bool Binds(XElement trigger, string binding, string value) =>
        (string?)trigger.Attribute("Binding") == binding && (string?)trigger.Attribute("Value") == value;

    private static XDocument MainWindow() =>
        XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml"));
}
