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
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;

namespace Heimdall.App.Controls;

/// <summary>
/// Builds the menu of the header icons that did not fit.
/// </summary>
internal static class HeaderOverflowMenu
{
    /// <summary>
    /// One item per icon, running the icon's own click. An item reads the icon again when it is
    /// chosen: the icon may have been disabled or hidden since the menu opened.
    /// </summary>
    internal static ContextMenu Create(IEnumerable<UIElement> icons, UIElement placementTarget)
    {
        ArgumentNullException.ThrowIfNull(icons);
        ArgumentNullException.ThrowIfNull(placementTarget);

        ContextMenu menu = new()
        {
            PlacementTarget = placementTarget,
            Placement = PlacementMode.Bottom,
        };

        foreach (UIElement icon in icons)
        {
            if (icon is not Button button)
            {
                continue;
            }

            string label = AutomationProperties.GetName(button);
            MenuItem item = new()
            {
                Header = string.IsNullOrEmpty(label) ? button.ToolTip as string : label,
                IsEnabled = button.IsEnabled,
                Icon = new TextBlock
                {
                    Text = button.Content as string,
                    FontFamily = button.FontFamily,
                    Foreground = button.Foreground,
                },
            };
            AutomationProperties.SetName(item, label);
            item.Click += (_, _) =>
            {
                if (CanRun(button))
                {
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                }
            };
            menu.Items.Add(item);
        }

        return menu;
    }

    /// <summary>Whether an icon may still be run from the menu: enabled and shown right now.</summary>
    internal static bool CanRun(Button icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        return icon.IsEnabled && icon.Visibility == Visibility.Visible;
    }
}
