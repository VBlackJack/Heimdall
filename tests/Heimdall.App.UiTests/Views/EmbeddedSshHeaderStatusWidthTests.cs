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

using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Controls;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.Views;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// The SSH session header on the constructed view: the buttons stay in the window and the
/// connection status stays readable when the buttons leave the texts only a little width.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedSshHeaderStatusWidthTests
{
    private const double PaneHeight = 400;
    private const double HeaderPadding = 16;
    private const double WidthLeftAtTheLiveCase = 40;
    private const double WidthLeftForTheTexts = 120;
    private const double CompanionPaneWidth = 344;
    private const double WideWidth = 1600;
    private const string Status = "Connected";
    private const string LongTitle = "production-database-server-01.example.internal";

    // At the live 800 px window the buttons leave the texts about 40 px. A minimum width on the
    // status made the header wider than the window and pushed Disconnect out of view.
    // Kills: a MinWidth on the status (or its column) that the leftover cannot honour.
    [StaFact]
    public void TheDisconnectButtonStaysInsideTheView_WhenTheTextsGetAlmostNoRoom()
    {
        double right = 0;
        double width = 0;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedSshView view = new();
            Prepare(view);
            FrameworkElement controls = Find<FrameworkElement>(view, "HeaderControls");
            FrameworkElement disconnect = Find<FrameworkElement>(view, "DisconnectButton");
            disconnect.Visibility = Visibility.Visible;

            Layout(view, 2000);
            width = controls.DesiredSize.Width + HeaderPadding + WidthLeftAtTheLiveCase;
            Layout(view, width);

            right = disconnect.TranslatePoint(new Point(0, 0), view).X + disconnect.ActualWidth;
        });

        Assert.True(right <= width + 0.5, $"Disconnect ends at {right} px in a view {width} px wide.");
    }

    // With some room left for the texts, the status is read in full and the title is the one cut.
    // Kills: the status back in the title's star-share grid.
    [StaFact]
    public void TheStatusKeepsItsTextWidth_AndTheTitleTrimsFirst()
    {
        double statusWidth = 0;
        double statusNeeded = 0;
        double titleWidth = 0;
        double titleNeeded = 0;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedSshView view = new();
            Prepare(view);
            TextBlock status = Find<TextBlock>(view, "StatusTextBlock");
            TextBlock title = Find<TextBlock>(view, "SessionTitleText");
            FrameworkElement controls = Find<FrameworkElement>(view, "HeaderControls");

            Layout(view, 2000);
            Layout(view, controls.DesiredSize.Width + HeaderPadding + WidthLeftForTheTexts);

            statusWidth = status.ActualWidth;
            statusNeeded = NaturalWidth(status);
            titleWidth = title.ActualWidth;
            titleNeeded = NaturalWidth(title);
        });

        Assert.True(statusNeeded > 0);
        Assert.True(statusWidth >= statusNeeded - 0.5, $"The status is {statusWidth} px wide, its text needs {statusNeeded} px.");
        Assert.True(titleWidth < titleNeeded, $"The title is {titleWidth} px wide and was not trimmed (text needs {titleNeeded} px).");
    }

    // The pane header of an 800 px window with the SFTP companion, as measured live.
    // Kills: Disconnect back in the icon cluster, which clips it from the right.
    [StaFact]
    public void AtTheCompanionWidth_DisconnectIsFullyVisible_TheStatusKeepsItsWidth_AndMoreHoldsTheIcons()
    {
        double right = 0;
        double disconnectNeeded = 0;
        double disconnectWidth = 0;
        double statusWidth = 0;
        double statusNeeded = 0;
        Visibility more = Visibility.Collapsed;
        string[] overflowed = [];

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedSshView view = new();
            Prepare(view);
            ShowConnectedIcons(view);
            FrameworkElement disconnect = Find<FrameworkElement>(view, "DisconnectButton");
            TextBlock status = Find<TextBlock>(view, "StatusTextBlock");
            SessionHeaderIconPanel cluster = Find<SessionHeaderIconPanel>(view, "HeaderControls");

            Layout(view, CompanionPaneWidth);

            right = disconnect.TranslatePoint(new Point(0, 0), view).X + disconnect.ActualWidth;
            disconnectWidth = disconnect.ActualWidth;
            disconnectNeeded = disconnect.DesiredSize.Width - disconnect.Margin.Left - disconnect.Margin.Right;
            statusWidth = status.ActualWidth;
            statusNeeded = NaturalWidth(status);
            more = ((FrameworkElement)Find<FrameworkElement>(view, "HeaderOverflowButton").Parent).Visibility;
            overflowed = cluster.OverflowedIcons.Select(icon => ((FrameworkElement)icon).Name).ToArray();
        });

        Assert.True(right <= CompanionPaneWidth + 0.5, $"Disconnect ends at {right} px in a view {CompanionPaneWidth} px wide.");
        Assert.True(disconnectWidth >= disconnectNeeded - 0.5, $"Disconnect is {disconnectWidth} px wide and needs {disconnectNeeded} px.");
        Assert.True(statusWidth >= statusNeeded - 0.5, $"The status is {statusWidth} px wide, its text needs {statusNeeded} px.");
        Assert.Equal(Visibility.Visible, more);
        Assert.Contains("PlayCastButton", overflowed);
        Assert.DoesNotContain("SplitButton", overflowed);
    }

    // Kills: the More slot kept when every icon fits.
    [StaFact]
    public void AtAWideWidth_EveryIconStays_AndThereIsNoMoreButton()
    {
        Visibility more = Visibility.Visible;
        int overflowed = -1;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedSshView view = new();
            Prepare(view);
            ShowConnectedIcons(view);

            Layout(view, WideWidth);

            more = ((FrameworkElement)Find<FrameworkElement>(view, "HeaderOverflowButton").Parent).Visibility;
            overflowed = Find<SessionHeaderIconPanel>(view, "HeaderControls").OverflowedIcons.Count;
        });

        Assert.Equal(Visibility.Collapsed, more);
        Assert.Equal(0, overflowed);
    }

    private static void ShowConnectedIcons(EmbeddedSshView view)
    {
        foreach (string name in new[] { "HotForwardButton", "SessionInfoButton", "HealthToggleButton", "DisconnectButton" })
        {
            Find<FrameworkElement>(view, name).Visibility = Visibility.Visible;
        }
    }

    private static void Prepare(EmbeddedSshView view)
    {
        Find<FrameworkElement>(view, "TerminalWebView").Visibility = Visibility.Collapsed;
        Find<TextBlock>(view, "SessionTitleText").Text = LongTitle;
        Find<TextBlock>(view, "EndpointTextBlock").Text = LongTitle + ":22";
        Find<TextBlock>(view, "StatusTextBlock").Text = Status;
    }

    private static T Find<T>(EmbeddedSshView view, string name)
        where T : class
        => Assert.IsAssignableFrom<T>(view.FindName(name));

    private static double NaturalWidth(TextBlock source)
    {
        TextBlock probe = new()
        {
            Text = source.Text,
            FontSize = source.FontSize,
            FontFamily = source.FontFamily,
            FontWeight = source.FontWeight,
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    private static void Layout(EmbeddedSshView view, double width)
    {
        view.Measure(new Size(width, PaneHeight));
        view.Arrange(new Rect(0, 0, width, PaneHeight));
        view.UpdateLayout();
    }
}
