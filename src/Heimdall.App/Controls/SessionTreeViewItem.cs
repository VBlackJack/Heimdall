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
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace Heimdall.App.Controls;

/// <summary>
/// A row of the session tree, carrying a peer that reports the view model's selection.
/// </summary>
/// <remarks>
/// It produces itself as the container for its own children, so every level of the tree - not just
/// the top one - reports selection through <see cref="SessionTreeViewItemAutomationPeer"/>. Styling
/// is unaffected: a style or template targeting <see cref="TreeViewItem"/> applies to this type.
/// <para>
/// It also overrides <see cref="OnKeyDown"/> because WPF starts arrow and page navigation from the
/// row carrying <see cref="TreeViewItem.IsSelected"/>, and a focused row of this tree may not carry
/// it: a folder is never selected, and a multi-selection gesture takes the flag off the focused
/// session. WPF then jumps to the first row, so the focused row takes the flag back just before
/// WPF reads the key, and the selection-changed handler decides what becomes of it.
/// </para>
/// </remarks>
public class SessionTreeViewItem : TreeViewItem
{
    protected override DependencyObject GetContainerForItemOverride() => new SessionTreeViewItem();

    protected override bool IsItemItsOwnContainerOverride(object item) => item is SessionTreeViewItem;

    protected override AutomationPeer OnCreateAutomationPeer()
        => new Automation.SessionTreeViewItemAutomationPeer(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled
            && IsKeyboardFocused
            && !IsSelected
            && StartsNativeNavigation(e.Key, Keyboard.Modifiers))
        {
            SetCurrentValue(IsSelectedProperty, true);
        }

        base.OnKeyDown(e);
    }

    /// <summary>
    /// Whether WPF moves the focus for this key starting from the natively selected row.
    /// </summary>
    /// <remarks>
    /// Ctrl and Alt combinations are refused: they scroll the tree or belong to the window's own
    /// gestures, and must not change the selection on the way.
    /// </remarks>
    /// <param name="key">The key pressed.</param>
    /// <param name="modifiers">The modifiers held with it.</param>
    internal static bool StartsNativeNavigation(Key key, ModifierKeys modifiers) =>
        key is Key.Up or Key.Down or Key.PageUp or Key.PageDown
        && modifiers is ModifierKeys.None or ModifierKeys.Shift;
}
