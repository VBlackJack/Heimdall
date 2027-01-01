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
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.ViewModels;

/// <summary>
/// Manages active embedded sessions (RDP, SSH, SFTP) displayed as tabs.
/// </summary>
public partial class ConnectionViewModel : ObservableObject
{
    private readonly LocalizationManager _localizer;
    private readonly IDialogService _dialogService;
    private readonly ISplitService _splitService;
    private readonly IPaneCloseArbiter _closeArbiter;

    /// <summary>Tabs whose close confirmation is open, so a repeated close asks nothing more.</summary>
    private readonly HashSet<SessionTabViewModel> _closeConfirmPending = [];

    [ObservableProperty]
    private ObservableCollection<SessionTabViewModel> _activeSessions = [];

    [ObservableProperty]
    private SessionTabViewModel? _activeSession;

    [ObservableProperty]
    private bool _hasActiveSessions;

    /// <summary>
    /// Sessions whose <see cref="INotifyPropertyChanged.PropertyChanged"/> we are attached to.
    /// Kept explicitly because <see cref="NotifyCollectionChangedAction.Reset"/> carries
    /// <c>OldItems == null</c>: on a <c>Clear()</c> there is no departing-item list to
    /// unsubscribe from, so per-action bookkeeping would leak every session at once.
    /// </summary>
    private readonly HashSet<SessionTabViewModel> _accessibleNameSubscriptions = [];

    private ObservableCollection<SessionTabViewModel>? _trackedSessions;

    private bool _refreshingAccessibleNames;

    private readonly ISessionWindowService _sessionWindows;

    private readonly LocalCopyRegistry? _localCopies;

    /// <summary>How long the exit waits for a cancelled local copy to remove its partial file.</summary>
    private static readonly TimeSpan LocalCopyStopTimeout = TimeSpan.FromSeconds(10);

    public ConnectionViewModel(
        LocalizationManager localizer,
        IDialogService dialogService,
        ISplitService splitService,
        IPaneCloseArbiter closeArbiter,
        ISessionWindowService sessionWindows,
        LocalCopyRegistry? localCopies = null)
    {
        _localCopies = localCopies;
        _localizer = localizer;
        _dialogService = dialogService;
        _splitService = splitService;
        _closeArbiter = closeArbiter ?? throw new ArgumentNullException(nameof(closeArbiter));
        _sessionWindows = sessionWindows ?? throw new ArgumentNullException(nameof(sessionWindows));

        TrackAccessibleNames(ActiveSessions);
    }

    /// <summary>Number of sessions currently subscribed to for accessible-name refreshes.</summary>
    /// <remarks>
    /// Exposed for tests only. A leaked subscription has no observable effect on an emptied
    /// collection - the orphaned handler recomputes nothing and changes nothing - so this count
    /// is the only signal that discriminates a correct unsubscribe from a missing one.
    /// </remarks>
    internal int TrackedAccessibleNameSubscriptionCount => _accessibleNameSubscriptions.Count;

    partial void OnActiveSessionsChanged(ObservableCollection<SessionTabViewModel> value)
        => TrackAccessibleNames(value);

    private void TrackAccessibleNames(ObservableCollection<SessionTabViewModel>? sessions)
    {
        if (ReferenceEquals(_trackedSessions, sessions))
        {
            return;
        }

        if (_trackedSessions is not null)
        {
            _trackedSessions.CollectionChanged -= OnTrackedSessionsChanged;
        }

        _trackedSessions = sessions;

        if (_trackedSessions is not null)
        {
            _trackedSessions.CollectionChanged += OnTrackedSessionsChanged;
        }

        ReconcileAccessibleNameSubscriptions();
    }

    // Every mutation path funnels through here, including the four that live outside this class
    // (SessionWindowService, MainViewModel and the two in SessionCoordinator) and never call a
    // ConnectionViewModel method. Hooking the collection is what covers them.
    private void OnTrackedSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ReconcileAccessibleNameSubscriptions();
        RefreshTabGroupFlags();
        RefreshSessionLoadNotice();
    }

    /// <summary>
    /// Brings the subscription set back in line with the collection - subscribe to what is
    /// present and unsubscribed, unsubscribe from what is subscribed and absent - then refreshes
    /// the names. Reconciliation rather than per-action bookkeeping, so that Reset is handled
    /// like every other action.
    /// </summary>
    private void ReconcileAccessibleNameSubscriptions()
    {
        HashSet<SessionTabViewModel> current = _trackedSessions is null
            ? []
            : [.. _trackedSessions];

        foreach (SessionTabViewModel departed in _accessibleNameSubscriptions.Where(session => !current.Contains(session)).ToList())
        {
            departed.PropertyChanged -= OnTrackedSessionPropertyChanged;
            _accessibleNameSubscriptions.Remove(departed);
        }

        foreach (SessionTabViewModel arrived in current.Where(session => !_accessibleNameSubscriptions.Contains(session)))
        {
            arrived.PropertyChanged += OnTrackedSessionPropertyChanged;
            _accessibleNameSubscriptions.Add(arrived);
        }

        RefreshAccessibleNames();
    }

    private void OnTrackedSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The profile behind a tab is often named after the tab joined the strip, so its folder
        // group is only known from here.
        if (GroupTabsByFolder
            && sender is SessionTabViewModel session
            && string.Equals(e.PropertyName, nameof(SessionTabViewModel.ProfileLookupServerId), StringComparison.Ordinal))
        {
            string? previousKey = session.TabGroupKey;
            AssignTabGroup(session);
            if (!string.Equals(previousKey, session.TabGroupKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyPinnedOrdering();
            }
            else
            {
                // The label was reset to the folder's own name; the strip decides what it shows.
                RefreshTabGroupFlags();
            }
        }

        if (IsTabGroupRowActive
            && e.PropertyName is null or nameof(SessionTabViewModel.HeaderState))
        {
            RefreshTabGroupAttention();
        }

        if (e.PropertyName is null
            or nameof(SessionTabViewModel.Title)
            or nameof(SessionTabViewModel.CustomTitle)
            or nameof(SessionTabViewModel.RdpModeOverrideSuffix)
            or nameof(SessionTabViewModel.DisplayTitle)
            or nameof(SessionTabViewModel.HeaderState))
        {
            RefreshAccessibleNames();
        }
    }

    /// <summary>
    /// Gives every tab an announced name, adding an ordinal only where the displayed title
    /// collides. The ordinal is the rank in the CURRENT order of the collection, not creation
    /// order: pinning reorders the tabs, and the announced number must match what the user would
    /// count on screen. No translatable word is introduced.
    /// </summary>
    private void RefreshAccessibleNames()
    {
        if (_trackedSessions is null || _refreshingAccessibleNames)
        {
            return;
        }

        _refreshingAccessibleNames = true;
        try
        {
            Dictionary<string, int> occurrences = new(StringComparer.Ordinal);
            foreach (SessionTabViewModel session in _trackedSessions)
            {
                occurrences[session.DisplayTitle] = occurrences.GetValueOrDefault(session.DisplayTitle) + 1;
            }

            Dictionary<string, int> assigned = new(StringComparer.Ordinal);
            foreach (SessionTabViewModel session in _trackedSessions)
            {
                string title = session.DisplayTitle;
                string name = title;
                if (occurrences[title] > 1)
                {
                    int ordinal = assigned.GetValueOrDefault(title) + 1;
                    assigned[title] = ordinal;
                    name = $"{title} ({ordinal})";
                }

                ApplyAccessibleNames(session, name);
            }
        }
        finally
        {
            _refreshingAccessibleNames = false;
        }
    }

    /// <summary>
    /// Rewords every stored localized string the strip holds after a language change: the tab and
    /// close-button names, the folder group labels and chip names, and the open-sessions notice.
    /// Runs on the calling thread, which must be the UI thread. User-given titles are untouched.
    /// </summary>
    public void RefreshLocalizedText()
    {
        RefreshAccessibleNames();
        foreach (SessionTabViewModel session in ActiveSessions)
        {
            AssignTabGroup(session);
        }

        RefreshTabGroupFlags();
        RefreshSessionLoadNoticeText();
    }

    /// <summary>
    /// Names a tab and its close button from the disambiguated title. A tab that needs a look
    /// says why after its name, so a screen reader hears the dropped session among the healthy
    /// ones; the close button names the tab it closes, since every tab has one.
    /// </summary>
    private void ApplyAccessibleNames(SessionTabViewModel session, string name)
    {
        string? stateKey = SessionTabHeaderStates.ResolveKey(session.HeaderState, session.Status);
        session.AccessibleName = stateKey is null
            ? name
            : _localizer.Format("SessionTabAccessibleNameWithState", name, _localizer[stateKey]);
        session.CloseAccessibleName = _localizer.Format("A11yCloseSessionTabNamed", name);
    }

    /// <summary>
    /// The name a list of tabs to pick from shows for <paramref name="session"/>: its title, or
    /// the numbered name when another tab of the strip carries the same one.
    /// </summary>
    internal string PickListNameFor(SessionTabViewModel session)
        => !string.IsNullOrEmpty(session.AccessibleName)
            && ActiveSessions.Count(tab => string.Equals(tab.DisplayTitle, session.DisplayTitle, StringComparison.Ordinal)) > 1
                ? session.AccessibleName
                : session.DisplayTitle;

    /// <summary>The service that owns the floating session windows.</summary>
    internal ISessionWindowService SessionWindows => _sessionWindows;

    /// <summary>Every open session: the tabs in the strip and those detached to their own window.</summary>
    internal IEnumerable<SessionTabViewModel> AllOpenSessions =>
        ActiveSessions.Concat(_sessionWindows.DetachedSessions);

    /// <summary>
    /// Raised when a floating session window has been shown or has closed. A detached tab leaves the
    /// strip before its window exists, so the change of the strip alone does not say where it went.
    /// </summary>
    internal event Action? DetachedSessionsChanged;

    internal void NotifyDetachedSessionsChanged() => DetachedSessionsChanged?.Invoke();

    /// <summary>
    /// Adds a new embedded connection, and shows the open-sessions notice when it goes past
    /// <paramref name="sessionThreshold"/>. Never refuses: see <see cref="NoteNewConnection"/>.
    /// Local tool tabs, external-client tabs, and reintroduced sessions use the three-argument
    /// overload because they do not open another embedded connection.
    /// </summary>
    public SessionTabViewModel AddSession(
        string serverId,
        string title,
        string connectionType,
        int sessionThreshold)
    {
        NoteNewConnection(sessionThreshold);
        return AddSession(serverId, title, connectionType);
    }

    /// <summary>
    /// Counts the embedded connections across a set of session tabs: every hosted pane except
    /// tools and the companion panes Heimdall opens beside a session on its own.
    /// </summary>
    /// <remarks>
    /// <para>The limit is a limit on what the machine is hosting, so it has to be counted over
    /// everything hosted. Counting only this window's tabs meant detaching a session removed it
    /// from the count while it kept its ActiveX or WebView2 host alive, so detaching repeatedly
    /// let the limit be passed without bound.</para>
    /// <para>Distinct because a reattach puts the session back in the tab collection before the
    /// floating window closes, so for that moment it is legitimately in both places and must
    /// still count once. Tool panes are excluded, matching what the limit has always meant.</para>
    /// <para>Companion panes are excluded too. Every pane used to count, so the SFTP pane that
    /// opens beside each SSH session by default made one SSH tab cost two: the default limit of
    /// 10 stopped an SSH user at 5 tabs, and the highest setting at 10. See
    /// <see cref="IsCompanionPane"/>.</para>
    /// </remarks>
    internal static int CountEmbeddedConnections(IEnumerable<SessionTabViewModel> sessions) => sessions
        .Distinct()
        .Sum(CountConnections);

    private static int CountConnections(SessionTabViewModel session)
    {
        List<SessionPaneModel> hosted = Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent)
            .Where(pane => pane.HostControl is not null
                && !ConnectionTypeCatalog.IsToolConnectionType(pane.ConnectionType))
            .ToList();

        return hosted.Count(pane => !IsCompanionPane(pane, hosted));
    }

    /// <summary>
    /// True for a pane opened beside a session rather than a connection of its own: the local
    /// file browser of a local shell, which has no session key, and an SFTP pane on the same
    /// profile as another pane of the tab, which is how the SFTP companion of an SSH session
    /// arrives. A standalone SFTP tab, or a split between two different hosts, still counts.
    /// </summary>
    internal static bool IsCompanionPane(SessionPaneModel pane, IReadOnlyList<SessionPaneModel> tabPanes)
    {
        ArgumentNullException.ThrowIfNull(pane);
        ArgumentNullException.ThrowIfNull(tabPanes);

        if (string.Equals(pane.ConnectionType, LocalConnectionType, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(pane.ServerId))
        {
            return true;
        }

        if (!string.Equals(pane.ConnectionType, SftpConnectionType, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(pane.ProfileLookupServerId))
        {
            return false;
        }

        return tabPanes.Any(other => !ReferenceEquals(other, pane)
            && !string.Equals(other.ConnectionType, SftpConnectionType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(other.ProfileLookupServerId, pane.ProfileLookupServerId, StringComparison.Ordinal));
    }

    private const string LocalConnectionType = "LOCAL";
    private const string SftpConnectionType = "SFTP";

    /// <summary>
    /// Adds an uncounted tab for a local tool, an external client, a diagnostic,
    /// or a remote session that is being reintroduced after a split/window move.
    /// </summary>
    public SessionTabViewModel AddSession(string serverId, string title, string connectionType)
    {
        var session = new SessionTabViewModel
        {
            ServerId = serverId,
            Title = title,
            ConnectionType = connectionType,
            Status = "Connecting",
        };

        _splitService.RegisterSession(session);
        ActiveSessions.Add(session);
        AssignTabGroup(session);
        ApplyPinnedOrdering();
        ActiveSession = session;
        HasActiveSessions = ActiveSessions.Count > 0;

        return session;
    }

    /// <summary>
    /// Sets the pinned state of a tab and enforces the invariant that all pinned
    /// tabs precede all unpinned tabs, each group keeping its relative order. The
    /// current selection (<see cref="ActiveSession"/>) is preserved across the
    /// reorder. No-op when the session is not in <see cref="ActiveSessions"/>.
    /// </summary>
    public void SetPinned(SessionTabViewModel session, bool pinned)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (!ActiveSessions.Contains(session))
        {
            return;
        }

        session.IsPinned = pinned;
        AssignTabGroup(session);
        ApplyPinnedOrdering();
    }

    /// <summary>
    /// Moves a session towards <paramref name="targetIndex"/> while keeping the
    /// pinned-before-unpinned invariant. The index is a request, not a command: the
    /// re-partition that follows confines the move to the session's own group, so a drag
    /// can never interleave pinned and unpinned tabs. No-op when the session is not in
    /// <see cref="ActiveSessions"/>, since a drag can only target a visible tab and an
    /// absent session means stale drag state.
    /// </summary>
    public void MoveSession(SessionTabViewModel session, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(session);

        var currentIndex = ActiveSessions.IndexOf(session);
        if (currentIndex < 0)
        {
            return;
        }

        var boundedIndex = Math.Clamp(targetIndex, 0, ActiveSessions.Count - 1);
        if (boundedIndex != currentIndex)
        {
            ActiveSessions.Move(currentIndex, boundedIndex);
        }

        ApplyPinnedOrdering();
    }

    /// <summary>
    /// Reinserts a session returning from a floating window at the boundary of the group
    /// matching its pinned state, instead of appending at the tail where a pinned tab
    /// would land after every unpinned one. No-op when the session is already present:
    /// the restore path is reachable twice for a single window.
    /// </summary>
    public void ReintroduceSession(SessionTabViewModel session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (ActiveSessions.Contains(session))
        {
            return;
        }

        ActiveSessions.Add(session);
        AssignTabGroup(session);
        ApplyPinnedOrdering();
    }

    /// <summary>
    /// Re-partitions <see cref="ActiveSessions"/> through <see cref="OrderForStrip"/> and
    /// restores the current selection, which the reorder would otherwise drop.
    /// </summary>
    private void ApplyPinnedOrdering()
    {
        var desired = OrderForStrip(ActiveSessions);
        var selected = ActiveSession;

        for (var target = 0; target < desired.Count; target++)
        {
            var current = ActiveSessions.IndexOf(desired[target]);
            if (current != target)
            {
                ActiveSessions.Move(current, target);
            }
        }

        ActiveSession = selected;
        RefreshTabGroupFlags();
    }

    /// <summary>
    /// Stable partition: pinned sessions first, then unpinned, each group keeping
    /// its relative input order. Pure helper for <see cref="SetPinned"/>.
    /// </summary>
    internal static IReadOnlyList<SessionTabViewModel> OrderByPinned(
        IReadOnlyList<SessionTabViewModel> sessions)
    {
        var pinned = new List<SessionTabViewModel>();
        var unpinned = new List<SessionTabViewModel>();
        foreach (var session in sessions)
        {
            (session.IsPinned ? pinned : unpinned).Add(session);
        }

        pinned.AddRange(unpinned);
        return pinned;
    }


    [RelayCommand]
    private async Task CloseSession(SessionTabViewModel? session)
        => await CloseSessionAsync(session, DisconnectReason.TabClose);

    /// <param name="clearedRequest">
    /// A request the guards already cleared for this gesture (a floating window asks them before
    /// it lets go of the session). Reusing it keeps their answer instead of asking again. The
    /// request is released here.
    /// </param>
    public async Task<PaneCloseResult> CloseSessionAsync(
        SessionTabViewModel? session,
        DisconnectReason reason,
        bool confirm = true,
        CloseIntent intent = CloseIntent.Interactive,
        CloseRequest? clearedRequest = null)
    {
        if (session is null)
        {
            if (clearedRequest is not null)
            {
                _closeArbiter.Release(clearedRequest);
            }

            return PaneCloseResult.Closed;
        }

        // Check ALL panes in the split tree for connected status (not just the primary shim)
        bool anyConnected = Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent)
            .Any(pane => ConnectionStateSets.IsConnected(pane.Status));
        if (confirm && anyConnected)
        {
            string title = _localizer["ConfirmCloseSessionTitle"];
            string message = _localizer.Format("ConfirmCloseSessionMessage", session.DisplayTitle);

            // The confirmation is a modal that pumps messages: a second click on the tab's close
            // button lands while the first question is still open. One tab asks one question.
            if (!_closeConfirmPending.Add(session))
            {
                if (clearedRequest is not null)
                {
                    _closeArbiter.Release(clearedRequest);
                }

                return PaneCloseResult.Blocked(CloseGuardLocaleKeys.BlockedGeneric);
            }

            bool confirmed;
            try
            {
                confirmed = await _dialogService.ShowConfirmAsync(title, message, "warning");
            }
            finally
            {
                _closeConfirmPending.Remove(session);
            }

            if (!confirmed)
            {
                if (clearedRequest is not null)
                {
                    _closeArbiter.Release(clearedRequest);
                }

                return PaneCloseResult.Blocked(CloseGuardLocaleKeys.BlockedGeneric);
            }
        }

        // The connected-session confirmation above stays first and separate. A guard is not a
        // confirmation: no clearance may be issued for a close the user then declines.
        CloseRequest request = clearedRequest
            ?? (intent == CloseIntent.Silent
                ? CloseRequest.Silent(reason)
                : CloseRequest.Interactive(reason));
        try
        {
            return await CloseSessionWithRequestAsync(session, request);
        }
        finally
        {
            _closeArbiter.Release(request);
        }
    }

    /// <summary>
    /// The close cycle every path shares: poll, resolve the guards that deferred, retry once.
    /// </summary>
    /// <remarks>
    /// The retry runs EXACTLY once. It can succeed without any guard changing its answer because
    /// clearance lives in the arbiter, not in the guard - so implementers are never trusted to
    /// "answer allow next time", and a second deferral is reported as a refusal rather than
    /// looping. Everything awaited here happens outside the synchronous close primitive.
    /// </remarks>
    private async Task<PaneCloseResult> CloseSessionWithRequestAsync(
        SessionTabViewModel session,
        CloseRequest request)
    {
        PaneCloseResult result = CloseSessionInternal(session, request);
        if (result.Outcome != PaneCloseOutcome.Deferred)
        {
            ReportIfBlocked(session, result);
            return result;
        }

        IReadOnlyList<object?> hosts = LeafHosts(session);
        if (!await _closeArbiter.ResolveAsync(request, hosts))
        {
            PaneCloseResult refused = PaneCloseResult.Blocked(
                result.ReasonKey ?? CloseGuardLocaleKeys.BlockedGeneric);
            ReportIfBlocked(session, refused);
            return refused;
        }

        result = CloseSessionInternal(session, request);
        if (result.Outcome == PaneCloseOutcome.Deferred)
        {
            result = PaneCloseResult.Blocked(result.ReasonKey ?? CloseGuardLocaleKeys.BlockedGeneric);
        }

        ReportIfBlocked(session, result);
        return result;
    }

    /// <summary>
    /// Asks every guarded pane of every open session, detached windows included, whether the
    /// application may exit. False means the user kept the window open.
    /// </summary>
    internal async Task<bool> ConfirmCloseForExitAsync(bool workspaceLocked = false)
    {
        // Locked: no tool prompt, file dialog or pane title may appear behind the lock, so the
        // close proceeds as it did before the sweep existed. Nobody was asked, so no consent a
        // pane recorded stands for this exit.
        if (workspaceLocked)
        {
            if (_localCopies is { HasRunning: true })
            {
                Core.Logging.FileLogger.Warn("[LocalFileBrowser] exit while locked: the running local copies are stopped");
                await StopLocalCopiesAsync();
            }

            return true;
        }

        // Asked of the application, not of the views: a copy goes on after its tab has closed.
        if (_localCopies is { HasRunning: true }
            && !await _dialogService.ShowConfirmAsync(
                _localizer["FileBrowserCopyExitTitle"],
                _localizer["FileBrowserCopyExitMessage"],
                "warning",
                _localizer["FileBrowserCopyExitConfirm"],
                _localizer["BtnCancel"]))
        {
            return false;
        }

        List<ExitCloseHost> hosts =
        [
            .. AllOpenSessions.SelectMany(session =>
                Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent)
                    // A tab with one pane is named as its tab is, renamed or not.
                    .Select(pane => new ExitCloseHost(
                        pane.HostControl, session.IsSplit ? pane.Title : session.DisplayTitle)))
        ];

        CloseRequest? sweepRequest = null;
        bool confirmed = await ExitCloseGuardSweep.ConfirmAsync(
            hosts,
            _closeArbiter,
            (reasonKey, title) => _dialogService.ShowInfo(
                _localizer[CloseGuardLocaleKeys.BlockedTitle],
                _localizer.Format(reasonKey, title)),
            request => sweepRequest = request);

        // A yes to the exit stands only for the consents given under this sweep's request; a no
        // leaves the window open, so none of them stands.
        foreach (ExitCloseHost host in hosts)
        {
            if (host.Control is not IInlineEditTeardownTarget target)
            {
                continue;
            }

            if (confirmed && sweepRequest is not null)
            {
                target.ConfirmExitConsent(sweepRequest.RequestId);
            }
            else
            {
                target.RevokeExitConsent();
            }
        }

        // Stopped only once nothing else can keep the window open.
        if (confirmed)
        {
            await StopLocalCopiesAsync();
        }

        return confirmed;
    }

    private async Task StopLocalCopiesAsync()
    {
        if (_localCopies is null)
        {
            return;
        }

        Task stopped = _localCopies.CancelAllAsync();
        if (await Task.WhenAny(stopped, Task.Delay(LocalCopyStopTimeout)) != stopped)
        {
            Core.Logging.FileLogger.Warn("[LocalFileBrowser] a local copy did not stop before the exit");
        }
    }

    /// <summary>
    /// Withdraws every consent the exit sweep confirmed, because the exit did not go ahead after
    /// all: the window stays open and the panes with it.
    /// </summary>
    internal void RevokeExitConsent()
    {
        foreach (SessionTabViewModel session in AllOpenSessions)
        {
            foreach (SessionPaneModel pane in Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent))
            {
                (pane.HostControl as IInlineEditTeardownTarget)?.RevokeExitConsent();
            }
        }
    }

    /// <summary>
    /// Tells every pane host that the workspace lock is about to tear it down, so the reason of an
    /// unsaved edit kept on the way out stays "locked" even when the disposal runs after the unlock.
    /// A host that fails is logged without stopping the lock.
    /// </summary>
    internal void NoteLockTeardown()
    {
        foreach (SessionTabViewModel session in AllOpenSessions)
        {
            foreach (SessionPaneModel pane in Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent))
            {
                if (pane.HostControl is not IInlineEditTeardownTarget target)
                {
                    continue;
                }

                try
                {
                    target.NoteLockTeardown();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Core.Logging.FileLogger.Warn(
                        $"NoteLockTeardown failed for pane '{pane.PaneId}': {ex.GetType().Name}");
                }
            }
        }
    }

    private static IReadOnlyList<object?> LeafHosts(SessionTabViewModel session)
        => [.. Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent)
                 .Select(pane => pane.HostControl)];

    private void ReportIfBlocked(SessionTabViewModel session, PaneCloseResult result)
    {
        if (result.Outcome != PaneCloseOutcome.Blocked || result.ReasonKey is null)
        {
            return;
        }

        _dialogService.ShowInfo(
            _localizer[CloseGuardLocaleKeys.BlockedTitle],
            _localizer.Format(result.ReasonKey, session.DisplayTitle));
    }

    /// <summary>
    /// Confirms a fixed group of connected sessions once, then closes every target
    /// without repeating the per-session confirmation. Busy tool tabs keep the
    /// existing fail-closed behavior of <see cref="ISplitService.CloseAllPanes"/>.
    /// </summary>
    internal async Task CloseSessionsAsync(
        IReadOnlyList<SessionTabViewModel> sessions,
        DisconnectReason reason)
    {
        int connectedCount = sessions.Count(session =>
            Core.Models.SplitTreeHelper.EnumerateLeaves(session.RootContent)
                .Any(pane => ConnectionStateSets.IsConnected(pane.Status)));

        if (connectedCount > 0)
        {
            string title = _localizer["ConfirmCloseSessionGroupTitle"];
            string message = _localizer.Format(
                "ConfirmCloseSessionGroupMessage",
                sessions.Count,
                connectedCount);
            bool confirmed = await _dialogService.ShowConfirmAsync(title, message, "warning");
            if (!confirmed)
            {
                return;
            }
        }

        await RememberAsOneGestureAsync(async () =>
        {
            foreach (SessionTabViewModel session in sessions)
            {
                await CloseSessionAsync(session, reason, confirm: false);
            }
        });
    }

    /// <summary>
    /// Synchronously closes the exact tab whose host materialization failed, so
    /// tunnel release occurs before the connection pipeline tears down its state.
    /// </summary>
    /// <remarks>
    /// Silent: the host never materialized, so there is no work to protect and no user to ask.
    /// </remarks>
    internal void CloseFailedMaterialization(SessionTabViewModel session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (!AllOpenSessions.Contains(session))
        {
            return;
        }

        CloseSessionInternal(session, CloseRequest.Silent(DisconnectReason.FailedSession));
    }

    /// <summary>
    /// Closes a session without showing a confirmation dialog.
    /// Used by <see cref="CloseAllSessions"/> to avoid multiple prompts.
    /// Delegates per-pane cleanup to <see cref="ISplitService.CloseAllPanes"/>.
    /// </summary>
    private PaneCloseResult CloseSessionInternal(
        SessionTabViewModel session,
        CloseRequest request)
    {
        PaneCloseResult result = _splitService.CloseAllPanes(session, request);
        if (!result.IsClosed)
        {
            // Withheld: either terminally, or pending an asynchronous decision. Either way nothing
            // was torn down, and it is the caller's job to decide what happens next.
            return result;
        }

        RemoveFromStrip(session);
        RememberClosedTab(session, request);

        HasActiveSessions = ActiveSessions.Count > 0;
        session.MarkClosed();
        return PaneCloseResult.Closed;
    }

    /// <summary>
    /// Takes a tab out of the strip. When it was the selected tab, its neighbour is selected: the
    /// tab that takes its place, or the one before it when it was last, as browsers and editors do.
    /// </summary>
    /// <remarks>
    /// The last tab of the strip used to be selected instead, so closing tab 3 of 10 jumped to
    /// tab 10.
    /// </remarks>
    internal void RemoveFromStrip(SessionTabViewModel session)
    {
        ArgumentNullException.ThrowIfNull(session);

        int index = ActiveSessions.IndexOf(session);
        if (index < 0)
        {
            return;
        }

        // Read before the removal: a view bound to the selection may move it while the item goes.
        bool wasSelected = ReferenceEquals(ActiveSession, session);
        ActiveSessions.RemoveAt(index);
        if (wasSelected || ReferenceEquals(ActiveSession, session))
        {
            ActiveSession = ActiveSessions.Count == 0
                ? null
                : IsTabGroupRowActive
                    ? NeighbourToSelectAfterRemoval(index)
                    : ActiveSessions[Math.Min(index, ActiveSessions.Count - 1)];
        }
    }

    /// <summary>
    /// On the folders' own row: the tab that takes the removed tab's place when it is shown, else
    /// the nearest shown neighbour (after it first, then before), else that tab anyway. Selecting
    /// a tab folded away would swap the folder shown, which closing a tab should not do.
    /// </summary>
    private SessionTabViewModel NeighbourToSelectAfterRemoval(int removedIndex)
    {
        int preferred = Math.Min(removedIndex, ActiveSessions.Count - 1);
        for (int distance = 0; distance < ActiveSessions.Count; distance++)
        {
            int after = preferred + distance;
            if (after < ActiveSessions.Count && !ActiveSessions[after].IsHiddenInCollapsedGroup)
            {
                return ActiveSessions[after];
            }

            int before = preferred - distance;
            if (before >= 0 && !ActiveSessions[before].IsHiddenInCollapsedGroup)
            {
                return ActiveSessions[before];
            }
        }

        return ActiveSessions[preferred];
    }

    /// <summary>
    /// Closes all sessions without prompting. Used during application shutdown, when WPF can no longer create dialogs.
    /// </summary>
    /// <remarks>
    /// Silent, and this is the one place where that is unambiguously right: the application is
    /// exiting, no dialog can be created any more, and a guard that withheld a pane here would
    /// leave its host undisposed rather than protect anything.
    /// <para>
    /// Reserved for application exit. The Close All command is a user gesture and drives the
    /// interactive path instead - a guard exists precisely to be consulted there.
    /// </para>
    /// <para><b>Per session, because one session's failure is not the others'.</b> This ran as a
    /// bare loop, so the first session that threw ended the cleanup for every session behind it -
    /// and one reliably did, at exit, on the very path this exists to serve. The caller's single
    /// catch logged the message and moved on to the next cleanup step, which reads exactly like
    /// success. What is lost is not tidiness: a session that is never closed is a host never
    /// disposed and a view never torn down, so anything a view settles on its way out stays
    /// unsettled and any connection waiting on it waits forever.</para>
    /// </remarks>
    public void CloseAllSessionsSilently()
    {
        foreach (var session in ActiveSessions.ToList())
        {
            try
            {
                CloseSessionInternal(session, CloseRequest.Silent(DisconnectReason.UserAction));
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.WarnDetailed(
                    $"Silent close failed for {Core.Logging.LogIdentity.Session(session.ServerId)}, continuing with the remaining sessions",
                    ex);
            }
        }
    }

    [RelayCommand]
    private async Task CloseAllSessions()
    {
        // Count connected sessions to decide whether to prompt
        int connectedCount = ActiveSessions.Count(s =>
            Core.Models.SplitTreeHelper.EnumerateLeaves(s.RootContent)
                .Any(pane => ConnectionStateSets.IsConnected(pane.Status)));

        if (connectedCount > 0)
        {
            string title = _localizer["ConfirmCloseAllTabs"];
            string message = _localizer.Format("ConfirmCloseAllTabsMessage", ActiveSessions.Count, connectedCount);
            bool confirmed = await _dialogService.ShowConfirmAsync(title, message, "warning");
            if (!confirmed)
            {
                return;
            }
        }

        // A user gesture, so every session goes through the interactive driver and its guards. The
        // group confirmation above settles "do you want to close these"; it says nothing about work
        // in flight, which is what a guard is for. Routing this through the silent path would have
        // torn down a running transfer without ever asking.
        await RememberAsOneGestureAsync(async () =>
        {
            foreach (SessionTabViewModel session in ActiveSessions.ToList())
            {
                // A session that refuses does not stop the others, matching what this command did
                // before guards existed: it closed everything it could.
                await CloseSessionAsync(session, DisconnectReason.UserAction, confirm: false);
            }
        });
    }

    [RelayCommand]
    private void ToggleFullscreen()
    {
        // Fullscreen toggle will be implemented in Phase 5B with the view layer
    }
}
