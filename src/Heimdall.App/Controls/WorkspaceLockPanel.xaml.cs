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
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;

namespace Heimdall.App.Controls;

/// <summary>
/// The workspace lock card and, in a modal dialog, what hides the form under it while locked.
/// </summary>
/// <remarks>
/// The form is hidden and disabled, never the window: hiding a window ends its
/// <c>ShowDialog</c> loop, and everything typed in it is lost.
/// </remarks>
public partial class WorkspaceLockPanel : System.Windows.Controls.UserControl
{
    private static readonly DependencyProperty IsLockedProperty = DependencyProperty.Register(
        nameof(IsLocked),
        typeof(bool),
        typeof(WorkspaceLockPanel),
        new PropertyMetadata(false, OnIsLockedChanged));

    private FrameworkElement? _form;
    private Window? _hookedWindow;
    private IInputElement? _savedFocus;

    public WorkspaceLockPanel()
    {
        InitializeComponent();
        SetBinding(
            IsLockedProperty,
            new System.Windows.Data.Binding(nameof(ViewModels.MainViewModel.IsWorkspaceLocked))
            {
                FallbackValue = false
            });
        PasswordBoxRefocus.Attach(Card, PasswordBox, () => Window.GetWindow(this) is { IsActive: true });
    }

    /// <summary>Whether the panel is covering its window.</summary>
    internal bool IsLocked => (bool)GetValue(IsLockedProperty);

    /// <summary>
    /// Makes the panel cover <paramref name="form"/> while <paramref name="lockSource"/> says the
    /// workspace is locked, at once when it already is.
    /// </summary>
    /// <param name="form">The content the panel hides.</param>
    /// <param name="lockSource">The main view model; null leaves the panel out of the way.</param>
    internal void Attach(FrameworkElement form, object? lockSource)
    {
        _form = form;
        DataContext = lockSource;
    }

    /// <summary>
    /// Puts the focus in the password box. The keyboard follows only in the active window, so a
    /// panel never pulls another window forward.
    /// </summary>
    internal void FocusPassword()
    {
        if (Window.GetWindow(this) is not { } window)
        {
            return;
        }

        FocusManager.SetFocusedElement(window, PasswordBox);
        if (window.IsActive)
        {
            PasswordBox.Focus();
        }
    }

    private static void OnIsLockedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var panel = (WorkspaceLockPanel)sender;
        if ((bool)e.NewValue)
        {
            panel.Cover();
        }
        else
        {
            panel.Uncover();
        }
    }

    private void Cover()
    {
        Window? window = Window.GetWindow(this);
        if (_form is not null)
        {
            _savedFocus = window is null ? null : FocusManager.GetFocusedElement(window);
            CloseDropDowns(_form, []);
            if (Mouse.Captured is DependencyObject captured && IsUnder(_form, captured))
            {
                // Closes an open context menu of the form.
                Mouse.Capture(null);
            }

            _form.Visibility = Visibility.Hidden;
            _form.IsEnabled = false;
            if (window is not null)
            {
                _hookedWindow = window;
                window.PreviewKeyDown += OnWindowPreviewKeyDown;
                window.Activated += OnWindowActivated;
            }
        }

        Visibility = Visibility.Visible;
        FocusPassword();
    }

    private void Uncover()
    {
        PasswordBox.Clear();
        Visibility = Visibility.Collapsed;
        if (_hookedWindow is not null)
        {
            _hookedWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
            _hookedWindow.Activated -= OnWindowActivated;
            _hookedWindow = null;
        }

        if (_form is null)
        {
            return;
        }

        _form.ClearValue(VisibilityProperty);
        _form.ClearValue(IsEnabledProperty);
        RestoreFocus(_form);
        _savedFocus = null;
    }

    private void RestoreFocus(FrameworkElement form)
    {
        if (Window.GetWindow(this) is not { } window)
        {
            return;
        }

        if (_savedFocus is UIElement { IsVisible: true, IsEnabled: true } saved)
        {
            FocusManager.SetFocusedElement(window, saved);
            if (window.IsActive)
            {
                saved.Focus();
            }
        }
        else if (window.IsActive)
        {
            form.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    // A key that does not come from the card is taken, as on the main window: focus can stay on a
    // window whose form is hidden, and window-level bindings would still act on it.
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool fromPanel = e.OriginalSource is DependencyObject source && IsUnder(this, source);
        if (MainWindow.ShouldSwallowKeyWhileLocked(e.Key, e.SystemKey, fromPanel))
        {
            e.Handled = true;
            FocusPassword();
        }
    }

    // A file picker, a child message or a nested dialog closed over this window.
    private void OnWindowActivated(object? sender, EventArgs e) => FocusPassword();

    private static bool IsUnder(DependencyObject root, DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (ReferenceEquals(current, root))
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element)
    {
        DependencyObject? parent = element is Visual ? VisualTreeHelper.GetParent(element) : null;
        return parent
            ?? LogicalTreeHelper.GetParent(element)
            ?? (element as System.Windows.Controls.ContextMenu)?.PlacementTarget;
    }

    // Both trees: templated rows are only in the visual one, unloaded tabs only in the logical one.
    private static void CloseDropDowns(DependencyObject element, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(element))
        {
            return;
        }

        if (element is System.Windows.Controls.ComboBox { IsDropDownOpen: true } comboBox)
        {
            comboBox.SetCurrentValue(System.Windows.Controls.ComboBox.IsDropDownOpenProperty, false);
        }

        if (element is Visual)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                CloseDropDowns(VisualTreeHelper.GetChild(element, i), seen);
            }
        }

        foreach (object child in LogicalTreeHelper.GetChildren(element))
        {
            if (child is DependencyObject dependencyObject)
            {
                CloseDropDowns(dependencyObject, seen);
            }
        }
    }

    private void OnPasswordBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            FocusPassword();
        }
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitPassword();
            e.Handled = true;
        }
    }

    private void OnUnlockClick(object sender, RoutedEventArgs e) => SubmitPassword();

    private void SubmitPassword()
    {
        if (Card.DataContext is not VaultUnlockDialogViewModel viewModel)
        {
            return;
        }

        // Read via SecurePassword and marshal to a pinned char[]; the VM zeroes it.
        using var secure = PasswordBox.SecurePassword;
        char[] password = SecurePasswordHelper.ToChars(secure);
        PasswordBox.Clear();
        viewModel.UnlockCommand.Execute(password);
    }
}
