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

using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.Theming;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace Heimdall.App;

/// <summary>
/// Partial of <see cref="MainWindow"/> hosting the session
/// <see cref="TreeView"/> interaction handlers: selection, double-click,
/// right-click pre-selection, keyboard context menu, and drag-drop between
/// folders or to the no-group root target. Transient state lives in the <c>_treeState</c> field
/// (<see cref="TreeInteractionState"/>) and, for the selection warm-up alone, in
/// <c>_dnsWarmupGate</c> and <c>_dnsWarmupCancellation</c>; this file only contains the WPF
/// event handlers that mutate that state and poke the named XAML elements
/// (<c>SessionTreeView</c>, <c>SessionTreeNoGroupDropZone</c>). Both detail panes, their
/// visibility and their texts, are bound to the view model and never written here.
/// </summary>
public partial class MainWindow
{
    /// <summary>The tree row template's part that holds a row's header, children excluded.</summary>
    private const string TreeRowHeaderPartName = "SelectionBorder";

    private readonly DnsWarmupGate _dnsWarmupGate = new();
    private readonly DnsWarmupCancellation _dnsWarmupCancellation = new();
    private IInlineRenameNode? _inlineRenameNode;
    private bool _inlineRenameCommitInProgress;

    // ── Keyboard context menu (Apps / Shift+F10) ─────────────────────

    /// <summary>
    /// Opens the TreeView context menu via keyboard (Shift+F10 or Apps key).
    /// Positions the menu at the focused TreeViewItem rather than at the mouse cursor.
    /// </summary>
    private void OpenTreeViewKeyboardContextMenu(MainViewModel vm)
    {
        if (!SessionTreeView.IsKeyboardFocusWithin)
        {
            return;
        }

        TreeViewItem? focusedContainer = TreeInteractionState.FindFocusedTreeViewItem(
            SessionTreeView,
            Keyboard.FocusedElement as DependencyObject);
        object? focusedTarget = focusedContainer?.DataContext;

        // A focused folder must win because folders are deliberately not selected.
        // Preserve the existing bulk action menu when focus remains on a selected server.
        object? target = TreeInteractionState.ResolveKeyboardContextTarget(
            focusedTarget,
            vm.ServerList.CreateBulkSelectionContext(),
            SessionTreeView.SelectedItem);
        var menu = _contextMenuFactory.CreateTreeContextMenu(target, vm, this);

        // Try to position the menu at the selected item's location
        var placementTarget = target is BulkSelectionContext bulkContext
            ? (object?)bulkContext.Primary ?? vm.ServerList.SelectedServer
            : target;
        var container = ReferenceEquals(placementTarget, focusedTarget)
            ? focusedContainer
            : GetOrRealizeSessionTreeItem(placementTarget);
        if (container is not null)
        {
            menu.PlacementTarget = container;
            menu.Placement = PlacementMode.Bottom;
        }
        else
        {
            menu.PlacementTarget = SessionTreeView;
            menu.Placement = PlacementMode.Center;
        }

        SessionTreeView.ContextMenu = menu;
        menu.IsOpen = true;
    }

    // ── Selection + detail panel switch ──────────────────────────────

    /// <summary>
    /// Handles TreeView selection changes. Only updates the ViewModel when a
    /// server item (leaf node) is selected, ignoring group node selections.
    /// </summary>
    private void OnTreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var preserveMultiSelection = _treeState.SuppressSelectedItemSync
            || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.None;
        _treeState.SuppressSelectedItemSync = false;

        if (sender is TreeView treeView
            && ShouldClearNativeSelection(preserveMultiSelection, e.NewValue, vm.ServerList.SelectedItems.Contains))
        {
            // The native flag comes off; focus stays where WPF put it.
            TreeViewItem? container = TreeInteractionState.FindTreeViewItemContainer(treeView, e.NewValue);
            if (container is not null)
            {
                ClearNativeSelection(container, e.NewValue);
            }
        }

        if (!preserveMultiSelection && e.NewValue is ServerItemViewModel server)
        {
            vm.ServerList.SelectSingle(server);
            ShowTreeSelection(vm, server);
            return;
        }

        ShowTreeSelection(vm, vm.ServerList.SelectedServer);
    }

    /// <summary>
    /// Moves the folder cursor mark to the row that has just taken keyboard focus, so the folder
    /// stays marked after focus leaves the tree.
    /// </summary>
    private void OnSessionTreeViewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        object? focusedNode = FindAncestor<TreeViewItem>(e.NewFocus as DependencyObject)?.DataContext;
        if (DataContext is MainViewModel vm)
        {
            MoveFolderCursorAndPanel(_treeState, vm.ServerList, focusedNode);
        }
        else
        {
            _treeState.MoveFolderCursor(focusedNode);
        }
    }

    /// <summary>
    /// Moves the folder cursor mark, and hands the properties panel to the folder when the mark
    /// moved onto one or off one.
    /// </summary>
    /// <remarks>
    /// Only a move counts. Focus comes back to the row that already has the mark after a dialog,
    /// a context menu or a switch to another window; handing the folder over then took the panel
    /// away from a selection made since, though the user never touched the folder.
    /// </remarks>
    /// <param name="state">The tree's interaction state, which owns the mark.</param>
    /// <param name="serverList">The list whose panel follows the folder.</param>
    /// <param name="focusedNode">The data context of the row that took keyboard focus, or
    /// <see langword="null"/> when focus is outside any row.</param>
    internal static void MoveFolderCursorAndPanel(
        TreeInteractionState state,
        ServerListViewModel serverList,
        object? focusedNode)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(serverList);

        if (state.MoveFolderCursor(focusedNode))
        {
            serverList.PropertiesFolder = state.CursorFolder;
        }
    }

    /// <summary>
    /// Decides whether the row WPF has just selected must have its native flag cleared.
    /// </summary>
    /// <remarks>
    /// Folders are never selected, so theirs always comes off. A session row comes off when a
    /// modifier gesture is preserving the multi-selection and the row is not part of it: WPF
    /// selects whatever it focuses, so Ctrl+Down walked the focus onto a row and dressed it as
    /// selected while the selection the modifier was protecting sat elsewhere - the same orphan
    /// Ctrl+click used to leave. Enter already refused such a row; now it does not look selected
    /// either.
    /// </remarks>
    /// <param name="preserveMultiSelection">Whether the change arrived under a modifier or a suppressed sync.</param>
    /// <param name="newValue">The item WPF has just selected.</param>
    /// <param name="isSelected">Reports whether a session belongs to the view model's selection.</param>
    internal static bool ShouldClearNativeSelection(
        bool preserveMultiSelection,
        object? newValue,
        Func<ServerItemViewModel, bool> isSelected)
    {
        ArgumentNullException.ThrowIfNull(isSelected);

        if (newValue is FolderViewModel)
        {
            return true;
        }

        return preserveMultiSelection
            && newValue is ServerItemViewModel server
            && !isSelected(server);
    }

    /// <summary>
    /// Takes WPF's native selected flag off a row it has just selected.
    /// </summary>
    /// <remarks>
    /// A folder is selected natively by WPF itself while it collapses over a selected descendant
    /// (<c>TreeView.HandleSelectionAndCollapsed</c>) when keyboard focus sits inside the natively
    /// selected session row below it, and WPF reads its own selected container again right after
    /// raising the change. Clearing the flag inside that notification leaves it null:
    /// WPF throws a <see cref="NullReferenceException"/>, the binding update that carried the
    /// chevron press swallows it, and the folder row never applies its collapsed state, so the
    /// arrow turns while the sessions stay on screen. A folder's flag therefore comes off once the
    /// notification has returned.
    /// </remarks>
    /// <param name="container">The row WPF has just selected.</param>
    /// <param name="selectedItem">The item the row stands for.</param>
    internal static void ClearNativeSelection(TreeViewItem container, object? selectedItem)
    {
        ArgumentNullException.ThrowIfNull(container);

        if (selectedItem is not FolderViewModel)
        {
            container.IsSelected = false;
            return;
        }

        _ = container.Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(() =>
            {
                if (ReferenceEquals(container.DataContext, selectedItem))
                {
                    container.IsSelected = false;
                }
            }));
    }

    /// <summary>
    /// Selects a session from code: the view model first, then WPF's own row flag with the sync
    /// suppressed.
    /// </summary>
    /// <remarks>
    /// Setting the native flag alone left the decision to the selection-changed handler, which
    /// reads the modifier keys: a reveal deferred to the dispatcher while Ctrl was still down from
    /// the gesture that asked for it was taken for a multi-selection gesture, and the view model
    /// never learned of the selection. Selecting the view model here and suppressing the sync
    /// makes the outcome the same whatever is held down when the deferred action runs.
    /// </remarks>
    internal static void SelectRowProgrammatically(
        TreeInteractionState treeState,
        TreeViewItem container,
        ServerItemViewModel server,
        Action<ServerItemViewModel> selectSingle)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(selectSingle);

        selectSingle(server);
        treeState.SuppressSelectedItemSync = true;
        try
        {
            container.IsSelected = true;
        }
        finally
        {
            treeState.SuppressSelectedItemSync = false;
        }
    }

    // ── Activation (double-click / Enter) → connect / open tool ──────

    /// <summary>
    /// Handles double-click on a server item in the TreeView to initiate a connection.
    /// Ensures only server leaf nodes trigger a connection (not group headers).
    /// </summary>
    private void OnTreeViewDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
            return;
        }

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        TreeViewItem? hitContainer = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        ServerItemViewModel? server = ResolveTreeDoubleClickServer(hitContainer?.DataContext);
        if (server is null) return;

        ApplyTreeActivation(
            server,
            target => OpenSessionTreeToolTab(vm, target),
            target => ConnectSessionTreeServer(vm, target));
    }

    /// <summary>
    /// Resolves a double-click target only when the hit container is a server.
    /// </summary>
    /// <remarks>
    /// The globally selected server is deliberately not an input: a double-click on a folder used
    /// to connect whichever server was selected elsewhere, and keeping the selection out of the
    /// signature is what makes that mistake impossible to reintroduce.
    /// </remarks>
    /// <param name="hitTarget">The data context of the container under the pointer.</param>
    /// <returns>The hit server, or <see langword="null"/> for any other target.</returns>
    internal static ServerItemViewModel? ResolveTreeDoubleClickServer(object? hitTarget)
    {
        return hitTarget as ServerItemViewModel;
    }

    /// <summary>
    /// Resolves the session an activation key press acts on, without reading global keyboard state.
    /// </summary>
    /// <param name="key">The key raised by the sessions tree.</param>
    /// <param name="modifiers">The exact modifier combination for the gesture.</param>
    /// <param name="isInlineRenameEditorSource">Whether the event originated inside the rename editor.</param>
    /// <param name="isRepeat">Whether the key press comes from keyboard auto-repeat.</param>
    /// <param name="focusedNode">The data context of the container owning keyboard focus.</param>
    /// <param name="selectedItem">The tree's native selection, used only when nothing holds focus.</param>
    /// <param name="isSelected">Reports whether a session belongs to the current selection.</param>
    /// <returns>The session to activate, or <see langword="null"/> when the gesture does nothing.</returns>
    internal static ServerItemViewModel? ResolveTreeActivationTarget(
        Key key,
        ModifierKeys modifiers,
        bool isInlineRenameEditorSource,
        bool isRepeat,
        object? focusedNode,
        object? selectedItem,
        Func<ServerItemViewModel, bool> isSelected)
    {
        ArgumentNullException.ThrowIfNull(isSelected);

        if (key != Key.Enter || modifiers != ModifierKeys.None || isInlineRenameEditorSource)
        {
            return null;
        }

        // A held Enter repeats about thirty times a second. Connecting absorbs that through
        // ConnectCommand.CanExecute, but the tool branch reaches AddSession, which counts
        // nothing and caps nothing, so one held key would fill the workspace with tabs.
        if (isRepeat)
        {
            return null;
        }

        // The fallback is on the node, not on the cast: focus parked on a folder
        // must resolve to nothing rather than activate a server selected elsewhere.
        if ((focusedNode ?? selectedItem) is not ServerItemViewModel candidate)
        {
            return null;
        }

        // Ctrl+Space and Ctrl+click leave keyboard focus on the row they have just removed
        // from the selection, so the focused row is not always the highlighted one. The help
        // this gesture exists to honour promises the selected server, never the focused one.
        return isSelected(candidate) ? candidate : null;
    }

    /// <summary>
    /// Resolves the folder an Enter press opens or closes, without reading global keyboard state.
    /// </summary>
    /// <remarks>
    /// Left and Right Arrow already do this; Enter is what every other tree does with a folder,
    /// and what a user who has not read the help tries first. The same guards as the session
    /// activation apply: no modifier, not from the rename editor, and not from auto-repeat, which
    /// would flap the branch thirty times a second.
    /// </remarks>
    /// <param name="key">The key raised by the sessions tree.</param>
    /// <param name="modifiers">The exact modifier combination for the gesture.</param>
    /// <param name="isInlineRenameEditorSource">Whether the event originated inside the rename editor.</param>
    /// <param name="isRepeat">Whether the key press comes from keyboard auto-repeat.</param>
    /// <param name="focusedNode">The data context of the container owning keyboard focus.</param>
    /// <returns>The folder to toggle, or <see langword="null"/> when the gesture is not a folder toggle.</returns>
    internal static FolderViewModel? ResolveTreeFolderActivation(
        Key key,
        ModifierKeys modifiers,
        bool isInlineRenameEditorSource,
        bool isRepeat,
        object? focusedNode)
    {
        if (key != Key.Enter || modifiers != ModifierKeys.None || isInlineRenameEditorSource || isRepeat)
        {
            return null;
        }

        return focusedNode as FolderViewModel;
    }

    /// <summary>
    /// Routes a resolved activation target to the tool tab or to the connect command.
    /// </summary>
    /// <param name="server">The session to activate, or null when the gesture resolved to nothing.</param>
    /// <param name="openTool">Opens the tool tab for a tool session.</param>
    /// <param name="connect">Connects a remote session.</param>
    /// <returns>True when the gesture acted and must be consumed.</returns>
    internal static bool ApplyTreeActivation(
        ServerItemViewModel? server,
        Action<ServerItemViewModel> openTool,
        Action<ServerItemViewModel> connect)
    {
        if (server is null)
        {
            return false;
        }

        if (ConnectionTypeCatalog.IsToolConnectionType(server.ConnectionType))
        {
            openTool(server);
        }
        else
        {
            connect(server);
        }

        return true;
    }

    private static void OpenSessionTreeToolTab(MainViewModel vm, ServerItemViewModel server)
    {
        var toolId = ConnectionTypeCatalog.StripToolPrefix(server.ConnectionType);
        var context = Services.ToolEntryContextFactory.ForTreeEntry(server);
        _ = vm.OpenToolTabAsync(toolId, server.DisplayName, context);
    }

    private static void ConnectSessionTreeServer(MainViewModel vm, ServerItemViewModel server)
    {
        // ConnectAsync disallows concurrent execution, so CanExecute is false while a
        // connect is already in flight; asking first keeps a second activation, from the
        // tree or from anywhere else, from restarting a connection that is under way.
        if (vm.ServerList.ConnectCommand.CanExecute(server))
        {
            vm.ServerList.ConnectCommand.Execute(server);
        }
    }

    private void OnSessionTreeViewItemPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is not MainViewModel vm || sender is not TreeViewItem treeViewItem)
        {
            return;
        }

        if (treeViewItem.DataContext is not ServerItemViewModel server)
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        (bool toggle, bool extend, bool additive) = ResolveTreePointerSelection(modifiers);
        if (additive)
        {
            ApplyTreeRangePress(_treeState, treeViewItem, () => vm.ServerList.AddSelectionRangeTo(server));
            ShowTreeSelection(vm, vm.ServerList.SelectedServer);
            e.Handled = true;
            return;
        }

        if (toggle)
        {
            vm.ServerList.ToggleSelection(server);
            SynchronizeNativeTreeSelection(
                _treeState,
                treeViewItem);
            ShowTreeSelection(vm, vm.ServerList.SelectedServer);
            e.Handled = true;
            return;
        }

        if (extend)
        {
            ApplyTreeRangePress(_treeState, treeViewItem, () => vm.ServerList.ExtendSelectionTo(server));
            ShowTreeSelection(vm, vm.ServerList.SelectedServer);
            e.Handled = true;
            return;
        }

        bool deferSelection = vm.ServerList.ShouldDeferSingleSelection(server);
        _treeState.RecordPointerPress(server, !deferSelection, e.ClickCount);
        if (ApplyTreePlainPress(
                _treeState,
                server,
                deferSelection,
                vm.ServerList.SelectSingle))
        {
            // Consumed so the native TreeView never moves its selection onto the row: doing so
            // raises SelectedItemChanged, whose unsuppressed branch is the SelectSingle this press
            // has just decided against. Focus still has to land on the row, which is exactly what
            // the Ctrl-toggle path already does.
            SynchronizeNativeTreeSelection(_treeState, treeViewItem);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Applies a Shift or Ctrl+Shift range press, then puts focus on the pressed row without
    /// letting that focus rewrite the selection the range has just made.
    /// </summary>
    /// <param name="treeState">The transient TreeView interaction state.</param>
    /// <param name="pressedContainer">The row under the pointer.</param>
    /// <param name="applyRange">Extends or adds the range in the view model.</param>
    internal static void ApplyTreeRangePress(
        TreeInteractionState treeState,
        TreeViewItem pressedContainer,
        Action applyRange)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(pressedContainer);
        ArgumentNullException.ThrowIfNull(applyRange);

        // The flag used to be set and left for the selection-changed handler to clear. Focusing
        // the row that already has focus raises no selection change, so nothing cleared it, and
        // the next genuine click was taken for a modifier gesture and swallowed.
        treeState.SuppressSelectedItemSync = true;
        try
        {
            applyRange();
            pressedContainer.Focus();
        }
        finally
        {
            treeState.SuppressSelectedItemSync = false;
        }
    }

    /// <summary>
    /// Focuses the row a right-click lands on before its context menu opens.
    /// </summary>
    /// <param name="treeState">The transient TreeView interaction state.</param>
    /// <param name="container">The row under the pointer.</param>
    /// <param name="opensBulkMenu">Whether the row belongs to a multi-selection the menu will act on.</param>
    internal static void FocusRowForContextMenu(
        TreeInteractionState treeState,
        TreeViewItem container,
        bool opensBulkMenu)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(container);

        if (!opensBulkMenu)
        {
            // Outside a multi-selection a right-click selects the row, which is what WPF's own
            // focus-then-select does through the selection sync.
            container.Focus();
            return;
        }

        // A row of the multi-selection that lacks keyboard focus is not WPF's selected row:
        // focusing it selects it, and an unsuppressed sync collapses the selection onto it
        // before the bulk menu the right-click asked for can open.
        treeState.SuppressSelectedItemSync = true;
        try
        {
            container.Focus();
        }
        finally
        {
            treeState.SuppressSelectedItemSync = false;
        }
    }

    /// <summary>
    /// The status line a Delete press on a folder shows, or <see langword="null"/> when the press
    /// is not one the tree refuses.
    /// </summary>
    /// <param name="focusedNode">The data context of the container owning keyboard focus.</param>
    /// <param name="localize">Resolves a locale key.</param>
    internal static string? DescribeRefusedTreeDeletion(object? focusedNode, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(localize);
        return focusedNode is FolderViewModel
            ? string.Format(localize("TreeStatusDeleteFolderHint"), localize("TreeCtxDeleteGroup"))
            : null;
    }

    /// <summary>
    /// Decides what a plain, unmodified press on a session row does.
    /// </summary>
    /// <remarks>
    /// Pressing a row that is one of several selected ones used to collapse the selection there and
    /// then, so a drag begun from that press carried a single session and the other seven were
    /// silently left behind. The press now defers, and the release applies the same single
    /// selection it always did. Only presses that land inside a multi-selection are deferred: a
    /// press anywhere else selects on the way down exactly as before, which is what keeps the
    /// detail panel, the DNS warm-up and the double-click path on their existing timing.
    /// </remarks>
    /// <param name="treeState">The transient TreeView interaction state.</param>
    /// <param name="pressedServer">The session under the pointer.</param>
    /// <param name="deferSelection">Whether the press lands inside a multi-selection.</param>
    /// <param name="selectSingle">Replaces the selection with a single session.</param>
    /// <returns>True when the press must be consumed and the selection left for the release.</returns>
    internal static bool ApplyTreePlainPress(
        TreeInteractionState treeState,
        ServerItemViewModel pressedServer,
        bool deferSelection,
        Action<ServerItemViewModel> selectSingle)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(pressedServer);
        ArgumentNullException.ThrowIfNull(selectSingle);

        if (deferSelection)
        {
            treeState.DeferSingleSelection(pressedServer);
            return true;
        }

        treeState.SuppressSelectedItemSync = false;
        selectSingle(pressedServer);
        return false;
    }

    /// <summary>
    /// Applies the selection a press deferred, once the button comes back up over the tree.
    /// </summary>
    private void OnSessionTreeViewPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // A click on a folder hands the properties panel to it even when the folder already had
        // the cursor mark, which focus alone would not do.
        if (DataContext is MainViewModel clickVm
            && FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext is FolderViewModel clicked)
        {
            clickVm.ServerList.PropertiesFolder = clicked;
        }

        ApplyTreeClickActivation(e);

        if (DataContext is not MainViewModel vm
            || !_treeState.TryTakeDeferredSingleSelection(out ServerItemViewModel? server)
            || server is null)
        {
            return;
        }

        vm.ServerList.SelectSingle(server);

        // The press was consumed, so the native selection never followed the pointer. Put it on the
        // row now - Enter, F2 and the keyboard context menu all fall back to TreeView.SelectedItem -
        // with the sync suppressed, because the view model has just been told and letting the
        // notification answer again would reroute the decision through whichever modifier keys
        // happen to be held down at release time.
        TreeViewItem? container = GetOrRealizeSessionTreeItem(server);
        if (container is not null)
        {
            _treeState.SuppressSelectedItemSync = true;
            try
            {
                container.IsSelected = true;
            }
            finally
            {
                _treeState.SuppressSelectedItemSync = false;
            }
        }

        ShowTreeSelection(vm, server);
    }

    /// <summary>
    /// A press whose release can no longer reach the tree must not complete into a click later.
    /// </summary>
    private void OnSessionTreeViewPointerLost(object sender, System.Windows.Input.MouseEventArgs e)
        => _treeState.ClearPointerPress();

    /// <inheritdoc />
    protected override void OnDeactivated(EventArgs e)
    {
        _treeState.ClearPointerPress();
        base.OnDeactivated(e);
    }

    /// <summary>
    /// Brings the tab of an already-open session to the front when the release completes a plain
    /// click on its row and the user turned that on. The row is selected as it always was, and the
    /// keyboard focus stays in the tree.
    /// </summary>
    private void ApplyTreeClickActivation(MouseButtonEventArgs e)
    {
        if (!_treeState.TryTakePointerPress(out TreePointerPress press)
            || DataContext is not MainViewModel vm
            || !vm.ServerList.ActivateOpenSessionOnTreeClick)
        {
            return;
        }

        object? releasedTarget = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext;
        TreeClickActivation activation = TreeClickActivationDecision.Resolve(
            enabled: true,
            new TreeClickGesture(Keyboard.Modifiers, press.ClickCount, _treeState.DragInProgress, press.PlainSelection),
            press.Server,
            releasedTarget,
            vm.Connection.ActiveSessions,
            vm.Connection.ActiveSession,
            _sessionWindowService.DetachedSessions);

        switch (activation.Kind)
        {
            case TreeClickActivationKind.AttachedTab:
                vm.Connection.ActiveSession = activation.Session;
                break;
            case TreeClickActivationKind.DetachedWindow:
                _sessionWindowService.BringDetachedSessionToFront(activation.Session!);
                break;
        }
    }

    /// <summary>
    /// Resolves pointer selection modifiers with additive range taking precedence over toggle.
    /// </summary>
    /// <param name="modifiers">The pointer event's keyboard modifier mask.</param>
    /// <returns>Whether the gesture toggles, replaces with a range, or adds a range.</returns>
    internal static (bool Toggle, bool Extend, bool Additive) ResolveTreePointerSelection(
        ModifierKeys modifiers)
    {
        bool control = (modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        bool shift = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        if (control && shift)
        {
            return (false, false, true);
        }

        if (control)
        {
            return (true, false, false);
        }

        return shift
            ? (false, true, false)
            : default;
    }

    /// <summary>
    /// Clears native selection after a Ctrl toggle while preserving pointer focus.
    /// </summary>
    /// <param name="treeState">The transient TreeView interaction state.</param>
    /// <param name="pointerContainer">The container targeted by the pointer.</param>
    internal static void SynchronizeNativeTreeSelection(
        TreeInteractionState treeState,
        TreeViewItem pointerContainer)
    {
        treeState.SuppressSelectedItemSync = true;
        try
        {
            pointerContainer.Focus();
        }
        finally
        {
            treeState.SuppressSelectedItemSync = false;
        }

        treeState.SuppressSelectedItemSync = true;
        try
        {
            pointerContainer.IsSelected = false;
        }
        finally
        {
            treeState.SuppressSelectedItemSync = false;
        }
    }

    // ── Right-click pre-selection + context menu opening ─────────────

    private void OnTreeViewPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var treeViewItem = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);

        _treeState.ContextTargetFromPointer = true;
        _treeState.ContextPointerHitEmptyArea = treeViewItem is null;
        _treeState.ContextTarget = treeViewItem?.DataContext;

        if (treeViewItem is not null)
        {
            // Asked before the focus moves: focusing a row WPF has not selected selects it, and
            // the selection sync that follows would collapse the very multi-selection the menu
            // is about to act on.
            bool opensBulkMenu = treeViewItem.DataContext is ServerItemViewModel pressed
                && DataContext is MainViewModel bulkViewModel
                && bulkViewModel.ServerList.ShouldOpenBulkContextMenu(pressed);
            FocusRowForContextMenu(_treeState, treeViewItem, opensBulkMenu);

            if (treeViewItem.DataContext is ServerItemViewModel server && DataContext is MainViewModel vm)
            {
                if (opensBulkMenu)
                {
                    _treeState.ContextTarget = vm.ServerList.CreateBulkSelectionContext() ?? (object)server;
                    ShowTreeSelection(vm, vm.ServerList.SelectedServer);
                    return;
                }

                vm.ServerList.SelectSingle(server);
                _treeState.ContextTarget = server;
                ShowTreeSelection(vm, server);
            }
        }
    }

    private void OnTreeViewContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not MainViewModel vm || sender is not TreeView treeView)
        {
            return;
        }

        object? target;
        if (_treeState.ContextTargetFromPointer)
        {
            target = _treeState.ContextPointerHitEmptyArea ? null : _treeState.ContextTarget;
        }
        else
        {
            target = vm.ServerList.CreateBulkSelectionContext() ?? treeView.SelectedItem;
        }

        _treeState.ContextTargetFromPointer = false;
        _treeState.ContextPointerHitEmptyArea = false;
        _treeState.ContextTarget = target;

        var menu = _contextMenuFactory.CreateTreeContextMenu(target, vm, this);
        menu.PlacementTarget = treeView;
        menu.Placement = PlacementMode.MousePoint;
        treeView.ContextMenu = menu;
    }

    private async void OnSessionTreeViewPreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool isSelectionGesture = (e.Key == Key.Space && modifiers == ModifierKeys.Control)
            || (e.Key is Key.Up or Key.Down && modifiers == ModifierKeys.Shift);
        if (isSelectionGesture
            && DataContext is MainViewModel selectionViewModel
            && !IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            TreeViewItem? focusedContainer = FindAncestor<TreeViewItem>(
                Keyboard.FocusedElement as DependencyObject);
            ServerItemViewModel? focusedServer = focusedContainer?.DataContext as ServerItemViewModel;
            IReadOnlyList<ServerItemViewModel> visibleServers = e.Key == Key.Space
                ? []
                : SelectionHelpers
                    .EnumerateVisibleLeaves(selectionViewModel.ServerList.GroupedServers)
                    .ToList();
            (bool handled, bool toggle, ServerItemViewModel? target) =
                ResolveTreeKeyboardSelection(
                    e.Key,
                    modifiers,
                    focusedServer,
                    visibleServers);

            TreeViewItem? targetContainer = target is null
                ? null
                : ReferenceEquals(target, focusedServer)
                    ? focusedContainer
                    : GetOrRealizeSessionTreeItem(target);
            bool selectionHandled = ApplyTreeKeyboardSelection(
                handled,
                toggle,
                target,
                targetContainer,
                selectionViewModel.ServerList.ToggleSelection,
                selectionViewModel.ServerList.ExtendSelectionTo,
                container => SynchronizeNativeTreeSelection(_treeState, container));

            if (selectionHandled)
            {
                e.Handled = true;
                if (target is not null && targetContainer is not null)
                {
                    ShowTreeSelection(
                        selectionViewModel,
                        selectionViewModel.ServerList.SelectedServer);
                }

                return;
            }
        }

        int nudgeDelta = ResolveTreeNudgeDelta(e, modifiers);
        if (nudgeDelta != 0
            && DataContext is MainViewModel nudgeViewModel
            && !IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            object? nudgedNode =
                FindAncestor<TreeViewItem>(Keyboard.FocusedElement as DependencyObject)?.DataContext;

            // A folder row takes the same keys; a shared one is refused with the read-only line.
            if (nudgedNode is FolderViewModel nudgedFolder)
            {
                e.Handled = true;
                await ((IContextMenuCallbacks)this).NudgeFolderAsync(nudgedFolder, nudgeDelta);
                return;
            }

            ServerItemViewModel? nudged = nudgedNode as ServerItemViewModel;
            if (nudged is null)
            {
                return;
            }

            // Consumed before the write: Alt+Up left unhandled reaches the tree's own navigation.
            e.Handled = true;
            if (await nudgeViewModel.ServerList.NudgeServerAsync(nudged, nudgeDelta))
            {
                RefocusSessionRow(nudged);
            }

            return;
        }

        if (e.Key == Key.A
            && modifiers == ModifierKeys.Control
            && DataContext is MainViewModel selectAllViewModel
            && !IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            selectAllViewModel.ServerList.SelectAllVisible();
            ShowTreeSelection(selectAllViewModel, selectAllViewModel.ServerList.SelectedServer);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2
            && modifiers == ModifierKeys.None
            && !IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            object? focusedNode =
                FindAncestor<TreeViewItem>(Keyboard.FocusedElement as DependencyObject)?.DataContext
                ?? SessionTreeView.SelectedItem;
            e.Handled = BeginSessionTreeInlineRename(focusedNode);
            return;
        }

        if (e.Key == Key.Escape && DataContext is MainViewModel escapeViewModel)
        {
            ServerListViewModel list = escapeViewModel.ServerList;
            bool fromRenameEditor = IsInlineRenameEditorSource(e.OriginalSource as DependencyObject);
            bool hasSearchText = !string.IsNullOrEmpty(list.SearchText);
            TreeEscapeAction escape = ResolveTreeEscape(e.Key, modifiers, fromRenameEditor, e.IsRepeat, list.SelectionCount, hasSearchText);
            TreeViewItem? focusedRow = FindAncestor<TreeViewItem>(Keyboard.FocusedElement as DependencyObject);
            e.Handled = ApplyTreeEscape(_treeState, list, escape, focusedRow, RefocusNearestVisibleRow);
            if (escape == TreeEscapeAction.ReduceSelection)
            {
                ShowTreeSelection(escapeViewModel, escapeViewModel.ServerList.SelectedServer);
            }

            return;
        }

        // The cheap key test keeps the visual-tree walk below off every other keystroke.
        // Leaving the event unhandled lets it tunnel on to the rename editor, which
        // commits the pending edit in OnInlineRenameEditorPreviewKeyDown.
        if (e.Key == Key.Enter && DataContext is MainViewModel activationViewModel)
        {
            object? focusedNode =
                FindAncestor<TreeViewItem>(Keyboard.FocusedElement as DependencyObject)?.DataContext;
            bool isInlineRenameEditorSource = IsInlineRenameEditorSource(e.OriginalSource as DependencyObject);

            // A folder answers Enter itself, by opening or closing; the session resolver below
            // keeps refusing it, so a folder holding the focus never connects a session
            // selected elsewhere.
            FolderViewModel? folderToToggle = ResolveTreeFolderActivation(
                e.Key,
                modifiers,
                isInlineRenameEditorSource,
                e.IsRepeat,
                focusedNode);
            if (folderToToggle is not null)
            {
                folderToToggle.IsExpanded = !folderToToggle.IsExpanded;
                e.Handled = true;
                return;
            }

            ServerItemViewModel? activationTarget = ResolveTreeActivationTarget(
                e.Key,
                modifiers,
                isInlineRenameEditorSource,
                e.IsRepeat,
                focusedNode,
                SessionTreeView.SelectedItem,
                activationViewModel.ServerList.SelectedItems.Contains);
            e.Handled = ApplyTreeActivation(
                activationTarget,
                target => OpenSessionTreeToolTab(activationViewModel, target),
                target => ConnectSessionTreeServer(activationViewModel, target));
            return;
        }

        if (e.Key != Key.Delete
            || modifiers != ModifierKeys.None
            || DataContext is not MainViewModel vm)
        {
            return;
        }

        (bool deleteHandled, bool deleteSelection) = ResolveTreeDeletion(
            e.Key,
            modifiers,
            FindAncestor<TreeViewItem>(Keyboard.FocusedElement as DependencyObject)?.DataContext,
            vm.ServerList.SelectionCount,
            IsInlineRenameEditorSource(e.OriginalSource as DependencyObject));

        // A selection holding a shared session is refused here, aloud. Left unhandled, the press
        // would reach the window-level shortcut, which deletes the one selected session.
        if (deleteHandled && deleteSelection && vm.ServerList.SelectionHasShared)
        {
            e.Handled = true;
            vm.StatusText = vm.ServerList.DescribeSharedRefusal(
                vm.ServerList.SelectedItems.Count(item => item.IsShared),
                vm.ServerList.SelectionCount);
            return;
        }

        if (!deleteHandled
            || (deleteSelection && !vm.ServerList.DeleteSelectedCommand.CanExecute(null)))
        {
            return;
        }

        // Consumed before the branch that acts on nothing returns: an unhandled press reaches
        // the window-level Delete shortcut, which deletes the selected session.
        e.Handled = true;

        if (!deleteSelection)
        {
            // A folder refuses the key rather than deleting the session selected elsewhere, and
            // says so: a key that does nothing, silently, reads as a key that is broken.
            if (DescribeRefusedTreeDeletion(
                    FindAncestor<TreeViewItem>(Keyboard.FocusedElement as DependencyObject)?.DataContext,
                    vm.Localize) is { } refusal)
            {
                vm.StatusText = refusal;
            }

            return;
        }

        await vm.ServerList.DeleteSelectedCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// Resolves an Alt-arrow nudge, including WPF system-key events.
    /// </summary>
    internal static int ResolveTreeNudgeDelta(KeyEventArgs e, ModifierKeys modifiers)
    {
        ArgumentNullException.ThrowIfNull(e);
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        return modifiers == ModifierKeys.Alt
            ? key switch { Key.Up => -1, Key.Down => 1, _ => 0 }
            : 0;
    }

    /// <summary>
    /// Resolves what a Delete press does, without reading global keyboard state.
    /// </summary>
    /// <param name="key">The key raised by the sessions tree.</param>
    /// <param name="modifiers">The exact modifier combination for the gesture.</param>
    /// <param name="focusedNode">The data context of the container owning keyboard focus.</param>
    /// <param name="selectionCount">How many sessions the view model reports as selected.</param>
    /// <param name="isInlineRenameEditorSource">Whether text editing owns the key.</param>
    /// <returns>
    /// Whether the tree consumes the press, and whether it deletes the current selection.
    /// </returns>
    internal static (bool Handled, bool DeleteSelection) ResolveTreeDeletion(
        Key key,
        ModifierKeys modifiers,
        object? focusedNode,
        int selectionCount,
        bool isInlineRenameEditorSource = false)
    {
        if (key != Key.Delete || modifiers != ModifierKeys.None || isInlineRenameEditorSource)
        {
            return default;
        }

        // Clicking a folder never changes the selection - OnTreeViewSelectedItemChanged pushes
        // the container's IsSelected back to false - so the session selected before the click
        // keeps the highlight and the detail panel while the folder keeps only the focus ring.
        // Enter already refuses to act on a session the focus ring is not on
        // (ResolveTreeActivationTarget); Delete is the destructive half of the same gesture and
        // resolving it by a different rule is what makes it surprising.
        if (focusedNode is FolderViewModel)
        {
            return (true, false);
        }

        // A single selection stays with the window-level shortcut, which owns the confirmation
        // and the Delete gesture the help documents.
        return selectionCount > 1
            ? (true, true)
            : default;
    }

    /// <summary>
    /// Resolves a keyboard multi-selection gesture without reading global keyboard state.
    /// </summary>
    /// <param name="key">The key raised by the sessions tree.</param>
    /// <param name="modifiers">The exact modifier combination for the gesture.</param>
    /// <param name="focusedServer">The server whose container owns keyboard focus.</param>
    /// <param name="visibleServers">The visible server leaves in display order.</param>
    /// <returns>A handled flag, whether the action is a toggle, and the action target.</returns>
    internal static (bool Handled, bool Toggle, ServerItemViewModel? Target)
        ResolveTreeKeyboardSelection(
            Key key,
            ModifierKeys modifiers,
            ServerItemViewModel? focusedServer,
            IReadOnlyList<ServerItemViewModel> visibleServers)
    {
        if (focusedServer is null)
        {
            return default;
        }

        if (key == Key.Space && modifiers == ModifierKeys.Control)
        {
            return (true, true, focusedServer);
        }

        if (modifiers != ModifierKeys.Shift || key is not (Key.Up or Key.Down))
        {
            return default;
        }

        int focusedIndex = -1;
        for (int index = 0; index < visibleServers.Count; index++)
        {
            if (ReferenceEquals(visibleServers[index], focusedServer))
            {
                focusedIndex = index;
                break;
            }
        }

        if (focusedIndex < 0)
        {
            return default;
        }

        int targetIndex = key == Key.Down
            ? focusedIndex + 1
            : focusedIndex - 1;
        if (targetIndex < 0 || targetIndex >= visibleServers.Count)
        {
            return (true, false, null);
        }

        return (true, false, visibleServers[targetIndex]);
    }

    /// <summary>
    /// Applies a resolved keyboard selection while consuming handled decisions fail-closed.
    /// </summary>
    /// <param name="handled">Whether the resolver recognized the gesture.</param>
    /// <param name="toggle">Whether the target should be toggled instead of extended to.</param>
    /// <param name="target">The resolved server target, or null for a boundary no-op.</param>
    /// <param name="targetContainer">The realized native container for the target.</param>
    /// <param name="toggleSelection">Applies a logical toggle to the target.</param>
    /// <param name="extendSelection">Extends logical selection to the target.</param>
    /// <param name="synchronizeNativeSelection">Synchronizes native selection with the logical state.</param>
    /// <returns>True when the keyboard event must be consumed.</returns>
    internal static bool ApplyTreeKeyboardSelection(
        bool handled,
        bool toggle,
        ServerItemViewModel? target,
        TreeViewItem? targetContainer,
        Action<ServerItemViewModel> toggleSelection,
        Action<ServerItemViewModel> extendSelection,
        Action<TreeViewItem> synchronizeNativeSelection)
    {
        if (!handled)
        {
            return false;
        }

        if (target is null || targetContainer is null)
        {
            return true;
        }

        if (toggle)
        {
            toggleSelection(target);
        }
        else
        {
            extendSelection(target);
        }

        synchronizeNativeSelection(targetContainer);
        return true;
    }

    private async void OnInlineRenameEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not WpfTextBox editor || editor.DataContext is not IInlineRenameNode node)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SessionTreeInlineRename.CancelEdit(node, RestoreInlineRenameFocus);
            return;
        }

        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        e.Handled = true;
        await CommitInlineRenameAsync(node, editor, restoreFocusAfterCompletion: true);
    }

    private async void OnInlineRenameEditorCommitRequested(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not WpfTextBox editor || editor.DataContext is not IInlineRenameNode node)
        {
            return;
        }

        e.Handled = true;
        await CommitInlineRenameAsync(node, editor, restoreFocusAfterCompletion: false);
    }

    private bool BeginSessionTreeInlineRename(object? node)
    {
        if (_inlineRenameCommitInProgress)
        {
            return false;
        }

        if (node is not IInlineRenameNode editableNode)
        {
            return false;
        }

        // F2 on a shared row or folder is answered, not ignored: a key that does nothing reads as
        // a broken key.
        if (SessionTreeInlineRename.IsReadOnly(node))
        {
            if (DataContext is MainViewModel readOnlyViewModel)
            {
                readOnlyViewModel.StatusText = node is FolderViewModel
                    ? readOnlyViewModel.Localize("StatusSharedFolderReadOnly")
                    : readOnlyViewModel.Localize("StatusSharedSessionReadOnly");
            }

            return true;
        }

        if (_inlineRenameNode is not null && !ReferenceEquals(_inlineRenameNode, editableNode))
        {
            _inlineRenameNode.CancelInlineEdit();
        }

        if (!SessionTreeInlineRename.TryBeginEdit(node))
        {
            return false;
        }

        _inlineRenameNode = editableNode;
        RefocusInlineRenameEditor(editableNode);
        return true;
    }

    private async Task CommitInlineRenameAsync(
        IInlineRenameNode node,
        WpfTextBox editor,
        bool restoreFocusAfterCompletion)
    {
        if (_inlineRenameCommitInProgress
            || !node.IsEditing
            || DataContext is not MainViewModel vm)
        {
            return;
        }

        _inlineRenameCommitInProgress = true;
        editor.IsEnabled = false;
        try
        {
            switch (node)
            {
                case ServerItemViewModel server:
                    await CommitServerInlineRenameAsync(
                        vm,
                        server,
                        restoreFocusAfterCompletion);
                    break;

                case FolderViewModel folder:
                    await CommitFolderInlineRenameAsync(
                        vm,
                        folder,
                        restoreFocusAfterCompletion);
                    break;
            }
        }
        finally
        {
            editor.IsEnabled = true;
            _inlineRenameCommitInProgress = false;
        }
    }

    private async Task CommitServerInlineRenameAsync(
        MainViewModel vm,
        ServerItemViewModel server,
        bool restoreFocusAfterCompletion)
    {
        try
        {
            ServerRenameResult result =
                await vm.ServerList.WithOrganizationUndoAsync(
                    TreeOrganizationChange.Rename,
                    () => new ServerRenameService(vm.ConfigManager).RenameAsync(server.Id, server.EditName),
                    serverIds: new[] { server.Id });

            switch (result.Status)
            {
                case ServerRenameStatus.Renamed:
                    vm.ServerList.ApplyInlineServerRename(
                        server,
                        result.Server
                            ?? throw new InvalidOperationException(
                                "A successful server rename must return the persisted server."));
                    CompleteInlineRename(server, restoreFocusAfterCompletion);
                    break;

                case ServerRenameStatus.NoChange:
                    CompleteInlineRename(server, restoreFocusAfterCompletion);
                    break;

                case ServerRenameStatus.InvalidName:
                    vm.DialogService.ShowWarning(
                        vm.Localize("InlineRenameDialogTitle"),
                        vm.Localize("InlineRenameServerInvalid"));
                    RefocusInlineRenameEditor(server);
                    break;

                case ServerRenameStatus.NameTooLong:
                    vm.DialogService.ShowWarning(
                        vm.Localize("InlineRenameDialogTitle"),
                        string.Format(
                            vm.Localize("InlineRenameServerTooLong"),
                            ServerRenameService.MaxDisplayNameLength));
                    RefocusInlineRenameEditor(server);
                    break;

                case ServerRenameStatus.NotFound:
                    vm.DialogService.ShowError(
                        vm.Localize("InlineRenameDialogTitle"),
                        vm.Localize("InlineRenameServerSaveFailed"));
                    RefocusInlineRenameEditor(server);
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unexpected server rename status: {result.Status}.");
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Server inline rename failed", ex);
            vm.DialogService.ShowError(
                vm.Localize("InlineRenameDialogTitle"),
                vm.Localize("InlineRenameServerSaveFailed"));
            RefocusInlineRenameEditor(server);
        }
    }

    private async Task CommitFolderInlineRenameAsync(
        MainViewModel vm,
        FolderViewModel folder,
        bool restoreFocusAfterCompletion)
    {
        string oldPath = folder.FullPath;
        try
        {
            await vm.ServerList.FlushExpandStateForCloseAsync();
            FolderRenameResult result =
                await vm.ServerList.WithOrganizationUndoAsync(
                    TreeOrganizationChange.FolderRename,
                    () => new FolderRenameService(vm.ConfigManager).RenameAsync(oldPath, folder.EditName),
                    result => result.Status == FolderRenameStatus.Renamed
                        ? new FolderRenamePlan(result.NewPath!, oldPath) : null);

            switch (result.Status)
            {
                case FolderRenameStatus.Renamed:
                    vm.ServerList.ApplyInlineFolderRename(folder, oldPath, result);
                    CompleteInlineRename(folder, restoreFocusAfterCompletion);
                    vm.StatusText = string.Format(
                        vm.Localize("StatusGroupRenamed"),
                        oldPath,
                        result.NewPath);
                    break;

                case FolderRenameStatus.NoChange:
                    CompleteInlineRename(folder, restoreFocusAfterCompletion);
                    break;

                case FolderRenameStatus.InvalidSegment:
                    vm.DialogService.ShowWarning(
                        vm.Localize("RenameGroupDialogTitle"),
                        vm.Localize("RenameGroupErrorInvalidSegment"));
                    RefocusInlineRenameEditor(folder);
                    break;

                case FolderRenameStatus.SiblingCollision:
                    vm.DialogService.ShowWarning(
                        vm.Localize("RenameGroupDialogTitle"),
                        vm.Localize("RenameGroupErrorSiblingCollision"));
                    RefocusInlineRenameEditor(folder);
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unexpected folder rename status: {result.Status}.");
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Folder inline rename failed", ex);
            vm.DialogService.ShowError(
                vm.Localize("RenameGroupDialogTitle"),
                vm.Localize("RenameGroupErrorPersistence"));
            RefocusInlineRenameEditor(folder);
        }
    }

    private void CompleteInlineRename(
        IInlineRenameNode node,
        bool restoreFocusAfterCompletion)
    {
        Action<IInlineRenameNode> completion = restoreFocusAfterCompletion
            ? RestoreInlineRenameFocus
            : ReleaseInlineRename;
        SessionTreeInlineRename.CompleteEdit(node, completion);
    }

    private void ReleaseInlineRename(IInlineRenameNode node)
    {
        if (ReferenceEquals(_inlineRenameNode, node))
        {
            _inlineRenameNode = null;
        }
    }

    private void RefocusInlineRenameEditor(IInlineRenameNode node)
    {
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                TreeViewItem? container =
                    GetOrRealizeSessionTreeItem(node);
                WpfTextBox? editor = container is null
                    ? null
                    : FindVisualDescendant<WpfTextBox>(
                        container,
                        candidate => ReferenceEquals(candidate.DataContext, node) && candidate.IsVisible);
                if (editor is null)
                {
                    return;
                }

                editor.Focus();
                editor.SelectAll();
            }));
    }

    private void RestoreInlineRenameFocus(IInlineRenameNode node)
    {
        if (!ReferenceEquals(_inlineRenameNode, node))
        {
            return;
        }

        _inlineRenameNode = null;

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() =>
            {
                TreeViewItem? container =
                    GetOrRealizeSessionTreeItem(node);
                if (container is null)
                {
                    return;
                }

                if (node is ServerItemViewModel)
                {
                    container.IsSelected = true;
                }

                container.BringIntoView();
                container.Focus();
            }));
    }

    internal static bool IsInlineRenameEditorSource(DependencyObject? source)
        => FindAncestor<WpfTextBox>(source) is not null;

    /// <summary>
    /// Puts WPF's own selection on the row of a session the view model selected without a
    /// gesture, and scrolls it into view.
    /// </summary>
    /// <remarks>
    /// The sync is suppressed because the view model already holds the selection: letting the
    /// notification answer again would route the restore through whichever modifier keys happen
    /// to be down at that instant.
    /// </remarks>
    private void RestoreTreeSelectionRow(ServerItemViewModel? server)
    {
        if (server is null || DataContext is not MainViewModel vm)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                TreeViewItem? container = GetOrRealizeSessionTreeItem(server);
                if (container is null)
                {
                    return;
                }

                // A restored multi-selection already holds this row: selecting it alone would
                // throw the rest of the restored selection away.
                SelectRowProgrammatically(
                    _treeState,
                    container,
                    server,
                    row =>
                    {
                        if (!vm.ServerList.SelectedItems.Contains(row))
                        {
                            vm.ServerList.SelectSingle(row);
                        }
                    });
                container.BringIntoView();
            }));
    }

    /// <summary>
    /// Where keyboard focus goes once the startup selection has been restored.
    /// </summary>
    internal enum StartupFocusHandoff
    {
        /// <summary>Focus is somewhere meaningful, or nowhere better is available: leave it.</summary>
        Keep,

        /// <summary>Focus the row of the restored selection.</summary>
        SelectedRow,

        /// <summary>Focus the session filter box.</summary>
        FilterBox,
    }

    /// <summary>
    /// Decides where startup focus goes when it has landed on the session tree's container.
    /// </summary>
    /// <remarks>
    /// The container takes focus before its rows exist, and the focus frame then outlines the
    /// whole sidebar until a row is clicked. Only that case moves: focus anywhere else, such as on
    /// the tour's Next button, was put there on purpose. The restored row comes first because it
    /// is already selected, so focusing it changes nothing else; any other row would select itself
    /// on focus and replace the start page. The filter box is the fallback. The container keeps
    /// its own frame otherwise, which a keyboard user tabbing into an empty tree needs.
    /// </remarks>
    /// <param name="focusIsOnTreeContainer">Whether focus is on the tree but on none of its rows.</param>
    /// <param name="selectedRowRealized">Whether the restored selection has a row to focus.</param>
    /// <param name="filterBoxFocusable">Whether the filter box is shown and enabled.</param>
    /// <returns>Where focus should go.</returns>
    internal static StartupFocusHandoff ResolveStartupFocusHandoff(
        bool focusIsOnTreeContainer,
        bool selectedRowRealized,
        bool filterBoxFocusable)
    {
        if (!focusIsOnTreeContainer)
        {
            return StartupFocusHandoff.Keep;
        }

        if (selectedRowRealized)
        {
            return StartupFocusHandoff.SelectedRow;
        }

        return filterBoxFocusable ? StartupFocusHandoff.FilterBox : StartupFocusHandoff.Keep;
    }

    /// <summary>
    /// Puts the selection restored from the settings on its tree row, then moves startup focus
    /// off the tree's container.
    /// </summary>
    /// <remarks>
    /// The view model restored the last selection from the settings; WPF's own row selection has
    /// to follow, so Enter, F2 and the keyboard menu have their fallback. Body-level steps, in
    /// that order, so a guard can read them.
    /// </remarks>
    /// <param name="viewModel">The loaded main view model.</param>
    private void RestoreStartupSelection(MainViewModel viewModel)
    {
        RestoreTreeSelectionRow(viewModel.ServerList.SelectedServer);
        HandStartupFocusFromTreeContainer(viewModel.ServerList.SelectedServer);
    }

    /// <summary>
    /// Moves startup focus off the session tree's container once the restored selection is in place.
    /// </summary>
    /// <param name="restored">The selection restored from the settings, if any.</param>
    private void HandStartupFocusFromTreeContainer(ServerItemViewModel? restored)
    {
        // Idle runs after the background-priority restore of the selected row.
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                TreeViewItem? row = restored is null ? null : GetOrRealizeSessionTreeItem(restored);
                bool onContainer = Keyboard.FocusedElement is DependencyObject focused
                    && (ReferenceEquals(focused, SessionTreeView)
                        || (SessionTreeView.IsAncestorOf(focused) && FindAncestor<TreeViewItem>(focused) is null));

                switch (ResolveStartupFocusHandoff(
                    onContainer,
                    row is not null,
                    Mw_FilterBox.IsVisible && Mw_FilterBox.IsEnabled))
                {
                    case StartupFocusHandoff.SelectedRow:
                        row!.BringIntoView();
                        row.Focus();
                        break;
                    case StartupFocusHandoff.FilterBox:
                        Mw_FilterBox.Focus();
                        break;
                    case StartupFocusHandoff.Keep:
                        break;
                }
            }));
    }

    /// <summary>
    /// Puts keyboard focus back on a session's row after a rebuild replaced its container.
    /// </summary>
    private void RefocusSessionRow(ServerItemViewModel server)
    {
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() =>
            {
                TreeViewItem? container = GetOrRealizeSessionTreeItem(server);
                if (container is null)
                {
                    return;
                }

                BringIntoViewWhenHidden(container);
                container.Focus();
            }));
    }

    /// <summary>
    /// Scrolls <paramref name="container"/> into view only when its header row is not already
    /// vertically inside the visible area of the session tree, so a reorder that kept the rows
    /// does not move the scroll. The header is measured alone: an expanded folder's container
    /// also spans all its children.
    /// </summary>
    private void BringIntoViewWhenHidden(TreeViewItem container)
    {
        ScrollContentPresenter? viewport = FindVisualDescendant<ScrollContentPresenter>(SessionTreeView, _ => true);
        if (viewport is null
            || container.Template?.FindName(TreeRowHeaderPartName, container) is not FrameworkElement header
            || !header.IsDescendantOf(viewport))
        {
            container.BringIntoView();
            return;
        }

        Rect row = header
            .TransformToAncestor(viewport)
            .TransformBounds(new Rect(header.RenderSize));
        if (TreeInteractionState.NeedsBringIntoView(row, new Rect(viewport.RenderSize)))
        {
            container.BringIntoView();
        }
    }

    /// <summary>
    /// Puts keyboard focus on the row of <paramref name="node"/>, or on the closed folder that
    /// hides it, leaving the selection and the folders as they are.
    /// </summary>
    /// <remarks>
    /// Used where the rows were rebuilt under the user: after a drop, so the arrow keys keep
    /// working, and after Escape cleared the search. <see cref="RefocusSessionRow"/> is not used
    /// there because realizing a hidden session opens every folder above it, and because focusing
    /// a row would reduce a multi-selection to that row.
    /// <para>
    /// The priority is that of <see cref="RestoreTreeSelectionRow"/> on purpose. A rebuild that
    /// brings a hidden selection back posts that restore while it runs, so before this call, and
    /// selecting a row while the tree holds the focus moves the focus to it. Work of one priority
    /// runs in the order posted, so the focus asked for here is applied last. At a higher priority
    /// the restore would run afterwards and take the focus away.
    /// </para>
    /// </remarks>
    /// <param name="node">The session or folder the focus belongs to.</param>
    private void RefocusNearestVisibleRow(object node)
    {
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (DataContext is not MainViewModel vm)
                {
                    return;
                }

                object? target = TreeInteractionState.ResolveVisibleFocusTarget(vm.ServerList.GroupedServers, node);
                if (GetOrRealizeSessionTreeItem(target) is not { } container)
                {
                    return;
                }

                BringIntoViewWhenHidden(container);
                FocusRowKeepingSelection(_treeState, container);
            }));
    }

    /// <summary>
    /// Focuses a row without letting the focus rewrite the selection.
    /// </summary>
    /// <remarks>
    /// WPF selects whatever it focuses, and the selection sync then replaces the view model's
    /// selection with that one row.
    /// </remarks>
    /// <param name="treeState">The transient TreeView interaction state.</param>
    /// <param name="container">The row to focus.</param>
    internal static void FocusRowKeepingSelection(TreeInteractionState treeState, TreeViewItem container)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(container);

        treeState.SuppressSelectedItemSync = true;
        try
        {
            container.Focus();
        }
        finally
        {
            treeState.SuppressSelectedItemSync = false;
        }
    }

    /// <summary>What an Escape press in the sessions tree does.</summary>
    internal enum TreeEscapeAction
    {
        /// <summary>Nothing: the key is left to the shell.</summary>
        None,

        /// <summary>Reduce a multi-selection to one session.</summary>
        ReduceSelection,

        /// <summary>Clear the search text.</summary>
        ClearSearch,
    }

    /// <summary>
    /// Resolves what an Escape press in the sessions tree does, without reading global keyboard
    /// state.
    /// </summary>
    /// <remarks>
    /// The rename editor is excluded because this handler tunnels through before the editor's own
    /// handler, whose Escape cancels the rename. A held key is ignored, so that it does not reduce
    /// the selection and then clear the search in one press. With nothing to dismiss the key is
    /// left unhandled. Leaving fullscreen does not depend on that: the window's preview handler
    /// (<c>OnWindowPreviewKeyDown</c>) takes Escape in fullscreen before the tree receives it.
    /// </remarks>
    /// <param name="key">The key raised by the sessions tree.</param>
    /// <param name="modifiers">The exact modifier combination for the gesture.</param>
    /// <param name="isInlineRenameEditorSource">Whether the event originated inside the rename editor.</param>
    /// <param name="isRepeat">Whether the key press comes from keyboard auto-repeat.</param>
    /// <param name="selectionCount">How many sessions the view model reports as selected.</param>
    /// <param name="hasSearchText">Whether the session search holds text.</param>
    internal static TreeEscapeAction ResolveTreeEscape(
        Key key,
        ModifierKeys modifiers,
        bool isInlineRenameEditorSource,
        bool isRepeat,
        int selectionCount,
        bool hasSearchText)
    {
        if (key != Key.Escape || modifiers != ModifierKeys.None || isInlineRenameEditorSource || isRepeat)
        {
            return TreeEscapeAction.None;
        }

        if (selectionCount > 1)
        {
            return TreeEscapeAction.ReduceSelection;
        }

        return hasSearchText ? TreeEscapeAction.ClearSearch : TreeEscapeAction.None;
    }

    /// <summary>
    /// The session that stays selected when Escape reduces a multi-selection.
    /// </summary>
    /// <param name="focusedNode">The data context of the row owning keyboard focus.</param>
    /// <param name="primary">The view model's selected session.</param>
    /// <param name="selected">The current multi-selection.</param>
    internal static ServerItemViewModel? ResolveTreeEscapeSurvivor(
        object? focusedNode,
        ServerItemViewModel? primary,
        IReadOnlyList<ServerItemViewModel> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);

        if (focusedNode is ServerItemViewModel focused && selected.Contains(focused))
        {
            return focused;
        }

        return primary ?? (selected.Count > 0 ? selected[0] : null);
    }

    /// <summary>
    /// Applies a resolved Escape action.
    /// </summary>
    /// <param name="treeState">The transient TreeView interaction state.</param>
    /// <param name="serverList">The list holding the selection and the search text.</param>
    /// <param name="action">What the press resolved to.</param>
    /// <param name="focusedRow">The row owning keyboard focus, if any.</param>
    /// <param name="refocusRow">Puts focus back on a node's row once the rows are rebuilt.</param>
    /// <returns>True when the press acted and must be consumed.</returns>
    internal static bool ApplyTreeEscape(
        TreeInteractionState treeState,
        ServerListViewModel serverList,
        TreeEscapeAction action,
        TreeViewItem? focusedRow,
        Action<object> refocusRow)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(serverList);
        ArgumentNullException.ThrowIfNull(refocusRow);

        object? focusedNode = focusedRow?.DataContext;
        switch (action)
        {
            case TreeEscapeAction.ReduceSelection:
                ServerItemViewModel? survivor = ResolveTreeEscapeSurvivor(
                    focusedNode,
                    serverList.SelectedServer,
                    serverList.SelectedItems);
                if (survivor is null)
                {
                    return false;
                }

                // On the survivor's own row WPF's selected flag has to follow; elsewhere only
                // the view model changes, and focus stays where it is.
                if (focusedRow is not null && ReferenceEquals(focusedNode, survivor))
                {
                    SelectRowProgrammatically(treeState, focusedRow, survivor, serverList.SelectSingle);
                }
                else
                {
                    serverList.SelectSingle(survivor);
                }

                return true;

            case TreeEscapeAction.ClearSearch:
                // An emptied search applies at once, without the typing debounce.
                serverList.SearchText = "";
                if (focusedNode is not null)
                {
                    refocusRow(focusedNode);
                }

                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Selects a folder's row and puts keyboard focus back on it after a rebuild replaced its
    /// container.
    /// </summary>
    private void RefocusFolderRow(string folderPath)
    {
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() =>
            {
                if (DataContext is not MainViewModel vm
                    || FindFolderByPath(vm.ServerList.GroupedServers, folderPath) is not { } folder
                    || GetOrRealizeSessionTreeItem(folder) is not { } container)
                {
                    return;
                }

                container.IsSelected = true;
                BringIntoViewWhenHidden(container);
                container.Focus();
            }));
    }

    /// <inheritdoc />
    async Task IContextMenuCallbacks.NudgeFolderAsync(FolderViewModel folder, int delta)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            string path = folder.FullPath;
            if (await vm.ServerList.NudgeFolderAsync(folder, delta))
            {
                RefocusFolderRow(path);
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Folder reorder failed", ex);
            vm.StatusText = string.Format(vm.Localize("StatusTreeMoveFailed"), folder.Name);
        }
    }

    /// <inheritdoc />
    async Task IContextMenuCallbacks.SortFolderAlphabeticallyAsync(FolderViewModel folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            string path = folder.FullPath;
            if (await vm.ServerList.SortFolderAlphabeticallyAsync(folder))
            {
                RefocusFolderRow(path);
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Folder sort failed", ex);
            vm.StatusText = string.Format(vm.Localize("StatusTreeMoveFailed"), folder.Name);
        }
    }

    /// <inheritdoc />
    async Task IContextMenuCallbacks.SortTopLevelAlphabeticallyAsync()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            await vm.ServerList.SortTopLevelAlphabeticallyAsync();
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Top-level folder sort failed", ex);
            vm.StatusText = vm.Localize("StatusTopLevelSortFailed");
        }
    }

    /// <inheritdoc />
    async Task IContextMenuCallbacks.NudgeSessionAsync(ServerItemViewModel server, int delta)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            if (await vm.ServerList.NudgeServerAsync(server, delta))
            {
                RefocusSessionRow(server);
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Session reorder failed", ex);
            vm.StatusText = string.Format(vm.Localize("StatusTreeMoveFailed"), server.DisplayName);
        }
    }

    private TreeViewItem? GetOrRealizeSessionTreeItem(object? item)
    {
        TreeViewItem? realized =
            TreeInteractionState.FindTreeViewItemContainer(SessionTreeView, item);
        if (realized is not null
            || item is null
            || DataContext is not MainViewModel vm
            || !TreeInteractionState.TryBuildItemPath(
                vm.ServerList.GroupedServers,
                item,
                out IReadOnlyList<object> itemPath))
        {
            return realized;
        }

        return TreeInteractionState.RealizeTreeViewItemContainer(
            SessionTreeView,
            itemPath);
    }

    private static T? FindVisualDescendant<T>(
        DependencyObject root,
        Predicate<T> predicate)
        where T : DependencyObject
    {
        int childCount = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < childCount; index++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T candidate && predicate(candidate))
            {
                return candidate;
            }

            T? descendant = FindVisualDescendant(child, predicate);
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }

    /// <inheritdoc />
    void IContextMenuCallbacks.BeginInlineRename(object node)
        => BeginSessionTreeInlineRename(node);

    // ── TreeView drag-drop: move servers between groups/projects ─────

    private void OnTreeViewDragStart(object sender, MouseButtonEventArgs e)
    {
        _treeState.ResetDrag();

        if (IsInlineRenameEditorSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.None)
        {
            return;
        }

        TreeViewItem? pressedContainer =
            FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        _treeState.CaptureDragCandidate(e.GetPosition(null), pressedContainer);
    }

    private void OnTreeViewDragMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // Asked before TryStartDrag, not after: TryStartDrag marks the drag in progress as it
        // returns, and it refuses every later gesture while that flag is set, so a bail-out
        // between the two would leave the tree unable to start a drag at all.
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        bool hasDisallowedModifiers =
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.None;
        if (!_treeState.TryStartDrag(
                e.GetPosition(null),
                e.LeftButton == MouseButtonState.Pressed,
                hasDisallowedModifiers,
                out TreeViewItem? sourceContainer,
                out object? sourceItem)
            || sourceContainer is null)
        {
            return;
        }

        try
        {
            // A shared row or folder never leaves its source; the refusal is said once, as the
            // drag would have started.
            if (!TreeInteractionState.CanStartDrag(
                    sourceItem,
                    sourceItem is ServerItemViewModel pressed ? vm.ServerList.ResolveDragSelection(pressed) : null))
            {
                _treeState.ResetDrag();
                vm.StatusText = sourceItem is FolderViewModel
                    ? vm.Localize("StatusSharedFolderReadOnly")
                    : vm.Localize("StatusSharedSessionMoveRefused");
                return;
            }

            // DoDragDrop runs its own loop until the drop: the drop zone shows for exactly that long.
            vm.ServerList.IsTreeDragInProgress = true;
            switch (sourceItem)
            {
                case ServerItemViewModel sourceServer:
                    ExecuteTreeDrag(
                        _treeState,
                        sourceContainer,
                        new TreeServerDragPayload(
                            sourceServer,
                            vm.ServerList.ResolveDragSelection(sourceServer)),
                        static (container, data) =>
                            DragDrop.DoDragDrop(container, data, System.Windows.DragDropEffects.Move));
                    break;

                case FolderViewModel sourceFolder:
                    ExecuteTreeDrag(
                        _treeState,
                        sourceContainer,
                        TreeFolderDragPayload.DataFormat,
                        new TreeFolderDragPayload(sourceFolder),
                        static (container, data) =>
                            DragDrop.DoDragDrop(container, data, System.Windows.DragDropEffects.Move));
                    break;

                default:
                    _treeState.ResetDrag();
                    break;
            }
        }
        finally
        {
            vm.ServerList.IsTreeDragInProgress = false;
            StopTreeDragNavigation();
            ClearDropHighlight();
        }
    }

    internal static void ExecuteTreeDrag(
        TreeInteractionState treeState,
        TreeViewItem sourceContainer,
        TreeServerDragPayload payload,
        Action<TreeViewItem, System.Windows.DataObject> executeDrag)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ExecuteTreeDrag(treeState, sourceContainer, TreeServerDragPayload.DataFormat, payload, executeDrag);
    }

    internal static void ExecuteTreeDrag(
        TreeInteractionState treeState,
        TreeViewItem sourceContainer,
        string dataFormat,
        object payload,
        Action<TreeViewItem, System.Windows.DataObject> executeDrag)
    {
        ArgumentNullException.ThrowIfNull(treeState);
        ArgumentNullException.ThrowIfNull(sourceContainer);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFormat);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(executeDrag);

        System.Windows.DataObject data = new(dataFormat, payload);
        try
        {
            executeDrag(sourceContainer, data);
        }
        finally
        {
            treeState.ResetDrag();
        }
    }

    /// <summary>
    /// Reads the session payload out of a drag, when the drag is one of ours.
    /// </summary>
    private static bool TryGetTreeDragPayload(
        System.Windows.IDataObject data,
        [NotNullWhen(true)] out TreeServerDragPayload? payload)
    {
        payload = data.GetDataPresent(TreeServerDragPayload.DataFormat)
            ? data.GetData(TreeServerDragPayload.DataFormat) as TreeServerDragPayload
            : null;
        return payload is not null;
    }

    /// <summary>
    /// Reads the folder payload out of a drag, when the drag is one of ours.
    /// </summary>
    private static bool TryGetTreeFolderDragPayload(
        System.Windows.IDataObject data,
        [NotNullWhen(true)] out TreeFolderDragPayload? payload)
    {
        payload = data.GetDataPresent(TreeFolderDragPayload.DataFormat)
            ? data.GetData(TreeFolderDragPayload.DataFormat) as TreeFolderDragPayload
            : null;
        return payload is not null;
    }

    /// <summary>
    /// Reacts to a session being shown in the tree: warms its DNS entry.
    /// </summary>
    /// <remarks>
    /// Which detail pane is on screen is not decided here. It used to be: this method wrote
    /// <c>SessionDetailPanel.Visibility</c>, <c>ToolDetailPanel.Visibility</c> and the Connect
    /// button's label as local values, and a local value on a bound dependency property replaces
    /// the binding. The first click on the tree therefore severed the <c>HasSelection</c> binding
    /// the markup declared, and every later selection change that did not pass through a tree
    /// handler - a search with no match, the collapse of the folder holding the selection, a UI
    /// Automation Select - left the pane exactly as the last click had put it, title blank and
    /// Connect button inert. The panes now bind to
    /// <see cref="ServerListViewModel.ShowSessionDetail"/> and
    /// <see cref="ServerListViewModel.ShowToolDetail"/>, and nothing in code-behind writes them.
    /// The tool pane's texts followed for the same reason: written from here, they described the
    /// previous tool after any selection that did not come through a tree handler.
    /// </remarks>
    private void ShowTreeSelection(MainViewModel vm, ServerItemViewModel? server)
    {
        if (server is not null)
        {
            WarmDns(server);
        }
    }

    private void WarmDns(ServerItemViewModel server)
    {
        if (!TryBeginDnsWarmup(
                _dnsWarmupGate,
                _dnsWarmupCancellation,
                server.RemoteServer,
                out CancellationToken cancellationToken))
        {
            return;
        }

        string profileTag = Heimdall.Core.Logging.LogIdentity.Profile(server.Id);
        _ = WarmDnsAsync(server.RemoteServer, profileTag, cancellationToken);
    }

    /// <summary>
    /// Decides whether showing a selection starts a lookup, and hands the lookup it starts the
    /// token the next warm-up will cancel.
    /// </summary>
    /// <remarks>
    /// The gate and the cancellation answer two different questions and both are needed: the gate
    /// asks whether this host is already warmed, the cancellation asks whether a lookup is still
    /// wanted. The cancellation is taken behind the gate and never in front of it, because a show
    /// that warms nothing - a folder row, a right-click on the row already warmed - must leave the
    /// lookup the user is actually waiting on running.
    /// </remarks>
    /// <param name="gate">Remembers the host that was last warmed.</param>
    /// <param name="cancellation">Owns the token of the warm-up in flight.</param>
    /// <param name="host">The host of the session being shown.</param>
    /// <param name="cancellationToken">The token the lookup about to start must be given.</param>
    /// <returns><see langword="true"/> when the caller must resolve <paramref name="host"/>.</returns>
    internal static bool TryBeginDnsWarmup(
        DnsWarmupGate gate,
        DnsWarmupCancellation cancellation,
        string? host,
        out CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(cancellation);

        if (!gate.ShouldWarm(host))
        {
            cancellationToken = CancellationToken.None;
            return false;
        }

        cancellationToken = cancellation.Begin();
        return true;
    }

    /// <summary>
    /// Best-effort DNS cache pre-warm so a later connect resolves faster.
    /// </summary>
    private static Task WarmDnsAsync(string host, string profileTag, CancellationToken cancellationToken)
        => WarmDnsAsync(
            host,
            System.Net.Dns.GetHostEntryAsync,
            message => Heimdall.Core.Logging.FileLogger.Debug($"{profileTag}: {message}"),
            cancellationToken);

    /// <summary>
    /// Runs one pre-warm, keeping the two outcomes that are not failures out of the log.
    /// </summary>
    /// <remarks>
    /// Hosts reachable only through a gateway will not resolve here; that is expected and logged
    /// at Debug rather than left as an unobserved task exception. A cancelled lookup is not even
    /// that: an arrow-key scan abandons a row the instant the next one is shown, so cancellation
    /// is what ordinary navigation looks like, and reporting it would bury the gateway case under
    /// one line per row travelled.
    /// </remarks>
    /// <param name="host">The host to resolve.</param>
    /// <param name="resolve">Resolves the host, honouring the cancellation token.</param>
    /// <param name="log">Records a host that did not resolve.</param>
    /// <param name="cancellationToken">Cancelled as soon as another session is shown.</param>
    internal static async Task WarmDnsAsync(
        string host,
        Func<string, CancellationToken, Task> resolve,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(log);

        try
        {
            await resolve(host, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The selection moved on before the answer came back. Nothing failed, so nothing is
            // reported: this is the expected outcome of scanning the list, not an error.
        }
        catch (Exception ex)
        {
            log($"WarmDns: a host did not resolve ({ex.GetType().Name}).");
        }
    }

    private void ClearDropHighlight()
    {
        if (_treeState.LastDropHighlight is not null)
        {
            DropTargetVisualState.SetIsDropTarget(_treeState.LastDropHighlight, false);
            DropTargetVisualState.SetInsertion(_treeState.LastDropHighlight, DropInsertion.None);
            _treeState.LastDropHighlight = null;
        }
    }

    /// <summary>
    /// The session row under the pointer and the side of it a drop would insert on, when the
    /// pointer is over a session row at all.
    /// </summary>
    private static bool TryResolveRowInsertion(
        System.Windows.DragEventArgs e,
        [NotNullWhen(true)] out TreeViewItem? row,
        [NotNullWhen(true)] out ServerItemViewModel? anchor,
        out DropInsertion insertion)
    {
        row = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        anchor = row?.DataContext as ServerItemViewModel;
        if (row is null || anchor is null)
        {
            row = null;
            insertion = DropInsertion.None;
            return false;
        }

        insertion = TreeInteractionState.ResolveInsertion(e.GetPosition(row).Y, row.ActualHeight);
        return true;
    }

    private void OnTreeViewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = System.Windows.DragDropEffects.None;
        ClearDropHighlight();
        e.Handled = true;

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        bool allowed;
        TreeViewItem? targetContainer;
        TreeFolderDragPayload? folderPayload = null;
        if (TryGetTreeDragPayload(e.Data, out TreeServerDragPayload? payload))
        {
            // Over a session row the drop is positioned: before or after that row, in its
            // folder. The folder highlight is for a drop on the folder's own row.
            if (TryResolveRowInsertion(e, out TreeViewItem? row, out ServerItemViewModel? anchor, out DropInsertion insertion))
            {
                if (!TreeInteractionState.CanReorderOnto(payload.Servers, anchor))
                {
                    SetTreeDropFeedback("");
                    UpdateTreeDragNavigation(e, null);
                    return;
                }

                e.Effects = System.Windows.DragDropEffects.Move;
                DropTargetVisualState.SetInsertion(row, insertion);
                _treeState.LastDropHighlight = row;
                SetTreeDropFeedback(string.Format(
                    vm.Localize(ResolveServerDropFeedbackKey(vm.GetLocalizer(), insertion, payload.Servers.Count)),
                    payload.Servers.Count, anchor.DisplayName,
                    string.IsNullOrWhiteSpace(anchor.Group) ? vm.Localize("TreeNodeNoGroup") : anchor.Group));
                UpdateTreeDragNavigation(e, null);
                return;
            }

            allowed = TryResolveTreeGroupDropTarget(sender, e, vm, out targetContainer, out string? targetGroup, out _)
                && vm.ServerList.IsBulkMoveTargetEnabled(payload.Servers, targetGroup);
        }
        else if (TryGetTreeFolderDragPayload(e.Data, out folderPayload))
        {
            allowed = TryResolveTreeGroupDropTarget(sender, e, vm, out targetContainer, out string? targetParent, out _)
                && TreeInteractionState.IsFolderMoveTarget(folderPayload.Folder.FullPath, targetParent);
        }
        else
        {
            StopTreeDragNavigation();
            return;
        }

        if (!allowed)
        {
            // A folder may be the current parent and still need opening to reach a child.
            // Navigation does not grant permission to drop on an invalid destination.
            SetTreeDropFeedback("");
            UpdateTreeDragNavigation(e, targetContainer?.DataContext as FolderViewModel);
            return;
        }

        e.Effects = System.Windows.DragDropEffects.Move;

        FolderViewModel? hoverFolder = targetContainer?.DataContext as FolderViewModel;
        string destination = string.IsNullOrWhiteSpace(hoverFolder?.FullPath)
            ? vm.Localize("TreeNodeNoGroup") : hoverFolder.FullPath;
        SetTreeDropFeedback(payload is not null
            ? string.Format(
                vm.Localize(ResolveServerDropFeedbackKey(vm.GetLocalizer(), DropInsertion.None, payload.Servers.Count)),
                payload.Servers.Count,
                destination)
            : string.Format(vm.Localize("TreeUxDropMoveFolder"), folderPayload!.Folder.Name, destination));
        UpdateTreeDragNavigation(e, hoverFolder);

        if (targetContainer is not null)
        {
            DropTargetVisualState.SetIsDropTarget(targetContainer, true);
            _treeState.LastDropHighlight = targetContainer;
        }
    }

    private void OnTreeViewDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        StopTreeDragNavigation();
        ClearDropHighlight();
    }

    private async void OnTreeViewDrop(object sender, System.Windows.DragEventArgs e)
    {
        StopTreeDragNavigation();
        ClearDropHighlight();

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (TryGetTreeFolderDragPayload(e.Data, out TreeFolderDragPayload? folderPayload))
        {
            if (TryResolveTreeGroupDropTarget(sender, e, vm, out _, out string? targetParent, out _)
                && TreeInteractionState.IsFolderMoveTarget(folderPayload.Folder.FullPath, targetParent))
            {
                await ((IContextMenuCallbacks)this).MoveFolderAsync(folderPayload.Folder, targetParent);
            }

            return;
        }

        if (!TryGetTreeDragPayload(e.Data, out TreeServerDragPayload? payload))
        {
            return;
        }

        if (TryResolveRowInsertion(e, out _, out ServerItemViewModel? anchor, out DropInsertion insertion))
        {
            if (TreeInteractionState.CanReorderOnto(payload.Servers, anchor))
            {
                bool reordered = await vm.ServerList.ReorderServersAsync(
                    payload.Servers,
                    anchor,
                    placeAfter: insertion == DropInsertion.After);
                if (reordered)
                {
                    RefocusNearestVisibleRow(payload.Source);
                }
            }

            return;
        }

        var resolved = TryResolveTreeGroupDropTarget(sender, e, vm, out _, out var targetGroup, out var targetDisplayName);
        var allowed = resolved
            && vm.ServerList.IsBulkMoveTargetEnabled(payload.Servers, targetGroup);

        if (!resolved || !allowed)
        {
            return;
        }

        int moved = await vm.ServerList.MoveServersToGroupAsync(payload.Servers, targetGroup);
        if (moved <= 0)
        {
            return;
        }

        vm.StatusText = FormatMovedToGroupStatus(vm.GetLocalizer(), payload.Servers, moved, targetDisplayName);
        RefocusNearestVisibleRow(payload.Source);
    }

    /// <summary>
    /// Words the status line after a drop moved sessions into a folder.
    /// </summary>
    /// <param name="localizer">The localizer; its language decides which count wording applies.</param>
    /// <param name="dragged">The sessions the drag carried.</param>
    /// <param name="moved">How many of them the move actually changed.</param>
    /// <param name="targetDisplayName">The destination folder as the tree shows it.</param>
    /// <returns>The status text.</returns>
    internal static string FormatMovedToGroupStatus(
        LocalizationManager localizer,
        IReadOnlyList<ServerItemViewModel> dragged,
        int moved,
        string targetDisplayName)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(dragged);

        // A one-row drag names the session. A set is counted, and worded from the count the move
        // reports rather than from the count the drag carried: two dragged with one already in
        // place used to read "Moved 1 sessions".
        if (dragged.Count == 1 && moved == 1)
        {
            return localizer.Format("StatusMovedToGroup", dragged[0].DisplayName, targetDisplayName);
        }

        return localizer.FormatCount(
            moved,
            "StatusMovedSessionsToGroupOne",
            "StatusMovedSessionsToGroup",
            moved,
            targetDisplayName);
    }

    /// <summary>
    /// The locale key the drop hint uses for a set of dragged sessions.
    /// </summary>
    /// <param name="localizer">The localizer; its language decides which count wording applies.</param>
    /// <param name="insertion">Where the drop lands relative to a row, or none for a folder drop.</param>
    /// <param name="count">How many sessions the drag carries.</param>
    /// <returns>The key to format with the count and the destination.</returns>
    /// <remarks>
    /// Each wording comes in two keys, one for a single session and one for several, so no
    /// language has to fall back on "session(s)". The single one names its number, because the
    /// French singular also covers zero and a hint reading "une session" for none would lie.
    /// </remarks>
    internal static string ResolveServerDropFeedbackKey(LocalizationManager localizer, DropInsertion insertion, int count)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        return insertion switch
        {
            DropInsertion.Before => localizer.SelectCountKey(count, "TreeUxDropBeforeOne", "TreeUxDropBefore"),
            DropInsertion.After => localizer.SelectCountKey(count, "TreeUxDropAfterOne", "TreeUxDropAfter"),
            _ => localizer.SelectCountKey(count, "TreeUxDropFolderOne", "TreeUxDropFolder"),
        };
    }

    private bool TryResolveTreeGroupDropTarget(
        object sender,
        System.Windows.DragEventArgs e,
        MainViewModel vm,
        out TreeViewItem? targetContainer,
        out string? targetGroup,
        out string targetDisplayName)
    {
        targetContainer = null;
        targetGroup = null;
        targetDisplayName = vm.Localize("TreeNodeNoGroup");

        var target = FindAncestorFolderTreeViewItem(e.OriginalSource as DependencyObject);
        FolderViewModel? folder = target?.DataContext as FolderViewModel;
        bool acceptsRootTarget =
            ReferenceEquals(sender, SessionTreeNoGroupDropZone)
            || (ReferenceEquals(sender, SessionTreeView)
                && FindAncestor<TreeViewItem>(
                    e.OriginalSource as DependencyObject) is null);
        if (!TreeInteractionState.TryResolveGroupDropTarget(
                folder,
                acceptsRootTarget,
                out targetGroup))
        {
            return false;
        }

        if (folder is not null)
        {
            targetContainer = target;
            targetDisplayName = folder.Name;
        }

        return true;
    }

    /// <inheritdoc />
    async Task IContextMenuCallbacks.MoveFolderAsync(FolderViewModel folder, string? targetParentPath)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (folder.IsShared || ServerListViewModel.IsSharedFolderKey(targetParentPath))
        {
            vm.StatusText = vm.Localize("StatusSharedFolderReadOnly");
            return;
        }

        try
        {
            // A debounced expand-state save still holding the old paths would land after the
            // reload and put them back; the deletion flushes for the same reason.
            await vm.ServerList.FlushExpandStateForCloseAsync();
            string oldPath = folder.FullPath;
            FolderMoveResult result = await vm.ServerList.WithOrganizationUndoAsync(
                TreeOrganizationChange.FolderMove,
                () => new FolderMoveService(vm.ConfigManager).MoveAsync(oldPath, targetParentPath),
                result => result.Status == FolderMoveStatus.Moved
                    ? new FolderRenamePlan(result.NewPath!, oldPath) : null,
                restoreMovedRank: r => r.DroppedRank);

            switch (result.Status)
            {
                case FolderMoveStatus.Moved:
                    vm.ServerList.LoadServers(
                        result.Servers
                            ?? throw new InvalidOperationException("A completed move must return the inventory."),
                        result.Settings
                            ?? throw new InvalidOperationException("A completed move must return the settings."));
                    vm.StatusText = string.Format(
                        vm.Localize("StatusFolderMoved"),
                        folder.Name,
                        string.IsNullOrEmpty(targetParentPath)
                            ? vm.Localize("TreeCtxMoveFolderToTopLevel")
                            : targetParentPath);
                    ((IContextMenuCallbacks)this).SelectFolder(
                        result.NewPath
                            ?? throw new InvalidOperationException("A completed move must return the new path."));
                    break;

                case FolderMoveStatus.NoChange:
                    break;

                case FolderMoveStatus.IntoItself:
                    vm.DialogService.ShowWarning(
                        vm.Localize("MoveFolderDialogTitle"),
                        vm.Localize("MoveFolderErrorIntoItself"));
                    break;

                case FolderMoveStatus.SiblingCollision:
                    vm.DialogService.ShowWarning(
                        vm.Localize("MoveFolderDialogTitle"),
                        vm.Localize("RenameGroupErrorSiblingCollision"));
                    break;

                default:
                    throw new InvalidOperationException($"Unexpected folder move status: {result.Status}.");
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Folder move failed", ex);
            vm.DialogService.ShowError(
                vm.Localize("MoveFolderDialogTitle"),
                vm.Localize("RenameGroupErrorPersistence"));
        }
    }

    private static TreeViewItem? FindAncestorFolderTreeViewItem(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is TreeViewItem item && item.DataContext is FolderViewModel)
            {
                return item;
            }

            current = GetParentObject(current);
        }

        return null;
    }
}

/// <summary>
/// Remembers the host the sessions tree last pre-warmed, so re-showing the same selection does
/// not resolve it again.
/// </summary>
/// <remarks>
/// The warm-up hangs off <c>ShowTreeSelection</c>, which also runs when a folder row is clicked
/// and when a right-click pre-selects a row. Neither moves the selection, so both re-resolved the
/// host of a session that was already warmed - a network call whose answer was already in the
/// resolver cache.
/// </remarks>
internal sealed class DnsWarmupGate
{
    private string? _lastWarmedHost;

    /// <summary>
    /// Reports whether <paramref name="host"/> still needs a warm-up, and records it when it does.
    /// </summary>
    /// <param name="host">The host of the session being shown.</param>
    /// <returns><see langword="true"/> when the caller should resolve the host.</returns>
    public bool ShouldWarm([NotNullWhen(true)] string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        // Host names are case-insensitive, so two spellings of one host are one warm-up.
        if (string.Equals(host, _lastWarmedHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _lastWarmedHost = host;
        return true;
    }
}

/// <summary>
/// Owns the cancellation token of the sessions tree's DNS pre-warm, so that each warm-up abandons
/// the one before it.
/// </summary>
/// <remarks>
/// Arrow-key navigation shows one selection per row, and every show used to start a lookup nobody
/// could stop: scanning twenty rows started twenty resolutions and let all twenty run to the end.
/// A debounce would have needed a delay picked for everyone, and it would have stopped warming the
/// click-then-connect case the pre-warm exists for. Cancelling costs no delay: a deliberate click
/// still resolves immediately, while a scan starts and abandons lookups as it goes and only the
/// row the user rests on completes.
/// </remarks>
internal sealed class DnsWarmupCancellation
{
    private CancellationTokenSource? _current;

    /// <summary>
    /// Cancels the warm-up in flight and returns the token of the one that replaces it.
    /// </summary>
    /// <returns>The token the lookup about to start must be given.</returns>
    public CancellationToken Begin()
    {
        CancellationTokenSource next = new();

        // Read before publishing: the moment the source is in the field the next Begin owns it and
        // may dispose it, and reading Token from a disposed source throws.
        CancellationToken token = next.Token;

        // One atomic swap, so two calls that overlap displace two different sources and no source
        // is cancelled or disposed twice. The lookup never disposes the source it was given, for
        // the same reason: a lookup returning at the same instant as the next arrow key would race
        // the Cancel below, and cancelling a disposed source throws.
        CancellationTokenSource? previous = Interlocked.Exchange(ref _current, next);
        if (previous is not null)
        {
            // Cancel first, dispose second. Cancel runs the waiting lookup's registered callbacks
            // to completion before it returns, so a lookup that is already returning is done with
            // the source by the time it goes away.
            previous.Cancel();
            previous.Dispose();
        }

        return token;
    }
}
