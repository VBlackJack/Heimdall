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

using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Extensions;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.Views;
using Heimdall.Core.Codecs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Ssh;
using Heimdall.Terminal;
using AppDialogs = Heimdall.App.Views.Dialogs;
using AppDialogViewModels = Heimdall.App.ViewModels.Dialogs;

namespace Heimdall.App.ViewModels.Session;

/// <summary>
/// Session-lifecycle coordinator. Owns the wire-up of SplitService +
/// EmbeddedSessionManager + ServerList.SessionReady, the broadcast-mode
/// cluster (toggle + fan-out + per-view indicators), and the async
/// handlers that materialize new session tabs
/// (<see cref="OnSessionReady"/>), auto-open SFTP companion panes
/// (<see cref="AutoOpenSftpAsync"/>) and reconnect stale sessions
/// (<see cref="OnReconnectRequestedAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// Composition: instantiated inside <see cref="MainViewModel"/>'s
/// constructor (<see cref="MainViewModel.Session"/>) - no DI registration.
/// Follows the same pattern as <c>TunnelsViewModel</c> and
/// <c>ScheduledTasksViewModel</c>: takes <see cref="MainViewModel"/> as
/// first ctor parameter and reaches other sub-VMs
/// (<c>ServerList</c>, <c>Connection</c>, <c>Split</c>, <c>Tunnels</c>)
/// through <c>_main.X</c>.
/// </para>
/// <para>
/// The coordinator wires 8 external callbacks in its constructor:
/// 5 <c>Split.*</c> providers/setters and 3 <see cref="IEmbeddedSessionManager"/>
/// callbacks (<c>BroadcastCallback</c>, <c>IsBroadcastActive</c>,
/// <c>ReconnectRequestedCallback</c>). The <c>OpenToolCallback</c> stays
/// on <see cref="MainViewModel"/> because <c>OpenToolTabAsync</c> is a
/// shell concern shared with the sidebar/tools-tab/palette consumers.
/// </para>
/// </remarks>
public sealed partial class SessionCoordinator : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;
    private readonly LocalizationManager _localizer;
    private readonly IConfigManager _configManager;

    /// <summary>Null only on the test-only instance built without a configuration manager.</summary>
    private readonly SharedPostConnectTrust? _sharedPostConnectTrust;
    private readonly IEmbeddedSessionManager _embeddedSessionManager;

    /// <summary>
    /// The sizes a Plink launch falls back on when its view is absent or silent. Shared with the
    /// split service and the session manager, which feed it.
    /// </summary>
    private readonly TerminalSizeHints _sizeHints = new();

    /// <summary>The whole width, in percent, the terminal and SFTP companion shares add up to.</summary>
    private const int CompanionWidthTotalPercent = 100;

    /// <summary>
    /// The companion pane standing in the tab from SessionStarting until the companion connects,
    /// keyed by SSH session id. Present so the terminal page measures its final width before a
    /// launch that can never resize; removed on every path where the companion does not come.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SessionPaneModel> _companionPlaceholders =
        new(StringComparer.Ordinal);

    /// <summary>
    /// The profile the companion will connect with: the inventory profile the connect read, carried
    /// from the start of the session. The companion deliberately uses this connect-time profile
    /// rather than reading the inventory again, so the placeholder decision and the companion
    /// cannot disagree, whatever is edited while the session connects.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ServerProfileDto> _companionProfiles =
        new(StringComparer.Ordinal);

    /// <summary>
    /// The sessions whose pending companion pane was withdrawn because the embedded client failed to
    /// authenticate and the connect moved on to Plink: the companion would share that client's
    /// credentials and could never prompt, so it is not opened once the session is ready.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _withdrawnCompanions =
        new(StringComparer.Ordinal);

    /// <summary>
    /// For a session whose companion pane was withdrawn, the task that completes when the terminal
    /// page reports a wider size, so the Plink launch that follows is made at the full width. Taken
    /// by the first size lookup that is allowed to wait.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<TerminalSize>> _pendingRelayouts =
        new(StringComparer.Ordinal);

    /// <summary>
    /// The profile whose manual reconnect is running in this async flow. Lets the session that the
    /// reconnect starts, and only that one, take the size of the terminal it replaces.
    /// </summary>
    private readonly AsyncLocal<string?> _manualReconnectProfileId = new();
    private readonly IPostConnectSequenceRunner _postConnectSequenceRunner;
    private readonly IPostConnectStepResolver _postConnectStepResolver;

    /// <summary>The longest the lookup of linked entry titles may hold a trust question back.</summary>
    private static readonly TimeSpan DefaultLinkedTitleLookupTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long the lookup may hold a trust question back; settable for tests.</summary>
    internal TimeSpan LinkedTitleLookupTimeout { get; set; } = DefaultLinkedTitleLookupTimeout;

    /// <summary>No title known: the rows of a trust question name a linked entry by its id.</summary>
    private static readonly IReadOnlyDictionary<string, string> EmptyLinkedTitles =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly IUiDispatcher _uiDispatcher;
    private readonly Dictionary<string, ConnectingSessionCancellation> _connectingCancellations = [];

    /// <summary>
    /// The SSH views mounted in their "Connecting" state, by session id. Written on the UI
    /// thread; read by the SSH handler from the connect thread to size the PTY, hence concurrent.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, EmbeddedSshView> _connectingSshViews =
        new(StringComparer.Ordinal);

    /// <summary>
    /// The detached profile and settings a shared SSH connection is being made with, by session
    /// id, from SessionStarting until the session is ready or the attempt failed. Their companion
    /// SFTP pane signs in with the same passwords: remembered, typed or from the vault.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SshConnectionInputs> _sharedSshConnectionInputs =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReconnectChainState> _reconnectChainsBySessionId = [];
    private readonly HashSet<ReconnectChainState> _activeReconnectChains = [];
    private readonly AsyncLocal<ReconnectChainState?> _currentReconnectChain = new AsyncLocal<ReconnectChainState?>();
    private readonly object _reconnectChainGate = new object();
    private bool _disposed;

    internal Func<TimeSpan, CancellationToken, Task> ReconnectDelayAsync { get; set; } =
        static (delay, cancellationToken) => Task.Delay(delay, cancellationToken);

    internal int ActiveReconnectChainCount
    {
        get
        {
            lock (_reconnectChainGate)
            {
                return _activeReconnectChains.Count;
            }
        }
    }

    /// <summary>
    /// Creates a new session coordinator and installs the 8 external
    /// wire-ups + the <see cref="ServerList.SessionReady"/> event handler.
    /// </summary>
    public SessionCoordinator(
        MainViewModel main,
        LocalizationManager localizer,
        IConfigManager configManager,
        IEmbeddedSessionManager embeddedSessionManager,
        IPostConnectSequenceRunner postConnectSequenceRunner,
        IPostConnectStepResolver postConnectStepResolver,
        IUiDispatcher uiDispatcher)
        : this(
            main,
            localizer,
            configManager,
            embeddedSessionManager,
            postConnectSequenceRunner,
            postConnectStepResolver,
            uiDispatcher,
            wireUpCallbacks: true)
    {
    }

    internal static SessionCoordinator CreateForTests(IUiDispatcher uiDispatcher)
    {
        return new SessionCoordinator(
            main: null!,
            localizer: null!,
            configManager: null!,
            embeddedSessionManager: null!,
            postConnectSequenceRunner: null!,
            postConnectStepResolver: null!,
            uiDispatcher,
            wireUpCallbacks: false);
    }

    private SessionCoordinator(
        MainViewModel main,
        LocalizationManager localizer,
        IConfigManager configManager,
        IEmbeddedSessionManager embeddedSessionManager,
        IPostConnectSequenceRunner postConnectSequenceRunner,
        IPostConnectStepResolver postConnectStepResolver,
        IUiDispatcher uiDispatcher,
        bool wireUpCallbacks)
    {
        _main = main;
        _localizer = localizer;
        _configManager = configManager;
        _embeddedSessionManager = embeddedSessionManager;
        _postConnectSequenceRunner = postConnectSequenceRunner;
        _postConnectStepResolver = postConnectStepResolver;
        _sharedPostConnectTrust = configManager is null ? null : new SharedPostConnectTrust(configManager);
        _uiDispatcher = uiDispatcher;

        if (!wireUpCallbacks)
        {
            return;
        }

        // Wire SplitService callbacks for access to session tab state
        _main.Split.ActiveSessionsProvider = () => _main.Connection.ActiveSessions;
        _main.Split.ActiveSessionProvider = () => _main.Connection.ActiveSession;
        _main.Split.NoteNewConnection = threshold => _main.Connection.NoteNewConnection(threshold);
        _main.Split.SetActiveSession = s => _main.Connection.ActiveSession = s;
        _main.Split.SetHasActiveSessions = v => _main.Connection.HasActiveSessions = v;
        _main.Split.SetStatusText = s => _main.StatusText = s;

        // Wire ConnectionService status-text relay
        _main.ServerList.ConnectionService.SetStatusText = s => _main.StatusText = s;

        // One hint table for the window: the views feed it, the pane reconnect and the tab
        // reconnect leave the size of the terminal they replace in it, the size relay reads it.
        _main.Split.SizeHints = _sizeHints;
        _main.Split.EnsureWindowsHello = (settings, ct) => _main.ServerList.EnsureWindowsHelloAsync(settings, ct);
        _main.Split.PreparePaneCredentials = (server, settings, ct) =>
            _main.ServerList.PreparePaneCredentialsAsync(server, settings, ct);
        _main.Split.DeferReconnectWhileLocked = (tab, pane) =>
            DeferPaneReconnectWhileLocked(tab, pane, automatic: false, seedAttempt: 0, maxAttempts: 0);
        _main.Split.SshPaneConnected = (tab, serverId, displayName, sshSession, automatic) =>
            RunPostConnectSequenceAsync(
                    tab,
                    serverId,
                    displayName,
                    sshSession,
                    _main.Split.GetSessionToken(tab),
                    automatic)
                .SafeFireAndForget();
        _main.Split.IsSessionConnecting = tab => _connectingSshViews.ContainsKey(tab.ServerId);
        if (_embeddedSessionManager is EmbeddedSessionManager concreteSessionManager)
        {
            concreteSessionManager.SizeHints = _sizeHints;

            // The notice that an unsaved edit was kept goes to the main status line. The service
            // itself comes from the container, which filled it into the manager.
            if (concreteSessionManager.EditRecovery is { } editRecovery)
            {
                editRecovery.SetStatusText = text => _main.StatusText = text;
                editRecovery.KeptCountChanged = _main.RefreshRecoveredEditsAvailability;
            }
        }

        // Wire the PTY-size relay: the SSH handler asks, just before it creates the PTY, what
        // size the connecting view's page has reported, waiting for it on the Plink path.
        _main.ServerList.ConnectionService.ResolveInitialTerminalSize =
            (sessionId, wait, token) => ResolveConnectingTerminalSizeAsync(sessionId, wait, token, extend: false);
        _main.ServerList.ConnectionService.ResolveInitialTerminalSizeExtended =
            (sessionId, wait, token) => ResolveConnectingTerminalSizeAsync(sessionId, wait, token, extend: true);

        // The embedded client could not authenticate and Plink takes over: the pending file panel
        // can never connect, so the terminal gets its full width back before Plink launches.
        _main.ServerList.ConnectionService.PlinkRetryStarting = OnPlinkRetryStarting;

        // Wire connect-time execution-trust confirmation relay
        _main.ServerList.ConnectionService.ConfirmExecution = ConfirmExecutionWithTitlesAsync;
        _main.ServerList.ConnectionService.ConfirmSshStartupTrust = ConfirmSshStartupTrustAsync;
        _main.ServerList.ConnectionService.ConfirmRemoteForwardTrust = AuthorizeRemoteForwardAsync;

        // Wire broadcast relay so terminal views can fan out input
        _embeddedSessionManager.BroadcastCallback = BroadcastToAllTerminals;
        _embeddedSessionManager.IsBroadcastActive = () => IsBroadcastMode;

        // Wire SSH reconnect: close the old session tab and re-connect from scratch
        _embeddedSessionManager.ReconnectRequestedCallback = OnReconnectRequested;
        _embeddedSessionManager.ReconnectPaneRequestedCallback = OnReconnectPaneRequested;
        _embeddedSessionManager.DisconnectRequestedCallback = OnDisconnectRequested;
        _embeddedSessionManager.EditServerRequestedCallback = OnEditServerRequested;
        // Wire overlay Close button: tear down the whole tab through the shared lifecycle path.
        _embeddedSessionManager.CloseRequestedCallback = OnCloseRequested;
        _embeddedSessionManager.HostReconnectRequestedCallback = OnHostReconnectRequested;
        _embeddedSessionManager.HostCloseRequestedCallback = OnHostCloseRequested;
        _embeddedSessionManager.TerminalFilesDroppedCallback = OnTerminalFilesDropped;
        _embeddedSessionManager.HostOwnerResolver = (createdFor, pane) =>
            ResolveHostOwner(_main.Connection.AllOpenSessions, createdFor, pane).Owner;

        // Subscribe to ServerList session lifecycle events to materialize session tabs.
        _main.ServerList.SessionStarting += OnSessionStarting;
        _main.ServerList.SessionStartFailed += OnSessionStartFailed;
        _main.ServerList.SessionReady += OnSessionReady;
        _main.ServerList.SessionFailed += OnSessionFailed;

        // The targeted-pane count spans every open tab, and several paths outside this class
        // close one; follow the list rather than ask each of them to announce it.
        _main.Connection.ActiveSessions.CollectionChanged += OnActiveSessionsChanged;
        _main.Connection.DetachedSessionsChanged += RefreshBroadcastChrome;
    }

    /// <summary>The open tabs whose split layout this coordinator follows.</summary>
    private readonly HashSet<SessionTabViewModel> _observedTabs = [];

    private void OnActiveSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Resynchronised from the list itself rather than from the event's item lists: a Reset
        // carries no old items, and a tab missed here would be listened to forever.
        var current = new HashSet<SessionTabViewModel>(_main.Connection.ActiveSessions);
        foreach (SessionTabViewModel gone in _observedTabs.Where(tab => !current.Contains(tab)).ToList())
        {
            gone.PropertyChanged -= OnObservedTabPropertyChanged;
            _observedTabs.Remove(gone);
            PurgePlinkRetryState(gone.ServerId);
        }

        foreach (SessionTabViewModel added in current.Where(_observedTabs.Add))
        {
            added.PropertyChanged += OnObservedTabPropertyChanged;
        }

        OnPropertyChanged(nameof(BroadcastScopeLabel));
        RefreshBroadcastChrome();
    }

    // A tab moved to its own window, or back, changes what its terminal may show.
    private void RefreshBroadcastChrome()
    {
        if (IsBroadcastMode)
        {
            UpdateBroadcastIndicators(true);
            RefreshBroadcastTabMarkers();
        }
    }

    /// <summary>
    /// A targeted pane can close inside a split without the tab list changing; every split
    /// operation replaces the tab's root, so that is what is followed.
    /// </summary>
    private void OnObservedTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionTabViewModel.RootContent))
        {
            OnPropertyChanged(nameof(BroadcastScopeLabel));
        }
    }

    // ── Broadcast mode ───────────────────────────────────────────────

    /// <summary>
    /// True while broadcast mode is active: keystrokes typed in one
    /// terminal view fan out to the terminal panes in <see cref="BroadcastScope"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBroadcastSelectionActive))]
    private bool _isBroadcastMode;

    /// <summary>
    /// Active broadcast scope. CurrentTab (default), AllTabs, and SelectedPanes
    /// (per-pane subset, Lot B). Mirrors <see cref="AppSettings.BroadcastScope"/> and
    /// is persisted when changed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BroadcastScopeLabel))]
    [NotifyPropertyChangedFor(nameof(IsBroadcastSelectionActive))]
    private BroadcastScope _broadcastScope = BroadcastScope.CurrentTab;

    /// <summary>
    /// True when per-session broadcast target selection is active (broadcast mode on
    /// AND scope is SelectedPanes). Drives the visibility of the tab-strip target
    /// markers. Notifies whenever broadcast mode or scope changes.
    /// </summary>
    public bool IsBroadcastSelectionActive =>
        IsBroadcastMode && BroadcastScope == BroadcastScope.SelectedPanes;

    /// <summary>Localized tooltip for the broadcast toggle button (scope-aware when on).</summary>
    public string BroadcastToggleTooltip => IsBroadcastMode
        ? _localizer.Format("BroadcastModeOn", BroadcastScopeLabel)
        : _localizer["TooltipToggleBroadcast"];

    /// <summary>Localized label for the broadcast scope indicator near the toolbar button.</summary>
    public string BroadcastScopeLabel => BroadcastScope switch
    {
        BroadcastScope.AllTabs => _localizer["BroadcastScopeAllTabs"],
        BroadcastScope.SelectedPanes => _localizer.Format("BroadcastScopeSelectedPanes", CountBroadcastTargets()),
        _ => _localizer["BroadcastScopeCurrentTab"],
    };

    /// <summary>
    /// Rewords the coordinator's localized lines after an interface language switch. Called by the
    /// shell's own language refresh, on the UI thread.
    /// </summary>
    internal void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(BroadcastScopeLabel));

        // A forced RDP mode is stored on its tab as worded text, so it is re-worded rather than
        // re-announced; setting it raises the tab's title and tooltip.
        foreach (SessionTabViewModel tab in _main.Connection.ActiveSessions)
        {
            if (tab.RdpModeOverride != RdpModeOverride.UseProfile)
            {
                tab.RdpModeOverrideSuffix = RdpModeOverrideSuffixFor(tab.RdpModeOverride);
            }
        }
    }

    /// <summary>
    /// Keeps <see cref="BroadcastToggleTooltip"/> in step with <see cref="BroadcastScopeLabel"/>,
    /// which it embeds while broadcast is on.
    /// </summary>
    /// <remarks>
    /// One rule here rather than a second notification beside every raise of the label: a pane or
    /// tab selection raised the label alone, so the tooltip kept the target count from before.
    /// </remarks>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(BroadcastScopeLabel))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(BroadcastToggleTooltip)));
        }
    }

    /// <summary>
    /// Generated partial: updates the per-view broadcast indicators and
    /// refreshes the tooltip whenever <see cref="IsBroadcastMode"/> flips.
    /// </summary>
    partial void OnIsBroadcastModeChanged(bool value)
    {
        UpdateBroadcastIndicators(value);
        OnPropertyChanged(nameof(BroadcastToggleTooltip));
        RefreshBroadcastTabMarkers();
    }

    /// <summary>
    /// Toggles <see cref="IsBroadcastMode"/> and reports the transition in
    /// the shell status bar. Enabling broadcast while the scope is
    /// <see cref="Heimdall.Core.Models.BroadcastScope.AllTabs"/> first asks for
    /// confirmation because input would reach terminal panes in other tabs;
    /// <see cref="Heimdall.Core.Models.BroadcastScope.CurrentTab"/> never prompts.
    /// </summary>
    [RelayCommand]
    private async Task ToggleBroadcastAsync()
    {
        if (IsBroadcastMode)
        {
            IsBroadcastMode = false;
            _main.StatusText = _localizer["BroadcastModeOff"];
            return;
        }

        SyncBroadcastScopeFromSettings();

        if (BroadcastScope == BroadcastScope.AllTabs
            && !await ConfirmAllTabsBroadcastAsync())
        {
            return;
        }

        IsBroadcastMode = true;
        _main.StatusText = _localizer.Format("BroadcastModeOn", BroadcastScopeLabel);
    }

    /// <summary>
    /// Cycles the broadcast scope CurrentTab -> AllTabs -> SelectedPanes -> CurrentTab.
    /// Switching to AllTabs while broadcast is already active requires confirmation
    /// (Lot A). Entering SelectedPanes resets every pane to "not a target" so the
    /// subset starts empty (explicit opt-in); SelectedPanes never prompts.
    /// </summary>
    [RelayCommand]
    private async Task CycleBroadcastScopeAsync()
    {
        SyncBroadcastScopeFromSettings();

        var next = BroadcastScope switch
        {
            BroadcastScope.CurrentTab => BroadcastScope.AllTabs,
            BroadcastScope.AllTabs => BroadcastScope.SelectedPanes,
            _ => BroadcastScope.CurrentTab,
        };

        if (next == BroadcastScope.AllTabs
            && IsBroadcastMode
            && !await ConfirmAllTabsBroadcastAsync())
        {
            return;
        }

        if (next == BroadcastScope.SelectedPanes)
        {
            ResetBroadcastTargets();
        }

        BroadcastScope = next;
        await PersistBroadcastScopeAsync(next);

        // Reflect the new scope in the per-pane toggles/badges while broadcast is on.
        if (IsBroadcastMode)
        {
            UpdateBroadcastIndicators(true);
        }

        RefreshBroadcastTabMarkers();
        OnPropertyChanged(nameof(BroadcastScopeLabel));

        // While broadcast is on, the status reflects the active scope; otherwise it
        // just reports the new default scope.
        _main.StatusText = IsBroadcastMode
            ? _localizer.Format("BroadcastModeOn", BroadcastScopeLabel)
            : _localizer.Format("BroadcastScopeStatus", BroadcastScopeLabel);
    }

    private Task<bool> ConfirmAllTabsBroadcastAsync()
    {
        return _main.DialogService.ShowConfirmAsync(
            _localizer["BroadcastAllTabsConfirmTitle"],
            _localizer["BroadcastAllTabsConfirmMessage"],
            "warning");
    }

    private void SyncBroadcastScopeFromSettings()
    {
        if (_main.CurrentSettings?.BroadcastScope is { } scope && scope != BroadcastScope)
        {
            BroadcastScope = scope;
        }
    }

    private async Task PersistBroadcastScopeAsync(BroadcastScope scope)
    {
        if (_main.CurrentSettings is not null)
        {
            _main.CurrentSettings.BroadcastScope = scope;
        }

        await _configManager.MergeSettingAsync(s => s.BroadcastScope = scope);
    }

    /// <summary>
    /// Whether a detached terminal shows the BROADCAST badge: what is typed there is sent to other
    /// terminals in every scope but Current tab, where its own window holds the only pane.
    /// </summary>
    internal static bool ShowsBroadcastBadgeWhenDetached(BroadcastScope scope)
        => scope != BroadcastScope.CurrentTab;

    /// <summary>
    /// Updates the per-pane broadcast chrome on all open SSH/Local terminal views.
    /// In SelectedPanes mode each terminal pane of a tab in the strip shows an include/exclude
    /// toggle whose state mirrors <see cref="SessionPaneModel.IsBroadcastTarget"/>; otherwise
    /// the generic broadcast badge reflects whether broadcast mode is active. A detached window
    /// can never be a target, so it shows no toggle, and a badge only where what is typed there
    /// is sent (<see cref="ShowsBroadcastBadgeWhenDetached"/>).
    /// </summary>
    private void UpdateBroadcastIndicators(bool active)
    {
        bool selectionMode = active && BroadcastScope == BroadcastScope.SelectedPanes;
        int matchedTerminalPanes = 0;

        foreach (var session in _main.Connection.AllOpenSessions.Distinct())
        {
            bool detached = !_main.Connection.ActiveSessions.Contains(session);
            foreach (var pane in SplitTreeHelper.EnumerateLeaves(session.RootContent))
            {
                if (pane.HostControl is not EmbeddedSshView sshView)
                {
                    continue;
                }

                matchedTerminalPanes++;
                sshView.SetBroadcastSelectionMode(selectionMode && !detached);

                if (detached)
                {
                    sshView.BroadcastTargetToggleRequested = null;
                    sshView.SetBroadcastIndicator(active && ShowsBroadcastBadgeWhenDetached(BroadcastScope));
                }
                else if (selectionMode)
                {
                    var capturedPane = pane;
                    var capturedView = sshView;
                    capturedView.BroadcastTargetToggleRequested =
                        () => ToggleBroadcastTarget(capturedPane, capturedView);
                    capturedView.SetBroadcastTargetState(capturedPane.IsBroadcastTarget);
                }
                else
                {
                    sshView.BroadcastTargetToggleRequested = null;
                    sshView.SetBroadcastIndicator(active);
                }
            }
        }

        // One-shot diagnostic so a missing per-pane toggle can be diagnosed from the
        // log: confirms selection mode was entered and how many terminal panes matched.
        if (selectionMode && !_broadcastIndicatorDiagnosticLogged)
        {
            _broadcastIndicatorDiagnosticLogged = true;
            FileLogger.Info(
                $"[Broadcast] UpdateBroadcastIndicators: selectionMode={selectionMode}, " +
                $"matchedTerminalPanes={matchedTerminalPanes}");
        }
    }

    private bool _broadcastIndicatorDiagnosticLogged;

    /// <summary>
    /// Toggles a whole session's broadcast-target membership from the tab strip:
    /// flips <see cref="SessionPaneModel.IsBroadcastTarget"/> on every terminal pane
    /// of the session, refreshes each pane's visual state, and updates the tab marker
    /// and the "Selected panes (N)" count. No-op for sessions with no terminal pane
    /// (RDP/VNC/SFTP/FTP/Citrix), which therefore cannot be selected.
    /// </summary>
    [RelayCommand]
    private void ToggleSessionBroadcastTarget(SessionTabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        bool? newValue = BroadcastTargetSelection.ToggleSession(
            tab.RootContent, static p => p.HostControl is EmbeddedSshView);
        if (newValue is null)
        {
            return; // Non-terminal session: not selectable.
        }

        foreach (var pane in SplitTreeHelper.EnumerateLeaves(tab.RootContent))
        {
            if (pane.HostControl is EmbeddedSshView view)
            {
                view.SetBroadcastTargetState(pane.IsBroadcastTarget);
            }
        }

        tab.IsBroadcastTarget = newValue.Value;
        OnPropertyChanged(nameof(BroadcastScopeLabel));
    }

    /// <summary>
    /// Pushes per-tab broadcast-target state (CanBeBroadcastTarget, IsBroadcastTarget,
    /// ShowBroadcastTargetMarker) onto every session tab so the tab-strip markers
    /// reflect the current selection mode and pane flags.
    /// </summary>
    private void RefreshBroadcastTabMarkers()
    {
        bool selectionActive = IsBroadcastSelectionActive;
        foreach (var tab in _main.Connection.ActiveSessions)
        {
            bool canTarget = BroadcastTargetSelection.SessionHasTerminal(
                tab.RootContent, static p => p.HostControl is EmbeddedSshView);
            tab.CanBeBroadcastTarget = canTarget;
            tab.IsBroadcastTarget = BroadcastTargetSelection.IsSessionTargeted(
                tab.RootContent, static p => p.HostControl is EmbeddedSshView);
            tab.ShowBroadcastTargetMarker = selectionActive && canTarget;
            tab.BroadcastTargetAccessibleName = _localizer.Format(
                tab.IsBroadcastTarget
                    ? "A11yBroadcastTabTargetSelected"
                    : "A11yBroadcastTabTargetNotSelected",
                tab.DisplayTitle);
        }
    }

    /// <summary>
    /// Flips a pane's broadcast-target membership in SelectedPanes mode, refreshes
    /// the pane's visual state, and updates the scope indicator count.
    /// </summary>
    private void ToggleBroadcastTarget(SessionPaneModel pane, EmbeddedSshView view)
    {
        pane.IsBroadcastTarget = !pane.IsBroadcastTarget;
        view.SetBroadcastTargetState(pane.IsBroadcastTarget);
        RefreshBroadcastTabMarkers();
        OnPropertyChanged(nameof(BroadcastScopeLabel));
    }

    /// <summary>Clears the broadcast-target flag on every pane (used when entering SelectedPanes).</summary>
    private void ResetBroadcastTargets()
    {
        foreach (var session in _main.Connection.AllOpenSessions)
        {
            session.IsBroadcastTarget = false;
            foreach (var pane in SplitTreeHelper.EnumerateLeaves(session.RootContent))
            {
                pane.IsBroadcastTarget = false;
            }
        }
    }

    /// <summary>Counts terminal panes currently marked as broadcast targets, across every tab.</summary>
    private int CountBroadcastTargets()
        => BroadcastTargetSelection.CountTargets(
            _main.Connection.ActiveSessions.Select(s => (ISplitContent?)s.RootContent),
            static p => p.HostControl is EmbeddedSshView);

    /// <summary>
    /// Fans broadcast input out to the terminal panes resolved for the active
    /// <see cref="BroadcastScope"/>, excluding the originating view and routing
    /// the payload through <see cref="BroadcastFanout"/> (the same
    /// <see cref="SmartPasteGuard"/> the terminal paste path uses). Called by
    /// <see cref="EmbeddedSshView"/> when broadcast mode is enabled.
    /// </summary>
    public void BroadcastToAllTerminals(byte[] data, object? sender)
    {
        if (!IsBroadcastMode)
        {
            return;
        }

        var targets = ResolveBroadcastTargets(sender);
        if (targets.Count == 0)
        {
            return;
        }

        var writers = new List<Action<byte[]>>(targets.Count);
        foreach (var pane in targets)
        {
            if (pane.HostControl is EmbeddedSshView sshView)
            {
                writers.Add(sshView.WriteBytes);
            }
        }

        var previewText = Encoding.UTF8.GetString(data);
        BroadcastFanout.Dispatch(
            data,
            isProduction: false,
            writers,
            risk => ConfirmRiskyBroadcastPaste(risk, previewText));
    }

    /// <summary>
    /// Resolves the in-scope terminal panes for broadcast using the pure
    /// <see cref="BroadcastTargetResolver"/>. The terminal-pane predicate keys on
    /// <see cref="EmbeddedSshView"/>, the shared SSH/local/telnet/WinRM terminal
    /// surface; RDP/VNC/SFTP/FTP/Citrix host controls are never targeted.
    /// </summary>
    private IReadOnlyList<SessionPaneModel> ResolveBroadcastTargets(object? sender)
    {
        var roots = new List<ISplitContent?>(_main.Connection.ActiveSessions.Count);
        foreach (var session in _main.Connection.ActiveSessions)
        {
            roots.Add(session.RootContent);
        }

        // In SelectedPanes mode only the panes the user explicitly marked are
        // targets; the other scopes target every terminal pane in range.
        Func<SessionPaneModel, bool> isBroadcastTarget = BroadcastScope == BroadcastScope.SelectedPanes
            ? static pane => pane.HostControl is EmbeddedSshView && pane.IsBroadcastTarget
            : static pane => pane.HostControl is EmbeddedSshView;

        // Current tab is the tab that was typed in, which a detached window is not: the selected
        // tab of the main window stands in only when no view originated the input. A sender found
        // in no open tab reaches nobody.
        ISplitContent? currentRoot = sender is null
            ? _main.Connection.ActiveSession?.RootContent
            : _main.Connection.AllOpenSessions
                .FirstOrDefault(session => SplitTreeHelper.EnumerateLeaves(session.RootContent)
                    .Any(pane => ReferenceEquals(pane.HostControl, sender)))
                ?.RootContent;

        return BroadcastTargetResolver.ResolveTargets(
            roots,
            currentRoot,
            BroadcastScope,
            sender,
            isBroadcastTarget);
    }

    /// <summary>
    /// Synchronous confirmation for a risky broadcast payload, mirroring the
    /// terminal paste guard dialog (<c>EmbeddedSshView.ConfirmPaste</c>). Returns
    /// true when the user approves fanning the payload out to every in-scope
    /// terminal.
    /// </summary>
    private bool ConfirmRiskyBroadcastPaste(SmartPasteGuard.PasteRisk risk, string previewText)
    {
        if (_localizer is null)
        {
            return false;
        }

        var dialogRisk = risk == SmartPasteGuard.PasteRisk.Dangerous
            ? AppDialogViewModels.PasteRisk.Dangerous
            : AppDialogViewModels.PasteRisk.MultiLine;

        var viewModel = new AppDialogViewModels.PasteConfirmDialogViewModel(
            dialogRisk,
            previewText,
            _localizer);
        var dialog = new AppDialogs.PasteConfirmDialog
        {
            Owner = System.Windows.Application.Current?.MainWindow,
            DataContext = viewModel,
        };

        return dialog.ShowDialog() == true;
    }

    // ── Session lifecycle handlers ───────────────────────────────────

    /// <summary>
    /// Handles the SSH-only session-starting event by mounting the tab and
    /// its embedded terminal view before the SSH connect call completes.
    /// </summary>
    private void OnSessionStarting(
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        ServerProfileDto server,
        AppSettings settings,
        CancellationTokenSource cancellationSource)
    {
        if (!string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ReconnectChainState? reconnectChain = _currentReconnectChain.Value;
        string? reconnectProfileId = reconnectChain?.ServerId ?? _manualReconnectProfileId.Value;
        ServerProfileDto? companionProfile = ResolveCompanionProfile(connectionType, server);
        if (!_uiDispatcher.CheckAccess())
        {
            InvokeOnUi(() => OnSessionStartingCore(
                sessionId,
                originalServerId,
                displayName,
                connectionType,
                server,
                settings,
                cancellationSource,
                reconnectChain,
                companionProfile,
                reconnectProfileId));
            return;
        }

        OnSessionStartingCore(
            sessionId,
            originalServerId,
            displayName,
            connectionType,
            server,
            settings,
            cancellationSource,
            reconnectChain,
            companionProfile,
            reconnectProfileId);
    }

    /// <summary>
    /// The profile the SFTP companion will connect with, or null when it will not open: read the
    /// way the auto-open reads it (the shared copy of a shared session, else the inventory), and
    /// only when the profile has a user name.
    /// </summary>
    /// <remarks>
    /// Not the connection copy: the credential vault writes the user name it found onto that copy,
    /// while the companion is built from the inventory profile and cannot open without a user name
    /// in it. Deciding on the copy put a placeholder where no companion would ever come. The
    /// inventory profile is the one the connect already read, noted by the server list; nothing is
    /// read here, and nothing here can fail the connect.
    /// </remarks>
    private ServerProfileDto? ResolveCompanionProfile(
        string connectionType,
        ServerProfileDto connectionCopy)
    {
        try
        {
            if (!WillOpenSftpCompanion(connectionType, _main.CurrentSettings))
            {
                return null;
            }

            ServerProfileDto? profile = SharedSessionIds.IsSharedProfile(connectionCopy)
                ? connectionCopy
                : (CompanionProfileSource ?? _main.ServerList.InventoryProfileOf)(connectionCopy);
            return string.IsNullOrEmpty(profile?.SshUsername) ? null : profile;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the layout is at stake: the SSH connect goes ahead, without a placeholder.
            FileLogger.Warn($"SFTP companion decision failed, opening the terminal at full width: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return null;
        }
    }

    /// <summary>Where the inventory profile of a connection copy comes from; replaced by tests.</summary>
    internal Func<ServerProfileDto, ServerProfileDto?>? CompanionProfileSource { get; set; }

    private void OnSessionStartingCore(
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        ServerProfileDto server,
        AppSettings settings,
        CancellationTokenSource cancellationSource,
        ReconnectChainState? reconnectChain,
        ServerProfileDto? companionProfile,
        string? reconnectProfileId)
    {
        SessionTabViewModel? existingTab = _main.Connection.ActiveSessions.FirstOrDefault(
            t => string.Equals(t.ServerId, sessionId, StringComparison.Ordinal));
        if (existingTab is not null)
        {
            FileLogger.Warn($"SessionStarting ignored duplicate SSH tab for {LogIdentity.Session(sessionId)}.");
            return;
        }

        SessionTabViewModel tab = _main.Connection.AddSession(
            sessionId,
            displayName,
            connectionType,
            settings.MaxEmbeddedSessions);

        tab.OriginalServerId = originalServerId;
        tab.FailureDetails = null;

        // Decided here, not after the connect: a Plink launch fixes the remote PTY width for good,
        // and a terminal that opens full width and is halved by the companion afterwards leaves the
        // remote wrapping at twice the width it shows.
        if (companionProfile is not null)
        {
            SessionPaneModel companionPlaceholder = new()
            {
                IsPendingCompanion = true,
                ServerId = BuildCompanionSftpSessionId(sessionId),
                OriginalServerId = originalServerId,
                ConnectionType = "SFTP",
                Title = tab.Title,
                Status = SessionStatusTokens.Connecting,
            };
            _companionPlaceholders[sessionId] = companionPlaceholder;
            _companionProfiles[sessionId] = companionProfile;
            tab.RootContent = new SplitContainerModel
            {
                First = tab.PrimaryPane,
                Second = companionPlaceholder,
                Orientation = SplitOrientation.Vertical,
                SplitRatio = CompanionTerminalShare(settings),
                ResetRatio = CompanionTerminalShare(settings)
            };
        }

        // A reconnect left the size of the tab it replaced under the profile id; this session is
        // the one that takes it over.
        if (string.Equals(reconnectProfileId, originalServerId, StringComparison.Ordinal))
        {
            _sizeHints.MovePrevious(originalServerId, sessionId);
        }

        TrackConnectingCancellation(sessionId, tab, cancellationSource);
        if (reconnectChain is not null)
        {
            lock (_reconnectChainGate)
            {
                _reconnectChainsBySessionId[sessionId] = reconnectChain;
            }

            reconnectChain.CurrentSessionId = sessionId;
            EmbeddedSessionManager.TryQueueReconnectSeed(tab, reconnectChain.Attempt, session: null);

            // The tab of the attempt before leaves only now that this one is in the strip, so the
            // strip never shows a gap between two attempts of the chain.
            ReleaseRetainedTab(reconnectChain);
        }

        EmbeddedSshView connectingView = _embeddedSessionManager.CreateConnectingSshHostControl(
            tab, displayName, server, settings);
        tab.HostControl = connectingView;
        _connectingSshViews[sessionId] = connectingView;

        // Only a shared profile: a local companion pane reads its profile again, as it always did.
        if (SharedSessionIds.IsSharedProfile(server))
        {
            _sharedSshConnectionInputs[sessionId] = new SshConnectionInputs(server, settings);
        }

        // The view's Cancel button ends the attempt through the same token a tab close would.
        if (connectingView is not null)
        {
            connectingView.CancelConnectRequested += () =>
            {
                try
                {
                    cancellationSource.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The attempt already finished and released its token.
                }

                // A tab the chain kept between two attempts has no attempt to cancel: the chain
                // itself is what Cancel ends.
                CancelReconnectChain(reconnectChain);
            };
        }
    }

    /// <summary>
    /// Removes the SSH placeholder tab if the connect attempt fails before
    /// SessionReady can attach the real session.
    /// </summary>
    private void OnSessionStartFailed(string sessionId)
    {
        if (!_uiDispatcher.CheckAccess())
        {
            InvokeOnUi(() => OnSessionStartFailed(sessionId));
            return;
        }

        bool cancellationRequested = ReleaseConnectingCancellation(sessionId);
        _connectingSshViews.TryRemove(sessionId, out _);
        _companionPlaceholders.TryRemove(sessionId, out SessionPaneModel? failedPlaceholder);
        _companionProfiles.TryRemove(sessionId, out _);
        PurgePlinkRetryState(sessionId);
        _sharedSshConnectionInputs.TryRemove(sessionId, out _);
        ReconnectChainState? reconnectChain = RemoveReconnectChainSession(sessionId);
        if (reconnectChain is not null)
        {
            reconnectChain.FailureObserved = true;
            if (cancellationRequested)
            {
                reconnectChain.UserCancelled = true;
                reconnectChain.CancellationSource.Cancel();
            }
        }

        // A connecting tab may have moved to its own window: its failure belongs there.
        SessionTabViewModel? tab = _main.Connection.AllOpenSessions.FirstOrDefault(
            t => string.Equals(t.ServerId, sessionId, StringComparison.Ordinal));
        if (tab is null)
        {
            if (reconnectChain is not null)
            {
                reconnectChain.FailureCleanupTask = Task.CompletedTask;
            }

            return;
        }

        // The companion that was never going to come leaves before the tab is closed, so closing
        // does not tear down a pane that never connected.
        if (failedPlaceholder is not null)
        {
            RemoveCompanionPlaceholder(tab, failedPlaceholder);
        }

        // An automatic reconnect keeps the tab of a failed attempt in the strip: the next attempt
        // (or the failed tab of the last one) replaces it, so the tab never vanishes for the
        // length of the delay between two attempts.
        if (reconnectChain is not null
            && !cancellationRequested
            && !reconnectChain.IsCompleted
            && !reconnectChain.CancellationSource.IsCancellationRequested)
        {
            RetainFailedAttemptTab(reconnectChain, tab);
            reconnectChain.FailureCleanupTask = Task.CompletedTask;
            return;
        }

        // Silent: this is the placeholder tab of a session that never materialized. There is no
        // host, therefore no work to protect and nobody to ask - and a guard withholding it would
        // strand a dead placeholder in the tab strip.
        Task cleanupTask = _main.Connection.CloseSessionAsync(
            tab,
            DisconnectReason.FailedSession,
            confirm: false,
            CloseIntent.Silent);
        if (reconnectChain is not null)
        {
            reconnectChain.FailureCleanupTask = cleanupTask;
        }
        else
        {
            cleanupTask.SafeFireAndForget();
        }
    }

    /// <summary>
    /// Handles the session-ready event from <see cref="ServerListViewModel"/>
    /// by creating a session tab in <see cref="ConnectionViewModel"/>,
    /// recording the connect in the history log, resolving the tunnel
    /// route for the header display, and optionally auto-opening an SFTP
    /// companion pane for SSH connections when
    /// <see cref="AppSettings.SftpAutoOpenOnSsh"/> is enabled.
    /// </summary>
    private void OnSessionReady(
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        ISessionResult? session,
        RdpModeOverride rdpModeOverride,
        Task? externalClientExited)
    {
        // Read here, as OnSessionStarting does: the chain flows with the calling async context,
        // which the hop to the dispatcher below does not carry.
        ReconnectChainState? reconnectChain = _currentReconnectChain.Value;
        if (!_uiDispatcher.CheckAccess())
        {
            InvokeOnUi(() => OnSessionReadyCore(
                sessionId,
                originalServerId,
                displayName,
                connectionType,
                session,
                rdpModeOverride,
                externalClientExited,
                reconnectChain));
            return;
        }

        OnSessionReadyCore(
            sessionId,
            originalServerId,
            displayName,
            connectionType,
            session,
            rdpModeOverride,
            externalClientExited,
            reconnectChain);
    }

    private void OnSessionReadyCore(
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        ISessionResult? session,
        RdpModeOverride rdpModeOverride,
        Task? externalClientExited,
        ReconnectChainState? reconnectChain)
    {
        ConnectionHistory.RecordConnect(originalServerId, displayName, connectionType);
        _main.ServerList.NoteOpened(originalServerId, DateTime.UtcNow);

        if (session is null)
        {
            if (string.Equals(connectionType, "RDP", StringComparison.OrdinalIgnoreCase))
            {
                if (rdpModeOverride != RdpModeOverride.UseProfile)
                {
                    var externalTab = _main.Connection.AddSession(sessionId, displayName, connectionType);
                    externalTab.OriginalServerId = originalServerId;
                    externalTab.FailureDetails = null;
                    ApplyRdpModeOverride(externalTab, connectionType, rdpModeOverride);
                    externalTab.Status = SessionStatusTokens.LaunchedExternalClient;
                    FollowExternalClient(externalTab, externalClientExited).SafeFireAndForget();
                }

                _main.StatusText = ComposeExternalLaunchStatus(sessionId);
            }
            else if (string.Equals(connectionType, "WEB", StringComparison.OrdinalIgnoreCase))
            {
                // A web profile without a session was opened by an external program.
                _main.StatusText = ComposeExternalLaunchStatus(sessionId);
            }
            else
            {
                _main.StatusText = ComposeConnectedStatus(sessionId, originalServerId, displayName, paneWillSayKeptNotice: false);
            }

            return;
        }

        if (string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            && session is SshSessionResult or TerminalSessionResult)
        {
            var existingTab = _main.Connection.AllOpenSessions.FirstOrDefault(
                t => string.Equals(t.ServerId, sessionId, StringComparison.Ordinal));
            if (existingTab is not null)
            {
                existingTab.OriginalServerId = originalServerId;
                existingTab.FailureDetails = null;
                ReleaseConnectingCancellation(sessionId);
                _connectingSshViews.TryRemove(sessionId, out _);
                try
                {
                    _embeddedSessionManager.AttachSshSession(existingTab, session, _main.CurrentSettings);
                }
                catch
                {
                    // The view never took the session: close it here and drop the placeholder, so
                    // neither a live connection nor a tab stuck in Connecting is left behind.
                    _companionPlaceholders.TryRemove(sessionId, out _);
                    _companionProfiles.TryRemove(sessionId, out _);
                    PurgePlinkRetryState(sessionId);
                    _main.Connection.CloseFailedMaterialization(existingTab);
                    SafeDisposeSessionResult(session);
                    throw;
                }

                existingTab.Status = SessionStatusTokens.Connected;
                CompleteReadySession(existingTab, sessionId, originalServerId, displayName, connectionType, session);
                CompleteReconnectChainForSession(sessionId);
                return;
            }

            if (_connectingCancellations.TryGetValue(sessionId, out ConnectingSessionCancellation? connecting)
                && connecting.IsCancellationRequested)
            {
                // The placeholder mounted for this attempt was closed (or its Cancel pressed): the
                // user walked away from it, so the late session is closed instead of reopening a
                // tab. A placeholder that only moved to a floating window is not cancelled.
                FileLogger.Info($"SessionReady for SSH {LogIdentity.Session(sessionId)} arrived after its tab was closed; discarding it.");
                _companionPlaceholders.TryRemove(sessionId, out _);
                _companionProfiles.TryRemove(sessionId, out _);
                PurgePlinkRetryState(sessionId);
                SafeDisposeSessionResult(session);
                throw new OperationCanceledException();
            }

            FileLogger.Warn(
                $"SessionReady for SSH {LogIdentity.Session(sessionId)} had no pre-mounted tab; falling back to legacy materialization.");
        }

        int maxEmbeddedSessions = _main.CurrentSettings?.MaxEmbeddedSessions
            ?? AppSettings.DefaultMaxEmbeddedSessions;
        var tab = _main.Connection.AddSession(
            sessionId,
            displayName,
            connectionType,
            maxEmbeddedSessions);

        tab.OriginalServerId = originalServerId;
        tab.FailureDetails = null;
        ApplyRdpModeOverride(tab, connectionType, rdpModeOverride);
        bool hostOwnsSession = false;
        try
        {
            // An automatic reconnect that lands here (a Telnet session, or an SSH one with no
            // pre-mounted tab) hands its attempt to the new view, which counts on from it. The
            // chain is not registered by session id: that would change what completes it.
            if (reconnectChain is not null)
            {
                EmbeddedSessionManager.TryQueueReconnectSeed(tab, reconnectChain.Attempt, session);
            }

            object hostControl;
            try
            {
                hostControl = _embeddedSessionManager.CreateHostControl(
                    tab,
                    displayName,
                    connectionType,
                    session,
                    _main.CurrentSettings);
            }
            finally
            {
                // Applied by the view or not, nothing stays queued for a later host.
                EmbeddedSessionManager.ClearQueuedReconnectAttempt(tab);
            }

            tab.HostControl = hostControl;
            hostOwnsSession = true;

            // RDP and a web console say Connected only once their surface has actually loaded.
            tab.Status = string.Equals(connectionType, "RDP", StringComparison.OrdinalIgnoreCase)
                || string.Equals(connectionType, "WEB", StringComparison.OrdinalIgnoreCase)
                ? SessionStatusTokens.Connecting
                : string.Equals(connectionType, "WINRM", StringComparison.OrdinalIgnoreCase)
                    ? SessionStatusTokens.RemoteSessionHandedOff
                    : SessionStatusTokens.Connected;

            CompleteReadySession(tab, sessionId, originalServerId, displayName, connectionType, session);
        }
        catch
        {
            if (!hostOwnsSession)
            {
                SafeDisposeSessionResult(session);
            }

            _main.Connection.CloseFailedMaterialization(tab);
            throw;
        }
    }

    /// <summary>
    /// The external launch status with the warning the connection ended on, which the plain
    /// status would overwrite.
    /// </summary>
    private string ComposeExternalLaunchStatus(string sessionId)
        => ConnectionService.WithConnectWarning(
            _localizer["StatusLaunchedExternalClient"],
            _main.ServerList.ConnectionService.TakeConnectWarning(sessionId));

    /// <summary>
    /// The connected status with the warning the connection ended on (certificate, port forward,
    /// agent confirmation not applied), which a plain status would overwrite.
    /// </summary>
    private string ComposeConnectedStatus(string sessionId, string profileId, string displayName, bool paneWillSayKeptNotice)
    {
        string connected = _localizer.Format("StatusConnected", displayName);
        string? warning = _main.ServerList.ConnectionService.TakeConnectWarning(sessionId);

        // A file open in an external editor is said by the SFTP pane this session hosts, not here.
        if (paneWillSayKeptNotice)
        {
            (_embeddedSessionManager as EmbeddedSessionManager)?.EditRecovery?.LeaveKeptNoticeToPane(profileId);
        }

        // The notice that an edit was kept for this reconnect, which the status would overwrite.
        string? keptNotice = (_embeddedSessionManager as EmbeddedSessionManager)?.EditRecovery?.TakeReconnectNoticeSuffix(profileId);
        return ComposeConnectedText(connected, warning, keptNotice);
    }

    /// <summary>
    /// Adds to the main status the kept-copy sentence held for a profile, when the SFTP pane that
    /// was to say it did not open. Nothing is added when none is held or a pane took it.
    /// </summary>
    private void AppendHeldKeptNoticeToStatus(string profileId)
    {
        InlineEditPaneNotice? notice =
            (_embeddedSessionManager as EmbeddedSessionManager)?.EditRecovery?.TakeNoticeOfProfile(profileId);
        if (notice is not null)
        {
            _main.StatusText = ComposeConnectedText(_main.StatusText, null, notice.Value.Text);
        }
    }

    /// <summary>
    /// The connected status, then the connect warning, then the kept-edit notice, each when present.
    /// The warning follows after a space; the notice follows after ". " unless the text before it
    /// already ends with a period, so it reads as its own sentence without a doubled period.
    /// </summary>
    internal static string ComposeConnectedText(string connected, string? warning, string? suffix)
    {
        string text = string.IsNullOrEmpty(warning) ? connected : connected + " " + warning;
        if (string.IsNullOrEmpty(suffix))
        {
            return text;
        }

        return text.EndsWith('.') ? text + " " + suffix : text + ". " + suffix;
    }

    private void CompleteReadySession(
        SessionTabViewModel tab,
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        ISessionResult session)
    {
        // Resolve tunnel chain route for visual display in session header
        // (uses sessionId - correct for state machine lookup; the profile names a shared gateway)
        tab.TunnelRoute = _main.Tunnels.ResolveRoute(sessionId, originalServerId);

        // A kept-copy sentence is left to the SFTP pane this session is planned to host.
        bool paneWillSayKeptNotice = string.Equals(connectionType, "SFTP", StringComparison.OrdinalIgnoreCase)
            || WillOpenSftpCompanion(connectionType, _main.CurrentSettings);
        _main.StatusText = string.Equals(connectionType, "RDP", StringComparison.OrdinalIgnoreCase)
            ? _localizer.Format("StatusEmbeddedRdpOpening", displayName)
            : ComposeConnectedStatus(sessionId, originalServerId, displayName, paneWillSayKeptNotice);

        // Read once, before the chain is completed by the caller: a session that an automatic
        // reconnect produced opens its companion and runs its steps without asking anything.
        bool automaticReconnect;
        lock (_reconnectChainGate)
        {
            automaticReconnect = _reconnectChainsBySessionId.ContainsKey(sessionId);
        }

        // Taken whether or not a pane opens: the passwords are not kept past this session's start.
        _sharedSshConnectionInputs.TryRemove(sessionId, out SshConnectionInputs? sharedConnection);

        // Auto-open SFTP alongside SSH - use original server ID for inventory lookup
        _companionPlaceholders.TryRemove(sessionId, out SessionPaneModel? companionPlaceholder);
        _companionProfiles.TryRemove(sessionId, out ServerProfileDto? plannedProfile);
        bool companionWithdrawn = _withdrawnCompanions.TryRemove(sessionId, out _);
        _pendingRelayouts.TryRemove(sessionId, out _);
        if (companionWithdrawn)
        {
            // The embedded client could not sign in and Plink did: a companion built on that client
            // would fail the same way, and opening it now would split the terminal again.
            _main.StatusText = _localizer.Format("StatusSftpCompanionNotOpenedAfterPlinkRetry", displayName);
            AppendHeldKeptNoticeToStatus(originalServerId);
        }
        else if (WillOpenSftpCompanion(connectionType, _main.CurrentSettings))
        {
            AutoOpenSftpAsync(
                    tab,
                    originalServerId,
                    sharedConnection,
                    companionPlaceholder,
                    plannedProfile,
                    session as SshSessionResult,
                    _main.Split.GetSessionToken(tab),
                    automaticReconnect)
                .SafeFireAndForget();
        }
        else if (companionPlaceholder is not null)
        {
            RemoveCompanionPlaceholder(tab, companionPlaceholder);
        }

        if (string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            && session is SshSessionResult sshSession)
        {
            RunPostConnectSequenceAsync(
                    tab,
                    originalServerId,
                    displayName,
                    sshSession,
                    _main.Split.GetSessionToken(tab),
                    automaticReconnect)
                .SafeFireAndForget();
        }
    }

    private void ApplyRdpModeOverride(
        SessionTabViewModel tab,
        string connectionType,
        RdpModeOverride rdpModeOverride)
    {
        if (!string.Equals(connectionType, "RDP", StringComparison.OrdinalIgnoreCase)
            || rdpModeOverride == RdpModeOverride.UseProfile)
        {
            return;
        }

        tab.RdpModeOverride = rdpModeOverride;
        tab.RdpModeOverrideSuffix = RdpModeOverrideSuffixFor(rdpModeOverride);
    }

    /// <summary>The worded title suffix of a forced RDP mode, in the current language.</summary>
    private string RdpModeOverrideSuffixFor(RdpModeOverride rdpModeOverride) => rdpModeOverride switch
    {
        RdpModeOverride.ForceEmbedded => _localizer["SessionTitleSuffixForcedEmbedded"],
        RdpModeOverride.ForceExternal => _localizer["SessionTitleSuffixForcedExternal"],
        _ => string.Empty
    };

    /// <summary>
    /// Creates a failed session tab so diagnostics can be inspected after the connection flow aborts.
    /// </summary>
    private void OnSessionFailed(
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        string statusText,
        SessionDiagnostic diagnostic)
    {
        // Read here, as OnSessionStarting does: the chain flows with the calling async context,
        // which the hop to the dispatcher below does not carry.
        ReconnectChainState? reconnectChain = _currentReconnectChain.Value;
        if (!_uiDispatcher.CheckAccess())
        {
            InvokeOnUi(() => OnSessionFailedCore(
                sessionId,
                originalServerId,
                displayName,
                connectionType,
                statusText,
                diagnostic,
                reconnectChain));
            return;
        }

        OnSessionFailedCore(
            sessionId,
            originalServerId,
            displayName,
            connectionType,
            statusText,
            diagnostic,
            reconnectChain);
    }

    private void OnSessionFailedCore(
        string sessionId,
        string originalServerId,
        string displayName,
        string connectionType,
        string statusText,
        SessionDiagnostic diagnostic,
        ReconnectChainState? reconnectChain)
    {
        // The kept tab of this very attempt shares the failed tab's session id: it goes first, in
        // the same dispatcher frame, so its teardown of that id cannot run over the failed tab.
        if (reconnectChain?.RetainedTab is { } kept
            && string.Equals(kept.ServerId, sessionId, StringComparison.Ordinal))
        {
            ReleaseRetainedTab(reconnectChain);
        }

        var tab = _main.Connection.AddSession(sessionId, displayName, connectionType);
        tab.OriginalServerId = originalServerId;
        // Free-form on purpose: a failed pane shows why it failed, and the display converter
        // passes an unrecognised value through unchanged for exactly this. No token would say as
        // much, and a failed session is not counted as live either way.
        tab.Status = statusText;
        tab.FailureDetails = diagnostic;
        tab.TunnelRoute = _main.Tunnels.ResolveRoute(sessionId, originalServerId);
        _main.StatusText = statusText;

        // The failed tab takes the place of the one the chain kept: one tab, never two and never
        // a moment with none.
        if (reconnectChain is not null)
        {
            ReleaseRetainedTab(reconnectChain);
        }
    }

    /// <summary>
    /// Closes the disconnected session tab and starts a fresh connection
    /// to the same server, reusing the standard connection flow. Sync
    /// entry point wired as the <see cref="IEmbeddedSessionManager"/>
    /// callback; delegates to <see cref="OnReconnectRequestedAsync"/>.
    /// </summary>
    // Reconnects requested while the vault workspace is locked: the stored
    // credential cannot be decrypted (CredentialProtector.Unprotect throws
    // VaultLockedException), so they are queued here and replayed after unlock
    // instead of being attempted (and failing/throwing) or wasting bounded retries.
    private readonly List<(
        SessionTabViewModel Tab,
        string ServerId,
        string ConnectionType,
        ReconnectRequestContext Context)> _deferredReconnects = new();
    private readonly List<(SessionTabViewModel Tab, string PaneId, bool Automatic, int Attempt, int MaxAttempts)>
        _deferredPaneReconnects = new();

    private void OnReconnectRequested(SessionTabViewModel tab, string serverId, string connectionType)
    {
        ReconnectRequestContext context = EmbeddedSessionManager.TakeReconnectRequest(tab);
        if (VaultReconnectPolicy.ShouldDeferReconnect(_main.IsWorkspaceLocked))
        {
            if (!_deferredReconnects.Any(d => ReferenceEquals(d.Tab, tab)))
            {
                _deferredReconnects.Add((tab, serverId, connectionType, context));
                FileLogger.Info("Reconnect deferred: vault workspace locked.");
            }

            return;
        }

        OnReconnectRequestedAsync(tab, serverId, connectionType, context).SafeFireAndForget();
    }

    /// <summary>
    /// Finds the tab a host's pane sits in now, and whether the pane is one of several in it.
    /// </summary>
    /// <remarks>
    /// A host is wired to the tab it was created for, and a merge, a detach or a split moves its
    /// pane elsewhere. The pane is looked up among the open tabs and the creating tab; a pane
    /// found nowhere falls back to the creating tab, which is what the host used to act on.
    /// </remarks>
    internal static (SessionTabViewModel Owner, bool IsOneOfSeveralPanes) ResolveHostOwner(
        IEnumerable<SessionTabViewModel> openTabs,
        SessionTabViewModel createdFor,
        SessionPaneModel? pane)
    {
        ArgumentNullException.ThrowIfNull(openTabs);
        ArgumentNullException.ThrowIfNull(createdFor);
        if (pane is null)
        {
            return (createdFor, false);
        }

        SessionTabViewModel? owner = openTabs
            .Prepend(createdFor)
            .FirstOrDefault(tab => ReferenceEquals(SplitTreeHelper.FindPane(tab.RootContent, pane.PaneId), pane));
        if (owner is null)
        {
            return (createdFor, false);
        }

        return (owner, owner.IsSplit);
    }

    private void OnHostReconnectRequested(SessionTabViewModel createdFor, SessionPaneModel? pane)
    {
        (SessionTabViewModel owner, bool oneOfSeveral) =
            ResolveHostOwner(_main.Connection.AllOpenSessions, createdFor, pane);
        if (oneOfSeveral)
        {
            // The tab-level request recorded for an SSH host says whether the application asked for
            // this reconnect itself; the pane reconnect keeps that, so it asks nothing either.
            ReconnectRequestContext paneContext = EmbeddedSessionManager.TakeReconnectRequest(createdFor);
            OnReconnectPaneRequested(
                owner,
                pane!,
                paneContext.IsAutomatic ? new BackgroundPromptRecorder() : null,
                paneContext.IsAutomatic ? paneContext.Attempt : 0,
                paneContext.IsAutomatic ? paneContext.MaxAttempts : 0);
            return;
        }

        if (!ReferenceEquals(owner, createdFor))
        {
            EmbeddedSessionManager.MoveReconnectRequest(createdFor, owner);
        }

        OnReconnectRequested(owner, owner.ProfileLookupServerId, owner.ConnectionType);
    }

    private void OnHostCloseRequested(SessionTabViewModel createdFor, SessionPaneModel? pane)
    {
        (SessionTabViewModel owner, bool oneOfSeveral) =
            ResolveHostOwner(_main.Connection.AllOpenSessions, createdFor, pane);
        if (oneOfSeveral)
        {
            // The full pane-close path: a guard that defers is asked, retried and released. Closing
            // the pane directly ignored the deferral, so a disconnected SFTP pane holding unsaved
            // edits did nothing at all when its Close button was pressed.
            _main.ClosePaneAsync(owner, pane!.PaneId, DisconnectReason.UserAction).SafeFireAndForget();
            return;
        }

        OnCloseRequested(owner);
    }

    private void OnReconnectPaneRequested(SessionTabViewModel tab, SessionPaneModel pane)
        => OnReconnectPaneRequested(tab, pane, backgroundPrompts: null);

    private void OnReconnectPaneRequested(
        SessionTabViewModel tab,
        SessionPaneModel pane,
        BackgroundPromptRecorder? backgroundPrompts,
        int seedAttempt = 0,
        int maxAttempts = 0)
    {
        if (DeferPaneReconnectWhileLocked(
                tab, pane, automatic: backgroundPrompts is not null, seedAttempt, maxAttempts))
        {
            return;
        }

        if (backgroundPrompts is null)
        {
            _main.Split.ReconnectPaneAsync(tab, pane.PaneId).SafeFireAndForget();
            return;
        }

        RunAutomaticPaneReconnectAsync(tab, pane, backgroundPrompts, seedAttempt, maxAttempts)
            .SafeFireAndForget();
    }

    /// <summary>
    /// Keeps a pane reconnect for the unlock when the workspace is locked. True when it was kept.
    /// </summary>
    private bool DeferPaneReconnectWhileLocked(
        SessionTabViewModel tab,
        SessionPaneModel pane,
        bool automatic,
        int seedAttempt,
        int maxAttempts)
    {
        if (!VaultReconnectPolicy.ShouldDeferReconnect(_main.IsWorkspaceLocked))
        {
            return false;
        }

        if (!_deferredPaneReconnects.Any(d =>
                ReferenceEquals(d.Tab, tab)
                && string.Equals(d.PaneId, pane.PaneId, StringComparison.Ordinal)))
        {
            _deferredPaneReconnects.Add((tab, pane.PaneId, automatic, seedAttempt, maxAttempts));
            FileLogger.Info("Pane reconnect deferred: vault workspace locked.");
        }

        return true;
    }

    /// <summary>
    /// One automatic attempt on a pane, then the next one after its delay, as the tab chain does:
    /// up to <paramref name="maxAttempts"/>, unless a question is waiting, the pane is gone or
    /// somebody else reconnected it meanwhile.
    /// </summary>
    private async Task RunAutomaticPaneReconnectAsync(
        SessionTabViewModel tab,
        SessionPaneModel pane,
        BackgroundPromptRecorder backgroundPrompts,
        int attempt,
        int maxAttempts)
    {
        await _main.Split.ReconnectPaneAsync(tab, pane.PaneId, backgroundPrompts, attempt);

        int reconnects = _main.Split.PaneReconnectCount(pane);
        if (backgroundPrompts.AnyNeeded
            || !AllowsAnotherAttempt(pane.FailureDetails)
            || attempt >= maxAttempts
            || FailedPaneOwner(pane, reconnects) is not { } owner)
        {
            return;
        }

        try
        {
            await ReconnectDelayAsync(
                TimeSpan.FromSeconds(EmbeddedSshView.ComputeAutoReconnectDelaySeconds(
                    _main.CurrentSettings,
                    attempt + 1)),
                _main.Split.GetSessionToken(owner));
        }
        catch (OperationCanceledException)
        {
            // The tab is closing, or its pane was merged into another one: looked up below.
        }

        if (!_disposed && FailedPaneOwner(pane, reconnects) is { } stillOwner)
        {
            OnReconnectPaneRequested(stillOwner, pane, new BackgroundPromptRecorder(), attempt + 1, maxAttempts);
        }
    }

    /// <summary>
    /// False for an SSH failure that another unattended attempt cannot clear: a host key or
    /// certificate warning, a refused sign-in or a configuration refusal. A revoked key asks no
    /// question, so no recorder shows it, and a rejected password sent again can lock the account.
    /// A refused or cancelled Windows Hello verification ends the series too: another attempt would
    /// only open the prompt again.
    /// Only the causes <see cref="SshReconnectPolicy"/> calls transient are tried again.
    /// </summary>
    private static bool AllowsAnotherAttempt(SessionDiagnostic? failure)
    {
        if (failure is null)
        {
            return true;
        }

        if (string.Equals(failure.MessageKey, SplitService.WindowsHelloRefusedKey, StringComparison.Ordinal))
        {
            return false;
        }

        bool sshStage = failure.Stage is SessionFailureStage.SshGateway
            or SessionFailureStage.SshPreflight
            or SessionFailureStage.SshAuth
            or SessionFailureStage.SshHostKey
            or SessionFailureStage.SshPlinkFallback
            or SessionFailureStage.SshPipeMode;

        // The number means an SSH failure code on the SSH stages only.
        SshFailureCode? code = sshStage ? (SshFailureCode?)failure.Code : null;
        bool needsTheUser = IsUserStage(failure.Stage)
            || (code is { } known && IsUserStage(SshSessionDiagnosticFactory.MapStage(known)));
        return !needsTheUser || (code is { } cause && SshReconnectPolicy.AllowsAutoReconnect(cause));
    }

    private static bool IsUserStage(SessionFailureStage stage)
        => stage is SessionFailureStage.SshHostKey
            or SessionFailureStage.SshAuth
            or SessionFailureStage.SshPreflight;

    /// <summary>
    /// The open tab holding <paramref name="pane"/>, or null when it is closed or no longer in the
    /// failed state that its last reconnect left.
    /// </summary>
    private SessionTabViewModel? FailedPaneOwner(SessionPaneModel pane, int reconnects)
        => pane.HostControl is null
            && pane.HasFailureDetails
            && !_main.Split.IsAwaitingGate(pane)
            && _main.Split.PaneReconnectCount(pane) == reconnects
                ? _main.Connection.AllOpenSessions.FirstOrDefault(
                    tab => ReferenceEquals(SplitTreeHelper.FindPane(tab.RootContent, pane.PaneId), pane))
                : null;

    /// <summary>
    /// Replay reconnects that were deferred while the workspace was locked. Called
    /// after a successful unlock.
    /// </summary>
    public void ResumeDeferredReconnects()
    {
        if (_deferredReconnects.Count == 0 && _deferredPaneReconnects.Count == 0)
        {
            return;
        }

        // A tab or pane closed while the vault was locked was given up by the user: replaying its
        // reconnect would bring it back.
        var openTabs = _main.Connection.AllOpenSessions.ToHashSet();
        var pending = _deferredReconnects
            .Where(d => openTabs.Contains(d.Tab))
            .ToList();
        _deferredReconnects.Clear();
        var pendingPanes = _deferredPaneReconnects
            .Where(d => openTabs.Contains(d.Tab) && SplitTreeHelper.FindPane(d.Tab.RootContent, d.PaneId) is not null)
            .ToList();
        _deferredPaneReconnects.Clear();
        foreach ((
            SessionTabViewModel tab,
            string serverId,
            string connectionType,
            ReconnectRequestContext context) in pending)
        {
            OnReconnectRequestedAsync(tab, serverId, connectionType, context).SafeFireAndForget();
        }

        foreach ((SessionTabViewModel tab, string paneId, bool automatic, int attempt, int maxAttempts)
            in pendingPanes)
        {
            // An automatic request stays automatic after the unlock: a new recorder per attempt.
            if (SplitTreeHelper.FindPane(tab.RootContent, paneId) is { } pane)
            {
                OnReconnectPaneRequested(
                    tab,
                    pane,
                    automatic ? new BackgroundPromptRecorder() : null,
                    attempt,
                    maxAttempts);
            }
        }
    }

    /// <summary>
    /// Public entry point for "Reconnect Session" UI actions (tab context menu,
    /// keyboard shortcut). Resolves the persisted server id from
    /// <see cref="SessionTabViewModel.OriginalServerId"/> (falling back to the
    /// session id) and routes through the same close-then-reconnect path used
    /// by the disconnect overlay so the old tab is always replaced.
    /// </summary>
    public void ReconnectSession(SessionTabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        if (tab.IsAdHoc && tab.AdHocProfileSnapshot is ServerProfileDto snapshot)
        {
            ServerProfileDto runtimeProfile = CloneAdHocProfileForConnection(snapshot);
            OnReconnectAdHocRequestedAsync(tab, snapshot, runtimeProfile).SafeFireAndForget();
            return;
        }

        string serverId = tab.ProfileLookupServerId;

        if (string.IsNullOrEmpty(serverId))
        {
            return;
        }

        OnReconnectRequested(tab, serverId, tab.ConnectionType);
    }

    /// <summary>
    /// Opens another connection for the supplied tab while retaining the source tab.
    /// Ad-hoc tabs reconnect from their immutable profile snapshot; persisted tabs keep
    /// using the inventory-backed connection.
    /// </summary>
    public void DuplicateSession(SessionTabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        if (tab.IsAdHoc && tab.AdHocProfileSnapshot is ServerProfileDto snapshot)
        {
            ServerProfileDto runtimeProfile = CloneAdHocProfileForConnection(snapshot);
            ConnectAdHocProfileAsync(snapshot, runtimeProfile).SafeFireAndForget();
            return;
        }

        string lookupId = tab.ProfileLookupServerId;
        if (string.IsNullOrEmpty(lookupId))
        {
            return;
        }

        // The whole inventory, not the tree's filtered view: with a search or a filter hiding the
        // profile in the tree, Duplicate did nothing.
        ServerItemViewModel? server = _main.ServerList.AllServers.FirstOrDefault(
            candidate => string.Equals(candidate.Id, lookupId, StringComparison.Ordinal));
        if (server is not null)
        {
            _main.ServerList.ConnectAlongsideAndReportAsync(server).SafeFireAndForget();
        }
    }

    /// <summary>
    /// Reconnects the profiles of the most recent close gesture, every tab a bulk close closed,
    /// skipping profiles deleted since.
    /// </summary>
    public void ReopenClosedTab()
    {
        IReadOnlyList<string> profileIds = _main.Connection.TakeMostRecentlyClosed(
            id => _main.ServerList.AllServers.Any(
                candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal)));
        List<ServerItemViewModel> servers = profileIds
            .Select(profileId => _main.ServerList.AllServers.First(
                candidate => string.Equals(candidate.Id, profileId, StringComparison.Ordinal)))
            .ToList();
        if (servers.Count == 1)
        {
            _main.ServerList.ConnectAlongsideAndReportAsync(servers[0]).SafeFireAndForget();
        }
        else if (servers.Count > 1)
        {
            // Through the bulk path: it is where the session limit and the sign-in gate are
            // applied to a batch.
            _main.ServerList.ConnectServersBulkCoreAsync(servers).SafeFireAndForget();
        }
    }

    private void OnDisconnectRequested(
        SessionTabViewModel tab,
        SessionPaneModel pane,
        DisconnectReason reason)
    {
        OnDisconnectRequestedAsync(tab, pane, reason).SafeFireAndForget();
    }

    /// <summary>
    /// Closes the entire session tab when the user clicks the "Close" button
    /// on a disconnect overlay. Routes through the shared lifecycle so the
    /// embedded host is disposed, tunnels are released, and the tab is
    /// removed from <c>ConnectionViewModel.ActiveSessions</c>.
    /// </summary>
    private void OnCloseRequested(SessionTabViewModel tab)
    {
        OnCloseRequestedAsync(tab).SafeFireAndForget();
    }

    private async Task OnCloseRequestedAsync(SessionTabViewModel tab)
    {
        FileLogger.Info($"Overlay close requested: {LogIdentity.Session(tab.ServerId)}");

        PaneCloseResult result = await _main.Connection.CloseSessionAsync(
            tab, DisconnectReason.UserAction, confirm: false);

        // Defensive guard mirrors OnReconnectRequestedAsync: if the standard
        // close path failed to remove the tab from the collection for any
        // reason, force the removal so the user actually sees the tab close.
        //
        // Gated on the outcome, and that gate is load-bearing. A tab that survives because a close
        // guard withheld it is not the failure this block exists to paper over: forcing it out here
        // would make the tab vanish from the UI while CloseAllPanes never ran, leaving the host
        // undisposed, the tunnel reference unreleased and the transfer still going. A veto has to
        // leave the tab exactly where it is.
        if (result.IsClosed && _main.Connection.ActiveSessions.Contains(tab))
        {
            FileLogger.Warn(
                $"Overlay close: forcing removal of orphan tab {LogIdentity.Session(tab.ServerId)} " +
                $"(CloseSessionAsync did not remove it)");
            _main.Connection.RemoveFromStrip(tab);

            _main.Connection.HasActiveSessions =
                _main.Connection.ActiveSessions.Count > 0;
        }
    }

    private void OnEditServerRequested(string serverId)
    {
        OnEditServerRequestedAsync(serverId).SafeFireAndForget();
    }

    private async Task OnEditServerRequestedAsync(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return;
        }

        // A quick-connect session has no saved profile to edit: its Edit profile opens the session
        // dialog on what was typed, the dialog the tab menu's Save as profile opens. Resolved by the
        // open tab rather than by the identifier's prefix, which a saved profile may share.
        ServerProfileDto? adHocSnapshot = _main.Connection.AllOpenSessions
            .FirstOrDefault(tab => tab.IsAdHoc
                && string.Equals(tab.ProfileLookupServerId, serverId, StringComparison.Ordinal))
            ?.AdHocProfileSnapshot;
        if (adHocSnapshot is not null)
        {
            await _main.ServerList.SaveAdHocAsProfileCommand.ExecuteAsync(adHocSnapshot);
            return;
        }

        try
        {
            if (!await _main.ServerList.EditServerByIdAsync(serverId, CancellationToken.None))
            {
                _main.StatusText = _localizer["ErrorServerNotFound"];
            }
        }
        catch (Exception ex)
        {
            FileLogger.Error($"Open server profile failed for {LogIdentity.Session(serverId)}", ex);
            _main.StatusText = _localizer["ErrorServerNotFound"];
        }
    }

    private async Task OnReconnectRequestedAsync(
        SessionTabViewModel tab,
        string serverId,
        string connectionType,
        ReconnectRequestContext context)
    {
        if (string.IsNullOrEmpty(serverId))
        {
            return;
        }

        // A quick-connect tab is not in the inventory: it reconnects from its own snapshot, as the
        // tab menu already did. The session's Reconnect button lands here instead, and used to
        // close the tab and report "not found".
        if (tab.IsAdHoc && tab.AdHocProfileSnapshot is ServerProfileDto snapshot)
        {
            await OnReconnectAdHocRequestedAsync(
                tab,
                snapshot,
                CloneAdHocProfileForConnection(snapshot),
                automatic: context.IsAutomatic,
                seedAttempt: context.IsAutomatic ? context.Attempt : 0,
                maxAttempts: context.IsAutomatic ? context.MaxAttempts : 0);
            return;
        }

        ReconnectChainState? reconnectChain = null;
        if (context.IsAutomatic)
        {
            reconnectChain = new ReconnectChainState(
                tab,
                serverId,
                connectionType,
                context.Attempt,
                context.MaxAttempts);
            lock (_reconnectChainGate)
            {
                _activeReconnectChains.Add(reconnectChain);
            }

            FileLogger.Info(
                $"Auto-reconnect chain {reconnectChain.LineageId} started: " +
                $"{LogIdentity.Session(reconnectChain.SourceTab.ServerId)} type={reconnectChain.ConnectionType} " +
                $"attempt={reconnectChain.Attempt}/{reconnectChain.MaxAttempts}.");
        }

        try
        {
            int oldTabCountBefore = _main.Connection.ActiveSessions.Count;
            bool oldTabWasPresent = _main.Connection.ActiveSessions.Contains(tab);
            FileLogger.Info(
                $"Reconnect requested: {LogIdentity.Session(serverId)} connectionType={connectionType} " +
                $"oldTabPresent={oldTabWasPresent} activeTabs={oldTabCountBefore}");

            // The terminal being replaced is the best guess for the size of the one that takes its
            // place, should the new page not report in time. Read before the close disposes it.
            if (tab.HostControl is ITerminalSizeSource replacedView
                && replacedView.LastKnownTerminalSize is { } replacedSize)
            {
                _sizeHints.RememberPrevious(serverId, replacedSize);
            }

            // Close the old tab (disposes the dead session). Silent: the session being replaced is
            // already dead, there is no live work to protect and no question worth asking - and a
            // guard that withheld it here would strand the user between two tabs.
            PaneCloseResult closeResult = await _main.Connection.CloseSessionAsync(
                tab,
                DisconnectReason.ReconnectInitiated,
                confirm: false,
                CloseIntent.Silent);

            bool stillPresentAfterClose = _main.Connection.ActiveSessions.Contains(tab);
            FileLogger.Info(
                $"Reconnect: post-close oldTabStillPresent={stillPresentAfterClose} " +
                $"activeTabs={_main.Connection.ActiveSessions.Count}");

            // Defensive guard: if the standard close path did not remove the
            // tab (unexpected - see logs for the original failure), force the
            // removal so the user never sees a stale tab next to the new
            // connection. Production bug observed 2026-05-16: in some real
            // sessions the tab persisted after a clean CloseSessionAsync call
            // even though unit tests reproduced the removal correctly.
            //
            // Gated on the outcome for the same reason as the overlay path: a tab still present
            // because a guard withheld it must stay put, host and all, rather than be forced out
            // of the collection while its panes were never torn down.
            if (closeResult.IsClosed && stillPresentAfterClose)
            {
                FileLogger.Warn(
                    $"Reconnect: forcing removal of orphan tab {LogIdentity.Session(serverId)} " +
                    $"(CloseSessionAsync did not remove it)");
                _main.Connection.RemoveFromStrip(tab);

                _main.Connection.HasActiveSessions =
                    _main.Connection.ActiveSessions.Count > 0;
            }

            if (reconnectChain is not null)
            {
                await RunReconnectAttemptAsync(reconnectChain);
                return;
            }

            if (await _main.ServerList.ProfileLookup.FindAsync(serverId) is null)
            {
                _main.StatusText = _localizer["ErrorServerNotFound"];
                return;
            }

            // The tab's forced mode travels with the reconnect. A session opened as "force
            // embedded" over a profile whose mode is External used to reconnect from the profile,
            // so the overlay's Reconnect button launched the external client and closed the
            // embedded tab whose title still carried the forced suffix.
            _manualReconnectProfileId.Value = serverId;
            try
            {
                await _main.ServerList.RestoreServerAsync(
                    serverId,
                    CancellationToken.None,
                    tab.RdpModeOverride,
                    replacesClosedTab: true,
                    allowCredentialPrompt: true);
            }
            finally
            {
                _manualReconnectProfileId.Value = null;
            }
        }
        catch (Exception ex)
        {
            // Never the exception text: it can carry a host name, a path or a server message.
            FileLogger.Warn($"Reconnect failed for {LogIdentity.Session(serverId)}: {ex.GetType().Name} 0x{ex.HResult:X8}");
            _main.StatusText = _localizer[ReconnectFailureKey(ex)];
            if (reconnectChain is not null)
            {
                reconnectChain.FailureObserved = true;
                await ContinueReconnectChainAfterFailureAsync(reconnectChain);
            }
        }
        finally
        {
            // Whatever became of the attempt, a size left under the profile id must not wait for
            // an unrelated later connect of the same profile.
            _sizeHints.Forget(serverId);
        }
    }

    private async Task RunReconnectAttemptAsync(ReconnectChainState reconnectChain)
    {
        if (reconnectChain.UserCancelled || reconnectChain.CancellationSource.IsCancellationRequested)
        {
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.Cancelled);
            return;
        }

        reconnectChain.FailureObserved = false;
        reconnectChain.FailureCleanupTask = Task.CompletedTask;
        _currentReconnectChain.Value = reconnectChain;

        // One per attempt: what this attempt was not allowed to ask. An automatic attempt never
        // opens a sign-in, agent or host key prompt; it notes the question and fails.
        BackgroundPromptRecorder backgroundPrompts = new();
        await NoteUnconfirmedPostConnectStepsAsync(reconnectChain, backgroundPrompts);
        FileLogger.Info(
            $"Auto-reconnect chain {reconnectChain.LineageId} attempt " +
            $"{reconnectChain.Attempt}/{reconnectChain.MaxAttempts} starting");
        bool restored;
        try
        {
            restored = await _main.ServerList.RestoreServerAsync(
                reconnectChain.ServerId,
                reconnectChain.CancellationSource.Token,
                reconnectChain.SourceTab.RdpModeOverride,
                ReportFor(reconnectChain),
                backgroundPrompts,
                replacesClosedTab: true);
        }
        catch (OperationCanceledException) when (reconnectChain.CancellationSource.IsCancellationRequested)
        {
            reconnectChain.UserCancelled = true;
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.Cancelled);
            return;
        }
        catch (Exception ex)
        {
            // Never the exception text: it can carry a host name, a path or a server message.
            FileLogger.Warn(
                $"Auto-reconnect attempt {reconnectChain.Attempt} failed for {LogIdentity.Session(reconnectChain.ServerId)}: " +
                $"{ex.GetType().Name} 0x{ex.HResult:X8}");
            reconnectChain.FailureObserved = true;
            restored = false;
        }
        finally
        {
            _currentReconnectChain.Value = null;
        }

        if (restored)
        {
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.Restored);
            return;
        }

        await reconnectChain.FailureCleanupTask;

        // The attempt reached a question only the user can answer. Another attempt would reach it
        // again: the chain ends here, the failed tab it left says what is waiting, and its
        // Reconnect (an interactive one) is the one moment the question may open.
        if (backgroundPrompts.AnyNeeded)
        {
            FileLogger.Info(
                $"Auto-reconnect chain {reconnectChain.LineageId} stopped at attempt {reconnectChain.Attempt}: " +
                "the connection needs a sign-in, agent confirmation, host key decision or confirmation of " +
                "post-connect commands from the user.");
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.NeedsUserPrompt);
            return;
        }

        // Not every failure goes through a placeholder (a preflight refusal, a Telnet session):
        // the attempt itself said it did not restore, and a silent attempt must not end the
        // chain without the last one reporting.
        reconnectChain.FailureObserved = true;

        await ContinueReconnectChainAfterFailureAsync(reconnectChain);
    }

    /// <summary>
    /// Sets the hint on <paramref name="backgroundPrompts"/> when the profile's post-connect steps
    /// are not confirmed, so the attempt stops before it connects instead of asking afterwards.
    /// The inventory profile is read: the approval of a shared profile is bound to fields that the
    /// group defaults rewrite on the copy a connection uses. No ConfigureAwait(false): the caller
    /// continues on the UI context.
    /// </summary>
    private async Task NoteUnconfirmedPostConnectStepsAsync(
        ReconnectChainState reconnectChain,
        BackgroundPromptRecorder backgroundPrompts)
    {
        ServerProfileDto? inventory = null;
        try
        {
            inventory = await _main.ServerList.ProfileLookup.FindAsync(reconnectChain.ServerId);
            if (inventory is null
                || !string.Equals(inventory.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int runnableSteps = inventory.PostConnectSteps.Count(step =>
                step.Enabled
                && (!string.IsNullOrWhiteSpace(step.Input) || !string.IsNullOrWhiteSpace(step.CommandLibraryId)));
            if (runnableSteps == 0)
            {
                return;
            }

            bool authorized = await AuthorizePostConnectAsync(
                inventory,
                ProfileExecutionTrust.CountPostConnectPayloads(inventory),
                askInstead: () => Task.FromResult(false));
            backgroundPrompts.PostConnectStepsPending = !authorized;
        }
        catch (Exception ex)
        {
            FileLogger.Warn(
                $"Auto-reconnect could not check the post-connect approval of {LogIdentity.Session(reconnectChain.ServerId)} ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// Only the last attempt of an automatic chain reports its failure, and never with a modal:
    /// the user did not ask for these attempts and would otherwise get one dialog per retry.
    /// </summary>
    private static ConnectFailureReport ReportFor(ReconnectChainState reconnectChain)
        => ReportForAttempt(reconnectChain.Attempt, reconnectChain.MaxAttempts);

    internal static ConnectFailureReport ReportForAttempt(int attempt, int maxAttempts)
        => attempt >= maxAttempts ? ConnectFailureReport.FailedTabOnly : ConnectFailureReport.Silent;

    private async Task ContinueReconnectChainAfterFailureAsync(ReconnectChainState reconnectChain)
    {
        if (reconnectChain.UserCancelled
            || reconnectChain.CancellationSource.IsCancellationRequested
            || reconnectChain.Attempt >= reconnectChain.MaxAttempts)
        {
            CompleteReconnectChain(
                reconnectChain,
                reconnectChain.UserCancelled || reconnectChain.CancellationSource.IsCancellationRequested
                    ? ReconnectChainEnd.Cancelled
                    : ReconnectChainEnd.MaxAttemptsReached);
            return;
        }

        reconnectChain.Attempt++;
        int delaySeconds = EmbeddedSshView.ComputeAutoReconnectDelaySeconds(
            _main.CurrentSettings,
            reconnectChain.Attempt);
        try
        {
            await ReconnectDelayAsync(
                TimeSpan.FromSeconds(delaySeconds),
                reconnectChain.CancellationSource.Token);
        }
        catch (OperationCanceledException) when (reconnectChain.CancellationSource.IsCancellationRequested)
        {
            reconnectChain.UserCancelled = true;
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.Cancelled);
            return;
        }
        catch (Exception ex)
        {
            FileLogger.Error(
                $"Auto-reconnect scheduler failed for chain {reconnectChain.LineageId}",
                ex);
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.SchedulerFailed);
            return;
        }

        await RunReconnectAttemptAsync(reconnectChain);
    }

    private async Task OnReconnectAdHocRequestedAsync(
        SessionTabViewModel tab,
        ServerProfileDto snapshot,
        ServerProfileDto runtimeProfile,
        bool automatic = false,
        int seedAttempt = 0,
        int maxAttempts = 0)
    {
        BackgroundPromptRecorder? backgroundPrompts = automatic ? new BackgroundPromptRecorder() : null;
        SessionTabViewModel? pendingTab = null;
        SessionTabViewModel? failedTab;
        AppSettings settings;

        // Taken once: closing the tab forgets its source before cancelling it, so a later lookup
        // answers None.
        CancellationToken tabToken = CancellationToken.None;

        // Closing the tab of a host that could not be built cancels that token too.
        bool hostFailed = false;
        try
        {
            settings = await _configManager.LoadSettingsAsync();
            pendingTab = await PrepareAdHocReconnectTabAsync(tab, snapshot, runtimeProfile, settings);
            tabToken = _main.Split.GetSessionToken(pendingTab);

            failedTab = await ConnectAdHocProfileAsync(
                snapshot,
                runtimeProfile,
                settings,
                backgroundPrompts,
                seedAttempt,
                pendingTab,
                onHostFailed: () => hostFailed = true);
        }
        catch (Exception) when (!hostFailed && tabToken.IsCancellationRequested)
        {
            // The user closed the tab while it was connecting: however the attempt ended, there is
            // nothing to show for it.
            return;
        }
        catch (Exception ex)
        {
            // Never the exception text: it can carry a host name, a path or a server message.
            FileLogger.Warn($"Ad-hoc reconnect failed for {LogIdentity.Profile(snapshot.Id)}: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string key = ReconnectFailureKey(ex);
            _main.StatusText = _localizer[key];
            SessionDiagnostic failure = new(SessionFailureStage.GenericFailure, key);
            if (pendingTab is not null && _main.Connection.AllOpenSessions.Contains(pendingTab))
            {
                pendingTab.Status = SessionStatusTokens.Error;
                pendingTab.FailureDetails = failure;
            }
            else if (!_main.Connection.AllOpenSessions.Contains(tab))
            {
                AddFailedAdHocTab(snapshot, runtimeProfile, SessionStatusTokens.Error, failure);
            }

            return;
        }

        // The same number of attempts as any other tab; the failed one stays between them, and
        // closing it or pressing its Reconnect ends the series.
        if (failedTab is null
            || backgroundPrompts is null
            || backgroundPrompts.AnyNeeded
            || !AllowsAnotherAttempt(failedTab.FailureDetails)
            || seedAttempt >= maxAttempts)
        {
            return;
        }

        int attempt = seedAttempt + 1;

        // Every reconnect of the tab gives it a new session id: another one means somebody else
        // took the tab while the delay ran.
        string failedSessionId = failedTab.ServerId;
        try
        {
            await ReconnectDelayAsync(
                TimeSpan.FromSeconds(EmbeddedSshView.ComputeAutoReconnectDelaySeconds(settings, attempt)),
                _main.Split.GetSessionToken(failedTab));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_disposed
            || !_main.Connection.AllOpenSessions.Contains(failedTab)
            || !string.Equals(failedTab.ServerId, failedSessionId, StringComparison.Ordinal))
        {
            return;
        }

        if (VaultReconnectPolicy.ShouldDeferReconnect(_main.IsWorkspaceLocked))
        {
            _deferredReconnects.Add((
                failedTab,
                snapshot.Id,
                failedTab.ConnectionType,
                ReconnectRequestContext.Automatic(attempt, maxAttempts)));
            return;
        }

        await OnReconnectAdHocRequestedAsync(
            failedTab,
            snapshot,
            CloneAdHocProfileForConnection(snapshot),
            automatic: true,
            seedAttempt: attempt,
            maxAttempts: maxAttempts);
    }

    /// <summary>
    /// The tab a quick-connect reconnect runs in, shown as connecting for the whole attempt so it
    /// can be seen and closed. A failed tab is taken again where it stands; a session that ended
    /// is closed and replaced at once.
    /// </summary>
    private async Task<SessionTabViewModel> PrepareAdHocReconnectTabAsync(
        SessionTabViewModel tab,
        ServerProfileDto snapshot,
        ServerProfileDto runtimeProfile,
        AppSettings settings)
    {
        if (tab.HostControl is null && tab.HasFailureDetails
            && _main.Connection.AllOpenSessions.Contains(tab))
        {
            // The state of the failed attempt goes before the key changes.
            _main.Split.CleanupOrphanedPane(tab.ServerId);
            tab.ServerId = runtimeProfile.Id;
            tab.FailureDetails = null;
            tab.Status = SessionStatusTokens.Connecting;
            return tab;
        }

        // Silent, aligned with the standard reconnect: the session being replaced is already
        // dead, and a guard withholding it would strand the user between two tabs.
        await _main.Connection.CloseSessionAsync(
            tab,
            DisconnectReason.ReconnectInitiated,
            confirm: false,
            CloseIntent.Silent);

        return AddAdHocTab(snapshot, runtimeProfile, settings.MaxEmbeddedSessions);
    }

    private SessionTabViewModel AddFailedAdHocTab(
        ServerProfileDto snapshot,
        ServerProfileDto runtimeProfile,
        string status,
        SessionDiagnostic failure)
    {
        SessionTabViewModel failedTab = AddAdHocTab(snapshot, runtimeProfile, sessionThreshold: null);
        failedTab.Status = status;
        failedTab.FailureDetails = failure;
        return failedTab;
    }

    private async Task ConnectAdHocProfileAsync(
        ServerProfileDto snapshot,
        ServerProfileDto runtimeProfile)
    {
        try
        {
            AppSettings settings = await _configManager.LoadSettingsAsync();
            await ConnectAdHocProfileAsync(snapshot, runtimeProfile, settings);
        }
        catch (Exception ex)
        {
            FileLogger.Error($"Ad-hoc duplicate failed for {LogIdentity.Profile(snapshot.Id)}", ex);
            _main.StatusText = _localizer["ErrorConnectionFailed"];
        }
    }

    /// <param name="pendingTab">
    /// The tab a reconnect already shows as connecting: it takes the outcome, and closing it
    /// cancels the connect. Null for a duplicate, which opens a tab only when it succeeds.
    /// </param>
    /// <param name="onHostFailed">
    /// Called when no view could be created, before the tab is closed for that reason: the close
    /// cancels the tab's token, which must not then read as a close by the user.
    /// </param>
    /// <returns>The tab left in place for a connection that failed, or null.</returns>
    private async Task<SessionTabViewModel?> ConnectAdHocProfileAsync(
        ServerProfileDto snapshot,
        ServerProfileDto runtimeProfile,
        AppSettings settings,
        BackgroundPromptRecorder? backgroundPrompts = null,
        int seedAttempt = 0,
        SessionTabViewModel? pendingTab = null,
        Action? onHostFailed = null)
    {
        string connectionType = runtimeProfile.ConnectionType.ToUpperInvariant();
        if (backgroundPrompts is not null)
        {
            BackgroundConnectGate.Set(runtimeProfile, backgroundPrompts);
        }

        CancellationToken ct = pendingTab is null
            ? CancellationToken.None
            : _main.Split.GetSessionToken(pendingTab);
        ConnectionResult result = connectionType switch
        {
            "RDP" => await _main.ServerList.ConnectionService.ConnectRdpAsync(runtimeProfile, settings, ct),
            "SFTP" => await _main.ServerList.ConnectionService.ConnectSftpAsync(runtimeProfile, settings, ct),
            "VNC" => await _main.ServerList.ConnectionService.ConnectVncAsync(runtimeProfile, settings, ct),
            "WEB" => await _main.ServerList.ConnectionService.ConnectWebAsync(runtimeProfile, settings, ct),
            "TELNET" => await _main.ServerList.ConnectionService.ConnectTelnetAsync(runtimeProfile, settings, ct),
            _ => await _main.ServerList.ConnectionService.ConnectSshAsync(runtimeProfile, settings, ct),
        };

        string? connectWarning = _main.ServerList.ConnectionService.TakeConnectWarning(runtimeProfile.Id);

        // Closed while connecting: whatever came back has no tab to go to.
        if (pendingTab is not null && !_main.Connection.AllOpenSessions.Contains(pendingTab))
        {
            SafeDisposeSessionResult(result.Session);
            _main.Split.CleanupOrphanedPane(runtimeProfile.Id);
            return null;
        }

        if (result.Success)
        {
            _main.CommandPalette.RecordTypedDestination(runtimeProfile.RemoteServer, connectionType);
        }

        if (result.Success && result.Session is not null)
        {
            SessionTabViewModel tab = pendingTab
                ?? AddAdHocTab(snapshot, runtimeProfile, settings.MaxEmbeddedSessions);
            try
            {
                // An automatic reconnect of a quick-connect terminal carries its attempt, so the
                // new view counts on from it instead of from zero.
                EmbeddedSessionManager.TryQueueReconnectSeed(tab, seedAttempt, result.Session);
                try
                {
                    tab.HostControl = _embeddedSessionManager.CreateHostControl(
                        tab,
                        runtimeProfile.DisplayName,
                        connectionType,
                        result.Session,
                        settings);
                }
                finally
                {
                    EmbeddedSessionManager.ClearQueuedReconnectAttempt(tab);
                }
            }
            catch
            {
                // No host took the session: close it and drop the tab rather than leave one
                // showing Connecting forever over a connection nobody can reach.
                SafeDisposeSessionResult(result.Session);
                onHostFailed?.Invoke();
                _main.Connection.CloseFailedMaterialization(tab);
                throw;
            }

            tab.Status = SessionStatusTokens.Connected;
            _main.StatusText = ConnectionService.WithConnectWarning(
                _localizer.Format(
                    "StatusConnected",
                    !string.IsNullOrWhiteSpace(runtimeProfile.DisplayName)
                        ? runtimeProfile.DisplayName
                        : runtimeProfile.RemoteServer),
                connectWarning);
            return null;
        }

        if (result.Success)
        {
            SessionTabViewModel tab = pendingTab ?? AddAdHocTab(snapshot, runtimeProfile, sessionThreshold: null);
            tab.Status = SessionStatusTokens.LaunchedExternalClient;
            FollowExternalClient(tab, result.ExternalClientExited).SafeFireAndForget();
            _main.StatusText = ConnectionService.WithConnectWarning(
                _localizer["StatusLaunchedExternalClient"],
                connectWarning);
            return null;
        }

        // A reconnect that failed leaves its tab in place with the reason and a Reconnect, which
        // is interactive: a quick-connect session has no inventory row to retry from, so a status
        // line alone would lose it.
        string status = SessionStatusTokens.Error;
        SessionDiagnostic failure;
        if (backgroundPrompts is not null
            && BackgroundPrompts.DescribeNeed(
                backgroundPrompts,
                _localizer,
                BackgroundPrompts.NameFor(runtimeProfile)) is { } needMessage)
        {
            _main.StatusText = needMessage;
            status = needMessage;
            failure = BackgroundPrompts.Diagnose(backgroundPrompts, needMessage);
        }
        else
        {
            _main.StatusText = result.ErrorMessage ?? _localizer["ErrorConnectionFailed"];
            failure = result.Failure ?? new SessionDiagnostic(
                SessionFailureStage.GenericFailure,
                "ErrorConnectionFailed",
                Detail: result.ErrorMessage);
        }

        if (pendingTab is not null)
        {
            // The reason first: whoever sees the status finds it there.
            pendingTab.FailureDetails = failure;
            pendingTab.Status = status;
        }

        return pendingTab;
    }

    private SessionTabViewModel AddAdHocTab(
        ServerProfileDto snapshot,
        ServerProfileDto runtimeProfile,
        int? sessionThreshold)
    {
        string connectionType = runtimeProfile.ConnectionType.ToUpperInvariant();
        SessionTabViewModel tab = sessionThreshold is { } threshold
            ? _main.Connection.AddSession(runtimeProfile.Id, runtimeProfile.DisplayName, connectionType, threshold)
            : _main.Connection.AddSession(runtimeProfile.Id, runtimeProfile.DisplayName, connectionType);
        tab.MarkAsAdHoc(snapshot);
        return tab;
    }

    /// <summary>
    /// Moves the tab of an external client session to Disconnected when the client process ends,
    /// so the tab stops reading "launched" and stops counting as a connected session. Does nothing
    /// when the end cannot be observed, when the tab has been closed, or when its status has moved
    /// on from the launched one in the meantime.
    /// </summary>
    /// <param name="tab">The lightweight tab created for the launched client.</param>
    /// <param name="exited">Completes when the client has exited; null when that cannot be observed.</param>
    internal async Task FollowExternalClient(SessionTabViewModel tab, Task? exited)
    {
        ArgumentNullException.ThrowIfNull(tab);

        if (exited is null)
        {
            FileLogger.Info($"External client end is not observable for {LogIdentity.Session(tab.ServerId)}; its tab keeps the launched status.");
            return;
        }

        SessionPaneModel pane = tab.PrimaryPane;
        await exited.ConfigureAwait(false);

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_disposed
                || tab.IsClosed
                || !string.Equals(pane.Status, SessionStatusTokens.LaunchedExternalClient, StringComparison.Ordinal))
            {
                return;
            }

            EmbeddedSessionManager.WriteHostStatus(tab, pane, SessionStatusTokens.Disconnected);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Runtime copy of an ad-hoc snapshot, carrying its own session-scoped identifier.
    /// </summary>
    /// <remarks>
    /// The JSON round-trip this replaced did not survive the presence flags, so reconnecting an
    /// ad-hoc SSH session silently dropped
    /// <see cref="ServerProfileDto.UsesLegacySshCredentialMapping"/>: the stored password stopped
    /// being offered as the key passphrase, and the reconnect could fail where the first connection
    /// had succeeded.
    /// </remarks>
    private static ServerProfileDto CloneAdHocProfileForConnection(ServerProfileDto snapshot)
    {
        ServerProfileDto runtimeProfile = snapshot.CloneFaithfully();
        runtimeProfile.AdoptSessionIdentity(SessionIdCodec.Create(snapshot.Id));
        return runtimeProfile;
    }

    private async Task OnDisconnectRequestedAsync(
        SessionTabViewModel createdFor,
        SessionPaneModel pane,
        DisconnectReason reason)
    {
        // Resolved like Reconnect and Close: a merge or a detach moves the pane out of the tab the
        // host was created for, and returning there left the view showing Disconnecting for good
        // over a session that stayed connected.
        (SessionTabViewModel tab, _) = ResolveHostOwner(_main.Connection.AllOpenSessions, createdFor, pane);
        if (SplitTreeHelper.FindPane(tab.RootContent, pane.PaneId) is null)
        {
            FileLogger.Warn($"Disconnect request for pane {LogIdentity.Session(pane.ServerId)} found no tab holding it.");
            return;
        }

        if (tab.IsSplit)
        {
            // A disconnect the user asked for, so the pane's guard is consulted like any other
            // interactive close - it is not a programmatic teardown.
            await _main.ClosePaneAsync(tab, pane.PaneId, reason);
            return;
        }

        await _main.Connection.CloseSessionAsync(tab, reason, confirm: false);
    }

    /// <summary>
    /// Automatically connects an SFTP session and attaches it as the
    /// secondary split pane of an existing SSH session tab. UI work is
    /// marshaled to the dispatcher because
    /// <see cref="ServerListViewModel.ConnectionService.ConnectSftpAsync"/>
    /// runs on a background thread.
    /// </summary>
    /// <param name="sharedConnection">
    /// The copies a shared SSH session was connected with, or null for a local profile, which is
    /// read again from the lookup. A shared session's own copies hold the passwords it was given
    /// after the Windows Hello gate and the vault; a profile read again holds none, and the pane
    /// would never ask for them (a companion pane asks nothing).
    /// </param>
    private async Task AutoOpenSftpAsync(
        SessionTabViewModel tab,
        string serverId,
        SshConnectionInputs? sharedConnection,
        SessionPaneModel? placeholder,
        ServerProfileDto? plannedProfile,
        SshSessionResult? parentSshSession = null,
        CancellationToken ct = default,
        bool automaticReconnect = false)
    {
        var attached = false;
        var keptAsFailed = false;
        try
        {
            // The pane that was to receive the companion is gone (closed, or the tab laid out
            // again): there is nowhere to put it, so nothing is connected for nothing.
            if (placeholder is not null
                && SplitTreeHelper.FindPane(tab.RootContent, placeholder.PaneId) is null)
            {
                FileLogger.Info($"SFTP auto-open skipped for {LogIdentity.Session(serverId)}: its pane is gone.");
                return;
            }

            IProfileLookup lookup = _main.ServerList.ProfileLookup;
            var server = sharedConnection?.Server ?? plannedProfile ?? await lookup.FindAsync(serverId);

            if (server is null || string.IsNullOrEmpty(server.SshUsername))
            {
                FileLogger.Info(
                    $"SFTP auto-open skipped for {LogIdentity.Session(serverId)}: server not found or no SSH username.");
                return;
            }

            var sftpSessionId = placeholder?.ServerId ?? BuildCompanionSftpSessionId(tab.ServerId);
            var sftpProfile = CreateCompanionSftpProfile(server, sftpSessionId);

            // The SSH session came from an automatic reconnect: its companion asks nothing either.
            BackgroundPromptRecorder? companionPrompts = automaticReconnect ? new BackgroundPromptRecorder() : null;
            if (companionPrompts is not null)
            {
                BackgroundConnectGate.Set(sftpProfile, companionPrompts);
            }

            AppSettings settings = sharedConnection?.Settings
                ?? lookup.EffectiveSettingsFor(server, _main.CurrentSettings!);

            // The companion is a connection of the SSH session's own row: while it is connected the
            // row is, whatever the terminal pane does.
            _main.ServerList.BeginAttributedSession(sftpSessionId, serverId);

            var sftpResult = await _main.ServerList.ConnectionService
                .ConnectSftpAsync(sftpProfile, settings, parentSshSession?.Session.ResolvedHostKeyVerifier, ct)
                .ConfigureAwait(false);

            // The companion writes no connected status of its own: nothing would read the entry.
            _ = _main.ServerList.ConnectionService.TakeConnectWarning(sftpSessionId);

            if (!sftpResult.Success || sftpResult.Session is null)
            {
                FileLogger.Warn(
                    $"SFTP auto-open failed for {LogIdentity.Session(serverId)}: {sftpResult.Failure?.Stage.ToString() ?? "unknown"} {sftpResult.Failure?.MessageKey ?? "no-diagnostic"}");
                if (companionPrompts is not null
                    && BackgroundPrompts.DescribeNeed(
                        companionPrompts,
                        _localizer,
                        BackgroundPrompts.NameFor(server)) is { } needMessage)
                {
                    // The pane stays, failed, with the reason and its own Reconnect: that one is
                    // interactive and is the moment the question may open.
                    InvokeOnUi(() =>
                    {
                        if (placeholder is not null)
                        {
                            placeholder.IsPendingCompanion = false;
                            placeholder.Status = needMessage;
                            placeholder.FailureDetails = BackgroundPrompts.Diagnose(companionPrompts, needMessage);
                            keptAsFailed = true;
                        }

                        _main.StatusText = needMessage;
                    });
                    return;
                }

                InvokeOnUi(() =>
                    _main.StatusText = _localizer.Format("StatusSftpAutoOpenFailed", sftpResult.ErrorMessage ?? ""));
                return;
            }

            if (ct.IsCancellationRequested)
            {
                SafeDisposeSessionResult(sftpResult.Session);
                _main.Split.CleanupOrphanedPane(sftpSessionId);
                return;
            }

            if (parentSshSession is not null && sftpResult.Session is SftpSessionBundle sftpBundle)
            {
                sftpBundle.Browser.AttachSharedSshClient(() => parentSshSession.Session.Client);
            }

            // Create the SFTP host control on the UI thread. The pane that was standing in for it
            // takes the host; with no stand-in (a session that did not start through
            // SessionStarting) the root is wrapped in a split container.
            InvokeOnUi(() =>
            {
                if (ct.IsCancellationRequested || !_main.Connection.ActiveSessions.Contains(tab))
                {
                    return;
                }

                if (placeholder is not null)
                {
                    if (SplitTreeHelper.FindPane(tab.RootContent, placeholder.PaneId) is null)
                    {
                        return;
                    }

                    placeholder.HostControl = _embeddedSessionManager.CreateHostControl(
                        tab, tab.Title, "SFTP", sftpResult.Session, _main.CurrentSettings);
                    placeholder.Status = SessionStatusTokens.Connected;
                    placeholder.IsPendingCompanion = false;
                    attached = true;
                    return;
                }

                var sftpPane = new SessionPaneModel
                {
                    // ServerId is the session/tunnel/state key. The companion SFTP
                    // pane gets a distinct key so closing or reconnecting it cannot
                    // reset the SSH pane's state entry. OriginalServerId remains the
                    // inventory id used for profile lookup and history.
                    ServerId = sftpSessionId,
                    OriginalServerId = serverId,
                    ConnectionType = "SFTP",
                    Title = tab.Title,
                    Status = "Connected"
                };
                sftpPane.HostControl = _embeddedSessionManager.CreateHostControl(
                    tab, tab.Title, "SFTP", sftpResult.Session, _main.CurrentSettings);
                var currentRoot = tab.RootContent;
                tab.RootContent = new SplitContainerModel
                {
                    First = currentRoot,
                    Second = sftpPane,
                    Orientation = SplitOrientation.Vertical,
                    SplitRatio = CompanionTerminalShare(settings),
                    ResetRatio = CompanionTerminalShare(settings)
                };
                attached = true;
            });

            if (!attached)
            {
                SafeDisposeSessionResult(sftpResult.Session);
                _main.Split.CleanupOrphanedPane(sftpSessionId);
                return;
            }

            FileLogger.Info($"SFTP auto-open succeeded for {LogIdentity.Session(serverId)}.");
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"SFTP auto-open error for {LogIdentity.Session(serverId)}: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
        finally
        {
            // Skipped, failed, cancelled or the tab gone: the terminal takes the full width back.
            if (!attached && !keptAsFailed && placeholder is not null)
            {
                RemoveCompanionPlaceholder(tab, placeholder);
            }

            // The pane that was to say the kept-copy sentence never opened: the status says it.
            if (!attached)
            {
                InvokeOnUi(() => AppendHeldKeptNoticeToStatus(serverId));
            }
        }
    }

    /// <summary>
    /// Whether an SSH session opens its SFTP companion: the one decision the tab layout before the
    /// connect and the auto-open after it must share, so they cannot disagree.
    /// </summary>
    internal static bool WillOpenSftpCompanion(string connectionType, AppSettings? settings) =>
        string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase)
        && settings?.SftpBrowserEnabled == true
        && settings.SftpAutoOpenOnSsh;

    /// <summary>
    /// The share of the width the terminal (the first pane) keeps beside the SFTP companion: the
    /// complement of the configured companion share, which is clamped into its declared range so a
    /// hand-edited value cannot squeeze either pane out. Null settings fall back to the default.
    /// </summary>
    internal static double CompanionTerminalShare(AppSettings? settings)
    {
        int stored = settings?.SftpCompanionWidthPercent ?? AppSettings.DefaultSftpCompanionWidthPercent;
        int companionPercent = SettingRanges.Of(nameof(AppSettings.SftpCompanionWidthPercent)).Clamp(stored);
        return (CompanionWidthTotalPercent - companionPercent) / (double)CompanionWidthTotalPercent;
    }

    /// <summary>
    /// Takes the stand-in companion pane out of the tab, if it is still there and still empty, so
    /// the terminal is the whole tab again.
    /// </summary>
    private void RemoveCompanionPlaceholder(SessionTabViewModel tab, SessionPaneModel placeholder)
    {
        InvokeOnUi(() =>
        {
            if (placeholder.HostControl is not null
                || SplitTreeHelper.FindPane(tab.RootContent, placeholder.PaneId) is null)
            {
                return;
            }

            tab.SetRootContent(
                SplitTreeHelper.RemovePane(tab.RootContent, placeholder.PaneId) ?? tab.PrimaryPane);
        });
    }

    /// <summary>The detached profile and settings one SSH connection was made with.</summary>
    private sealed record SshConnectionInputs(ServerProfileDto Server, AppSettings Settings);

    private static string BuildCompanionSftpSessionId(string sshSessionId)
    {
        var baseId = string.IsNullOrWhiteSpace(sshSessionId) ? "ssh" : sshSessionId;
        return $"sftp-{baseId}-{Guid.NewGuid():N}";
    }

    internal static ServerProfileDto CreateCompanionSftpProfile(
        ServerProfileDto server,
        string sftpSessionId)
    {
        var profile = new ServerProfileDto
        {
            Id = sftpSessionId,
            DisplayName = server.DisplayName,
            Origin = server.Origin,
            RemoteServer = server.RemoteServer,
            RemotePort = server.RemotePort,
            LocalPort = server.LocalPort,
            Group = server.Group,
            SshGatewayId = server.SshGatewayId,
            UseDirectConnection = server.UseDirectConnection,
            ProjectId = server.ProjectId,
            ConnectionType = "SFTP",
            SessionLoggingOverride = server.SessionLoggingOverride,
            VaultEntryName = server.VaultEntryName,
            CredentialLookupConfirmed = server.CredentialLookupConfirmed,
            SshUsername = server.SshUsername,
            SshPort = server.SshPort,
            SshMode = server.SshMode,
            SshAgentForwarding = server.SshAgentForwarding,
            SshAgentKeyFingerprint = server.SshAgentKeyFingerprint,
            SshKeyPath = server.SshKeyPath,
            SshCertificatePath = server.SshCertificatePath,
            SshPasswordEncrypted = server.SshPasswordEncrypted,
            SshCompression = server.SshCompression,
            SshCryptoPolicy = server.SshCryptoPolicy,
            SshProxyType = server.SshProxyType,
            SshProxyHost = server.SshProxyHost,
            SshProxyPort = server.SshProxyPort,
            SshProxyUsername = server.SshProxyUsername,
            SshProxyPasswordEncrypted = server.SshProxyPasswordEncrypted,
            SshX11Forwarding = server.SshX11Forwarding,
            SocksProxyPort = server.SocksProxyPort,
            RemoteBindPort = server.RemoteBindPort,
            RemoteLocalPort = server.RemoteLocalPort,
            ExecutionConfirmed = server.ExecutionConfirmed
        };

        if (server.HasSshKeyPassphraseEncryptedField)
        {
            profile.SshKeyPassphraseEncrypted = server.SshKeyPassphraseEncrypted;
        }

        return profile;
    }

    internal static void SafeDisposeSessionResult(ISessionResult? session)
    {
        switch (session)
        {
            case null:
                return;
            case IDisposable disposable:
                SafeDispose(disposable);
                return;
            case SshSessionResult ssh:
                SafeDispose(ssh.Session);
                return;
            case TerminalSessionResult terminal:
                SafeDispose(terminal.Session);
                return;
            case LocalShellBundle local:
                SafeDispose(local.Session);
                return;
            case SftpSessionBundle sftp:
                SafeDispose(sftp.Browser);
                return;
            case FtpSessionBundle ftp:
                SafeDispose(ftp.Browser);
                return;
            case CitrixSessionResult citrix:
                SafeDispose(citrix.Process);
                return;
        }
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        if (disposable is null)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Unexpected exception during session result disposal: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    private async Task RunPostConnectSequenceAsync(
        SessionTabViewModel tab,
        string serverId,
        string displayName,
        SshSessionResult sshSession,
        CancellationToken sessionToken,
        bool automaticReconnect = false)
    {
        // Log lines name the session by its profile's short id, never by its display name or host.
        string logTag = LogIdentity.Session(serverId);

        // Set once this run shows its progress: only then has it anything to take away again.
        Action? cancelRun = null;
        try
        {
            var server = await _main.ServerList.ProfileLookup.FindAsync(serverId).ConfigureAwait(false);
            if (server is null || server.PostConnectSteps.Count == 0)
            {
                return;
            }

            using var userCancelCts = new CancellationTokenSource();
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, userCancelCts.Token);
            var progress = new Progress<PostConnectRunProgress>(update =>
            {
                var current = Math.Min(update.CurrentStepIndex + 1, update.TotalSteps);
                var progressText = $"{current}/{update.TotalSteps}";
                var tooltip = _localizer.Format(
                    "PostConnectProgressTooltip",
                    progressText,
                    LocalizePostConnectStatus(update.Status),
                    update.CurrentStepDisplayText);
                if (update.ReasonKey is { } reasonKey)
                {
                    // The tooltip goes with the sequence; the status line keeps the reason.
                    _main.StatusText = _localizer[reasonKey];
                }

                SetPostConnectStateOnUiThread(tab, progressText, tooltip, userCancelCts.Cancel);
            });

            var runnableSteps = server.PostConnectSteps.Count(step =>
                step.Enabled
                && (!string.IsNullOrWhiteSpace(step.Input) || !string.IsNullOrWhiteSpace(step.CommandLibraryId)));
            if (runnableSteps == 0)
            {
                return;
            }

            if (sshSession.StartupTrustDeclined)
            {
                FileLogger.Info($"Post-connect skipped for {logTag}: declined at connect.");
                return;
            }

            // An automatic reconnect never asks, not even once it has connected: unconfirmed steps
            // are skipped here and the user is told, as for a declined question.
            Func<Task<bool>>? askInstead = automaticReconnect ? () => Task.FromResult(false) : null;
            if (!await AuthorizePostConnectAsync(
                        server,
                        ProfileExecutionTrust.CountPostConnectPayloads(server),
                        askInstead)
                    .ConfigureAwait(false))
            {
                FileLogger.Info($"Post-connect skipped for {logTag}: commands not approved.");
                InvokeOnUi(() => _main.StatusText = _localizer.Format(
                    "StatusPostConnectDeclined",
                    ExecutionTrustDescriber.Visible(displayName)));
                return;
            }

            cancelRun = userCancelCts.Cancel;
            InvokeOnUi(() => tab.BeginPostConnectRun(cancelRun));
            SetPostConnectStateOnUiThread(
                tab,
                $"0/{server.PostConnectSteps.Count}",
                _localizer["PostConnectProgressStarting"],
                cancelRun);

            FileLogger.Info($"Post-connect: starting {runnableSteps} command(s) for {logTag}.");
            var result = await _postConnectSequenceRunner.RunAsync(
                server.PostConnectSteps,
                input => sshSession.Session.Write(input + "\n"),
                progress,
                linkedCts.Token,
                new RemoteOsBoundStepResolver(_postConnectStepResolver, server.RemoteOs)).ConfigureAwait(false);
            FileLogger.Info(
                $"Post-connect: {logTag} executed={result.StepsExecuted}, " +
                $"skipped={result.StepsSkippedDisabled}, failed={result.StepsFailed}, broken={result.StepsBroken}, " +
                $"cancelled={result.WasCancelled}, stopped={result.WasStoppedByFailurePolicy}.");
        }
        catch (OperationCanceledException)
        {
            // Session closed or user cancelled; state cleanup happens in finally.
        }
        catch (Exception ex)
        {
            FileLogger.Error($"Post-connect run failed for {logTag}: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
        finally
        {
            if (cancelRun is not null)
            {
                InvokeOnUi(() =>
                {
                    if (tab.EndPostConnectRun(cancelRun))
                    {
                        ClearPostConnectStateOnUiThread(tab);
                    }
                });
            }
        }
    }

    /// <summary>
    /// Whether the post-connect commands of <paramref name="server"/> may run.
    /// </summary>
    /// <remarks>
    /// A shared profile is approved against its commands, never through the profile flag: asked
    /// the first time, and again whenever the shared file changes them. A local profile keeps the
    /// confirmation imported commands have always had.
    /// </remarks>
    internal Task<bool> AuthorizePostConnectAsync(ServerProfileDto server, int runnableSteps)
        => AuthorizePostConnectAsync(server, runnableSteps, askInstead: null);

    /// <summary>
    /// The same decision, with the question replaced by <paramref name="askInstead"/> when one is
    /// given: an approved profile still returns true first, and an answer given instead is never
    /// stored.
    /// </summary>
    private async Task<bool> AuthorizePostConnectAsync(
        ServerProfileDto server,
        int runnableSteps,
        Func<Task<bool>>? askInstead)
    {
        ArgumentNullException.ThrowIfNull(server);

        if (SharedSessionIds.IsSharedProfile(server))
        {
            return _sharedPostConnectTrust is not null
                && await _sharedPostConnectTrust.AuthorizeAsync(
                        server,
                        askInstead ?? (async () =>
                        {
                            // Read only when the question is asked: an approved profile never needs them.
                            IReadOnlyDictionary<string, string> titles =
                                await LoadLinkedTitlesAsync(server).ConfigureAwait(false);
                            return await ConfirmOnUiThreadAsync(
                                    () => _main.ServerList.ConfirmSharedPostConnectAsync(server, runnableSteps, titles))
                                .ConfigureAwait(false);
                        }))
                    .ConfigureAwait(false);
        }

        if (!ProfileExecutionTrust.RequiresPostConnectConfirmation(server))
        {
            return true;
        }

        if (askInstead is not null)
        {
            return await askInstead().ConfigureAwait(false);
        }

        IReadOnlyDictionary<string, string> linkedTitles = await LoadLinkedTitlesAsync(server).ConfigureAwait(false);
        return await ConfirmOnUiThreadAsync(
                () => _main.ServerList.ConfirmAndTrustPostConnectAsync(server, runnableSteps, linkedTitles))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the remote forward of <paramref name="server"/> may open. Asked on the UI thread;
    /// the caller has already established that the profile carries an unconfirmed forward, so
    /// unlike <see cref="AuthorizePostConnectAsync"/> there is no early approval for a profile
    /// without commands: a profile that only carries a forward must still be asked.
    /// </summary>
    internal async Task<bool> AuthorizeRemoteForwardAsync(ServerProfileDto server)
    {
        ArgumentNullException.ThrowIfNull(server);

        IReadOnlyDictionary<string, string> linkedTitles = await LoadLinkedTitlesAsync(server).ConfigureAwait(false);
        return await ConfirmOnUiThreadAsync(
                () => _main.ServerList.ConfirmAndTrustRemoteForwardAsync(server, linkedTitles))
            .ConfigureAwait(false);
    }

    private async Task<bool> ConfirmSshStartupTrustAsync(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        int payloadCount = Math.Max(1, ProfileExecutionTrust.CountPostConnectPayloads(profile));

        // A background attempt refuses the question and records it; an interactive one asks.
        BackgroundPromptRecorder? recorder = BackgroundConnectGate.Peek(profile);
        Func<Task<bool>>? askInstead = recorder is null ? null : BackgroundPrompts.PostConnectConsent(recorder);
        return await AuthorizePostConnectAsync(profile, payloadCount, askInstead).ConfigureAwait(false);
    }

    /// <summary>
    /// The connect-time question about a profile's program: the titles of its linked entries are
    /// read first, so the list names them.
    /// </summary>
    /// <remarks>
    /// No <c>ConfigureAwait(false)</c>: the caller is on the UI context and the dialog is shown
    /// from it.
    /// </remarks>
    private async Task<bool> ConfirmExecutionWithTitlesAsync(ServerProfileDto profile)
    {
        IReadOnlyDictionary<string, string> titles = await LoadLinkedTitlesAsync(profile);
        return await _main.ServerList.ConfirmAndTrustExecutionAsync(profile, titles);
    }

    /// <summary>
    /// The titles of the Command Library entries the enabled steps of <paramref name="profile"/>
    /// link to, by entry id. Never throws and never waits long: on any failure the list names an
    /// entry by its id.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> LoadLinkedTitlesAsync(ServerProfileDto profile)
    {
        List<string> libraryIds = (profile.PostConnectSteps ?? [])
            .Where(step => step is { Enabled: true } && !string.IsNullOrWhiteSpace(step.CommandLibraryId))
            .Select(step => step.CommandLibraryId!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (libraryIds.Count == 0 || _postConnectStepResolver is null)
        {
            return EmptyLinkedTitles;
        }

        try
        {
            // Off the UI thread: a library read that completes synchronously would otherwise hold
            // the window for as long as the database takes, and the bound below could not fire.
            // The lookup touches no UI state; the continuation returns to the caller's context.
            string culture = _localizer.CurrentLocale;
            IPostConnectStepResolver resolver = _postConnectStepResolver;
            using var timeout = new CancellationTokenSource(LinkedTitleLookupTimeout);
            return await Task
                .Run(() => resolver.GetLinkedTitlesAsync(libraryIds, culture, timeout.Token), timeout.Token)
                .WaitAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Could not read the titles of the linked Command Library entries: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return EmptyLinkedTitles;
        }
    }

    internal void ClearPostConnectStateOnUiThread(SessionTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        InvokeOnUi(tab.ClearPostConnectState);
    }

    // The post-connect run continues on the thread pool once the profiles have been read. The
    // progress state drives a command bound to a button and the confirmation is a modal
    // dialog; touched from the pool, both threw, the catch below logged "Post-connect run
    // failed", and the steps never ran. Only the clear went through the dispatcher.
    internal void SetPostConnectStateOnUiThread(
        SessionTabViewModel tab,
        string progressText,
        string tooltip,
        Action cancel)
    {
        ArgumentNullException.ThrowIfNull(tab);
        InvokeOnUi(() => tab.SetPostConnectState(true, progressText, tooltip, cancel));
    }

    internal async Task<bool> ConfirmOnUiThreadAsync(Func<Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        bool approved = false;
        await _uiDispatcher.InvokeAsync(async () => approved = await confirm()).ConfigureAwait(false);
        return approved;
    }

    private string LocalizePostConnectStatus(PostConnectStepStatus status)
    {
        return status switch
        {
            PostConnectStepStatus.Pending => _localizer["PostConnectProgressPending"],
            PostConnectStepStatus.Running => _localizer["PostConnectProgressRunning"],
            PostConnectStepStatus.Completed => _localizer["PostConnectProgressCompleted"],
            PostConnectStepStatus.Failed => _localizer["PostConnectProgressFailed"],
            PostConnectStepStatus.Skipped => _localizer["PostConnectProgressSkipped"],
            PostConnectStepStatus.Cancelled => _localizer["PostConnectProgressCancelled"],
            PostConnectStepStatus.Broken => _localizer["StatusPostConnectBroken"],
            _ => status.ToString()
        };
    }

    private void InvokeOnUi(Action action)
    {
        _uiDispatcher.Invoke(action);
    }

    /// <summary>
    /// The size the connecting SSH view's page reported for a session id, waiting at most
    /// <paramref name="wait"/> for its first report. Called from the connect thread; the
    /// dictionary and the view's report are safe for it, and nothing here blocks the UI thread.
    /// </summary>
    private async Task<TerminalSizeLookup> ResolveConnectingTerminalSizeAsync(
        string sessionId,
        TimeSpan wait,
        CancellationToken cancellationToken,
        bool extend = false)
    {
        // Only a lookup that may wait takes the relayout: the zero-wait lookup of the embedded dial
        // comes first and must leave it for the Plink launch.
        if (wait > TimeSpan.Zero && _pendingRelayouts.TryRemove(sessionId, out Task<TerminalSize>? relayout))
        {
            try
            {
                await relayout.WaitAsync(wait, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                FileLogger.Info(
                    $"Terminal page did not report a wider size within {wait.TotalMilliseconds:0} ms after the " +
                    $"companion pane was withdrawn for {LogIdentity.Session(sessionId)}; launching at the size it holds.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The wait was replaced by a newer one: the report holds whatever the page sent last.
                FileLogger.Info($"The wider-size wait for {LogIdentity.Session(sessionId)} was replaced; using the latest size.");
            }
        }

        return await TerminalSizeReport
            .ResolveAsync(
                ConnectingReportOf(sessionId),
                wait,
                cancellationToken,
                _sizeHints,
                sessionId,
                extendWhileSurfaceStarts: extend)
            .ConfigureAwait(false);
    }

    /// <summary>Where the connecting view's size report comes from; replaced by tests.</summary>
    internal Func<string, TerminalSizeReport?>? ConnectingSizeReportSource { get; set; }

    private TerminalSizeReport? ConnectingReportOf(string sessionId)
    {
        if (ConnectingSizeReportSource is { } source)
        {
            return source(sessionId);
        }

        return _connectingSshViews.TryGetValue(sessionId, out EmbeddedSshView? view) && view is not null
            ? view.TerminalSizeReport
            : null;
    }

    /// <summary>
    /// The embedded client failed to authenticate and Plink is about to take over. The id is the
    /// server id the SSH handler was given, which for a connect is the session id: the same key the
    /// size relay looks up in <c>_connectingSshViews</c> and the tab and placeholder are filed under.
    /// Runs on a pool thread; nothing is thrown out of it.
    /// </summary>
    private void OnPlinkRetryStarting(string sessionId)
    {
        try
        {
            InvokeOnUi(() =>
            {
                if (!_companionPlaceholders.TryGetValue(sessionId, out SessionPaneModel? placeholder))
                {
                    return;
                }

                SessionTabViewModel? tab = _main.Connection.ActiveSessions.FirstOrDefault(
                    t => string.Equals(t.ServerId, sessionId, StringComparison.Ordinal));
                if (tab is null
                    || placeholder.HostControl is not null
                    || SplitTreeHelper.FindPane(tab.RootContent, placeholder.PaneId) is null)
                {
                    return;
                }

                _companionPlaceholders.TryRemove(sessionId, out _);
                _companionProfiles.TryRemove(sessionId, out _);
                _withdrawnCompanions[sessionId] = true;

                // Armed before the tree changes, so the report that the new layout provokes is not
                // missed. Only for the selected tab: a tab that is not on screen is not laid out
                // again, so no wider report would come and the launch would wait for nothing. A page
                // that never reported (bulk connect, restore) has nothing to wait for either:
                // Plink launches at the size it already gets.
                if (ReferenceEquals(_main.Connection.ActiveSession, tab)
                    && ConnectingReportOf(sessionId) is { Latest: not null } report)
                {
                    _pendingRelayouts[sessionId] = report.ArmWiderReport();
                }

                RemoveCompanionPlaceholder(tab, placeholder);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            FileLogger.Warn($"Withdrawing the SFTP companion pane before the Plink retry failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>How many per-session companion and Plink retry entries are held; zero when nothing leaks.</summary>
    internal int CompanionStateCount =>
        _companionPlaceholders.Count + _companionProfiles.Count + _withdrawnCompanions.Count + _pendingRelayouts.Count;

    private void PurgePlinkRetryState(string sessionId)
    {
        _withdrawnCompanions.TryRemove(sessionId, out _);
        _pendingRelayouts.TryRemove(sessionId, out _);
    }

    private void TrackConnectingCancellation(
        string sessionId,
        SessionTabViewModel tab,
        CancellationTokenSource cancellationSource)
    {
        ReleaseConnectingCancellation(sessionId);

        var tabCloseToken = _main.Split.GetSessionToken(tab);
        var registration = tabCloseToken.CanBeCanceled
            ? tabCloseToken.Register(static state =>
            {
                var source = (CancellationTokenSource)state!;
                try { source.Cancel(); }
                catch (ObjectDisposedException) { }
            }, cancellationSource)
            : default;

        _connectingCancellations[sessionId] = new ConnectingSessionCancellation(
            cancellationSource,
            registration);
    }

    private bool ReleaseConnectingCancellation(string sessionId)
    {
        if (_connectingCancellations.Remove(sessionId, out ConnectingSessionCancellation? cancellation))
        {
            bool cancellationRequested = cancellation.IsCancellationRequested;
            cancellation.Dispose();
            return cancellationRequested;
        }

        return false;
    }

    private ReconnectChainState? RemoveReconnectChainSession(string sessionId)
    {
        lock (_reconnectChainGate)
        {
            if (_reconnectChainsBySessionId.Remove(sessionId, out ReconnectChainState? reconnectChain))
            {
                return reconnectChain;
            }
        }

        return null;
    }

    private void CompleteReconnectChainForSession(string sessionId)
    {
        ReconnectChainState? reconnectChain = RemoveReconnectChainSession(sessionId);
        if (reconnectChain is not null)
        {
            CompleteReconnectChain(reconnectChain, ReconnectChainEnd.Restored);
        }
    }

    private void CompleteReconnectChain(ReconnectChainState reconnectChain, ReconnectChainEnd endReason)
    {
        bool disposeCancellationSource = false;
        lock (_reconnectChainGate)
        {
            if (reconnectChain.IsCompleted)
            {
                return;
            }

            reconnectChain.IsCompleted = true;
            _activeReconnectChains.Remove(reconnectChain);
            if (!string.IsNullOrEmpty(reconnectChain.CurrentSessionId)
                && _reconnectChainsBySessionId.TryGetValue(
                    reconnectChain.CurrentSessionId,
                    out ReconnectChainState? current)
                && ReferenceEquals(current, reconnectChain))
            {
                _reconnectChainsBySessionId.Remove(reconnectChain.CurrentSessionId);
            }

            disposeCancellationSource = true;
        }

        if (disposeCancellationSource)
        {
            reconnectChain.CancellationSource.Dispose();
        }

        FileLogger.Info(
            $"Auto-reconnect chain {reconnectChain.LineageId} ended at attempt " +
            $"{reconnectChain.Attempt}/{reconnectChain.MaxAttempts}: {endReason}");

        // Whatever ended the chain, the tab it kept for the last failed attempt goes with it
        // unless a failed tab already took its place.
        ReleaseRetainedTab(reconnectChain);
    }

    /// <summary>
    /// Keeps the tab of a failed attempt in the strip until the next attempt's tab (or the failed
    /// tab of the last attempt) replaces it. Closing the kept tab, or pressing Cancel on it, ends
    /// the chain: the user walked away from the reconnect.
    /// </summary>
    private void RetainFailedAttemptTab(ReconnectChainState reconnectChain, SessionTabViewModel tab)
    {
        ReleaseRetainedTab(reconnectChain);
        reconnectChain.RetainedTab = tab;
        CancellationToken tabCloseToken = _main.Split.GetSessionToken(tab);
        reconnectChain.RetainedTabCloseRegistration = tabCloseToken.CanBeCanceled
            ? tabCloseToken.Register(
                static state => ((ReconnectChainState)state!).OnRetainedTabClosing(),
                reconnectChain)
            : default;
    }

    /// <summary>
    /// Closes the tab the chain kept, silently: it is a placeholder of an attempt that never
    /// materialized. The close registration goes first, or this close would cancel the chain.
    /// </summary>
    private void ReleaseRetainedTab(ReconnectChainState reconnectChain)
    {
        if (!_uiDispatcher.CheckAccess())
        {
            InvokeOnUi(() => ReleaseRetainedTab(reconnectChain));
            return;
        }

        SessionTabViewModel? retained = reconnectChain.RetainedTab;
        if (retained is null)
        {
            return;
        }

        reconnectChain.RetainedTab = null;
        reconnectChain.RetainedTabCloseRegistration.Dispose();
        reconnectChain.RetainedTabCloseRegistration = default;

        // Detached to a floating window during the delay: still open, still ours to close. A tab
        // whose session token is gone is already being closed (the user's close cancels it first):
        // closing it again would dispose its host twice.
        if (!_main.Connection.AllOpenSessions.Contains(retained)
            || !_main.Split.GetSessionToken(retained).CanBeCanceled)
        {
            return;
        }

        _main.Connection.CloseSessionAsync(
                retained,
                DisconnectReason.FailedSession,
                confirm: false,
                CloseIntent.Silent)
            .SafeFireAndForget();
    }

    private static void CancelReconnectChain(ReconnectChainState? reconnectChain)
    {
        if (reconnectChain is not null)
        {
            CancelReconnectChainSource(reconnectChain.CancellationSource);
        }
    }

    private static void CancelReconnectChainSource(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The chain already ended and released its token.
        }
    }

    // ── IDisposable ──────────────────────────────────────────────────

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _main.ServerList.SessionStarting -= OnSessionStarting;
        _main.ServerList.SessionStartFailed -= OnSessionStartFailed;
        _main.ServerList.SessionReady -= OnSessionReady;
        _main.ServerList.SessionFailed -= OnSessionFailed;
        _main.Connection.ActiveSessions.CollectionChanged -= OnActiveSessionsChanged;
        _main.Connection.DetachedSessionsChanged -= RefreshBroadcastChrome;
        foreach (SessionTabViewModel tab in _observedTabs)
        {
            tab.PropertyChanged -= OnObservedTabPropertyChanged;
        }

        _observedTabs.Clear();

        foreach (var cancellation in _connectingCancellations.Values)
        {
            cancellation.Dispose();
        }
        _connectingCancellations.Clear();
        _sharedSshConnectionInputs.Clear();
        _withdrawnCompanions.Clear();
        _pendingRelayouts.Clear();

        List<ReconnectChainState> endedChains;
        lock (_reconnectChainGate)
        {
            endedChains = [.. _activeReconnectChains];
            _activeReconnectChains.Clear();
            _reconnectChainsBySessionId.Clear();
        }

        foreach (ReconnectChainState reconnectChain in endedChains)
        {
            // The kept tab and its close registration first: cancelling the chain below must not
            // find a tab to close a second time.
            ReleaseRetainedTab(reconnectChain);
            CancelReconnectChain(reconnectChain);
            reconnectChain.CancellationSource.Dispose();
        }

        // The 8 provider/callback wire-ups on Split + EmbeddedSessionManager
        // + ConnectionService are owned by external services and are left
        // in place on shutdown - clearing them could break other teardown
        // paths that still reference them. No harm in leaving the delegate
        // references since the owning services are themselves disposed.
    }

    private void OnTerminalFilesDropped(
        SessionTabViewModel tab,
        EmbeddedSshView sshView,
        IReadOnlyList<string> localPaths,
        string? remoteCwd)
    {
        if (localPaths.Count == 0 || sshView.ActiveSshSession is not { IsConnected: true })
        {
            return;
        }

        _ = UploadDroppedFilesToTerminalAsync(tab, sshView, localPaths, remoteCwd);
    }

    /// <summary>The drop target as the confirmation names it.</summary>
    // The path is the remote side's word: invisible or direction characters are spelled out.
    internal static string DescribeDropTarget(string sanitizedDirectory)
        => string.Equals(sanitizedDirectory, Heimdall.Core.Ssh.TerminalDropPathValidator.DefaultRemoteDirectory, StringComparison.Ordinal)
            ? "~"
            : ExecutionTrustDescriber.Visible(sanitizedDirectory);

    private async Task UploadDroppedFilesToTerminalAsync(
        SessionTabViewModel tab,
        EmbeddedSshView sshView,
        IReadOnlyList<string> localPaths,
        string? remoteCwd)
    {
        try
        {
            // Read now: a view disposed while the question below is open has no session left.
            SshShellSession? shell = sshView.ActiveSshSession;
            if (shell is null)
            {
                return;
            }

            var profileId = sshView.OwningPane?.ProfileLookupServerId ?? tab.ProfileLookupServerId;
            var companionView = SplitTreeHelper.EnumerateLeaves(tab.RootContent)
                .Where(p => string.Equals(p.ConnectionType, "SFTP", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.ProfileLookupServerId, profileId, StringComparison.Ordinal))
                .Select(p => p.HostControl as EmbeddedSftpView)
                .FirstOrDefault(v => v?.ActiveBrowser is not null);

            string sanitizedDir = Heimdall.Core.Ssh.TerminalDropPathValidator.SanitizeRemoteDirectory(remoteCwd);
            if (string.Equals(sanitizedDir, Heimdall.Core.Ssh.TerminalDropPathValidator.DefaultRemoteDirectory, StringComparison.Ordinal)
                && companionView is not null
                && !string.IsNullOrWhiteSpace(companionView.CurrentPath))
            {
                sanitizedDir = Heimdall.Core.Ssh.TerminalDropPathValidator.SanitizeRemoteDirectory(companionView.CurrentPath);
            }

            string previewNames = string.Join(
                ", ",
                localPaths.Take(3).Select(System.IO.Path.GetFileName));
            if (localPaths.Count > 3)
            {
                previewNames += $" (+{localPaths.Count - 3})";
            }

            string targetLabel = DescribeDropTarget(sanitizedDir);

            bool confirmed = await _main.DialogService.ShowConfirmAsync(
                _localizer["TerminalDropUploadTitle"],
                _localizer.FormatCount(
                    localPaths.Count,
                    "TerminalDropUploadConfirmMessageOne",
                    "TerminalDropUploadConfirmMessage",
                    localPaths.Count,
                    previewNames,
                    targetLabel));
            if (!confirmed)
            {
                return;
            }

            Heimdall.Sftp.IRemoteBrowser? browser = companionView?.ActiveBrowser;
            ISessionResult? transientSession = null;
            using var uploadCts = new CancellationTokenSource();
            Action<SshSessionDisconnectInfo> onSessionEnded = CancelWhenSessionEnds(uploadCts, shell);
            int uploaded = 0;
            try
            {
                CancellationToken uploadCt = uploadCts.Token;
                if (browser is null)
                {
                    IProfileLookup lookup = _main.ServerList.ProfileLookup;
                    var server = await lookup.FindAsync(profileId);
                    if (server is null || string.IsNullOrWhiteSpace(server.SshUsername))
                    {
                        InvokeOnUi(() => _main.StatusText = _localizer["TerminalDropUploadNoProfile"]);
                        return;
                    }

                    var sftpProfile = CreateCompanionSftpProfile(server, $"drop-sftp-{Guid.NewGuid():N}");
                    AppSettings settings = lookup.EffectiveSettingsFor(server, _main.CurrentSettings!);

                    InvokeOnUi(() => _main.StatusText = _localizer["TerminalDropUploadConnecting"]);
                    var connectResult = await _main.ServerList.ConnectionService
                        .ConnectSftpAsync(sftpProfile, settings, shell.ResolvedHostKeyVerifier, uploadCt)
                        .ConfigureAwait(true);
                    // This id is used once: a warning left under it would stay until exit.
                    _ = _main.ServerList.ConnectionService.TakeConnectWarning(sftpProfile.Id);
                    // Owned before the check: the session can end while this connect completes.
                    transientSession = connectResult.Session;
                    uploadCt.ThrowIfCancellationRequested();

                    if (!connectResult.Success || connectResult.Session is not SftpSessionBundle bundle)
                    {
                        InvokeOnUi(() => _main.StatusText = _localizer.Format(
                            "TerminalDropUploadFailed",
                            connectResult.ErrorMessage ?? string.Empty));
                        return;
                    }

                    browser = bundle.Browser;
                }

                foreach (string localPath in localPaths)
                {
                    uploadCt.ThrowIfCancellationRequested();
                    string fileName = System.IO.Path.GetFileName(localPath);
                    if (!Heimdall.Core.Ssh.TerminalDropPathValidator.TryCombineRemoteFilePath(
                            sanitizedDir,
                            fileName,
                            out string remotePath))
                    {
                        continue;
                    }

                    InvokeOnUi(() => _main.StatusText = _localizer.Format("TerminalDropUploadProgress", fileName));
                    try
                    {
                        await browser.UploadFileAsync(localPath, remotePath, overwrite: false, uploadCt)
                            .ConfigureAwait(true);
                        uploaded++;
                    }
                    catch (Heimdall.Sftp.RemoteDestinationExistsException)
                    {
                        bool overwrite = await _main.DialogService.ShowConfirmAsync(
                            _localizer["TerminalDropUploadOverwriteTitle"],
                            _localizer.Format("TerminalDropUploadOverwriteMessage", remotePath));
                        if (!overwrite)
                        {
                            continue;
                        }

                        await browser.UploadFileAsync(localPath, remotePath, overwrite: true, uploadCt)
                            .ConfigureAwait(true);
                        uploaded++;
                    }
                }

                if (companionView is not null && uploaded > 0)
                {
                    InvokeOnUi(() => _ = companionView.RefreshCurrentDirectoryAsync());
                }

                InvokeOnUi(() => _main.StatusText = _localizer.FormatCount(
                    uploaded,
                    "TerminalDropUploadDoneOne",
                    "TerminalDropUploadDone",
                    uploaded,
                    targetLabel));
            }
            catch (OperationCanceledException)
            {
                InvokeOnUi(() => _main.StatusText = _localizer.Format(
                    "TerminalDropUploadCancelled",
                    uploaded,
                    localPaths.Count));
            }
            finally
            {
                shell.Disconnected -= onSessionEnded;
                SafeDisposeSessionResult(transientSession);
            }
        }
        catch (Exception ex)
        {
            // Never the exception text: it can carry a remote path or a server message.
            FileLogger.Warn($"[SessionCoordinator] Terminal drag-drop upload failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string failureKey = DropUploadFailureKey(ex);
            InvokeOnUi(() => _main.StatusText = _localizer[failureKey]);
        }
    }

    /// <summary>
    /// Cancels <paramref name="source"/> when <paramref name="session"/> ends, whether the server
    /// dropped it or its view was disposed. Switching, moving or merging tabs does neither.
    /// </summary>
    /// <returns>The handler to remove from <see cref="SshShellSession.Disconnected"/>.</returns>
    internal static Action<SshSessionDisconnectInfo> CancelWhenSessionEnds(
        CancellationTokenSource source,
        SshShellSession session)
    {
        void OnEnded(SshSessionDisconnectInfo info)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The upload finished while the end of the session was being announced.
            }
        }

        session.Disconnected += OnEnded;
        return OnEnded;
    }

    /// <summary>Locale key of the fixed sentence for a drag-drop upload that failed with this exception.</summary>
    internal static string DropUploadFailureKey(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex switch
        {
            TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException => "TerminalDropUploadFailedTimeout",
            UnauthorizedAccessException or Renci.SshNet.Common.SftpPermissionDeniedException => "TerminalDropUploadFailedPermission",
            // A local file problem (missing, path too long, in use by another process) is not a lost connection.
            System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException or System.IO.PathTooLongException
                or System.IO.IOException { HResult: unchecked((int)0x80070020) } => "TerminalDropUploadFailedOther",
            Renci.SshNet.Common.SshConnectionException or System.Net.Sockets.SocketException or System.IO.IOException
                => "TerminalDropUploadFailedConnection",
            _ => "TerminalDropUploadFailedOther",
        };
    }

    /// <summary>Locale key of the fixed sentence for a reconnect that failed with this exception.</summary>
    internal static string ReconnectFailureKey(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex switch
        {
            TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException => "StatusReconnectFailedTimeout",
            // A local file problem (a missing key file, for instance) is not a lost connection.
            System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException => "StatusReconnectFailed",
            Renci.SshNet.Common.SshConnectionException or System.Net.Sockets.SocketException or System.IO.IOException
                => "StatusReconnectFailedConnection",
            _ => "StatusReconnectFailed",
        };
    }

    private sealed class ConnectingSessionCancellation(
        CancellationTokenSource source,
        CancellationTokenRegistration tabCloseRegistration) : IDisposable
    {
        internal bool IsCancellationRequested => source.IsCancellationRequested;

        public void Dispose()
        {
            tabCloseRegistration.Dispose();
            source.Dispose();
        }
    }

    /// <summary>Why an automatic reconnect chain ended; written to the log, never shown to the user.</summary>
    private enum ReconnectChainEnd
    {
        Restored,
        Cancelled,
        MaxAttemptsReached,
        NeedsUserPrompt,
        SchedulerFailed,
    }

    private sealed class ReconnectChainState(
        SessionTabViewModel sourceTab,
        string serverId,
        string connectionType,
        int attempt,
        int maxAttempts)
    {
        internal Guid LineageId { get; } = Guid.NewGuid();

        internal SessionTabViewModel SourceTab { get; } = sourceTab;

        internal string ServerId { get; } = serverId;

        internal string ConnectionType { get; } = connectionType;

        internal int Attempt { get; set; } = attempt;

        internal int MaxAttempts { get; } = maxAttempts;

        internal string? CurrentSessionId { get; set; }

        internal bool FailureObserved { get; set; }

        internal bool UserCancelled { get; set; }

        internal bool IsCompleted { get; set; }

        internal Task FailureCleanupTask { get; set; } = Task.CompletedTask;

        /// <summary>The tab of the last failed attempt, kept in the strip until it is replaced.</summary>
        internal SessionTabViewModel? RetainedTab { get; set; }

        internal CancellationTokenRegistration RetainedTabCloseRegistration { get; set; }

        /// <summary>
        /// The user closed the kept tab: it is already closing, so it is forgotten first (a second
        /// close would dispose its host twice), then the chain it belonged to ends.
        /// </summary>
        internal void OnRetainedTabClosing()
        {
            RetainedTab = null;
            RetainedTabCloseRegistration.Dispose();
            RetainedTabCloseRegistration = default;
            try
            {
                CancellationSource.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The chain already ended and released its token.
            }
        }

        internal CancellationTokenSource CancellationSource { get; } = new CancellationTokenSource();
    }
}
