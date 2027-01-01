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

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Views;

/// <summary>
/// Leaf pane view in the recursive split tree. Displays a single session's host
/// control with loading and disconnected overlays. Overlay buttons route to
/// MainViewModel via visual tree traversal.
/// </summary>
public partial class SessionPaneControl : UserControl
{
    private SessionPaneModel? _model;
    private SessionTabViewModel? _watchedOwner;
    private ObservableCollection<SessionTabViewModel>? _watchedSessions;

    public SessionPaneControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ReconnectButton.Click += OnReconnectClick;
        ClosePaneButton.Click += OnClosePaneClick;
        EditProfileButton.Click += OnEditProfileClick;
        CopyErrorButton.Click += OnCopyErrorClick;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelPropertyChanged;
            _model.PropertyChanged += OnModelPropertyChanged;
        }
        SyncContent();
        UpdateOverlays();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelPropertyChanged;
        }

        UnwatchOwner();

        // Release the hosted UIElement so it can be reparented in a new
        // SessionPaneControl (e.g. after a swap). Without this, the old
        // control retains the WebView2/ActiveX child, blocking reparenting.
        if (!IsApplicationShuttingDown())
        {
            HostPresenter.Content = null;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // ContentPresenter/DataTemplate swaps can reuse the existing
        // SessionPaneControl instance and only change its DataContext.
        // Release any previously hosted UIElement before binding to the
        // next pane model so WebView2/ActiveX controls do not remain
        // parented to the old presenter.
        if (!IsApplicationShuttingDown())
        {
            HostPresenter.Content = null;
        }

        // Unsubscribe from previous model
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelPropertyChanged;
        }

        _model = e.NewValue as SessionPaneModel;

        // Only subscribe if we are currently loaded
        if (_model is not null && IsLoaded)
        {
            _model.PropertyChanged += OnModelPropertyChanged;
        }

        SyncContent();
        UpdateOverlays();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionPaneModel.HostControl):
                SyncContent();
                UpdateOverlays();
                break;
            case nameof(SessionPaneModel.Status):
            case nameof(SessionPaneModel.FailureDetails):
                UpdateOverlays();
                break;
        }
    }

    private void SyncContent()
    {
        if (IsLoaded)
        {
            HostPresenter.Content = _model?.HostControl;
        }
    }

    /// <summary>
    /// Whether the pane's generic Disconnected overlay covers its host: either a failed connection
    /// without hosted content, or an established pane whose host later reports disconnection or an
    /// error.
    /// </summary>
    internal static bool ShowsDisconnectedOverlay(object? hostControl, bool hasFailureDetails, string? status)
    {
        if (HostHandlesFailureOverlay(hostControl))
        {
            return false;
        }

        // A pane with no host that reads Disconnected is an external client that has exited (it never
        // had a host control): there is nothing left to wait for, so the pane's overlay is its end state.
        return hasFailureDetails
            || IsHostlessDisconnected(hostControl, status)
            || (hostControl is not null
                && (string.Equals(status, nameof(ConnectionState.Disconnected), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(status, nameof(ConnectionState.Error), StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Whether the pane shows its loading overlay: no host yet, no failure to report, and not an
    /// external-client pane that has already ended (which never gets a host and would spin forever).
    /// </summary>
    internal static bool ShowsLoadingOverlay(object? hostControl, bool hasFailureDetails, string? status)
        => hostControl is null
            && !hasFailureDetails
            && !string.Equals(status, SessionStatusTokens.Disconnected, StringComparison.Ordinal);

    /// <summary>
    /// Whether the pane draws its own loading overlay. The tab already draws one over its whole
    /// content, under exactly the conditions of <see cref="ShowsLoadingOverlay"/> read from its
    /// primary pane, so the sole pane of an unsplit tab stands aside: two stacked overlays put the
    /// pane title on the tab's status text and show two progress bars. A pane in a split keeps its
    /// own, and a pane whose owner is not known yet keeps it too, so no state is ever left blank.
    /// </summary>
    internal static bool ShowsOwnLoadingOverlay(
        object? hostControl, bool hasFailureDetails, string? status, bool isSoleVisiblePaneOfTab)
        => ShowsLoadingOverlay(hostControl, hasFailureDetails, status) && !isSoleVisiblePaneOfTab;

    private static bool IsHostlessDisconnected(object? hostControl, string? status)
        => hostControl is null
            && string.Equals(status, SessionStatusTokens.Disconnected, StringComparison.Ordinal);

    /// <summary>
    /// Whether the hosted view draws its own failure overlay, with its own Reconnect, Edit profile
    /// and Close routed through this pane. The generic overlay drawn over it would stack a second
    /// set of the same buttons on top of the first.
    /// </summary>
    internal static bool HostHandlesFailureOverlay(object? hostControl)
        => hostControl is EmbeddedRdpView or EmbeddedSshView or EmbeddedSftpView or EmbeddedVncView
            or EmbeddedCitrixView;

    private void UpdateOverlays()
    {
        if (!IsLoaded) return;

        if (_model is null)
        {
            UnwatchOwner();
            LoadingOverlay.Visibility = Visibility.Collapsed;
            DisconnectedOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var hasFailureDetails = _model.HasFailureDetails;

        // Recomputed with the overlay rather than once at load: the owning session is found by
        // walking the split tree, which is not populated yet when this control is first created.
        bool ownerKnown = TryFindOwningSession(out _, out SessionTabViewModel? owner);
        WatchOwner(owner);

        // Loading: pane exists but host control not yet assigned (connection in progress). The tab
        // draws the loading overlay for an unsplit tab, so this one is for the panes of a split.
        LoadingOverlay.Visibility = ShowsOwnLoadingOverlay(
                _model.HostControl, hasFailureDetails, _model.Status, ownerKnown && !owner!.IsSplit)
            ? Visibility.Visible
            : Visibility.Collapsed;

        DisconnectedOverlay.Visibility = ShowsDisconnectedOverlay(_model.HostControl, hasFailureDetails, _model.Status)
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateEditProfileAvailability();
        UpdateReconnectAvailability();
    }

    /// <summary>
    /// Follows the session that owns this pane, and the list it is found in, so the loading overlay
    /// is recomputed when the tab is split or unsplit, or when the session is added after this
    /// control was created.
    /// </summary>
    private void WatchOwner(SessionTabViewModel? owner)
    {
        if (!ReferenceEquals(_watchedOwner, owner))
        {
            if (_watchedOwner is not null)
            {
                _watchedOwner.PropertyChanged -= OnOwnerPropertyChanged;
            }

            _watchedOwner = owner;

            if (owner is not null)
            {
                owner.PropertyChanged += OnOwnerPropertyChanged;
            }
        }

        var sessions = FindMainViewModel()?.Connection.ActiveSessions;
        if (!ReferenceEquals(_watchedSessions, sessions))
        {
            if (_watchedSessions is not null)
            {
                _watchedSessions.CollectionChanged -= OnSessionsChanged;
            }

            _watchedSessions = sessions;

            if (sessions is not null)
            {
                sessions.CollectionChanged += OnSessionsChanged;
            }
        }
    }

    private void UnwatchOwner()
    {
        if (_watchedOwner is not null)
        {
            _watchedOwner.PropertyChanged -= OnOwnerPropertyChanged;
            _watchedOwner = null;
        }

        if (_watchedSessions is not null)
        {
            _watchedSessions.CollectionChanged -= OnSessionsChanged;
            _watchedSessions = null;
        }
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionTabViewModel.IsSplit) or nameof(SessionTabViewModel.RootContent))
        {
            UpdateOverlays();
        }
    }

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateOverlays();

    // ── Overlay button handlers (route to MainViewModel) ─────────

    private void OnReconnectClick(object sender, RoutedEventArgs e)
    {
        if (!TryFindOwningSession(out var vm, out var session) || _model is null)
        {
            return;
        }

        if (!session.IsSplit)
        {
            vm.Session.ReconnectSession(session);
            return;
        }

        _ = vm.ReconnectPaneAsync(session, _model.PaneId);
    }

    private void OnClosePaneClick(object sender, RoutedEventArgs e)
    {
        if (!TryFindOwningSession(out var vm, out var session) || _model is null)
        {
            return;
        }

        if (!session.IsSplit)
        {
            _ = vm.Connection.CloseSessionAsync(session, DisconnectReason.UserAction, confirm: false);
            return;
        }

        // A user gesture, so Interactive: the pane's guard may ask before anything is torn down.
        _ = vm.ClosePaneAsync(session, _model.PaneId);
    }

    /// <summary>
    /// Opens the profile whose settings just failed to connect.
    /// </summary>
    /// <remarks>
    /// This route did not exist here. Reconnect repeats whatever failed, so on a wrong username,
    /// a wrong port or a missing key the pane offered only "do it again" and "give up" - and a
    /// newcomer presses Reconnect two or three times before concluding the app cannot connect.
    /// The way to the field that is actually wrong existed already, wired to the RDP overlay
    /// alone: the one failure surface a first-time user is least likely to meet first, since SSH
    /// and SFTP are where they start.
    /// </remarks>
    private void OnEditProfileClick(object sender, RoutedEventArgs e)
    {
        if (!TryFindOwningSession(out MainViewModel? vm, out SessionTabViewModel? session))
        {
            return;
        }

        // The pane's own profile: a failed secondary pane used to open the primary pane's.
        string serverId = session.ProfileLookupServerIdFor(_model);
        if (string.IsNullOrEmpty(serverId))
        {
            return;
        }

        _ = vm.ServerList.EditServerByIdAsync(serverId, CancellationToken.None);
    }

    /// <summary>
    /// Puts the failure on the clipboard, so it can be pasted into a ticket or a message.
    /// </summary>
    /// <remarks>
    /// Built from the bound diagnostic rather than by scraping rendered TextBlocks the way the
    /// RDP overlay does: reading the model gives the same text on every protocol, and does not
    /// silently change meaning when the layout does.
    /// </remarks>
    private void OnCopyErrorClick(object sender, RoutedEventArgs e)
    {
        if (_model is null)
        {
            return;
        }

        List<string> lines = [];

        if (!string.IsNullOrWhiteSpace(_model.Title))
        {
            lines.Add(_model.Title);
        }

        if (_model.FailureDetails is { } failure)
        {
            lines.Add($"{L("SessionDiagnosticLabelStage")} {failure.Stage}");

            if (failure.Code is { } code)
            {
                lines.Add($"{L("SessionDiagnosticLabelCode")} {code}");
            }

            if (!string.IsNullOrWhiteSpace(failure.Detail))
            {
                lines.Add($"{L("SessionDiagnosticLabelDetail")} {failure.Detail}");
            }
        }

        if (lines.Count == 0)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, lines));
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            // Another process owns the clipboard. Not worth a dialog over a copy button.
            Heimdall.Core.Logging.FileLogger.Warn("[SessionPane] copy error failed", ex);
        }
    }

    /// <summary>
    /// Offers the profile edit only when there is a stored profile behind this pane.
    /// </summary>
    /// <remarks>
    /// An ad-hoc session has no saved profile to open, so the button would do nothing - which is
    /// the defect this change removes, one button over.
    /// </remarks>
    private void UpdateEditProfileAvailability()
    {
        bool editable = TryFindOwningSession(out _, out SessionTabViewModel? session)
            && session.HasEditableProfileFor(_model);

        EditProfileButton.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Whether the overlay's Reconnect can do anything for this pane. A pane inside a split reconnects
    /// through the split service, which skips a pane with no host and no failure as "already
    /// reconnecting": that is exactly an external-client pane that exited, so the button would do
    /// nothing. Outside a split the tab reconnect closes the tab and launches again, which works.
    /// </summary>
    internal static bool OffersReconnect(object? hostControl, bool hasFailureDetails, string? status, bool isSplit)
        => !(isSplit && !hasFailureDetails && IsHostlessDisconnected(hostControl, status));

    private void UpdateReconnectAvailability()
    {
        bool isSplit = TryFindOwningSession(out _, out SessionTabViewModel? session) && session.IsSplit;
        bool offered = _model is null
            || OffersReconnect(_model.HostControl, _model.HasFailureDetails, _model.Status, isSplit);

        ReconnectButton.Visibility = offered ? Visibility.Visible : Visibility.Collapsed;
    }

    private string L(string key)
    {
        var vm = FindMainViewModel();
        return vm?.GetLocalizer()[key] ?? key;
    }

    private bool TryFindOwningSession(
        [NotNullWhen(true)] out MainViewModel? vm,
        [NotNullWhen(true)] out SessionTabViewModel? session)
    {
        vm = FindMainViewModel();
        session = null;
        if (vm is null || _model is null)
        {
            return false;
        }

        // Find which session owns this pane.
        foreach (var candidate in vm.Connection.ActiveSessions)
        {
            if (SplitTreeHelper.FindPane(candidate.RootContent, _model.PaneId) is not null)
            {
                session = candidate;
                return true;
            }
        }

        return false;
    }

    private static MainViewModel? FindMainViewModel() => MainViewModelLocator.FindCurrent();

    private static bool IsApplicationShuttingDown()
    {
        Application? current = Application.Current;
        if (current is null)
        {
            return true;
        }

        return current is Heimdall.App.App app && app.IsShuttingDown;
    }
}
