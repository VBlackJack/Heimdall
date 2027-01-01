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
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Heimdall.App.Services;
using Heimdall.App.Views.EmbeddedRdp;

namespace Heimdall.App.Views;

/// <summary>
/// Decides whether the user's keyboard is somewhere a session view must not take it from:
/// another pane, another window, or a text input. The session tree, no focus at all, and the
/// view's own controls and native surface are not "elsewhere".
/// </summary>
/// <remarks>
/// Read it on the UI thread, before the view hides anything: a collapsed native surface gives
/// its focus away. The Win32 focus comes first because WPF's own focus stays stale while a
/// WebView2 has the keyboard.
/// </remarks>
internal static class SessionFocusPolicy
{
    /// <summary>
    /// Whether the keyboard is elsewhere for <paramref name="view"/>, whose native surface is
    /// <paramref name="surfaceHandle"/> (zero when it has none).
    /// </summary>
    internal static bool IsKeyboardElsewhere(FrameworkElement view, IntPtr surfaceHandle)
    {
        Window? window = Window.GetWindow(view);
        if (window is null)
        {
            return false;
        }

        return IsKeyboardElsewhere(
            WindowNative.GetFocus(),
            new WindowInteropHelper(window).Handle,
            surfaceHandle,
            window.IsActive,
            WindowNative.IsChild,
            () => IsFocusTargetElsewhere(Keyboard.FocusedElement as DependencyObject, view),
            () => IsFocusTargetElsewhere(FocusManager.GetFocusedElement(window) as DependencyObject, view));
    }

    /// <summary>The rule over the Win32 focus, with the two WPF readings it falls back to.</summary>
    /// <param name="focusHandle">The window that holds the Win32 focus, or zero when none does.</param>
    /// <param name="windowHandle">The window that hosts the view.</param>
    /// <param name="surfaceHandle">The view's own native surface, or zero.</param>
    /// <param name="windowIsActive">Whether the hosting window is the active one.</param>
    /// <param name="isDescendant">Tells whether the second window descends from the first.</param>
    /// <param name="keyboardFocusIsElsewhere">Reads the WPF keyboard focus.</param>
    /// <param name="rememberedFocusIsElsewhere">Reads the focus an inactive window remembers.</param>
    internal static bool IsKeyboardElsewhere(
        IntPtr focusHandle,
        IntPtr windowHandle,
        IntPtr surfaceHandle,
        bool windowIsActive,
        Func<IntPtr, IntPtr, bool> isDescendant,
        Func<bool> keyboardFocusIsElsewhere,
        Func<bool> rememberedFocusIsElsewhere)
    {
        if (focusHandle == IntPtr.Zero)
        {
            return !windowIsActive && rememberedFocusIsElsewhere();
        }

        if (RdpHostFocusPolicy.IsFocusInsideHost(focusHandle, surfaceHandle, isDescendant))
        {
            return false;
        }

        // Any other native window is another pane's surface or another window.
        return focusHandle != windowHandle || keyboardFocusIsElsewhere();
    }

    /// <summary>
    /// Whether a focused WPF element is a place the user is working in, away from
    /// <paramref name="view"/>: a text input, or anything inside another session pane.
    /// </summary>
    internal static bool IsFocusTargetElsewhere(DependencyObject? target, DependencyObject view)
    {
        if (target is null or Window || IsSelfOrAncestor(view, target))
        {
            return false;
        }

        if (target is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.PasswordBox)
        {
            return true;
        }

        for (DependencyObject? current = target; current is not null; current = ParentOf(current))
        {
            if (current is SessionPaneControl pane)
            {
                return !IsSelfOrAncestor(pane, view);
            }
        }

        return false;
    }

    private static bool IsSelfOrAncestor(DependencyObject ancestor, DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element)
        => (element is Visual or Visual3D ? VisualTreeHelper.GetParent(element) : null)
            ?? LogicalTreeHelper.GetParent(element);
}
