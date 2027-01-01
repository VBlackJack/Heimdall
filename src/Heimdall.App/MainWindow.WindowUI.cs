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
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using WinForms = System.Windows.Forms;

namespace Heimdall.App;

/// <summary>
/// Partial of <see cref="MainWindow"/> hosting the imperative window-UI
/// handlers that mutate named XAML elements: fullscreen toggle, sidebar
/// hide/show, tree scroll save/restore, and folder expand/collapse-all.
/// All transient state lives in the <c>_uiState</c> field
/// (<see cref="WindowUIState"/>); this file only contains the glue that
/// reads/writes that state and pokes the visual tree accordingly.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan FullscreenChromeAutoHideDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FullscreenChromeFadeDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan FullscreenChromeMousePollInterval = TimeSpan.FromMilliseconds(100);
    private const double FullscreenChromeRevealThresholdPx = 30;
    private const double FullscreenChromeRightMargin = 14;
    private const double FullscreenChromeTopMargin = 14;
    private const double FullscreenChromeEstimatedWidth = 50;
    private DispatcherTimer? _fullscreenChromeAutoHideTimer;
    private DispatcherTimer? _fullscreenChromeMousePollTimer;
    private System.Drawing.Point? _lastFullscreenMouseScreenPoint;
    private IDisposable? _lowLevelKeyboardHook;
    private bool _fullscreenChromeVisible;

    // ── Tree scroll save/restore ─────────────────────────────────────

    private void SaveTreeViewScrollPosition()
    {
        var sv = WindowUIState.FindScrollViewer(SessionTreeView);
        if (sv is not null)
        {
            _uiState.TreeScrollVerticalOffset = sv.VerticalOffset;
            _uiState.TreeScrollHorizontalOffset = sv.HorizontalOffset;
        }
    }

    private void RestoreTreeViewScrollPosition()
    {
        // Defer to allow the TreeView to re-render before restoring scroll position
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                var sv = WindowUIState.FindScrollViewer(SessionTreeView);
                if (sv is not null)
                {
                    sv.ScrollToVerticalOffset(_uiState.TreeScrollVerticalOffset);
                    sv.ScrollToHorizontalOffset(_uiState.TreeScrollHorizontalOffset);
                }
            }));
    }

    // ── Fullscreen toggle ────────────────────────────────────────────

    private void OnToggleFullscreenClick(object sender, RoutedEventArgs e)
    {
        ToggleFullscreen();
    }

    private void ToggleFullscreen()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (_uiState.IsFullscreen)
        {
            // Exit fullscreen
            ApplySidebarLayout(_uiState.ExitFullscreen());
            StopFullscreenChrome();
            NotifyEmbeddedViewsFullscreen(false);

            // Entering wrote local values, which win over the strip's style and its triggers.
            SessionTabControl.ClearValue(System.Windows.Controls.Control.PaddingProperty);
            SessionTabControl.ClearValue(FrameworkElement.MarginProperty);

            // Show toolbar, TreeView, status bar
            ToolbarRow.Height = new GridLength(WindowUIState.ToolbarHeight);
            StatusBarRow.Height = new GridLength(WindowUIState.StatusBarHeight);

            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _uiState.PreFullscreenState;
            if (_uiState.PreFullscreenState == WindowState.Normal)
            {
                Width = _uiState.PreFullscreenWidth;
                Height = _uiState.PreFullscreenHeight;
            }
        }
        else
        {
            // Enter fullscreen
            _uiState.PreFullscreenState = WindowState;
            _uiState.PreFullscreenWidth = ActualWidth;
            _uiState.PreFullscreenHeight = ActualHeight;
            ApplySidebarLayout(_uiState.EnterFullscreen(SessionTreeColumn.ActualWidth));

            // Hide toolbar, TreeView, status bar
            ToolbarRow.Height = new GridLength(0);
            StatusBarRow.Height = new GridLength(0);

            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            StartFullscreenChrome();

            // Hide session tab headers in fullscreen (session fills the screen)
            SessionTabControl.Padding = new Thickness(0);
            SessionTabControl.Margin = new Thickness(0);

            // Hide the session header bar inside embedded views
            NotifyEmbeddedViewsFullscreen(true);
        }

        // Either way, the banner follows the new state. It lives in its own layout row,
        // and one arriving late inserted a bar into a fullscreen session and resized the
        // live surface under it.
        vm.Update.IsSuppressedByFullscreen = _uiState.IsFullscreen;
    }

    private void NotifyEmbeddedViewsFullscreen(bool isFullscreen)
    {
        if (DataContext is not MainViewModel vm) return;
        EmbeddedFullscreenNotifier.Notify(vm.Connection.ActiveSessions, isFullscreen);

        // Hide/show entire tab strip by collapsing the TabPanel
        // Single session fullscreen = no tab bar needed
        bool hideTabStrip = isFullscreen && vm.Connection.ActiveSessions.Count <= 1;

        // The folder headers are a row of their own, outside the strip: they go with it.
        vm.Connection.IsTabStripHiddenInFullscreen = hideTabStrip;

        if (hideTabStrip)
        {
            SessionTabControl.Tag = "fullscreen-notabs";
            // Use a style that hides the header panel
            SessionTabControl.SetValue(System.Windows.Controls.Control.PaddingProperty, new Thickness(0));
            // Walk the visual tree to find and hide the TabPanel
            HideTabStripPanel(SessionTabControl, true);
        }
        else
        {
            SessionTabControl.Tag = null;
            HideTabStripPanel(SessionTabControl, false);
        }
    }

    private void OnExitFullscreenClick(object sender, RoutedEventArgs e)
    {
        if (_uiState.IsFullscreen) ToggleFullscreen();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool locked = IsWorkspaceLockedNow();
        if (locked
            && ShouldSwallowKeyWhileLocked(e.Key, e.SystemKey, IsInsideLockOverlay(e.OriginalSource)))
        {
            // Focus can stay behind the overlay (an idle lock fired while the window was inactive),
            // and the XAML key bindings and the context menu keys below do not go through the
            // shortcut service: the key is taken here, and focus goes back to the overlay.
            e.Handled = true;
            Mw_LockOverlayPasswordBox.Focus();
            return;
        }

        if (!ShouldRouteWindowPreviewKey(locked))
        {
            // Keys from the overlay and Alt+F4 keep reaching their target and must not fall through
            // to window-level context menu or fullscreen handlers while the workspace is locked.
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        bool isContextMenuKey = IsContextMenuKey(e, modifiers);
        if (isContextMenuKey
            && SessionTreeView.IsKeyboardFocusWithin
            && DataContext is MainViewModel contextMenuViewModel)
        {
            e.Handled = true;
            OpenTreeViewKeyboardContextMenu(contextMenuViewModel);
            return;
        }

        // The same keys on the tab strip open the tab's menu, which was mouse-only.
        if (isContextMenuKey
            && SessionTabControl.IsKeyboardFocusWithin
            && OpenSessionTabKeyboardContextMenu())
        {
            e.Handled = true;
            return;
        }

        // The palette is a popup whose keys tunnel through this window, its logical parent:
        // they are the palette's, Escape above all.
        if (IsCommandPaletteOpen())
        {
            return;
        }

        var action = ResolveWindowFullscreenShortcut(e.Key, modifiers, _uiState.IsFullscreen, locked);
        if (action == FullscreenShortcutAction.None)
        {
            return;
        }

        e.Handled = true;
        ApplyFullscreenShortcutAction(action);
    }

    /// <summary>
    /// Whether window-level preview handlers (context menu keys and fullscreen shortcuts) may run.
    /// </summary>
    internal static bool ShouldRouteWindowPreviewKey(bool isWorkspaceLocked) => !isWorkspaceLocked;

    /// <summary>
    /// Resolves fullscreen shortcuts for window preview key down, returning none while locked so
    /// overlay keys such as F11 and Escape never toggle fullscreen behind or through the overlay.
    /// </summary>
    internal static FullscreenShortcutAction ResolveWindowFullscreenShortcut(
        Key key,
        ModifierKeys modifiers,
        bool isFullscreen,
        bool isWorkspaceLocked)
        => ShouldRouteWindowPreviewKey(isWorkspaceLocked)
            ? FullscreenShortcutRouter.Resolve(key, modifiers, isFullscreen)
            : FullscreenShortcutAction.None;

    /// <summary>
    /// Whether a key pressed while the workspace is locked is taken away from its target.
    /// </summary>
    /// <param name="key">The key, <see cref="Key.System"/> for a key pressed with Alt.</param>
    /// <param name="systemKey">The real key when <paramref name="key"/> is <see cref="Key.System"/>.</param>
    /// <param name="sourceInsideOverlay">Whether the key comes from a control of the lock overlay.</param>
    /// <remarks>
    /// The overlay's own controls keep every key, so the password can be typed and submitted.
    /// Alt+F4 is never taken: exiting while locked is designed in, and the close path handles it.
    /// </remarks>
    internal static bool ShouldSwallowKeyWhileLocked(Key key, Key systemKey, bool sourceInsideOverlay)
    {
        if (sourceInsideOverlay)
        {
            return false;
        }

        return !(key == Key.System && systemKey == Key.F4);
    }

    private bool IsInsideLockOverlay(object? source)
        => source is DependencyObject element
            && (ReferenceEquals(element, Mw_LockOverlay) || Mw_LockOverlay.IsAncestorOf(element));

    /// <summary>
    /// True for the keys that open a context menu from the keyboard: Apps, and Shift+F10.
    /// </summary>
    /// <remarks>
    /// F10 is a system key: WPF reports it as <see cref="Key.System"/> with the real key in
    /// <see cref="KeyEventArgs.SystemKey"/>. Comparing <see cref="KeyEventArgs.Key"/> with F10
    /// therefore never matched, and Shift+F10 opened no menu, in the tree as on the tab strip.
    /// </remarks>
    internal static bool IsContextMenuKey(Key key, Key systemKey, ModifierKeys modifiers)
    {
        Key effective = key == Key.System ? systemKey : key;
        return effective == Key.Apps
            || (effective == Key.F10 && modifiers == ModifierKeys.Shift);
    }

    private static bool IsContextMenuKey(KeyEventArgs e, ModifierKeys modifiers)
        => IsContextMenuKey(e.Key, e.SystemKey, modifiers);

    private void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)
    {
        const int wmKeyDown = 0x0100;
        const int wmSysKeyDown = 0x0104;

        if (handled || (msg.message != wmKeyDown && msg.message != wmSysKeyDown) || IsWorkspaceLockedNow())
        {
            return;
        }

        var key = KeyInterop.KeyFromVirtualKey((int)msg.wParam);
        var modifiers = Keyboard.Modifiers;
        var action = FullscreenShortcutRouter.Resolve(key, modifiers, _uiState.IsFullscreen);
        if (action == FullscreenShortcutAction.None || !MainWindowOwnsFullscreenKeys())
        {
            return;
        }

        handled = true;
        Heimdall.Core.Logging.FileLogger.Info(
            $"MainWindow.ThreadPreprocessMessage intercepted key={key} fullscreen={_uiState.IsFullscreen} action={action} handled=true");

        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => ApplyFullscreenShortcutAction(action)));
    }

    // The hooks see the keys of every window of the process; only the main window goes full
    // screen. The palette popup leaves the main window active under it on some paths, so it is
    // tested on its own.
    private bool MainWindowOwnsFullscreenKeys() => IsActive && !IsCommandPaletteOpen();

    private bool IsCommandPaletteOpen() => GetMainVm()?.CommandPalette.IsOpen == true;

    private void ApplyFullscreenShortcutAction(FullscreenShortcutAction action)
    {
        switch (action)
        {
            case FullscreenShortcutAction.EnterFullscreen:
                if (!_uiState.IsFullscreen)
                {
                    ToggleFullscreen();
                }
                break;

            case FullscreenShortcutAction.ExitFullscreen:
                if (_uiState.IsFullscreen)
                {
                    ToggleFullscreen();
                }
                break;

            case FullscreenShortcutAction.ToggleFullscreen:
                ToggleFullscreen();
                break;
        }
    }

    private void OnFullscreenChromeMouseActivity(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_uiState.IsFullscreen)
        {
            return;
        }

        ShowFullscreenChrome(restartAutoHide: true);
    }

    private void StartFullscreenChrome()
    {
        StartFullscreenChromeMousePolling();
        ShowFullscreenChrome(restartAutoHide: true);
    }

    private void StopFullscreenChrome()
    {
        StopFullscreenChromeAutoHideTimer();
        StopFullscreenChromeMousePolling();
        _fullscreenChromeVisible = false;
        FullscreenChromePopup.IsOpen = false;
        FullscreenChromeRoot.Opacity = 0;
    }

    private void ShowFullscreenChrome(bool restartAutoHide)
    {
        UpdateFullscreenChromePlacement();

        if (!FullscreenChromePopup.IsOpen)
        {
            FullscreenChromeRoot.Opacity = 0;
            FullscreenChromePopup.IsOpen = true;
        }

        _fullscreenChromeVisible = true;
        AnimateFullscreenChromeOpacity(1, closeWhenDone: false);

        if (restartAutoHide)
        {
            RestartFullscreenChromeAutoHideTimer();
        }
    }

    private void HideFullscreenChrome()
    {
        if (!FullscreenChromePopup.IsOpen)
        {
            _fullscreenChromeVisible = false;
            return;
        }

        _fullscreenChromeVisible = false;
        AnimateFullscreenChromeOpacity(0, closeWhenDone: true);
    }

    private void InstallLowLevelKeyboardHook()
    {
        if (_lowLevelKeyboardHook is not null)
        {
            return;
        }

        try
        {
            // WH_KEYBOARD_LL is process-foreground filtered in the hook proc.
            // Some EDR/AV products flag low-level hooks; keeping the filter
            // strict prevents Heimdall from consuming keys in other apps.
            _lowLevelKeyboardHook = LowLevelKeyboardHook.Install(OnLowLevelKeyboardHookKeyDown);
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "LowLevelKeyboardHook install failed", ex);
        }
    }

    private void DisposeLowLevelKeyboardHook()
    {
        if (_lowLevelKeyboardHook is null)
        {
            return;
        }

        try
        {
            _lowLevelKeyboardHook.Dispose();
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "LowLevelKeyboardHook dispose failed", ex);
        }
        finally
        {
            _lowLevelKeyboardHook = null;
        }
    }

    private bool OnLowLevelKeyboardHookKeyDown(Key key, ModifierKeys modifiers)
    {
        // Nothing is routed by the hook while locked: the early return skips the direct Ctrl+K,
        // fullscreen, and global shortcut paths below, and returning false only passes the key on
        // to its target. WPF controls in this window still hit
        // OnWindowPreviewKeyDown; an out-of-process WebView2 surface keeps its keystrokes in
        // the browser process and never raises WPF PreviewKeyDown (see the Ctrl+L note below).
        if (IsWorkspaceLockedNow())
        {
            return false;
        }

        FullscreenShortcutAction action = FullscreenShortcutRouter.Resolve(key, modifiers, _uiState.IsFullscreen);
        if (action == FullscreenShortcutAction.None)
        {
            if (IsActive && LowLevelGlobalShortcutRouter.ShouldRoute(key, modifiers))
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() => _keyboardShortcutService.TryHandle(key, modifiers)));
                return true;
            }

            if (IsActive
                && LowLevelGlobalShortcutRouter.ShouldRouteUnlessRdpFocused(key, modifiers)
                && !RdpKeyboardEscapeHook.IsRegisteredRdpViewFocused())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() => _keyboardShortcutService.TryHandle(key, modifiers)));
                return true;
            }

            if (key == Key.K
                && modifiers == ModifierKeys.Control
                && RdpKeyboardEscapeHook.IsRegisteredRdpViewFocused())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(OpenCommandPalette));
                return true;
            }

            // Ctrl+L: lock the workspace even while an embedded terminal/RDP/VNC surface
            // owns focus. WebView2 runs out-of-process (its keystrokes never reach the UI
            // thread's message pump) and a shell binds Ctrl+L to "clear screen", so neither
            // the bubbling KeyDown nor OnThreadPreprocessMessage sees it. The low-level hook
            // does. Absorb it (return true) so the surface does not also act on it. Gated on
            // IsActive so Ctrl+L is never intercepted while Heimdall is in the background.
            if (key == Key.L
                && modifiers == ModifierKeys.Control
                && IsActive
                && GetMainVm()?.LockWorkspaceCommand is { } lockCommand
                && lockCommand.CanExecute(null))
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() => lockCommand.Execute(null)));
                return true;
            }

            return false;
        }

        // A dialog, a detached session or the palette keeps its Escape and F11.
        if (!MainWindowOwnsFullscreenKeys())
        {
            return false;
        }

        Heimdall.Core.Logging.FileLogger.Info(
            $"LowLevelKeyboardHook intercepted key={key} modifiers={modifiers} fullscreen={_uiState.IsFullscreen} action={action} absorbed=true");

        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => ApplyFullscreenShortcutAction(action)));
        return true;
    }

    private void AnimateFullscreenChromeOpacity(double targetOpacity, bool closeWhenDone)
    {
        var animation = new DoubleAnimation(targetOpacity, FullscreenChromeFadeDuration)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };

        if (closeWhenDone)
        {
            animation.Completed += (_, _) =>
            {
                if (!_fullscreenChromeVisible)
                {
                    FullscreenChromePopup.IsOpen = false;
                }
            };
        }

        FullscreenChromeRoot.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    private void RestartFullscreenChromeAutoHideTimer()
    {
        StopFullscreenChromeAutoHideTimer();
        _fullscreenChromeAutoHideTimer = new DispatcherTimer(
            FullscreenChromeAutoHideDelay,
            DispatcherPriority.Background,
            OnFullscreenChromeAutoHideTick,
            Dispatcher);
        _fullscreenChromeAutoHideTimer.Start();
    }

    private void StopFullscreenChromeAutoHideTimer()
    {
        if (_fullscreenChromeAutoHideTimer is null)
        {
            return;
        }

        _fullscreenChromeAutoHideTimer.Stop();
        _fullscreenChromeAutoHideTimer.Tick -= OnFullscreenChromeAutoHideTick;
        _fullscreenChromeAutoHideTimer = null;
    }

    private void OnFullscreenChromeAutoHideTick(object? sender, EventArgs e)
    {
        StopFullscreenChromeAutoHideTimer();
        if (_uiState.IsFullscreen)
        {
            HideFullscreenChrome();
        }
    }

    private void StartFullscreenChromeMousePolling()
    {
        if (_fullscreenChromeMousePollTimer is not null)
        {
            return;
        }

        _lastFullscreenMouseScreenPoint = WinForms.Control.MousePosition;
        _fullscreenChromeMousePollTimer = new DispatcherTimer(
            FullscreenChromeMousePollInterval,
            DispatcherPriority.Background,
            OnFullscreenChromeMousePollTick,
            Dispatcher);
        _fullscreenChromeMousePollTimer.Start();
    }

    private void StopFullscreenChromeMousePolling()
    {
        if (_fullscreenChromeMousePollTimer is null)
        {
            return;
        }

        _fullscreenChromeMousePollTimer.Stop();
        _fullscreenChromeMousePollTimer.Tick -= OnFullscreenChromeMousePollTick;
        _fullscreenChromeMousePollTimer = null;
        _lastFullscreenMouseScreenPoint = null;
    }

    private void OnFullscreenChromeMousePollTick(object? sender, EventArgs e)
    {
        if (!_uiState.IsFullscreen)
        {
            StopFullscreenChrome();
            return;
        }

        var current = WinForms.Control.MousePosition;
        if (_lastFullscreenMouseScreenPoint is { } previous
            && previous != current
            && _fullscreenChromeVisible)
        {
            RestartFullscreenChromeAutoHideTimer();
        }

        _lastFullscreenMouseScreenPoint = current;

        if (IsPointerNearFullscreenTopEdge(current))
        {
            ShowFullscreenChrome(restartAutoHide: true);
        }
    }

    private bool IsPointerNearFullscreenTopEdge(System.Drawing.Point screenPoint)
    {
        var topLeft = PointToScreen(new System.Windows.Point(0, 0));
        var bottomRight = PointToScreen(new System.Windows.Point(ActualWidth, ActualHeight));

        return screenPoint.X >= topLeft.X
            && screenPoint.X <= bottomRight.X
            && screenPoint.Y >= topLeft.Y
            && screenPoint.Y <= topLeft.Y + FullscreenChromeRevealThresholdPx;
    }

    private void UpdateFullscreenChromePlacement()
    {
        FullscreenChromePopup.HorizontalOffset = Math.Max(
            FullscreenChromeRightMargin,
            ActualWidth - FullscreenChromeEstimatedWidth - FullscreenChromeRightMargin);
        FullscreenChromePopup.VerticalOffset = FullscreenChromeTopMargin;
    }

    // ── Sidebar toggle ───────────────────────────────────────────────

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar()
    {
        ApplySidebarLayout(_uiState.ToggleSidebar(SessionTreeColumn.ActualWidth));
    }

    private void ApplySidebarLayout(SidebarLayoutProjection layout)
    {
        ApplySidebarLayout(
            layout,
            SessionTreeColumn,
            SplitterColumn,
            ShowSidebarButton);
    }

    internal static void ApplySidebarLayout(
        SidebarLayoutProjection layout,
        ColumnDefinition sessionTreeColumn,
        ColumnDefinition splitterColumn,
        Button showSidebarButton)
    {
        if (layout.IsVisible)
        {
            sessionTreeColumn.MinWidth = WindowUIState.MinSidebarWidth;
            sessionTreeColumn.MaxWidth = WindowUIState.MaxSidebarWidth;
            sessionTreeColumn.Width = new GridLength(layout.Width);
            splitterColumn.Width = GridLength.Auto;
        }
        else
        {
            sessionTreeColumn.MinWidth = 0;
            sessionTreeColumn.MaxWidth = 0;
            sessionTreeColumn.Width = new GridLength(0);
            splitterColumn.Width = new GridLength(0);
        }

        showSidebarButton.Visibility = layout.ShowRestoreButton
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ── Folder expand/collapse all ───────────────────────────────────

    private void OnExpandAllClick(object sender, RoutedEventArgs e)
    {
        SetAllFoldersExpanded(true);
    }

    private void OnCollapseAllClick(object sender, RoutedEventArgs e)
    {
        SetAllFoldersExpanded(false);
    }

    // The entry that opens the kept edits reads its availability when the menu opens, so an edit
    // kept since the last time cannot leave the entry greyed out.
    private void OnSidebarOverflowMenuOpened(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.RefreshRecoveredEditsAvailability();
        }
    }

    private void SetAllFoldersExpanded(bool expanded)
    {
        if (DataContext is not MainViewModel vm) return;

        foreach (var folder in vm.ServerList.GroupedServers)
        {
            WindowUIState.SetFolderExpandedRecursive(folder, expanded);
        }
    }
}
