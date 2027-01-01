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

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Codecs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// What preparing the credentials of a pane connection leaves to be done once it has ended.
/// </summary>
/// <param name="VaultFailure">What the credential provider's failure said, to repeat after a failed connection.</param>
/// <param name="SettleAsync">Keeps or drops the remembered shared passwords from how the connection ended.</param>
internal sealed record PaneCredentials(string? VaultFailure, Func<ConnectionResult, Task> SettleAsync);

/// <summary>
/// Manages split/merge operations for session tabs. Handles tree mutations,
/// per-session cancellation, tunnel lifecycle, and layout persistence.
/// </summary>
public sealed class SplitService : ISplitService
{
    public const int MaxPanesPerTab = 8;

    private readonly IConfigManager _configManager;
    private readonly IProfileLookup _profileLookup;
    private readonly LocalizationManager _localizer;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly TunnelManager _tunnelManager;
    private readonly IEmbeddedSessionManager _sessionManager;
    private readonly IConnectionService _connectionService;
    private readonly ToolRegistry _toolRegistry;
    private readonly IToolAvailability _toolAvailability;
    private readonly IDialogService _dialogService;
    private readonly IPaneCloseArbiter _closeArbiter;

    /// <summary>
    /// Per-session cancellation tokens. Cancelled when a session tab is closed
    /// to abort in-progress split/reconnect operations gracefully.
    /// </summary>
    private readonly ConcurrentDictionary<SessionTabViewModel, CancellationTokenSource> _sessionCts = new();

    /// <summary>Split layout persistence for paired server suggestions.</summary>
    public SplitLayoutMemory LayoutMemory { get; }

    // ── Callbacks wired by MainViewModel after construction ──────────
    // Follows the same pattern as EmbeddedSessionManager's callback properties.

    internal Func<ObservableCollection<SessionTabViewModel>>? ActiveSessionsProvider { get; set; }
    internal Func<SessionTabViewModel?>? ActiveSessionProvider { get; set; }

    /// <summary>
    /// Records that a split is opening another embedded connection against the open-sessions
    /// threshold, which shows the notice when it goes past. It never refuses the split.
    /// </summary>
    internal Action<int>? NoteNewConnection { get; set; }
    internal Action<SessionTabViewModel?>? SetActiveSession { get; set; }
    internal Action<bool>? SetHasActiveSessions { get; set; }
    internal Action<string>? SetStatusText { get; set; }

    /// <summary>
    /// Where a pane reconnect leaves the size of the terminal it replaces, so the Plink launch that
    /// follows (which cannot resize afterwards) starts at the size the pane had.
    /// </summary>
    internal TerminalSizeHints? SizeHints { get; set; }

    /// <summary>
    /// Whether a tab is still waiting for its SSH session to attach. Wired by the session
    /// coordinator, which owns the connecting views.
    /// </summary>
    internal Func<SessionTabViewModel, bool>? IsSessionConnecting { get; set; }

    /// <summary>
    /// The Windows Hello gate, wired by the session coordinator to the one a tab connect passes.
    /// Returns false to refuse the connection.
    /// </summary>
    internal Func<AppSettings, CancellationToken, Task<bool>>? EnsureWindowsHello { get; set; }

    /// <summary>
    /// Fills a pane's connection copy with the passwords a tab connect would have found (credential
    /// provider, remembered shared passwords) without asking anything, wired by the session coordinator.
    /// </summary>
    internal Func<ServerProfileDto, AppSettings, CancellationToken, Task<PaneCredentials>>? PreparePaneCredentials { get; set; }

    /// <summary>
    /// Raised when an SSH pane has connected or reconnected: tab, profile id, display name,
    /// session, and whether the application reconnected it on its own.
    /// </summary>
    internal Action<SessionTabViewModel, string, string, SshSessionResult, bool>? SshPaneConnected { get; set; }

    /// <summary>The failure an automatic pane reconnect records when Windows Hello refuses it.</summary>
    internal const string WindowsHelloRefusedKey = "WarnWindowsHelloFailed";

    /// <summary>
    /// Asked once a user-requested reconnect has passed the gate, wired by the session coordinator:
    /// true when the workspace locked meanwhile and the reconnect now waits for the unlock.
    /// </summary>
    internal Func<SessionTabViewModel, SessionPaneModel, bool>? DeferReconnectWhileLocked { get; set; }

    // Panes whose user-requested reconnect is waiting on the gate: a second click must not ask again.
    private readonly HashSet<SessionPaneModel> _panesAwaitingGate = [];

    // How many reconnects each pane has started, so a waiting retry can tell it was overtaken.
    private readonly ConditionalWeakTable<SessionPaneModel, StrongBox<int>> _paneReconnects = new();

    internal int PaneReconnectCount(SessionPaneModel pane)
        => _paneReconnects.TryGetValue(pane, out StrongBox<int>? started) ? started.Value : 0;

    // A retry that is due while the user is still answering must not start beside the answer.
    internal bool IsAwaitingGate(SessionPaneModel pane) => _panesAwaitingGate.Contains(pane);

    // Fails closed: with the requirement on and no gate to ask, nothing connects.
    private async Task<bool> PassesWindowsHelloAsync(AppSettings settings, CancellationToken ct)
        => !settings.RequireWindowsHelloOnConnect
            || (EnsureWindowsHello is { } gate && await gate(settings, ct));

    public SplitService(
        IConfigManager configManager,
        LocalizationManager localizer,
        ConnectionStateMachine connectionSm,
        TunnelManager tunnelManager,
        IEmbeddedSessionManager sessionManager,
        IConnectionService connectionService,
        ToolRegistry toolRegistry,
        IDialogService dialogService,
        IPaneCloseArbiter closeArbiter,
        IToolAvailability toolAvailability,
        IProfileLookup? profileLookup = null)
    {
        _configManager = configManager;
        _profileLookup = profileLookup ?? ProfileLookup.LocalOnly(configManager);
        _localizer = localizer;
        _connectionSm = connectionSm;
        _tunnelManager = tunnelManager;
        _sessionManager = sessionManager;
        _connectionService = connectionService;
        _toolRegistry = toolRegistry;
        _toolAvailability = toolAvailability;
        _dialogService = dialogService;
        _closeArbiter = closeArbiter ?? throw new ArgumentNullException(nameof(closeArbiter));

        LayoutMemory = new SplitLayoutMemory(configManager.ConfigPath);
    }

    // ── Session lifecycle ────────────────────────────────────────────

    /// <summary>
    /// Registers a session for cancellation tracking. Call when a new tab is created.
    /// </summary>
    public void RegisterSession(SessionTabViewModel session)
    {
        CancellationTokenSource cts = new();
        if (!_sessionCts.TryAdd(session, cts))
        {
            cts.Dispose();
            Core.Logging.FileLogger.Debug(
                $"RegisterSession ignored: session {Core.Logging.LogIdentity.Session(session.ServerId)} is already registered.");
        }
    }

    /// <summary>
    /// Cancels in-progress split/reconnect operations and unregisters the session.
    /// Call before closing a tab to ensure async operations are aborted.
    /// The CTS is disposed after a short delay so in-flight operations can
    /// observe the cancellation token before the source is reclaimed.
    /// </summary>
    public void CancelSession(SessionTabViewModel session)
    {
        if (_sessionCts.TryRemove(session, out var cts))
        {
            // Every exception, not only ObjectDisposedException. Cancel() runs the token's
            // registered callbacks inline and wraps whatever they throw in an
            // AggregateException, and this call sits ABOVE the loop that closes each pane - so a
            // faulting callback would take the whole close down before a single host was
            // disconnected, which is the same shape as the teardown defect below it.
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* Already disposed */ }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Warn(
                    $"Cancelling the session token threw: {SshDialogFailureText.LogDetail(ex)}. Closing its panes anyway.");
            }

            // Deferred dispose: in-flight operations still hold token references
            // that must remain valid long enough for guard checks to observe cancellation.
            _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ =>
            {
                try { cts.Dispose(); }
                catch (ObjectDisposedException) { }
            }, TaskScheduler.Default);
        }
    }

    internal CancellationToken GetSessionToken(SessionTabViewModel session)
    {
        return _sessionCts.TryGetValue(session, out var cts) ? cts.Token : CancellationToken.None;
    }

    // ── Split with server (async connection) ─────────────────────────

    /// <summary>
    /// Connects to a server and inserts it as a sibling pane next to the target pane.
    /// The connection runs asynchronously with cancellation support and post-await guards.
    /// </summary>
    public async Task SplitSessionWithServerAsync(
        SessionTabViewModel session,
        string serverId,
        SplitOrientation orientation,
        string? paneId = null)
    {
        if (RefuseWhilePendingCompanion(session))
        {
            return;
        }

        CancellationToken ct = GetSessionToken(session);
        string? pendingPaneSessionId = null;
        bool connectionDispatchCompleted = false;
        SessionPaneModel? insertedPane = null;
        string? vaultFailure = null;
        try
        {
            var targetPane = ResolvePaneOrPrimary(session, paneId);
            if (targetPane is null)
            {
                Core.Logging.FileLogger.Warn(
                    $"Split aborted: target pane '{paneId}' not found in session {Core.Logging.LogIdentity.Session(session.ServerId)}.");
                return;
            }

            if (SplitTreeHelper.CountLeaves(session.RootContent) >= MaxPanesPerTab)
            {
                SetStatusText?.Invoke(_localizer["SplitMaxPanesReached"]);
                Core.Logging.FileLogger.Info(
                    $"Split rejected: max {MaxPanesPerTab} panes reached for {Core.Logging.LogIdentity.Session(session.ServerId)}.");
                return;
            }

            var serverDto = await _profileLookup.FindAsync(serverId);
            var settings = await _configManager.LoadSettingsAsync();
            ct.ThrowIfCancellationRequested();

            // Asked before anything is inserted, so a refusal leaves the tab as it was. The answer
            // takes the time the user takes: the target may be gone when it comes.
            if (serverDto is not null)
            {
                if (!await PassesWindowsHelloAsync(settings, ct))
                {
                    return;
                }

                ct.ThrowIfCancellationRequested();
                if (SplitTreeHelper.FindPane(session.RootContent, targetPane.PaneId) is null
                    || SplitTreeHelper.CountLeaves(session.RootContent) >= MaxPanesPerTab)
                {
                    return;
                }
            }

            // A split pane is a connection like a tab, so it counts against the same threshold.
            // Only opening a tab used to, and splitting every tab once hosted twice the setting.
            NoteNewConnection?.Invoke(settings.MaxEmbeddedSessions);

            if (serverDto is null)
            {
                Core.Logging.FileLogger.Warn(
                    $"Split aborted: server {Core.Logging.LogIdentity.Profile(serverId)} not found in inventory.");
                return;
            }

            settings = _profileLookup.EffectiveSettingsFor(serverDto, settings);

            if (ForceEmbeddedMode(serverDto))
            {
                NotifyForcedEmbeddedMode(serverDto);
            }

            string paneSessionId = SessionIdCodec.Create(serverDto.Id);
            pendingPaneSessionId = paneSessionId;
            string paneConnectionType = serverDto.ConnectionType ?? "";
            ServerProfileDto paneScopedServerDto = CreatePaneScopedServerProfile(
                serverDto,
                paneSessionId,
                paneConnectionType);

            // Create loading pane and insert into tree immediately (shows loading overlay).
            // Both IDs are set before connection so lifecycle cleanup remains pane-scoped.
            var newPane = new SessionPaneModel
            {
                ServerId = paneSessionId,
                OriginalServerId = serverDto.Id,
                ConnectionType = paneConnectionType,
                Title = serverDto.DisplayName,
                Status = _localizer["SplitSecondaryConnecting"],
            };
            var container = new SplitContainerModel
            {
                First = targetPane,
                Second = newPane,
                Orientation = orientation,
                SplitRatio = RememberedRatio(targetPane.OriginalServerId, serverDto.Id)
            };
            session.SetRootContent(SplitTreeHelper.ReplacePane(
                session.RootContent, targetPane.PaneId, container));
            insertedPane = newPane;

            PaneCredentials? credentials = await PreparePaneCredentialsIfWiredAsync(
                paneScopedServerDto, settings, ct);
            vaultFailure = credentials?.VaultFailure;

            // Async connection - can be cancelled or session can be closed while waiting
            ConnectionResult result = await ConnectByProtocolAsync(
                paneScopedServerDto,
                settings,
                ct,
                newPane.ConnectionType);
            connectionDispatchCompleted = true;
            if (credentials is not null)
            {
                await credentials.SettleAsync(result);
            }

            if (!result.Success || result.Session is null)
            {
                // Protocol handlers own transport rollback before returning failure.
                // Remove only the split state key to avoid releasing a shared tunnel twice.
                TeardownFailedConnectionState(paneSessionId);
                session.SetRootContent(SplitTreeHelper.RemovePane(
                    session.RootContent, newPane.PaneId) ?? session.PrimaryPane);

                SetStatusText?.Invoke(result.ErrorMessage ?? _localizer["ErrorSplitSessionFailed"]);
                RepeatVaultFailure(result.Declined ? null : vaultFailure);
                Core.Logging.FileLogger.Warn(
                    $"Split connection failed for pane '{newPane.PaneId}'.");
                return;
            }

            // Post-await guard: verify session and pane still exist after async connection.
            var activeSessions = ActiveSessionsProvider?.Invoke();
            if (activeSessions is null
                || !activeSessions.Contains(session)
                || SplitTreeHelper.FindPane(session.RootContent, newPane.PaneId) is null)
            {
                SafeDisposeSessionResult(result.Session);
                CleanupOrphanedPane(paneSessionId);
                Core.Logging.FileLogger.Info(
                    $"Split cancelled for pane '{newPane.PaneId}' - session or pane removed during connection.");
                return;
            }

            object hostControl;
            try
            {
                hostControl = _sessionManager.CreateHostControl(
                    session, serverDto.DisplayName, serverDto.ConnectionType ?? "SSH",
                    result.Session, settings);
            }
            catch (Exception ex)
            {
                SafeDisposeSessionResult(result.Session);
                CleanupOrphanedPane(paneSessionId);
                session.SetRootContent(SplitTreeHelper.RemovePane(
                    session.RootContent, newPane.PaneId) ?? session.PrimaryPane);
                SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
                Core.Logging.FileLogger.Error(
                    $"Split host creation failed: {SshDialogFailureText.LogDetail(ex)}");
                return;
            }

            newPane.HostControl = hostControl;
            newPane.Status = SessionStatusTokens.Connected;

            // The pane gets its post-connect steps now, as a tab does and as its Reconnect will.
            // The user opened it, so unapproved steps are asked for.
            if (result.Session is SshSessionResult sshSession)
            {
                SshPaneConnected?.Invoke(session, serverDto.Id, serverDto.DisplayName, sshSession, false);
            }

            LayoutMemory.Record(
                targetPane.OriginalServerId, serverDto.Id,
                orientation, container.SplitRatio);

            Core.Logging.FileLogger.Info(
                $"Split session with server {Core.Logging.LogIdentity.Profile(serverDto.InventoryProfileId)} as {orientation}.");
        }
        catch (OperationCanceledException)
        {
            if (!connectionDispatchCompleted)
            {
                TeardownFailedConnectionState(pendingPaneSessionId);
            }

            MarkAbandonedSplitPane(insertedPane);
            Core.Logging.FileLogger.Info(
                $"Split cancelled for session {Core.Logging.LogIdentity.Session(session.ServerId)} - tab closed during connection.");
        }
        catch (Exception ex)
        {
            if (!connectionDispatchCompleted)
            {
                TeardownFailedConnectionState(pendingPaneSessionId);
            }

            MarkAbandonedSplitPane(insertedPane);
            Core.Logging.FileLogger.Error($"Split session error: {SshDialogFailureText.LogDetail(ex)}");
            SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
            RepeatVaultFailure(vaultFailure);
        }
    }

    // Called once the Windows Hello gate has passed, on the pane-scoped copy.
    private async Task<PaneCredentials?> PreparePaneCredentialsIfWiredAsync(
        ServerProfileDto paneScopedServerDto,
        AppSettings settings,
        CancellationToken ct)
        => PreparePaneCredentials is { } prepare
            ? await prepare(paneScopedServerDto, settings, ct)
            : null;

    // The connect error replaced the vault's on the status line; the vault failure is the cause,
    // except when the user declined the connection.
    private void RepeatVaultFailure(string? vaultFailure)
    {
        if (vaultFailure is not null)
        {
            SetStatusText?.Invoke(vaultFailure);
        }
    }

    // A pane left with no host and no failure reads as still connecting: its overlay has neither
    // Reconnect nor Close. A pane that already got its host is left alone.
    private void MarkAbandonedSplitPane(SessionPaneModel? pane)
    {
        if (pane is { HostControl: null })
        {
            MarkPaneReconnectFailed(
                pane, "ErrorSplitSessionFailed", SshDialogFailureText.Fixed(_localizer, connectionFailed: false));
        }
    }

    // ── Split with tool (synchronous) ────────────────────────────────

    /// <inheritdoc />
    void ISplitService.SplitSessionWithTool(
        SessionTabViewModel session,
        string paletteToolPayload,
        SplitOrientation orientation,
        string? paneId)
        => SplitSessionWithTool(session, paletteToolPayload, orientation, paneId);

    /// <summary>
    /// Docks a built-in tool into a new pane. No network connection needed. A tool whose pack is
    /// switched off, or forbidden by policy, is refused before any pane is built, and the status
    /// text names the reason.
    /// </summary>
    /// <param name="inheritedContext">
    /// What the tool inherits from the tree selection; used when the payload carries no argument.
    /// </param>
    /// <returns>True when the pane was added; false when nothing was split, for whatever reason.</returns>
    public bool SplitSessionWithTool(
        SessionTabViewModel session,
        string paletteToolPayload,
        SplitOrientation orientation,
        string? paneId = null,
        ToolContext? inheritedContext = null)
    {
        if (RefuseWhilePendingCompanion(session))
        {
            return false;
        }

        var pipeIndex = paletteToolPayload.IndexOf('|');
        var toolId = pipeIndex >= 0 ? paletteToolPayload[..pipeIndex] : paletteToolPayload;
        var argument = pipeIndex >= 0 ? paletteToolPayload[(pipeIndex + 1)..] : null;

        var descriptor = _toolRegistry.GetById(toolId);
        if (descriptor is null) return false;

        ToolAvailabilityState availability = _toolAvailability.GetState(toolId);
        if (ToolUnavailableException.IsRefusal(availability))
        {
            SetStatusText?.Invoke(_localizer.Format(
                ToolUnavailableException.MessageKeyFor(availability),
                RecipeToolText.TabTitle(descriptor, _localizer.GetString)));
            return false;
        }

        var targetPane = ResolvePaneOrPrimary(session, paneId);
        if (targetPane is null) return false;

        if (SplitTreeHelper.CountLeaves(session.RootContent) >= MaxPanesPerTab)
        {
            SetStatusText?.Invoke(_localizer["SplitMaxPanesReached"]);
            return false;
        }

        var connectionType = $"TOOL:{toolId.ToUpperInvariant()}";
        var title = RecipeToolText.TabTitle(descriptor, _localizer.GetString);
        ToolContext? context = !string.IsNullOrEmpty(argument)
            ? new ToolContext(Argument: argument)
            : inheritedContext;

        var newPane = new SessionPaneModel
        {
            ServerId = $"tool-{toolId.ToLowerInvariant()}-{Guid.NewGuid():N}",
            ConnectionType = connectionType,
            Title = title,
            Status = _localizer["StatusReady"],
            OpenedForSessionHost = !string.IsNullOrWhiteSpace(context?.TargetHost),
        };

        newPane.UseTitleWording(() => RecipeToolText.TabTitle(descriptor, _localizer.GetString));
        newPane.UseStatusWording(() => _localizer["StatusReady"]);

        newPane.HostControl = _sessionManager.CreateToolControl(
            session, toolId, context, null);

        var container = new SplitContainerModel
        {
            First = targetPane,
            Second = newPane,
            Orientation = orientation,
            SplitRatio = SplitContainerModel.DefaultRatio
        };
        session.SetRootContent(SplitTreeHelper.ReplacePane(
            session.RootContent, targetPane.PaneId, container));

        Core.Logging.FileLogger.Info(
            $"Split session {Core.Logging.LogIdentity.Session(session.ServerId)} with tool '{toolId}' as {orientation}.");
        return true;
    }

    // ── Merge existing session ───────────────────────────────────────

    /// <summary>
    /// Merges an existing session tab into the target session's split tree.
    /// Reparents the source tab's content without reconnecting.
    /// </summary>
    public void MergeExistingSession(
        SessionTabViewModel target,
        string sourceSessionId,
        SplitOrientation orientation,
        string? targetPaneId = null)
    {
        var activeSessions = ActiveSessionsProvider?.Invoke();
        if (activeSessions is null) return;

        if (RefuseWhilePendingCompanion(target))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(sourceSessionId))
        {
            SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
            Core.Logging.FileLogger.Warn("Merge aborted: source session ID is empty.");
            return;
        }

        var source = activeSessions.FirstOrDefault(
            s => string.Equals(s.ServerId, sourceSessionId, StringComparison.Ordinal));

        // Check any leaf has a host control (not just the primary shim),
        // because in a split tab the primary pane may be disconnected while others are active.
        var sourceHasContent = source is not null && source != target
            && SplitTreeHelper.EnumerateLeaves(source.RootContent).Any(p => p.HostControl is not null);

        if (source is null || source == target || !sourceHasContent)
        {
            SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
            Core.Logging.FileLogger.Warn(
                $"Merge aborted: source {Core.Logging.LogIdentity.Session(sourceSessionId)} not found, same as target, or has no host control.");
            return;
        }

        var sourceLeafCount = SplitTreeHelper.CountLeaves(source.RootContent);
        if (SplitTreeHelper.CountLeaves(target.RootContent) + sourceLeafCount > MaxPanesPerTab)
        {
            SetStatusText?.Invoke(_localizer["SplitMaxPanesReached"]);
            return;
        }

        var targetPane = ResolvePaneOrPrimary(target, targetPaneId);
        if (targetPane is null) return;

        // Block the merge while any source pane is still mid-connection. Such a
        // pane has no host control and no failure diagnostics: its connection is
        // in flight. Merging would re-parent it and then CancelSession(source)
        // aborts that connection, stranding the pane in the "connecting"
        // placeholder forever. A failed pane (HasFailureDetails set) is terminal,
        // not in-flight, and merges fine.
        foreach (SessionPaneModel leaf in SplitTreeHelper.EnumerateLeaves(source.RootContent))
        {
            // Still connecting: no host yet, or a companion still pending.
            if ((leaf.HostControl is null && !leaf.HasFailureDetails) || leaf.IsPendingCompanion)
            {
                SetStatusText?.Invoke(_localizer["SplitMergeBlockedByConnecting"]);
                Core.Logging.FileLogger.Info(
                    $"Merge blocked: source pane '{leaf.PaneId}' is still connecting.");
                return;
            }
        }

        // An SSH tab whose session has not attached yet: moving it would leave the session, when it
        // arrives, no tab to attach to.
        if (IsSessionConnecting?.Invoke(source) == true)
        {
            SetStatusText?.Invoke(_localizer["SplitMergeBlockedByConnecting"]);
            Core.Logging.FileLogger.Info(
                $"Merge blocked: source session {Core.Logging.LogIdentity.Session(source.ServerId)} has not attached yet.");
            return;
        }

        // Check CanClose for tool panes in the source tree (busy tool blocks the merge)
        foreach (var leaf in SplitTreeHelper.EnumerateLeaves(source.RootContent))
        {
            if (ConnectionTypeCatalog.IsToolConnectionType(leaf.ConnectionType)
                && leaf.HostControl is IToolView toolView
                && !toolView.CanClose())
            {
                string? reasonKey = ToolCloseRefusalReport.ReasonKeyFor(
                    toolView.CloseRefusal, "SplitMergeBlockedByTool");
                if (reasonKey is not null)
                {
                    SetStatusText?.Invoke(_localizer.Format(reasonKey, leaf.Title));
                }

                Core.Logging.FileLogger.Info(
                    $"Merge blocked: source tool pane '{leaf.PaneId}' reports CanClose()=false "
                        + $"({toolView.CloseRefusal}).");
                return;
            }
        }

        // Step 1: Save all host control references from the source tree and detach
        // them from the WPF visual tree (UIElement single-parent rule).
        var hostControls = new Dictionary<string, object?>();
        foreach (var pane in SplitTreeHelper.EnumerateLeaves(source.RootContent))
        {
            hostControls[pane.PaneId] = pane.HostControl;
            pane.HostControl = null;
        }

        // Step 2: Detach source from the tab system
        var sourceContent = source.RootContent;
        source.RootContent = new SessionPaneModel();
        activeSessions.Remove(source);
        if (ActiveSessionProvider?.Invoke() == source)
            SetActiveSession?.Invoke(target);
        SetHasActiveSessions?.Invoke(activeSessions.Count > 0);

        // Cancel any in-progress operations for the source session
        CancelSession(source);

        // Step 3: Wrap target pane and source content in a new split container.
        // Restore prior ratio from split layout memory if available.
        // Only this exact pair counts, mirrored when it was recorded the other way round: the
        // most recent partner of the target alone could be another server, and a reversed pair
        // used to come back with the shares swapped.
        var sourceOrigId = SplitTreeHelper.FirstLeaf(sourceContent)?.OriginalServerId ?? "";
        var mergeRatio = RememberedRatio(targetPane.OriginalServerId, sourceOrigId);

        var container = new SplitContainerModel
        {
            First = targetPane,
            Second = sourceContent,
            Orientation = orientation,
            SplitRatio = mergeRatio
        };
        target.SetRootContent(SplitTreeHelper.ReplacePane(
            target.RootContent, targetPane.PaneId, container));

        // Step 4: Restore host controls now that panes are in the new tree
        foreach (var (id, control) in hostControls)
        {
            var pane = SplitTreeHelper.FindPane(target.RootContent, id);
            if (pane is not null)
            {
                pane.HostControl = control;
            }
            else
            {
                Core.Logging.FileLogger.Warn(
                    $"Merge: orphaned host control for pane '{id}' - pane not found after reparent.");
                SafeDispose(control as IDisposable);
            }
        }

        Core.Logging.FileLogger.Info(
            $"Merged session {Core.Logging.LogIdentity.Session(sourceSessionId)} into {Core.Logging.LogIdentity.Session(target.ServerId)} as {orientation} split.");

        var sourceOriginalId = SplitTreeHelper.FirstLeaf(sourceContent)?.OriginalServerId ?? "";
        LayoutMemory.Record(
            targetPane.OriginalServerId, sourceOriginalId,
            orientation, container.SplitRatio);
    }

    /// <summary>
    /// Records the share the user dragged a splitter to, for the pair of servers either side of
    /// it. The ratio used to be recorded only when the split was made, so it was always the
    /// default and a resized layout came back at 50/50.
    /// </summary>
    public void RememberSplitRatio(SplitContainerModel container)
    {
        ArgumentNullException.ThrowIfNull(container);

        string first = SplitTreeHelper.FirstLeaf(container.First)?.OriginalServerId ?? string.Empty;
        string second = SessionTabViewModel.SecondaryPaneOf(container)?.OriginalServerId ?? string.Empty;
        LayoutMemory.Record(first, second, container.Orientation, container.SplitRatio);
    }

    private double RememberedRatio(string firstServerId, string secondServerId)
        => LayoutMemory.FindRatio(firstServerId, secondServerId) ?? SplitContainerModel.DefaultRatio;

    // ── Close pane ───────────────────────────────────────────────────

    /// <summary>
    /// Closes a specific pane in the split tree. Releases tunnel, tears down state tracking,
    /// disconnects/disposes the host, detaches it, and promotes the sibling.
    /// </summary>
    public PaneCloseResult ClosePane(
        SessionTabViewModel session,
        string paneId,
        CloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var pane = SplitTreeHelper.FindPane(session.RootContent, paneId);
        if (pane is null)
        {
            Core.Logging.FileLogger.Info(
                $"ClosePane: pane '{paneId}' not found - already removed or double-close.");
            return PaneCloseResult.Closed;
        }

        // The guard runs before anything is torn down, and before the tool check: a pane may be
        // guarded whether or not it is a tool, and nothing may be dismantled for a close that is
        // about to be withheld.
        CloseDecision decision = _closeArbiter.Poll(request, [pane.HostControl]);
        if (decision.Verdict != CloseVerdict.Allow)
        {
            Core.Logging.FileLogger.Info(
                $"ClosePane withheld: pane '{pane.PaneId}' reports {decision.Verdict}.");
            string reasonKey = decision.ReasonKey ?? CloseGuardLocaleKeys.BlockedGeneric;
            return decision.Verdict == CloseVerdict.Defer
                ? PaneCloseResult.Deferred(reasonKey)
                : PaneCloseResult.Blocked(reasonKey);
        }

        var isToolPane = ConnectionTypeCatalog.IsToolConnectionType(pane.ConnectionType);

        if (isToolPane)
        {
            if (pane.HostControl is IToolView toolView && !toolView.CanClose())
            {
                Core.Logging.FileLogger.Info(
                    $"ClosePane blocked: tool pane '{pane.PaneId}' reports CanClose()=false "
                        + $"({toolView.CloseRefusal}).");
                return ToolCloseRefusalReport.Refused(toolView.CloseRefusal);
            }
        }
        else if (!string.IsNullOrEmpty(pane.ServerId) && !pane.IsPendingCompanion)
        {
            string historyId = pane.ProfileLookupServerId;
            Core.Logging.ConnectionHistory.RecordDisconnect(
                historyId, pane.Title, pane.ConnectionType);

            if (_connectionSm.TryTakeTunnelLocalPort(pane.ServerId, out int localPort, out long leaseId))
                _tunnelManager.ReleaseReference(localPort, leaseId);

            // Guarded for the reason TearDownPaneState gives: a state observer that throws must
            // not skip the disconnect below, nor leave the pane in the tree.
            TearDownPaneState(pane);
        }

        NoteTeardown(pane, request);
        DisconnectPaneHost(pane, request.Reason);
        pane.HostControl = null;

        var newRoot = SplitTreeHelper.RemovePane(session.RootContent, paneId);
        session.SetRootContent(newRoot ?? new SessionPaneModel());
        return PaneCloseResult.Closed;
    }

    // ── Reconnect pane (async) ───────────────────────────────────────

    /// <summary>
    /// Reconnects a pane by closing its old connection and re-establishing it.
    /// Supports cancellation when the session tab is closed during reconnection.
    /// </summary>
    // A pane with no host and no failure reads as still connecting: it showed the loading
    // overlay, which has no Reconnect or Close button, a second reconnect skipped it as already
    // in progress, and a merge refused its tab. These failures left exactly that. The failure is
    // recorded so the pane shows its disconnected overlay and can be tried again.
    private void MarkPaneReconnectFailed(SessionPaneModel pane, string messageKey, string? detail)
    {
        ForgetReconnectSuffix(pane.OriginalServerId);
        pane.Status = SessionStatusTokens.Error;
        pane.FailureDetails = new SessionDiagnostic(
            SessionFailureStage.GenericFailure,
            messageKey,
            Detail: detail);
    }

    // A pane that fails to reconnect never takes its kept-edit notice, so the suffix held for its
    // profile must not wait for the next connected status of that profile.
    private void ForgetReconnectSuffix(string? profileId)
    {
        if (!string.IsNullOrEmpty(profileId))
        {
            (_sessionManager as EmbeddedSessionManager)?.EditRecovery?.ForgetReconnectSuffix(profileId);
        }
    }

    public Task ReconnectPaneAsync(SessionTabViewModel session, string paneId)
        => ReconnectPaneAsync(session, paneId, backgroundPrompts: null);

    /// <param name="backgroundPrompts">
    /// Set when the application reconnects the pane on its own: the connection then asks nothing
    /// (sign-in, agent confirmation, host key), notes the question here and the pane fails with
    /// the reason and its own interactive Reconnect. Null keeps every dialog.
    /// </param>
    internal async Task ReconnectPaneAsync(
        SessionTabViewModel session,
        string paneId,
        BackgroundPromptRecorder? backgroundPrompts,
        int seedAttempt = 0)
    {
        var ct = GetSessionToken(session);
        var pane = SplitTreeHelper.FindPane(session.RootContent, paneId);
        if (pane is null) return;

        // Guard: if HostControl is already null with no failure diagnostic, a
        // reconnect is already in progress. Failed panes created without a
        // host still need to be reconnectable from their generic overlay.
        if (pane.HostControl is null && !pane.HasFailureDetails)
        {
            Core.Logging.FileLogger.Info(
                $"ReconnectPane skipped: pane '{paneId}' already reconnecting (HostControl is null).");
            return;
        }

        var serverId = pane.OriginalServerId;
        if (string.IsNullOrEmpty(serverId))
        {
            SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
            Core.Logging.FileLogger.Warn(
                $"ReconnectPane failed: pane '{paneId}' has no OriginalServerId.");
            return;
        }

        // A reconnect the user asked for passes the gate before the teardown, so a refusal leaves
        // the pane as it was. An automatic one passes it below and fails the pane instead.
        if (backgroundPrompts is null && !await PassesGateBeforeTeardownAsync(session, pane, ct))
        {
            return;
        }

        // The workspace can lock while the question is open: the pane is then left as it is.
        if (backgroundPrompts is null && DeferReconnectWhileLocked?.Invoke(session, pane) == true)
        {
            return;
        }

        // Save old connection state for cleanup before reconnecting. Reconnects
        // target the same server id, so deferring this until after ConnectAsync
        // can reset the freshly established state machine entry.
        var oldServerId = pane.ServerId;
        var oldConnectionStateReleased = false;

        // The state key the new attempt runs under, once dispatched and until it succeeds. A
        // handler that fails has already released its own tunnel reference, but the port it
        // recorded stays under this key; the next reconnect or close would release it again.
        string? pendingDispatchKey = null;

        void ReleaseOldConnectionStateOnce(string context)
        {
            if (oldConnectionStateReleased)
            {
                return;
            }

            TryReleaseOldConnectionState(oldServerId, context);
            oldConnectionStateReleased = true;
        }

        _paneReconnects.GetOrCreateValue(pane).Value++;
        string? vaultFailure = null;

        try
        {
            CaptureSftpReconnectPathHint(pane);
            CaptureTerminalSizeHint(pane, oldServerId);

            // Dispose current host control through the shared teardown order before
            // replacing it with the reconnect placeholder state.
            NoteTeardown(pane, CloseRequest.Silent(DisconnectReason.ReconnectInitiated));
            _sessionManager.DisconnectSession(pane, DisconnectReason.ReconnectInitiated);
            ReleaseOldConnectionStateOnce("ReconnectPane pre-connect");
            pane.FailureDetails = null;
            pane.HostControl = null;
            pane.Status = SessionStatusTokens.Connecting;

            var serverDto = await _profileLookup.FindAsync(serverId);
            var settings = await _configManager.LoadSettingsAsync();
            ct.ThrowIfCancellationRequested();

            if (serverDto is null)
            {
                MarkPaneReconnectFailed(pane, "ErrorServerNotFound", detail: null);
                Core.Logging.FileLogger.Warn(
                    $"ReconnectPane failed: server {Core.Logging.LogIdentity.Profile(serverId)} no longer in inventory.");
                return;
            }

            settings = _profileLookup.EffectiveSettingsFor(serverDto, settings);

            if (backgroundPrompts is not null && !await PassesWindowsHelloAsync(settings, ct))
            {
                ct.ThrowIfCancellationRequested();
                MarkPaneReconnectFailed(pane, WindowsHelloRefusedKey, detail: null);
                return;
            }

            var effectiveConnectionType = ResolvePaneConnectionType(
                pane.ConnectionType,
                serverDto.ConnectionType);
            var paneScopedServerDto = CreatePaneScopedServerProfile(
                serverDto,
                oldServerId,
                effectiveConnectionType);
            if (backgroundPrompts is not null)
            {
                BackgroundConnectGate.Set(paneScopedServerDto, backgroundPrompts);
            }

            if (ForceEmbeddedMode(paneScopedServerDto))
            {
                NotifyForcedEmbeddedMode(paneScopedServerDto);
            }

            PaneCredentials? credentials = await PreparePaneCredentialsIfWiredAsync(
                paneScopedServerDto, settings, ct);
            vaultFailure = credentials?.VaultFailure;

            pendingDispatchKey = paneScopedServerDto.Id;
            var result = await ConnectByProtocolAsync(
                paneScopedServerDto,
                settings,
                ct,
                effectiveConnectionType);
            if (credentials is not null)
            {
                await credentials.SettleAsync(result);
            }

            if (!result.Success || result.Session is null)
            {
                // The pane never takes its kept-edit notice on any failure below.
                ForgetReconnectSuffix(serverId);

                // Protocol handlers own transport rollback before returning failure.
                // Remove only the pane state key to avoid releasing a shared tunnel twice.
                TryTeardownFailedDispatchState(ref pendingDispatchKey, "ReconnectPane failure");
                if (backgroundPrompts is not null
                    && BackgroundPrompts.DescribeNeed(
                        backgroundPrompts,
                        _localizer,
                        BackgroundPrompts.NameFor(paneScopedServerDto)) is { } needMessage)
                {
                    pane.Status = needMessage;
                    pane.FailureDetails = BackgroundPrompts.Diagnose(backgroundPrompts, needMessage);
                    SetStatusText?.Invoke(needMessage);
                    RepeatVaultFailure(vaultFailure);
                    Core.Logging.FileLogger.Info(
                        $"ReconnectPane stopped on a question for server {Core.Logging.LogIdentity.Profile(paneScopedServerDto.InventoryProfileId)}.");
                    return;
                }

                if (result.Failure is not null)
                {
                    pane.Status = SessionStatusTokens.Error;
                    pane.FailureDetails = result.Failure;
                }
                else
                {
                    MarkPaneReconnectFailed(pane, "ErrorSplitSessionFailed", result.ErrorMessage);
                }

                SetStatusText?.Invoke(result.ErrorMessage ?? _localizer["ErrorSplitSessionFailed"]);
                RepeatVaultFailure(result.Declined ? null : vaultFailure);
                Core.Logging.FileLogger.Warn(
                    $"ReconnectPane failed for server {Core.Logging.LogIdentity.Profile(paneScopedServerDto.InventoryProfileId)}.");
                return;
            }

            // The attempt succeeded: its tunnel reference is live and owned by the new session.
            pendingDispatchKey = null;

            // Post-await guard
            var activeSessions = ActiveSessionsProvider?.Invoke();
            if (activeSessions is null
                || !activeSessions.Contains(session)
                || SplitTreeHelper.FindPane(session.RootContent, paneId) is null)
            {
                ForgetReconnectSuffix(serverId);
                SafeDisposeSessionResult(result.Session);
                CleanupOrphanedPane(paneScopedServerDto.Id);
                Core.Logging.FileLogger.Info(
                    $"ReconnectPane cancelled for server {Core.Logging.LogIdentity.Profile(paneScopedServerDto.InventoryProfileId)} - session or pane removed.");
                return;
            }

            object hostControl;
            try
            {
                try
                {
                    // An automatic reconnect of a pane carries its attempt to the new view. Nothing
                    // is awaited between this and the creation, so no other host takes it.
                    EmbeddedSessionManager.TryQueueReconnectSeed(session, seedAttempt, result.Session);

                    hostControl = _sessionManager.CreateHostControl(
                        session, paneScopedServerDto.DisplayName, effectiveConnectionType,
                        result.Session, settings, pane.SftpReconnectPathHint);
                }
                finally
                {
                    pane.SftpReconnectPathHint = null;

                    // The tab outlives a failed host: a count left queued would seed the next pane.
                    EmbeddedSessionManager.ClearQueuedReconnectAttempt(session);
                }
            }
            catch (Exception ex)
            {
                SafeDisposeSessionResult(result.Session);
                CleanupOrphanedPane(paneScopedServerDto.Id);
                MarkPaneReconnectFailed(
                    pane, "ErrorSplitSessionFailed", SshDialogFailureText.Fixed(_localizer, connectionFailed: false));
                SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
                Core.Logging.FileLogger.Error(
                    $"ReconnectPane host creation failed: {SshDialogFailureText.LogDetail(ex)}");
                return;
            }

            pane.HostControl = hostControl;
            pane.ServerId = paneScopedServerDto.Id;
            pane.ConnectionType = effectiveConnectionType;
            pane.Status = SessionStatusTokens.Connected;

            if (result.Session is SshSessionResult sshSession)
            {
                SshPaneConnected?.Invoke(
                    session,
                    serverId,
                    paneScopedServerDto.DisplayName,
                    sshSession,
                    backgroundPrompts is not null);
            }

            // No LayoutMemory.Record here - reconnect targets the same server,
            // and the pair was already recorded when the split was first created.
        }
        catch (OperationCanceledException)
        {
            ForgetReconnectSuffix(serverId);
            TryTeardownFailedDispatchState(ref pendingDispatchKey, "ReconnectPane cancellation");
            ReleaseOldConnectionStateOnce("ReconnectPane cancellation");
            Core.Logging.FileLogger.Info(
                $"ReconnectPane cancelled for session {Core.Logging.LogIdentity.Session(session.ServerId)} - tab closed during reconnection.");
        }
        catch (Exception ex)
        {
            MarkPaneReconnectFailed(
                pane, "ErrorSplitSessionFailed", SshDialogFailureText.Fixed(_localizer, connectionFailed: false));
            TryTeardownFailedDispatchState(ref pendingDispatchKey, "ReconnectPane exception");
            ReleaseOldConnectionStateOnce("ReconnectPane exception");
            Core.Logging.FileLogger.Error($"ReconnectPane error: {SshDialogFailureText.LogDetail(ex)}");
            SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
            RepeatVaultFailure(vaultFailure);
        }
        finally
        {
            // The connect has resolved its size by now, or never will: a hint left behind would be
            // picked up by an unrelated later connect of this pane.
            SizeHints?.Forget(oldServerId);
        }
    }

    /// <summary>
    /// Runs the Windows Hello gate for a user-requested pane reconnect. False when it is refused,
    /// already being asked, or the pane changed while it was.
    /// </summary>
    private async Task<bool> PassesGateBeforeTeardownAsync(
        SessionTabViewModel session,
        SessionPaneModel pane,
        CancellationToken ct)
    {
        if (!_panesAwaitingGate.Add(pane))
        {
            return false;
        }

        try
        {
            object? hostBefore = pane.HostControl;
            int reconnectsBefore = PaneReconnectCount(pane);
            AppSettings settings = await _configManager.LoadSettingsAsync();

            // A failed pane has no host before and after another attempt starts: the count, and
            // a host that is gone without a failure to show, tell that one did.
            return await PassesWindowsHelloAsync(settings, ct)
                && !ct.IsCancellationRequested
                && PaneReconnectCount(pane) == reconnectsBefore
                && ReferenceEquals(pane.HostControl, hostBefore)
                && (pane.HostControl is not null || pane.HasFailureDetails)
                && SplitTreeHelper.FindPane(session.RootContent, pane.PaneId) is not null;
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error($"ReconnectPane gate failed: {SshDialogFailureText.LogDetail(ex)}");
            SetStatusText?.Invoke(_localizer["ErrorSplitSessionFailed"]);
            return false;
        }
        finally
        {
            _panesAwaitingGate.Remove(pane);
        }
    }

    /// <summary>
    /// Refuses a layout command while the tab still waits for its SFTP companion: the SSH session
    /// is looked up by the tab's first pane, so a swap would lose it, and a split, merge or detach
    /// would move a pane the companion is about to fill.
    /// </summary>
    private bool RefuseWhilePendingCompanion(SessionTabViewModel session)
    {
        if (!session.HasPendingCompanion)
        {
            return false;
        }

        SetStatusText?.Invoke(_localizer["SplitBlockedByPendingCompanion"]);
        return true;
    }

    /// <summary>
    /// Remembers the size the pane's terminal last showed under the key the reconnect will connect
    /// with, before the teardown disposes the view. A pane that never reported leaves nothing.
    /// </summary>
    private void CaptureTerminalSizeHint(SessionPaneModel pane, string paneSessionKey)
    {
        if (SizeHints is not null
            && !string.IsNullOrEmpty(paneSessionKey)
            && pane.HostControl is ITerminalSizeSource sizeSource
            && sizeSource.LastKnownTerminalSize is { } size)
        {
            SizeHints.RememberPrevious(paneSessionKey, size);
        }
    }

    private static void CaptureSftpReconnectPathHint(SessionPaneModel pane)
    {
        if (pane.HostControl is not EmbeddedSftpView sftpView)
        {
            return;
        }

        string currentPath = sftpView.CurrentPath;
        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            pane.SftpReconnectPathHint = currentPath;
        }
    }

    // ── Swap panes ───────────────────────────────────────────────────

    /// <summary>
    /// Swaps the First and Second children of a pane's parent container. Each pane keeps its
    /// size and only changes side (see <see cref="SplitContainerModel.SwapChildren"/>).
    /// </summary>
    public async Task SwapSplitPanesAsync(SessionTabViewModel session, string? paneId = null)
    {
        Dictionary<string, object?>? detachedHostControls = null;

        try
        {
            if (!session.IsSplit) return;
            if (RefuseWhilePendingCompanion(session)) return;

            var container = !string.IsNullOrEmpty(paneId)
                ? SplitTreeHelper.FindParent(session.RootContent, paneId)
                : session.RootContent as SplitContainerModel;

            if (container is null) return;

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;

            // Detach all host controls (UIElement single-parent rule)
            detachedHostControls = new Dictionary<string, object?>();
            foreach (var pane in SplitTreeHelper.EnumerateLeaves(container))
            {
                detachedHostControls[pane.PaneId] = pane.HostControl;
                pane.HostControl = null;
            }

            // Let the current SessionPaneControls process HostControl=null and
            // release their visual children before the subtree swap. Doing the
            // detach and swap in one dispatcher turn still races WebView2/ActiveX
            // reparenting because WPF has not stabilized the intermediate state yet.
            await AwaitVisualTreeAsync(dispatcher);

            container.SwapChildren();
            session.NotifyShimPropertiesChanged();

            // Let ContentPresenters finish rebinding / recreating their template
            // children against the swapped tree before reattaching the live hosts.
            await AwaitVisualTreeAsync(dispatcher);

            ObservableCollection<SessionTabViewModel>? activeSessions =
                ActiveSessionsProvider?.Invoke();
            if (activeSessions is null || !activeSessions.Contains(session))
            {
                DisconnectDetachedHosts(session, detachedHostControls);
                detachedHostControls = null;
                Core.Logging.FileLogger.Info(
                    $"Swap split panes aborted for {Core.Logging.LogIdentity.Session(session.ServerId)} - tab closed during the swap.");
                return;
            }

            RestoreHostControls(session, detachedHostControls);
            detachedHostControls = null;

            // The primary/secondary shim properties are computed from the tree and
            // do not forward leaf PropertyChanged automatically. Nudge them again
            // after restore so tab overlays / headers observe the new host owner.
            session.NotifyShimPropertiesChanged();

            Core.Logging.FileLogger.Info(
                string.Format(_localizer["LogSplitSwapped"], Core.Logging.LogIdentity.Session(session.ServerId)));
        }
        catch (OperationCanceledException)
        {
            TryRestoreDetachedHostControls(session, detachedHostControls);
            Core.Logging.FileLogger.Info(
                $"Swap split panes cancelled for session {Core.Logging.LogIdentity.Session(session.ServerId)}.");
        }
        catch (Exception ex)
        {
            TryRestoreDetachedHostControls(session, detachedHostControls);
            Core.Logging.FileLogger.Error($"Swap split panes error: {SshDialogFailureText.LogDetail(ex)}");
            SetStatusText?.Invoke(_localizer["ErrorSplitSwapFailed"]);
        }
    }

    // ── Toggle orientation ───────────────────────────────────────────

    /// <summary>
    /// Toggles the orientation of a pane's parent container (Horizontal ↔ Vertical).
    /// </summary>
    public void ToggleSplitOrientation(SessionTabViewModel session, string? paneId = null)
    {
        if (!session.IsSplit) return;
        if (RefuseWhilePendingCompanion(session)) return;

        var container = !string.IsNullOrEmpty(paneId)
            ? SplitTreeHelper.FindParent(session.RootContent, paneId)
            : session.RootContent as SplitContainerModel;

        if (container is null) return;

        container.Orientation = container.Orientation == SplitOrientation.Horizontal
            ? SplitOrientation.Vertical
            : SplitOrientation.Horizontal;

        Core.Logging.FileLogger.Info(
            string.Format(_localizer["LogSplitOrientationToggled"],
                Core.Logging.LogIdentity.Session(session.ServerId), container.Orientation));
    }

    // ── Cleanup ──────────────────────────────────────────────────────

    /// <summary>
    /// Releases tunnel reference and tears down state tracking for a pane that was
    /// orphaned by tab close or detach while still connecting.
    /// </summary>
    public void CleanupOrphanedPane(string serverId)
    {
        if (string.IsNullOrEmpty(serverId)) return;

        if (_connectionSm.TryTakeTunnelLocalPort(serverId, out int port, out long leaseId))
            _tunnelManager.ReleaseReference(port, leaseId);

        // Same guard, same reason. This one runs while tidying up after a pane that is already
        // gone, so a throw here would abandon the tidy-up and log nothing about why.
        try
        {
            _connectionSm.Teardown(serverId);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"Connection state teardown failed for orphaned server {Core.Logging.LogIdentity.Session(serverId)}: "
                + $"{SshDialogFailureText.LogDetail(ex)}. Continuing the cleanup.");
        }

        Core.Logging.FileLogger.Info(
            $"Cleaned up orphaned pane resources for server {Core.Logging.LogIdentity.Session(serverId)}.");
    }

    private void TeardownFailedConnectionState(string? serverId)
    {
        if (!string.IsNullOrWhiteSpace(serverId))
        {
            _connectionSm.Teardown(serverId);
        }
    }

    /// <summary>
    /// Forgets the state a failed reconnect attempt left under its key, without releasing the
    /// tunnel port recorded there: the handler already released that reference itself.
    /// </summary>
    private void TryTeardownFailedDispatchState(ref string? pendingDispatchKey, string context)
    {
        string? key = pendingDispatchKey;
        pendingDispatchKey = null;
        try
        {
            TeardownFailedConnectionState(key);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"{context}: failed to tear down the failed attempt state for {Core.Logging.LogIdentity.Session(key)}: {SshDialogFailureText.LogDetail(ex)}");
        }
    }

    // ── Close all panes (tab teardown) ─────────────────────────────

    /// <summary>
    /// Tears down all panes in the session tree: releases tunnels, removes state tracking,
    /// records disconnect history, and disposes host controls. Returns false if a busy
    /// tool pane blocked the close.
    /// </summary>
    public PaneCloseResult CloseAllPanes(
        SessionTabViewModel session,
        CloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var leaves = SplitTreeHelper.EnumerateLeaves(session.RootContent).ToList();

        // Every pane is asked before anything is torn down, and both checks sit ahead of
        // CancelSession: a session must never be left half dismantled by a refusal that arrived
        // after the first pane was already gone.
        CloseDecision decision = _closeArbiter.Poll(request, [.. leaves.Select(pane => pane.HostControl)]);
        if (decision.Verdict != CloseVerdict.Allow)
        {
            Core.Logging.FileLogger.Info(
                $"CloseAllPanes withheld for {Core.Logging.LogIdentity.Session(session.ServerId)}: {decision.Verdict}.");
            string reasonKey = decision.ReasonKey ?? CloseGuardLocaleKeys.BlockedGeneric;
            return decision.Verdict == CloseVerdict.Defer
                ? PaneCloseResult.Deferred(reasonKey)
                : PaneCloseResult.Blocked(reasonKey);
        }

        // Check CanClose for all tool panes before proceeding (any busy tool blocks the close).
        //
        // Interactive requests only, which the arbiter above has done all along and this check
        // never did. A busy tool refusing a SILENT close is refusing the one close that cannot be
        // deferred to: at application exit it blocked its own teardown, so the Dispose that
        // cancels the tool and kills its child process never ran - and Windows does not end a
        // child with its parent, so a long-running ping outlived the application that started it.
        // There is nowhere later for the refusal to be honoured, and nothing else cleans up
        // behind it.
        if (request.IsInteractive)
        {
            foreach (var pane in leaves)
            {
                if (ConnectionTypeCatalog.IsToolConnectionType(pane.ConnectionType)
                    && pane.HostControl is IToolView toolView
                    && !toolView.CanClose())
                {
                    return ToolCloseRefusalReport.Refused(toolView.CloseRefusal);
                }
            }
        }

        CancelSession(session);

        foreach (var pane in leaves)
        {
            // A companion that never connected has no session to record or tear down.
            if (!ConnectionTypeCatalog.IsToolConnectionType(pane.ConnectionType)
                && !string.IsNullOrEmpty(pane.ServerId)
                && !pane.IsPendingCompanion)
            {
                string historyId = pane.ProfileLookupServerId;
                Core.Logging.ConnectionHistory.RecordDisconnect(
                    historyId, pane.Title, pane.ConnectionType);

                if (_connectionSm.TryTakeTunnelLocalPort(pane.ServerId, out int localPort, out long leaseId))
                    _tunnelManager.ReleaseReference(localPort, leaseId);

                TearDownPaneState(pane);
            }

            NoteTeardown(pane, request);
            DisconnectPaneHost(pane, request.Reason);
            pane.HostControl = null;
        }

        return PaneCloseResult.Closed;
    }

    /// <summary>Drops the connection state a closing pane owns.</summary>
    /// <remarks>
    /// <para><b>Guarded, for the same reason <see cref="DisconnectPaneHost"/> is, and it was the
    /// asymmetry between the two that mattered.</b> The cheap call was protected and the throwing
    /// one was not, so a fault here skipped the disconnect below it and every pane after it.</para>
    /// <para><b>It throws in the one situation where this loop matters most: application
    /// exit.</b> <c>Teardown</c> publishes the state change and deliberately rethrows an
    /// observer's exception. <c>ServerListViewModel</c> is such an observer, and its handler's
    /// first act is to reach the UI dispatcher through <c>Application.Current.Dispatcher</c> -
    /// which is null once WPF has begun shutting down, and throws synchronously rather than
    /// returning a faulted task. The shipped logs show it: every exit that saved a session
    /// snapshot is followed by "session cleanup: UI dispatcher is not available." and by no
    /// disconnect at all, so no host was closed and no view was disposed. Anything a view settles
    /// on its way out - a certificate question a connection is still waiting on, among others -
    /// was simply never settled.</para>
    /// </remarks>
    private void TearDownPaneState(SessionPaneModel pane)
    {
        SizeHints?.Forget(pane.ServerId);

        try
        {
            _connectionSm.Teardown(pane.ServerId);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"Connection state teardown failed for pane '{pane.PaneId}': {SshDialogFailureText.LogDetail(ex)}. "
                + "Closing the pane's host anyway, so the session is not left open.");
        }
    }

    // ── Private helpers ──────────────────────────────────────────────

    private SessionPaneModel? ResolvePaneOrPrimary(SessionTabViewModel session, string? paneId)
    {
        return !string.IsNullOrEmpty(paneId)
            ? SplitTreeHelper.FindPane(session.RootContent, paneId)
            : session.PrimaryPane;
    }

    /// <summary>
    /// Routes a connection attempt to the correct protocol handler.
    /// Deduplicates the switch statement used by split and reconnect flows.
    /// </summary>
    private async Task<ConnectionResult> ConnectByProtocolAsync(
        ServerProfileDto serverDto,
        AppSettings settings,
        CancellationToken ct,
        string? paneConnectionType = null)
    {
        ct.ThrowIfCancellationRequested();

        string connectionType = ResolvePaneConnectionType(
            paneConnectionType,
            serverDto.ConnectionType);

        // Every handler starts at ValidatingConfig, which the state machine only accepts from
        // Initializing. Only WinRM used to be given that first step here, so a split pane of any
        // other protocol had every later transition refused, without a word, and never showed as
        // connected. The main connection pipeline takes the same step for every protocol.
        _connectionSm.TryTransition(serverDto.Id, ConnectionState.Initializing);

        ConnectionResult paneResult = connectionType.ToUpperInvariant() switch
        {
            "SSH" => await _connectionService.ConnectSshAsync(serverDto, settings, ct),
            "SFTP" => await _connectionService.ConnectSftpAsync(serverDto, settings, ct),
            "LOCAL" => await _connectionService.ConnectLocalShellAsync(serverDto, settings, ct),
            "TELNET" => await _connectionService.ConnectTelnetAsync(serverDto, settings, ct),
            "VNC" => await _connectionService.ConnectVncAsync(serverDto, settings, ct),
            "WEB" => await _connectionService.ConnectWebAsync(serverDto, settings, ct),
            "FTP" => await _connectionService.ConnectFtpAsync(serverDto, settings, ct),
            "CITRIX" => await _connectionService.ConnectCitrixAsync(serverDto, settings, ct),
            "WINRM" => await _connectionService.ConnectWinRmAsync(serverDto, settings, ct),
            _ => await _connectionService.ConnectRdpAsync(serverDto, settings, ct),
        };

        // A pane shows no connected status of its own, so the stored warning has no reader.
        (_connectionService as ConnectionService)?.TakeConnectWarning(serverDto.Id);
        return paneResult;
    }

    private static string ResolvePaneConnectionType(
        string? paneConnectionType,
        string? inventoryConnectionType)
    {
        return !string.IsNullOrWhiteSpace(paneConnectionType)
            ? paneConnectionType
            : inventoryConnectionType ?? "RDP";
    }

    /// <summary>
    /// The profile a pane runs with: the configured one when nothing needs re-scoping, otherwise an
    /// independent copy carrying the pane's own state key and connection type.
    /// </summary>
    /// <remarks>Internal so the copy's fidelity can be exercised without driving a whole split.</remarks>
    internal static ServerProfileDto CreatePaneScopedServerProfile(
        ServerProfileDto serverDto,
        string paneServerId,
        string connectionType)
    {
        string stateKey = string.IsNullOrWhiteSpace(paneServerId)
            ? serverDto.Id
            : paneServerId;

        if (string.Equals(stateKey, serverDto.Id, StringComparison.Ordinal)
            && string.Equals(connectionType, serverDto.ConnectionType, StringComparison.OrdinalIgnoreCase))
        {
            return serverDto;
        }

        var clone = CloneServerProfile(serverDto);

        // Through AdoptSessionIdentity, so the pane records which inventory profile it is a pane
        // OF. A bare assignment leaves that recoverable only from the key's text, and the key's
        // text cannot be told apart from an imported profile's own identifier.
        clone.AdoptSessionIdentity(stateKey);
        clone.ConnectionType = connectionType;
        return clone;
    }

    /// <summary>
    /// Independent copy of the profile for a pane-scoped session, through the single fidelity
    /// primitive rather than a hand-written assignment list.
    /// </summary>
    /// <remarks>
    /// The list this replaced omitted the JSON extension data. Its guarded copy of the key
    /// passphrase, which existed precisely so the presence flag was not fabricated, is subsumed by
    /// the primitive: a memberwise copy carries the flag itself rather than re-deriving it.
    /// </remarks>
    private static ServerProfileDto CloneServerProfile(ServerProfileDto server)
        => server.CloneFaithfully();

    /// <summary>
    /// Forces embedded mode for split panes (external processes cannot be docked).
    /// </summary>
    internal static bool ForceEmbeddedMode(ServerProfileDto serverDto)
    {
        var convertedExternalRdp = false;
        if (string.Equals(serverDto.ConnectionType, "RDP", StringComparison.OrdinalIgnoreCase))
        {
            convertedExternalRdp = string.Equals(
                serverDto.RdpMode,
                "External",
                StringComparison.OrdinalIgnoreCase);
            serverDto.RdpMode = "Embedded";
        }

        if (string.Equals(serverDto.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase))
        {
            serverDto.SshMode = "Embedded";
        }

        return convertedExternalRdp;
    }

    private void NotifyForcedEmbeddedMode(ServerProfileDto serverDto)
    {
        Core.Logging.FileLogger.Info(
            $"SplitService converted server {Core.Logging.LogIdentity.Profile(serverDto.InventoryProfileId)} from External to Embedded for split-pane hosting");
        _dialogService.ShowInfo(
            _localizer["SplitForcedEmbeddedTitle"],
            _localizer.Format("SplitForcedEmbeddedMessage", serverDto.DisplayName));
    }

    /// <summary>
    /// Releases tunnel reference and tears down state tracking for a previous connection.
    /// <see cref="ReconnectPaneAsync"/> calls it before the new connection starts: both use
    /// the same server id, so a later release would reset the new state entry.
    /// </summary>
    private void ReleaseOldConnectionState(string oldServerId)
    {
        if (string.IsNullOrEmpty(oldServerId)) return;

        if (_connectionSm.TryTakeTunnelLocalPort(oldServerId, out int port, out long leaseId))
            _tunnelManager.ReleaseReference(port, leaseId);
        _connectionSm.Teardown(oldServerId);
    }

    private void TryReleaseOldConnectionState(string oldServerId, string context)
    {
        try
        {
            ReleaseOldConnectionState(oldServerId);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"{context}: failed to release old connection state for {Core.Logging.LogIdentity.Session(oldServerId)}: {SshDialogFailureText.LogDetail(ex)}");
        }
    }

    internal static void RestoreHostControls(
        SessionTabViewModel session,
        IReadOnlyDictionary<string, object?> hostControls)
    {
        foreach (var (id, control) in hostControls)
        {
            var pane = SplitTreeHelper.FindPane(session.RootContent, id);
            if (pane is not null)
            {
                pane.HostControl = control;
            }
            else
            {
                SafeDispose(control as IDisposable);
            }
        }
    }

    private static void TryRestoreDetachedHostControls(
        SessionTabViewModel session,
        IReadOnlyDictionary<string, object?>? hostControls)
    {
        if (hostControls is null) return;

        try
        {
            RestoreHostControls(session, hostControls);
            session.NotifyShimPropertiesChanged();
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"Failed to restore detached split pane hosts after swap error: {SshDialogFailureText.LogDetail(ex)}");
        }
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        if (disposable is null) return;
        try { disposable.Dispose(); }
        catch (ObjectDisposedException) { /* Expected when disposing already-closed host controls */ }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Unexpected exception during host control disposal: {SshDialogFailureText.LogDetail(ex)}");
        }
    }

    private static void SafeDisposeSessionResult(ISessionResult? session)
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
                SafeDispose(sftp.Browser as IDisposable);
                return;
            case FtpSessionBundle ftp:
                SafeDispose(ftp.Browser as IDisposable);
                return;
            case CitrixSessionResult citrix:
                SafeDispose(citrix.Process);
                return;
        }
    }

    /// <summary>
    /// Tears down host controls detached for a swap that can no longer be
    /// completed (the session tab was closed mid-swap). Without this the
    /// controls leak: they were detached to HostControl = null, so
    /// CloseAllPanes skipped disposing them.
    /// </summary>
    private void DisconnectDetachedHosts(
        SessionTabViewModel session,
        IReadOnlyDictionary<string, object?> hostControls)
    {
        foreach (KeyValuePair<string, object?> entry in hostControls)
        {
            string id = entry.Key;
            object? control = entry.Value;
            SessionPaneModel? pane = SplitTreeHelper.FindPane(session.RootContent, id);
            if (pane is not null)
            {
                // Re-attach so the teardown sequence (RDP COM teardown
                // included) can see the host, then detach again.
                pane.HostControl = control;
                DisconnectPaneHost(pane, DisconnectReason.UserAction);
                pane.HostControl = null;
            }
            else
            {
                SafeDispose(control as IDisposable);
            }
        }
    }

    /// <summary>
    /// Tells a pane host which request is about to dispose it, so the host can tell a close the
    /// user was asked about from a teardown nobody asked them about. A host that does not care
    /// is not asked, and a host that fails is logged without stopping the teardown.
    /// </summary>
    private static void NoteTeardown(SessionPaneModel pane, CloseRequest request)
    {
        if (pane.HostControl is not IInlineEditTeardownTarget target)
        {
            return;
        }

        try
        {
            target.NoteTeardown(request);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.Logging.FileLogger.Warn(
                $"NoteTeardown failed for pane '{pane.PaneId}': {ex.GetType().Name}");
        }
    }

    private void DisconnectPaneHost(SessionPaneModel pane, DisconnectReason reason)
    {
        try
        {
            _sessionManager.DisconnectSession(pane, reason);
        }
        catch (Exception ex)
        {
            // Type, HResult and stack, not the message: the message can carry the profile name or host;
            // the stack is kept because this catch is the only record of an RDP teardown fault (f83249fa).
            Core.Logging.FileLogger.Warn(
                $"DisconnectSession failed for pane '{pane.PaneId}' reason={reason}: {Heimdall.Core.Logging.ExceptionLogText.DescribeWithStack(ex)}");
        }
    }

    private static async Task AwaitVisualTreeAsync(System.Windows.Threading.Dispatcher dispatcher)
    {
        await dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        await dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }
}
