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

namespace Heimdall.App.Behaviors;

/// <summary>
/// Makes a window's access keys (the underscore labels such as "_Disconnect") answer to Alt plus the
/// letter only. WPF's access key manager treats a plain character that no element handled as if Alt
/// were held, so with a button focused, typing "d" would press "_Disconnect" and cut a session with
/// no question asked. Setting <see cref="RequireAltProperty"/> on a window marks the plain character
/// handled before the manager sees it.
/// </summary>
/// <remarks>
/// <para>
/// Kept apart from <c>CoreCompatibilityPreferences.IsAltKeyRequiredInAccessKeyDefaultScope</c>, which
/// was considered and rejected: it also disables IsDefault and IsCancel (Enter and Escape) in every
/// window of the process, and it cannot be changed once WPF has read it.
/// </para>
/// <para>
/// The gate is set on the main and the floating session windows only, never on a dialog or the
/// splash, where a plain letter on a focused button stays a shortcut. Text typed into a text box is
/// handled by the box before it reaches the window, so it is not affected. A fallback on
/// <c>AccessKeyManager.AccessKeyPressed</c> would have to exempt the Enter and Escape keys
/// and clear the target; it was not needed.
/// </para>
/// </remarks>
public static class AccessKeyAltGateBehavior
{
    /// <summary>True on a window whose access keys need Alt.</summary>
    public static readonly DependencyProperty RequireAltProperty =
        DependencyProperty.RegisterAttached(
            "RequireAlt",
            typeof(bool),
            typeof(AccessKeyAltGateBehavior),
            new PropertyMetadata(false, OnRequireAltChanged));

    public static void SetRequireAlt(DependencyObject element, bool value) =>
        element.SetValue(RequireAltProperty, value);

    public static bool GetRequireAlt(DependencyObject element) =>
        (bool)element.GetValue(RequireAltProperty);

    /// <summary>
    /// Decides whether a text input event must be swallowed. Alt counts as held only when Control is
    /// not also down, because AltGr reports both and is a plain character key on many layouts. A
    /// control character (Enter, Escape) is never swallowed, so IsDefault and IsCancel keep working.
    /// </summary>
    /// <param name="text">The text of the event; empty for an Alt combination.</param>
    /// <param name="systemText">The text of an Alt combination; empty for plain typing.</param>
    /// <param name="modifiers">The modifier keys down when the event was raised.</param>
    /// <param name="sourceIsWindowRooted">False when the focused element lives in a popup or a menu.</param>
    internal static bool ShouldSwallow(
        string? text, string? systemText, ModifierKeys modifiers, bool sourceIsWindowRooted)
    {
        if (!sourceIsWindowRooted || string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(systemText))
        {
            return false;
        }

        bool altHeld = (modifiers & (ModifierKeys.Alt | ModifierKeys.Control)) == ModifierKeys.Alt;
        return !altHeld && !char.IsControl(text[0]);
    }

    private static void OnRequireAltChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        if (dependencyObject is not Window window)
        {
            return;
        }

        window.RemoveHandler(TextCompositionManager.TextInputEvent, (TextCompositionEventHandler)OnTextInput);
        if (eventArgs.NewValue is true)
        {
            window.AddHandler(TextCompositionManager.TextInputEvent, (TextCompositionEventHandler)OnTextInput);
        }
    }

    private static void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Handled || sender is not Window window)
        {
            return;
        }

        // A focusable content element (a hyperlink) is not a visual, so the root comes from the
        // presentation source; a popup or a menu has a source of its own, whose root is not the window.
        bool sourceIsWindowRooted = e.OriginalSource is DependencyObject source
            && ReferenceEquals(PresentationSource.FromDependencyObject(source)?.RootVisual, window);

        if (ShouldSwallow(e.Text, e.SystemText, Keyboard.Modifiers, sourceIsWindowRooted))
        {
            e.Handled = true;
        }
    }
}
