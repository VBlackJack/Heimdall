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

using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel for a single embedded session tab. Supports recursive N-pane split
/// layouts via a tree of <see cref="ISplitContent"/> nodes. The tree root is either
/// a single <see cref="SessionPaneModel"/> (no split) or a <see cref="SplitContainerModel"/>
/// (one or more splits).
/// </summary>
public partial class SessionTabViewModel : ObservableObject
{
    /// <summary>
    /// The root of the recursive split pane tree.
    /// A single <see cref="SessionPaneModel"/> when unsplit, or a
    /// <see cref="SplitContainerModel"/> when split into multiple panes.
    /// </summary>
    [ObservableProperty]
    private ISplitContent _rootContent = new SessionPaneModel();

    public SessionTabViewModel()
    {
        WatchPrimaryPaneStatus();
    }

    /// <summary>
    /// Indicates the session is performing a long-running operation
    /// (scan, export, etc.). Drives the tab header busy indicator.
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isActive;

    /// <summary>
    /// True when an embedded terminal in this tab emitted a bell (BEL) while the tab was
    /// in the background. Cleared automatically when the tab becomes active.
    /// </summary>
    [ObservableProperty]
    private bool _hasBellNotification;

    partial void OnIsActiveChanged(bool value)
    {
        if (value && HasBellNotification)
        {
            HasBellNotification = false;
        }
    }

    /// <summary>Records a terminal bell notification when this tab is not currently active.</summary>
    public void NotifyBell()
    {
        if (!IsActive)
        {
            HasBellNotification = true;
        }
    }

    /// <summary>
    /// Set once the session's panes have been torn down. A floating window hosting it closes on
    /// this, whoever closed the session (a reconnect, a host's close button, a disconnect).
    /// </summary>
    public bool IsClosed { get; private set; }

    /// <summary>Records that the session's panes were torn down.</summary>
    internal void MarkClosed()
    {
        if (IsClosed)
        {
            return;
        }

        IsClosed = true;
        OnPropertyChanged(nameof(IsClosed));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(HeaderToolTip))]
    private RdpModeOverride _rdpModeOverride = RdpModeOverride.UseProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(HeaderToolTip))]
    private string _rdpModeOverrideSuffix = string.Empty;

    /// <summary>
    /// Name announced by assistive technology for this tab. Assigned by
    /// <see cref="ConnectionViewModel"/>, the only owner able to see the sibling tabs and
    /// therefore to tell two sessions of the same profile apart: <see cref="DisplayTitle"/>
    /// alone is identical for both by construction, so a screen reader would hear one tab.
    /// </summary>
    [ObservableProperty]
    private string _accessibleName = string.Empty;

    /// <summary>
    /// Name of the tab's close button, naming the tab it closes. Assigned by
    /// <see cref="ConnectionViewModel"/> beside <see cref="AccessibleName"/>.
    /// </summary>
    [ObservableProperty]
    private string _closeAccessibleName = string.Empty;

    /// <summary>
    /// User-supplied custom tab title. When non-blank it overrides the auto title
    /// (and suppresses the RDP mode suffix). Session-lifetime only; never persisted.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(HeaderToolTip))]
    private string? _customTitle;

    /// <summary>
    /// True when the user pinned this tab. Pinned tabs sort before unpinned tabs
    /// and are excluded from "Close others" / "Close to the right". Session-lifetime
    /// only; never persisted.
    /// </summary>
    [ObservableProperty]
    private bool _isPinned;

    /// <summary>
    /// Full path of the folder whose tab group this tab belongs to, or null when the tab is
    /// not grouped: grouping off, a pinned tab, a tool tab, or a profile outside any folder.
    /// Assigned by <see cref="ConnectionViewModel"/>, which owns the strip order.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTabGroup))]
    private string? _tabGroupKey;

    /// <summary>The folder name drawn on the group chip.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabGroupDisplayText))]
    private string _tabGroupLabel = string.Empty;

    /// <summary>
    /// The parent folders drawn before <see cref="TabGroupLabel"/> to tell two folders of the same
    /// name apart, or empty when the label stands alone.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTabGroupPrefix))]
    [NotifyPropertyChangedFor(nameof(TabGroupDisplayText))]
    private string _tabGroupPrefix = string.Empty;

    /// <summary>The label the folder resolver gave, before the naming mode and the other groups changed it.</summary>
    internal string TabGroupBaseLabel { get; set; } = string.Empty;

    /// <summary>The folder as the announced names of its chip and header read it.</summary>
    internal string TabGroupFolderText { get; set; } = string.Empty;

    /// <summary>The folder colour as a palette hex string, or empty for the themed default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTabGroupColor))]
    private string _tabGroupColor = string.Empty;

    /// <summary>True on the first tab of its group, the one that draws the group chip.</summary>
    [ObservableProperty]
    private bool _isTabGroupHead;

    /// <summary>
    /// True when this tab draws the folder chip: it heads its group and the folders are not on
    /// their own row, where the header row draws them instead.
    /// </summary>
    [ObservableProperty]
    private bool _showsTabGroupChip;

    /// <summary>True when this tab's group is collapsed.</summary>
    [ObservableProperty]
    private bool _isTabGroupCollapsed;

    /// <summary>
    /// True when this tab is folded away in a collapsed group. The group head is never hidden:
    /// it stays in the strip to carry the chip that expands the group again.
    /// </summary>
    [ObservableProperty]
    private bool _isHiddenInCollapsedGroup;

    /// <summary>What a screen reader reads for the group chip, state included.</summary>
    [ObservableProperty]
    private string _tabGroupAccessibleName = string.Empty;

    /// <summary>True when the tab belongs to a folder group.</summary>
    public bool HasTabGroup => TabGroupKey is not null;

    /// <summary>True when parent folders are drawn before the folder name.</summary>
    public bool HasTabGroupPrefix => TabGroupPrefix.Length > 0;

    /// <summary>The folder as one text: its parents, when drawn, then its name.</summary>
    public string TabGroupDisplayText => SessionTabGroupLabels.Join(TabGroupPrefix, TabGroupLabel);

    /// <summary>True when the group chip takes the folder's colour rather than the theme's.</summary>
    public bool HasTabGroupColor => !string.IsNullOrWhiteSpace(TabGroupColor);

    /// <summary>
    /// True when this session was started ad-hoc from the Command Palette
    /// (typing a bare IP/hostname) and is not backed by a saved server profile.
    /// </summary>
    public bool IsAdHoc { get; private set; }

    /// <summary>
    /// Snapshot of the connection DTO captured when the ad-hoc session was
    /// started. Used to seed the "Save as profile" dialog. Null for sessions
    /// backed by an existing server profile.
    /// </summary>
    public ServerProfileDto? AdHocProfileSnapshot { get; private set; }

    /// <summary>
    /// Per-tab manual override of the Tunnels panel expanded state, set by the user
    /// during the tab's lifetime. null = no manual override; falls back to profile
    /// or app default. Lives only as long as the tab; never persisted.
    /// </summary>
    [ObservableProperty]
    private bool? _tunnelsPanelManualOverride;

    /// <summary>
    /// Aggregated tunnel badge state for this tab. Computed by walking all
    /// panes via SplitTreeHelper.EnumerateLeaves and inspecting TunnelManager
    /// state for each pane's ServerId. Updated by TunnelsViewModel on tunnel
    /// open/close events and on tab structure changes.
    /// </summary>
    [ObservableProperty]
    private TunnelBadgeState _tunnelBadgeState;

    /// <summary>
    /// True when this session exposes at least one terminal pane and can therefore
    /// be picked as a broadcast target from the tab strip. Pushed by
    /// <c>SessionCoordinator</c>; non-terminal sessions (RDP/VNC/SFTP/FTP/Citrix)
    /// stay false and show no marker.
    /// </summary>
    [ObservableProperty]
    private bool _canBeBroadcastTarget;

    /// <summary>
    /// Aggregate broadcast-target membership for this session: true when it has
    /// terminal panes and they are all marked. Kept in sync with the underlying
    /// <see cref="SessionPaneModel.IsBroadcastTarget"/> flags by <c>SessionCoordinator</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isBroadcastTarget;

    /// <summary>
    /// What a screen reader reads for the tab-strip broadcast marker, state included. Written by
    /// <c>SessionCoordinator.RefreshBroadcastTabMarkers</c>, which owns the localizer and already
    /// computes the rest of this tab's marker state in the same pass.
    /// </summary>
    /// <remarks>
    /// The marker is a Button rather than a CheckBox, because <see cref="IsBroadcastTarget"/> is
    /// derived from the panes and nothing may write it back. A Button announces no checked state
    /// of its own, so the state is carried in the name rather than left unsaid.
    /// </remarks>
    [ObservableProperty]
    private string _broadcastTargetAccessibleName = string.Empty;

    /// <summary>
    /// True when the tab-strip target marker should be shown for this session
    /// (broadcast SelectedPanes mode active AND <see cref="CanBeBroadcastTarget"/>).
    /// Pushed by <c>SessionCoordinator</c> so the marker stays uncluttered otherwise.
    /// </summary>
    [ObservableProperty]
    private bool _showBroadcastTargetMarker;

    /// <summary>
    /// Returns the first leaf pane in the tree (the "primary" pane).
    /// Used for tab header display (title, icon, status).
    /// </summary>
    public SessionPaneModel PrimaryPane =>
        SplitTreeHelper.FirstLeaf(RootContent) ?? _emptyPane;

    /// <summary>
    /// Marks this tab as an ad-hoc session and stores the profile snapshot
    /// used to seed a future saved profile.
    /// </summary>
    public void MarkAsAdHoc(ServerProfileDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        IsAdHoc = true;
        AdHocProfileSnapshot = snapshot;
        OnPropertyChanged(nameof(IsAdHoc));
        OnPropertyChanged(nameof(AdHocProfileSnapshot));
    }

    partial void OnRootContentChanged(ISplitContent value) => NotifyTreeDependentProperties();

    // ── Backward-compatibility shim properties ────────────────────
    // These delegate to PrimaryPane so existing consumers (tab header
    // bindings, context menu, palette) continue working during migration.
    // Setters update the primary pane in-place.

    public string ServerId
    {
        get => PrimaryPane.ServerId;
        set
        {
            PrimaryPane.ServerId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProfileLookupServerId));
        }
    }

    public string OriginalServerId
    {
        get => PrimaryPane.OriginalServerId;
        set
        {
            PrimaryPane.OriginalServerId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProfileLookupServerId));
        }
    }

    /// <summary>
    /// Profile-scoped lookup id for this tab's primary pane.
    /// See <see cref="SessionPaneModel.ProfileLookupServerId"/>.
    /// </summary>
    public string ProfileLookupServerId => PrimaryPane.ProfileLookupServerId;

    /// <summary>
    /// The profile behind <paramref name="pane"/>: in a split, a secondary pane belongs to its own
    /// server, not to the tab's primary one. Falls back to the tab's when the pane has none.
    /// </summary>
    public string ProfileLookupServerIdFor(SessionPaneModel? pane)
        => pane is not null && !string.IsNullOrWhiteSpace(pane.ProfileLookupServerId)
            ? pane.ProfileLookupServerId
            : ProfileLookupServerId;

    /// <summary>
    /// True when <paramref name="pane"/> resolves to a stored server profile id that can be opened
    /// in the profile editor (non-empty and not an ad-hoc session id).
    /// </summary>
    public bool HasEditableProfileFor(SessionPaneModel? pane)
    {
        string id = ProfileLookupServerIdFor(pane);
        return !string.IsNullOrWhiteSpace(id) && !AdHocProfileIds.IsAdHoc(id);
    }

    public string Title
    {
        get => PrimaryPane.Title;
        set
        {
            PrimaryPane.Title = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayTitle));
            OnPropertyChanged(nameof(HeaderToolTip));
        }
    }

    public string DisplayTitle
    {
        get
        {
            // A user-supplied custom title wins verbatim, with no RDP mode suffix.
            if (!string.IsNullOrWhiteSpace(CustomTitle))
            {
                return CustomTitle;
            }

            return string.IsNullOrWhiteSpace(RdpModeOverrideSuffix)
                ? Title
                : $"{Title} {RdpModeOverrideSuffix}";
        }
    }

    public string ConnectionType
    {
        get => PrimaryPane.ConnectionType;
        set { PrimaryPane.ConnectionType = value; OnPropertyChanged(); OnPropertyChanged(nameof(HeaderState)); }
    }

    public string Status
    {
        get => PrimaryPane.Status;
        set { PrimaryPane.Status = value; OnPropertyChanged(); OnPropertyChanged(nameof(HeaderState)); }
    }

    /// <summary>The condition the tab header marks, folded from <see cref="Status"/>.</summary>
    public SessionTabHeaderState HeaderState => SessionTabHeaderStates.From(Status, HasFailureDetails, ConnectionType);

    public string EnvironmentColor
    {
        get => PrimaryPane.EnvironmentColor;
        set { PrimaryPane.EnvironmentColor = value; OnPropertyChanged(); }
    }

    public string TunnelRoute
    {
        get => PrimaryPane.TunnelRoute;
        set
        {
            PrimaryPane.TunnelRoute = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HeaderToolTip));
        }
    }

    public SessionDiagnostic? FailureDetails
    {
        get => PrimaryPane.FailureDetails;
        set
        {
            PrimaryPane.FailureDetails = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFailureDetails));
            OnPropertyChanged(nameof(HeaderState));
        }
    }

    public bool HasFailureDetails => PrimaryPane.HasFailureDetails;

    public object? HostControl
    {
        get => PrimaryPane.HostControl;
        set { PrimaryPane.HostControl = value; OnPropertyChanged(); }
    }

    public string HeaderToolTip =>
        string.IsNullOrWhiteSpace(TunnelRoute)
            ? DisplayTitle
            : $"{DisplayTitle} {TunnelRoute}";

    /// <summary>
    /// True when the tree has more than one pane (root is a <see cref="SplitContainerModel"/>).
    /// Setter for backward compatibility: setting to true wraps the current root into a
    /// split container with an empty secondary pane; setting to false collapses back to
    /// the primary pane only (caller must handle secondary cleanup before this).
    /// </summary>
    public bool IsSplit
    {
        get => RootContent is SplitContainerModel;
        set
        {
            if (value == IsSplit) return;

            if (value)
            {
                // Wrap current root (primary pane) into a split container with
                // a new empty secondary pane
                var primary = PrimaryPane;
                var secondary = new SessionPaneModel();
                RootContent = new SplitContainerModel
                {
                    First = primary,
                    Second = secondary,
                    Orientation = SplitOrientation.Vertical,
                    SplitRatio = 0.5
                };
            }
            else
            {
                // Collapse back to primary pane only
                var primary = PrimaryPane;
                RootContent = primary;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Orientation of the root-level split. Returns Vertical when not split.
    /// </summary>
    public SplitOrientation SplitOrientation
    {
        get => RootContent is SplitContainerModel c ? c.Orientation : SplitOrientation.Vertical;
        set
        {
            if (RootContent is SplitContainerModel c)
            {
                c.Orientation = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Splitter ratio of the root-level split. Returns 0.5 when not split.
    /// </summary>
    public double SplitRatio
    {
        get => RootContent is SplitContainerModel c ? c.SplitRatio : 0.5;
        set
        {
            if (RootContent is SplitContainerModel c)
            {
                c.SplitRatio = value;
                OnPropertyChanged();
            }
        }
    }

    // ── Secondary pane shim properties ────────────────────────────
    // These target the SECOND leaf (if any) for backward compatibility
    // with code that references the "secondary" pane directly.

    /// <summary>
    /// The first leaf of the root split's secondary subtree, or <see langword="null"/> when the
    /// session is not split.
    /// </summary>
    /// <remarks>
    /// The single answer to "which pane is the secondary one". It already backed every secondary
    /// shim property below; it is internal so the four places that used to recompute the same
    /// expression - the two shell commands, and detach and unsplit in
    /// <c>SessionWindowService</c> - resolve it here instead. A second resolver would have been a
    /// second definition of which pane the user means.
    /// <para>
    /// Depth matters: <c>FirstLeaf</c> descends through the secondary subtree, so a nested split
    /// on that side resolves to the leaf a user would point at rather than to the container.
    /// </para>
    /// </remarks>
    internal SessionPaneModel? SecondaryPaneOrNull => SecondaryPaneOf(RootContent);

    /// <summary>
    /// Whether a pane of this tab stands in for an SFTP companion that has not connected yet. The
    /// one predicate the layout commands, their menu items and the close loops share.
    /// </summary>
    internal bool HasPendingCompanion =>
        SplitTreeHelper.EnumerateLeaves(RootContent).Any(pane => pane.IsPendingCompanion);

    /// <summary>
    /// The same resolution for any split, not only a tab's root: the one definition, which
    /// <see cref="SecondaryPaneOrNull"/> and the split-ratio memory both ask.
    /// </summary>
    internal static SessionPaneModel? SecondaryPaneOf(ISplitContent? root) =>
        root is SplitContainerModel c
            ? SplitTreeHelper.FirstLeaf(c.Second)
            : null;

    public object? SecondaryHostControl
    {
        get => SecondaryPaneOrNull?.HostControl;
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.HostControl = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryServerId
    {
        get => SecondaryPaneOrNull?.ServerId ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.ServerId = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryOriginalServerId
    {
        get => SecondaryPaneOrNull?.OriginalServerId ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.OriginalServerId = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryConnectionType
    {
        get => SecondaryPaneOrNull?.ConnectionType ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.ConnectionType = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryTitle
    {
        get => SecondaryPaneOrNull?.Title ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.Title = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryStatus
    {
        get => SecondaryPaneOrNull?.Status ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.Status = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryTunnelRoute
    {
        get => SecondaryPaneOrNull?.TunnelRoute ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.TunnelRoute = value; OnPropertyChanged(); }
        }
    }

    public string SecondaryEnvironmentColor
    {
        get => SecondaryPaneOrNull?.EnvironmentColor ?? "";
        set
        {
            var pane = SecondaryPaneOrNull;
            if (pane is not null) { pane.EnvironmentColor = value; OnPropertyChanged(); }
        }
    }

    /// <summary>
    /// Notifies all shim property bindings that depend on the tree structure.
    /// Called externally after in-place tree mutations (e.g., swap) that don't
    /// change the <see cref="RootContent"/> reference.
    /// </summary>
    public void NotifyShimPropertiesChanged() => NotifyTreeDependentProperties();

    /// <summary>
    /// Applies the result of a tree mutation. <see cref="SplitTreeHelper"/> edits a nested tree in
    /// place and hands back the same root, so assigning it to <see cref="RootContent"/> raised
    /// nothing: closing a nested primary pane left the header on the closed server's title, tooltip
    /// and icon. The header is refreshed whether or not the root reference changed.
    /// </summary>
    public void SetRootContent(ISplitContent root)
    {
        ArgumentNullException.ThrowIfNull(root);

        if (ReferenceEquals(RootContent, root))
        {
            NotifyTreeDependentProperties();
            return;
        }

        RootContent = root;
    }

    /// <summary>
    /// Shared notification for all tree-dependent shim properties.
    /// Used by both <see cref="OnRootContentChanged"/> and <see cref="NotifyShimPropertiesChanged"/>.
    /// </summary>
    private void NotifyTreeDependentProperties()
    {
        WatchPrimaryPaneStatus();
        OnPropertyChanged(nameof(PrimaryPane));
        OnPropertyChanged(nameof(ServerId));
        OnPropertyChanged(nameof(OriginalServerId));
        OnPropertyChanged(nameof(ProfileLookupServerId));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(ConnectionType));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(HostControl));
        OnPropertyChanged(nameof(TunnelRoute));
        OnPropertyChanged(nameof(HeaderToolTip));
        OnPropertyChanged(nameof(EnvironmentColor));
        OnPropertyChanged(nameof(FailureDetails));
        OnPropertyChanged(nameof(HasFailureDetails));
        OnPropertyChanged(nameof(HeaderState));
        OnPropertyChanged(nameof(IsSplit));
        OnPropertyChanged(nameof(SplitOrientation));
        OnPropertyChanged(nameof(SplitRatio));
    }

    /// <summary>
    /// Follows the status, host, title and failure of whichever pane is primary now.
    /// </summary>
    /// <remarks>
    /// A host writes its own pane's status once that pane has been moved, and a pane detached into
    /// a tab of its own is that tab's primary. Without this the header kept the status the tab
    /// opened with, because only the tab's own setter raised the change.
    /// </remarks>
    private void WatchPrimaryPaneStatus()
    {
        SessionPaneModel primary = PrimaryPane;
        if (ReferenceEquals(_watchedPrimaryPane, primary))
        {
            return;
        }

        if (_watchedPrimaryPane is not null)
        {
            _watchedPrimaryPane.PropertyChanged -= OnWatchedPrimaryPanePropertyChanged;
        }

        _watchedPrimaryPane = primary;
        primary.PropertyChanged += OnWatchedPrimaryPanePropertyChanged;
    }

    private void OnWatchedPrimaryPanePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionPaneModel.Status):
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(HeaderState));
                break;
            case nameof(SessionPaneModel.HostControl):
                OnPropertyChanged(nameof(HostControl));
                break;
            case nameof(SessionPaneModel.Title):
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(HeaderToolTip));
                break;
            case nameof(SessionPaneModel.FailureDetails):
                OnPropertyChanged(nameof(FailureDetails));
                OnPropertyChanged(nameof(HasFailureDetails));
                OnPropertyChanged(nameof(HeaderState));
                break;
        }
    }

    private SessionPaneModel? _watchedPrimaryPane;

    /// <summary>
    /// Fallback pane for when the tree is empty. Per-instance to avoid shared state.
    /// </summary>
    private readonly SessionPaneModel _emptyPane = new();
}
