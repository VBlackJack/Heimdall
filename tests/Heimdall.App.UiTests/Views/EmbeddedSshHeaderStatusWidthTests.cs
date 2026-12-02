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
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.Views;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// The SSH session header on the constructed view: the connection status stays readable when
/// the buttons leave the texts only a little width.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedSshHeaderStatusWidthTests
{
    private const double PaneHeight = 400;
    private const double HeaderPadding = 16;
    private const double WidthLeftForTheTexts = 120;
    private const string Status = "Connected";

    // At an 800 px window the buttons leave the texts very little width; the status took a star
    // share of it and fell to about 9 px. It must keep the width its own text needs.
    // Kills: the status column back to a bare star share (no MinWidth).
    [StaFact]
    public void TheStatusKeepsItsTextWidth_WhenTheButtonsLeaveLittleRoom()
    {
        double actual = 0;
        double needed = 0;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedSshView view = new();
            ((FrameworkElement)view.FindName("TerminalWebView")).Visibility = Visibility.Collapsed;
            TextBlock status = Assert.IsType<TextBlock>(view.FindName("StatusTextBlock"));
            TextBlock title = Assert.IsType<TextBlock>(view.FindName("SessionTitleText"));
            TextBlock endpoint = Assert.IsType<TextBlock>(view.FindName("EndpointTextBlock"));
            FrameworkElement controls = Assert.IsAssignableFrom<FrameworkElement>(view.FindName("HeaderControls"));

            title.Text = "production-database-server-01.example.internal";
            endpoint.Text = "production-database-server-01.example.internal:22";
            status.Text = Status;

            Layout(view, 2000);
            double width = controls.DesiredSize.Width + HeaderPadding + WidthLeftForTheTexts;
            Layout(view, width);

            actual = status.ActualWidth;
            TextBlock probe = new()
            {
                Text = Status,
                FontSize = status.FontSize,
                FontFamily = status.FontFamily,
                FontWeight = status.FontWeight,
            };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            needed = probe.DesiredSize.Width;
        });

        Assert.True(needed > 0);
        Assert.True(actual >= needed, $"The status is {actual} px wide, its text needs {needed} px.");
    }

    private static void Layout(EmbeddedSshView view, double width)
    {
        view.Measure(new Size(width, PaneHeight));
        view.Arrange(new Rect(0, 0, width, PaneHeight));
        view.UpdateLayout();
    }
}
