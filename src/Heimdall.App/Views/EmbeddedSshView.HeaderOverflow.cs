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
using Size = System.Windows.Size;

namespace Heimdall.App.Views;

public partial class EmbeddedSshView
{
    /// <summary>
    /// Keeps the icon strip from taking the width the status and a minimum title need. The strip
    /// is told how much to leave whenever the status text or its size changes; both are events of
    /// the status element itself, which lives and dies with the view.
    /// </summary>
    private void WireHeaderOverflow()
    {
        StatusTextBlock.SizeChanged += (_, _) => UpdateHeaderReservation();
        UpdateHeaderReservation();
    }

    private void UpdateHeaderReservation()
    {
        TextBlock probe = new()
        {
            Text = StatusTextBlock.Text,
            FontSize = StatusTextBlock.FontSize,
            FontFamily = StatusTextBlock.FontFamily,
            FontWeight = StatusTextBlock.FontWeight,
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double status = Math.Min(probe.DesiredSize.Width, StatusTextBlock.MaxWidth);

        probe.Text = StatusSeparatorText.Text;
        probe.FontSize = StatusSeparatorText.FontSize;
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        HeaderControls.ReservedWidth = status + probe.DesiredSize.Width + HeaderOverflowLayout.MinTitleWidth;
    }

    /// <summary>Opens the menu of the icons that did not fit, built as it opens.</summary>
    private void OnHeaderOverflowClick(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = HeaderOverflowMenu.Create(HeaderControls.OverflowedIcons, HeaderOverflowButton);
        menu.IsOpen = menu.Items.Count > 0;
    }
}
