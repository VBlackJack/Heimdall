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
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.ViewModels.Shell;
using Heimdall.Core.Codecs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Network;
using Heimdall.Core.Security;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.SessionHealth;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Core.Utilities;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Microsoft.Win32;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel for the server list with filtering, sorting, and connection actions.
/// </summary>
public partial class ServerListViewModel : ObservableObject, IDisposable, ISessionRestoreHost, ISessionRestoreServerResolver
{
    internal static readonly TimeSpan SearchFilterDebounceDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>Default SSH port; omitted from a generated <c>ssh</c> command line.</summary>
    private const int DefaultSshPort = 22;

    private readonly IConfigManager _configManager;
    private readonly IProfileLookup _profileLookup;

    /// <summary>Remembered and asked passwords of shared sessions; null keeps none.</summary>
    private readonly SharedCredentialApplier? _sharedCredentials;

    /// <summary>
    /// The one way to find a profile by identifier, local inventory first, then the shared
    /// sources. Shared with the session coordinator and the scheduler, which reach it through here.
    /// </summary>
    internal IProfileLookup ProfileLookup => _profileLookup;
    private const string DefaultLocalShellExecutable = "powershell.exe";
    private const string ConfirmExecutionDetailSeparator = "; ";

    private readonly LocalizationManager _localizer;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly ConnectionService _connectionService;
    private readonly IProfileImportService _profileImportService;
    private readonly PuttySessionImporter _puttySessionImporter;
    private readonly KnownHostsImporter _knownHostsImporter;

    internal ConnectionService ConnectionService => _connectionService;
    private readonly IDialogService _dialogService;

    /// <summary>
    /// Shared with the settings panel: both create a gateway from outside that panel, and
    /// one owner for that sequence is the point.
    /// </summary>
    private IGatewayCreationService? _gatewayCreation;
    private bool _disposed;

    private List<ServerItemViewModel> _allServers = [];

    /// <summary>
    /// Every saved profile, whatever the sidebar is currently showing.
    /// </summary>
    /// <remarks>
    /// <para><c>Servers</c> is the FILTERED view: applying a filter replaces its contents with the
    /// visible results. Anything that answers a question about the inventory rather than about the
    /// list on screen must read this instead, or the answer changes when the user types in the
    /// search box.</para>
    /// <para>That is not hypothetical. The scheduler resolved a task's profile from the filtered
    /// view, so with a filter active it could not see the profile the task names - and then found
    /// a DIFFERENT profile of the same display name among the visible ones, and connected to it.
    /// No deletion and no stale reference required; a filter was enough.</para>
    /// </remarks>
    internal IReadOnlyList<ServerItemViewModel> AllServers => _allServers;

    /// <summary>
    /// Every saved profile in the order the tree lists them (folders in tree order, sub-folders
    /// before a folder's own sessions, each folder's sessions by sort order then name), whatever
    /// the tree is filtered to. For lists outside the tree that want the tree's order without its filter.
    /// </summary>
    internal IReadOnlyList<ServerItemViewModel> InventoryInTreeOrder => _treeOrderServers;
    private readonly Dictionary<string, ServerItemViewModel> _healthServerById =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastHealthGenerationByServerId =
        new(StringComparer.Ordinal);

    /// <summary>Guards the two fields below; never held while a change is applied or posted.</summary>
    private readonly object _pendingHealthGate = new();
    private readonly Dictionary<string, HealthStateChange> _pendingHealthChanges =
        new(StringComparer.Ordinal);
    private bool _healthBatchQueued;
    private List<ProjectTarget> _projectTargets = [];
    private readonly Dictionary<string, Dictionary<string, SessionStateRevision>> _sessionStatesByInventoryId =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, TerminalSessionRevision> _lastTerminalSessionRevisionByInventoryId =
        new(StringComparer.Ordinal);

    // Written by the connecting thread before the session's first transition, read on the UI
    // thread when its changes arrive. Kept after the session ends: a pane reconnect connects again
    // under the same key. One entry per companion pane opened, each key minted once.
    private readonly ConcurrentDictionary<string, string> _inventoryIdBySessionId =
        new(StringComparer.Ordinal);
    private AppSettings? _currentSettings;
    private readonly HashSet<string> _expandedNodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _expandSaveSync = new();
    private ITimer? _searchFilterTimer;
    private ITimer? _expandSaveTimer;
    private Task _expandSaveTask = Task.CompletedTask;
    private long _expandSaveVersion;
    private bool _expandStateSavePending;
    private bool _expandStateFlushInProgress;

    /// <summary>
    /// The selection the settings file holds, so the close flush writes only when the user has
    /// moved on from it.
    /// </summary>
    private string? _persistedSelectionId;
    private int _searchFilterVersion;
    internal static readonly TimeSpan ExpandStateSaveDelay = TimeSpan.FromMilliseconds(500);

    [ObservableProperty]
    private ObservableCollection<ServerItemViewModel> _servers = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int _filteredCount;

    [ObservableProperty]
    private ObservableCollection<FolderViewModel> _groupedServers = [];

    [ObservableProperty]
    private ObservableCollection<string> _projects = [];

    [ObservableProperty]
    private ObservableCollection<string> _groups = [];

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private string _selectedProject = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ServerItemViewModel? _selectedServer;

    [ObservableProperty]
    private bool _isSidebarVisible = true;

    /// <summary>
    /// True when the server list contains no entries, used to show the empty state overlay.
    /// </summary>
    public bool IsEmpty => FilteredCount == 0;

    /// <summary>
    /// True when a server is selected in the TreeView, used to toggle the detail panel.
    /// </summary>
    public bool HasSelection => SelectionCount > 0;

    /// <summary>
    /// Raised BEFORE the protocol-specific connect call, so subscribers can
    /// mount a placeholder tab in a "Connecting" state. Today only the SSH
    /// path fires this; other protocols still rely solely on
    /// <see cref="SessionReady"/>. The event payload intentionally omits
    /// <c>ISessionResult</c> because no session exists yet, but includes the
    /// linked cancellation source that can abort the in-flight SSH connect.
    /// </summary>
    public event Action<string, string, string, string, ServerProfileDto, AppSettings, CancellationTokenSource>? SessionStarting;

    /// <summary>
    /// Raised when a connection result is ready and a session tab should be created.
    /// Parameters: sessionId, originalServerId, displayName, connectionType, session result,
    /// RDP mode override, and the task that completes when the external client process Heimdall
    /// launched has exited (null when none was launched or its end cannot be observed).
    /// </summary>
    public event Action<string, string, string, string, Core.Models.ISessionResult?, RdpModeOverride, Task?>? SessionReady;

    /// <summary>
    /// Raised when a connect that previously fired
    /// <see cref="SessionStarting"/> fails (any reason: result.Success false,
    /// exception, cancellation). Subscribers should remove the placeholder tab.
    /// </summary>
    public event Action<string>? SessionStartFailed;

    /// <summary>
    /// Raised when a connection fails with structured diagnostics and should surface a failed tab.
    /// Parameters: sessionId, originalServerId, displayName, connectionType, user-facing status text, diagnostic payload.
    /// </summary>
    public event Action<string, string, string, string, string, SessionDiagnostic>? SessionFailed;

    /// <summary>
    /// Raised when a TOOL:* entry is double-clicked. MainViewModel handles opening the tool tab.
    /// Parameters: (toolId, displayName, context).
    /// </summary>
    public event Action<string, string, Core.Models.ToolContext>? ToolSessionRequested;

    /// <summary>
    /// Raised when a non-modal status message should be surfaced in the shell.
    /// </summary>
    public event Action<string>? StatusMessageRequested;

    public ServerListViewModel(
        IConfigManager configManager,
        LocalizationManager localizer,
        IUiDispatcher uiDispatcher,
        ConnectionStateMachine connectionSm,
        ConnectionService connectionService,
        IDialogService dialogService,
        IRdpImportService rdpImportService,
        PuttySessionImporter puttySessionImporter,
        KnownHostsImporter knownHostsImporter,
        IRecentConnectionTracker? recentConnections = null,
        IProfileImportService? profileImportService = null,
        SessionHealthMonitor? healthMonitor = null,
        ICredentialProviderFactory? credentialProviderFactory = null,
        IWindowsHelloService? windowsHelloService = null,
        TimeProvider? timeProvider = null,
        ICredentialGuardService? credentialGuardService = null,
        IProfileLookup? profileLookup = null,
        SharedCredentialApplier? sharedCredentials = null)
    {
        _configManager = configManager;
        _sharedCredentials = sharedCredentials;
        _profileLookup = profileLookup ?? Services.SharedSessions.ProfileLookup.LocalOnly(configManager);
        _localizer = localizer;
        _uiDispatcher = uiDispatcher;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _connectionSm = connectionSm;
        _connectionService = connectionService;
        _dialogService = dialogService;
        _profileImportService = profileImportService
            ?? new ProfileImportService(configManager, localizer, dialogService, rdpImportService);
        _puttySessionImporter = puttySessionImporter;
        _knownHostsImporter = knownHostsImporter;
        _recentConnections = recentConnections ?? new RecentConnectionTracker();
        _healthMonitor = healthMonitor;
        _credentialProviderFactory = credentialProviderFactory ?? new CredentialProviderFactory();
        _windowsHelloService = windowsHelloService ?? new WindowsHelloService();
        _credentialGuardService = credentialGuardService ?? new CredentialGuardService();

        InitializeFilterOptions();
        InitializeSelectionModel();
        _connectionSm.StateChanged += OnConnectionStateChanged;
        _configManager.SettingsChanged += OnSettingsChanged;
        SubscribeToSharedSessions();
        if (_healthMonitor is not null)
        {
            _healthMonitor.StatusChanged += OnServerHealthChanged;
        }
    }

    /// <summary>
    /// Re-resolves every row's gateway when the configuration changes underneath the list.
    /// </summary>
    /// <remarks>
    /// Rows resolve their gateway once, against the inventory they were built with. A gateway
    /// renamed in the Settings tab changes that inventory and nothing about the profiles, so no
    /// row is rebuilt and every one of them keeps the old name - in the badge, its tooltip, the
    /// name a screen reader announces, and the detail pane. Seen live on 2026-09-04: two rows
    /// showed two different names for one gateway id at the same instant, the one that happened
    /// to have been saved through the editor being the only one to have picked up the rename.
    ///
    /// This re-resolves rather than reloading the list. A reload would rebuild every row and
    /// discard what the rows carry and the configuration does not: selection, expansion, health
    /// verdicts, connection state.
    ///
    /// It refreshes <see cref="_currentSettings" /> for the same reason
    /// <see cref="RereadSettingsAfterDialogAsync" /> does: a field left describing the
    /// pre-change configuration is a defect waiting on whichever path reads it next.
    /// </remarks>
    private void OnSettingsChanged(AppSettings settings)
    {
        _ = _uiDispatcher.InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            _currentSettings = settings;
            ApplyPersistedViewPreferences(settings);
            ReloadSharedSessionsIfSourcesChanged(settings);
            SessionGatewayContext gateways = SessionGatewayContext.FromSettings(settings);
            SessionGatewayContext sharedGateways = SharedGatewayContext(settings);
            foreach (ServerItemViewModel server in _allServers)
            {
                server.RefreshGatewayState(server.IsShared ? sharedGateways : gateways);
            }

            RefreshLookupCollections(settings);
            RefreshFolderColors();
        });
    }

    private readonly SessionHealthMonitor? _healthMonitor;

    /// <summary>
    /// Routes a health probe verdict back to the corresponding
    /// <see cref="ServerItemViewModel"/>. Always marshals to the UI thread
    /// because <see cref="SessionHealthMonitor.StatusChanged"/> fires from a
    /// background scheduler thread.
    /// </summary>
    /// <remarks>
    /// At most one batch waits on the UI thread, holding the latest change of each server. The
    /// monitor keeps cycling whatever the UI thread does, so one operation per change grew
    /// without bound for as long as the UI thread was busy.
    /// </remarks>
    private void OnServerHealthChanged(HealthStateChange change)
    {
        lock (_pendingHealthGate)
        {
            if (!_pendingHealthChanges.TryGetValue(change.ServerId, out HealthStateChange pending)
                || change.Generation >= pending.Generation)
            {
                _pendingHealthChanges[change.ServerId] = change;
            }

            if (_healthBatchQueued)
            {
                return;
            }

            _healthBatchQueued = true;
        }

        try
        {
            _ = _uiDispatcher.InvokeAsync(ApplyPendingHealthChanges);
        }
        catch
        {
            // Nothing will drain the batch, so the next change has to queue one again.
            lock (_pendingHealthGate)
            {
                _healthBatchQueued = false;
            }

            throw;
        }
    }

    private void ApplyPendingHealthChanges()
    {
        HealthStateChange[] changes;
        lock (_pendingHealthGate)
        {
            changes = [.. _pendingHealthChanges.Values];
            _pendingHealthChanges.Clear();
            _healthBatchQueued = false;
        }

        foreach (HealthStateChange change in changes)
        {
            ApplyServerHealthChange(change);
        }
    }

    internal int HealthServerIndexCount => _healthServerById.Count;

    internal bool ApplyServerHealthChange(HealthStateChange change)
    {
        if (_lastHealthGenerationByServerId.TryGetValue(
                change.ServerId,
                out long lastGeneration)
            && change.Generation < lastGeneration)
        {
            return false;
        }

        _lastHealthGenerationByServerId[change.ServerId] = change.Generation;
        if (!_healthServerById.TryGetValue(change.ServerId, out ServerItemViewModel? vm))
        {
            return false;
        }

        vm.HealthState = change.State;
        return true;
    }

    private void RebuildHealthServerIndex()
    {
        _healthServerById.Clear();
        Dictionary<string, DateTime> lastOpened = GetLastOpenedById();
        foreach (ServerItemViewModel server in _allServers)
        {
            if (!string.IsNullOrEmpty(server.Id))
            {
                _healthServerById[server.Id] = server;

                // Every path that builds or restores a row passes here, an undone delete
                // included, so the row shows the history its id already has.
                server.LastOpenedUtc = lastOpened.TryGetValue(server.Id, out DateTime openedUtc)
                    ? openedUtc
                    : null;
            }

            // Same reasoning: a row built here starts knowing which tools may be used.
            server.ToolStateResolver = _toolStateResolver;
        }

        // Generation entries deliberately outlive an index entry so a health
        // event queued before removal cannot regress a later VM with the same ID.
    }

    /// <summary>
    /// Reads when each profile was last opened. The connection history by default; a test
    /// replaces it before the first rebuild.
    /// </summary>
    internal Func<IReadOnlyDictionary<string, DateTime>> LastOpenedSource { get; set; } =
        ConnectionHistory.ReadLastOpened;

    private Dictionary<string, DateTime>? _lastOpenedById;

    /// <summary>
    /// The history is read once, on the first rebuild; <see cref="NoteOpened"/> keeps it
    /// current from then on.
    /// </summary>
    private Dictionary<string, DateTime> GetLastOpenedById() =>
        _lastOpenedById ??= new Dictionary<string, DateTime>(LastOpenedSource(), StringComparer.Ordinal);

    /// <summary>
    /// Records that a profile was just opened, for the properties panel.
    /// </summary>
    /// <param name="serverId">The profile id the connection history was given.</param>
    /// <param name="openedUtc">When it was opened, in UTC.</param>
    internal void NoteOpened(string serverId, DateTime openedUtc)
    {
        if (string.IsNullOrEmpty(serverId))
        {
            return;
        }

        GetLastOpenedById()[serverId] = openedUtc;
        if (_healthServerById.TryGetValue(serverId, out ServerItemViewModel? server))
        {
            server.LastOpenedUtc = openedUtc;
        }
    }

    private readonly IRecentConnectionTracker _recentConnections;

    internal int ActiveSessionAggregationEntryCount => _sessionStatesByInventoryId.Count;

    private readonly ICredentialProviderFactory _credentialProviderFactory;

    private readonly IWindowsHelloService _windowsHelloService;

    private readonly ICredentialGuardService _credentialGuardService;

    /// <summary>
    /// In-memory timestamp of the last successful Windows Hello verification. Used to honor
    /// the grace window so the user is not prompted on every connect. Not persisted across
    /// app restarts by design.
    /// </summary>
    private DateTimeOffset? _lastWindowsHelloVerifiedAt;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Closing the application drops unsaved panel edits without a question.
        _propertiesEdit?.TrySettle();
        _propertiesEdit = null;
        DetachStableTreeFolderEvents();
        _searchFilterTimer?.Dispose();
        _organizationUndoExpiry?.Dispose();
        lock (_expandSaveSync)
        {
            _expandSaveVersion++;
            _expandSaveTimer?.Dispose();
            _expandSaveTimer = null;
            _expandStateSavePending = false;
        }

        _connectionSm.StateChanged -= OnConnectionStateChanged;
        _configManager.SettingsChanged -= OnSettingsChanged;
        UnsubscribeFromSharedSessions();
        if (_healthMonitor is not null)
        {
            _healthMonitor.StatusChanged -= OnServerHealthChanged;
        }
    }

    /// <summary>
    /// Confirms and best-effort persists trust for a profile carrying local-execution payload.
    /// </summary>
    /// <remarks>
    /// The one flag approves every gated value of the profile, post-connect commands included, so
    /// the question lists all of them as the dialog notice does. Declining is the default answer.
    /// </remarks>
    /// <param name="profile">The profile about to connect.</param>
    /// <param name="linkedTitles">The titles of its linked Command Library entries, by entry id.</param>
    internal async Task<bool> ConfirmAndTrustExecutionAsync(
        ServerProfileDto profile,
        IReadOnlyDictionary<string, string>? linkedTitles = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (IsExternalCommandTooLong(profile))
        {
            // A description cut short could hide the end of the arguments from the one who
            // confirms, so nothing is asked. The error shown here is the whole report: the
            // connect that asked reads the same predicate and adds no "you chose" status line.
            _dialogService.ShowError(
                _localizer["ConfirmExecutionImportedTitle"],
                _localizer[WebExternalLaunch.CommandTooLongErrorKey]);
            return false;
        }

        // What the question describes: the profile as the next load would see it, so a legacy
        // post-connect command is shown as the step it becomes.
        ServerProfileDto shown = AsLoaded(profile);
        string body = IsSingleIcaFilePayload(shown)
            ? _localizer.Format(
                IcaFileBodyKey,
                VisibleProfileName(shown),
                UntrustedText.MakeVisible(shown.CitrixIcaFilePath, UntrustedText.NoLengthLimit))
            : _localizer.Format(
                ExecutionTrustBodyKey,
                VisibleProfileName(shown),
                ExecutionTrustDescriber.Describe(shown, linkedTitles ?? EmptyLinkedTitles, _localizer));
        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["ConfirmExecutionImportedTitle"],
            body,
            "warning",
            _localizer["ConfirmExecutionTrustAllow"],
            _localizer["ConfirmExecutionTrustDecline"]);

        if (!confirmed)
        {
            return false;
        }

        profile.ExecutionConfirmed = true;
        await PersistExecutionTrustAsync(profile, shown);

        return true;
    }

    /// <summary>
    /// Whether the external command of a WEB profile is too long to be listed whole, the one case
    /// where the trust question is refused before it is asked.
    /// </summary>
    internal static bool IsExternalCommandTooLong(ServerProfileDto profile)
        => string.Equals(profile.ConnectionType, "WEB", StringComparison.OrdinalIgnoreCase)
            && !WebExternalLaunch.FitsDescription(profile.WebExternalProgram, profile.WebExternalArguments);

    private const string ExecutionTrustBodyKey = "ConfirmExecutionTrustBody";

    private const string IcaFileBodyKey = "ConfirmExecutionImportedIcaBody";

    /// <summary>
    /// Whether the only value the gate asks about is a Citrix ICA file path.
    /// </summary>
    /// <remarks>
    /// The one-sentence ICA body then shows the whole payload on a single line. Any other gated
    /// value, an enabled post-connect step above all, needs the list of rows, because the one
    /// flag approves it too. <paramref name="profile"/> is the profile as <see cref="AsLoaded"/>
    /// returns it, so a legacy command has already become a step and counts here.
    /// </remarks>
    private static bool IsSingleIcaFilePayload(ServerProfileDto profile)
        => string.Equals(profile.ConnectionType, "CITRIX", StringComparison.OrdinalIgnoreCase)
            && ProfileExecutionTrust.CarriesLocalExecutionPayload(profile)
            && !ProfileExecutionTrust.CarriesPostConnectPayload(profile);

    /// <summary>
    /// The profile as the next load would see it: a legacy post-connect command turned into the
    /// steps it becomes, the way loading does, so a command is listed and compared whether or not
    /// the object came through loading. The profile itself when there is nothing to turn.
    /// </summary>
    private static ServerProfileDto AsLoaded(ServerProfileDto profile)
    {
        if (profile.PostConnectSteps is not { Count: 0 } || string.IsNullOrWhiteSpace(profile.PostConnectCommand))
        {
            return profile;
        }

        ServerProfileDto copy = profile.CloneFaithfully();
        PostConnectMigration.Migrate(copy);
        return copy;
    }

    /// <summary>
    /// What the execution gate asks about for the type of <paramref name="profile"/>, as one
    /// comparable value: the fields the gate tests for that type and the post-connect steps.
    /// </summary>
    private static string GatedValues(ServerProfileDto profile)
    {
        string type = (profile.ConnectionType ?? string.Empty).ToUpperInvariant();
        object?[] own = type switch
        {
            "LOCAL" =>
            [
                profile.LocalShellExecutable,
                profile.LocalShellArguments,
                profile.LocalShellWorkingDirectory,
                profile.EffectiveElevationMode
            ],
            "WEB" => [profile.WebOpenExternally, profile.WebExternalProgram, profile.WebExternalArguments],
            "CITRIX" => [profile.CitrixIcaFilePath],
            "SSH" =>
            [
                profile.SshStartupCommand,
                profile.SshEnvironmentVariables,
                profile.RemoteBindPort,
                profile.RemoteLocalPort
            ],
            _ => []
        };

        return System.Text.Json.JsonSerializer.Serialize(
            new object?[] { type, own, PostConnectFingerprint.Compute(profile.PostConnectSteps) });
    }

    /// <summary>No linked entry titles known: the rows name each linked entry by its id.</summary>
    private static readonly IReadOnlyDictionary<string, string> EmptyLinkedTitles =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The display name of a profile as the header of a trust question shows it: written out
    /// visibly and escaped as the rows are, so a name from a file can neither start a row of its
    /// own nor close the quotes the body puts around it.
    /// </summary>
    private static string VisibleProfileName(ServerProfileDto profile)
        => ExecutionTrustDescriber.Visible(profile.DisplayName);

    /// <summary>
    /// Describes everything a LOCAL profile would run, matching what the execution gate counts:
    /// the program, then its arguments, working directory and elevation, each only when set.
    /// </summary>
    internal static string DescribeLocalShellExecution(ServerProfileDto profile, LocalizationManager localizer)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(localizer);

        // The elevation line comes first so a long value cannot push it out of view.
        List<string> parts = [];
        if (profile.EffectiveElevationMode != ElevationMode.None)
        {
            parts.Add(localizer["ConfirmExecutionDetailElevated"]);
        }

        parts.Add(
            string.IsNullOrWhiteSpace(profile.LocalShellExecutable)
                ? DefaultLocalShellExecutable
                : MakeVisible(profile.LocalShellExecutable, closedByQuote: false));

        if (!string.IsNullOrWhiteSpace(profile.LocalShellArguments))
        {
            parts.Add(localizer.Format("ConfirmExecutionDetailArguments", MakeVisible(profile.LocalShellArguments)));
        }

        if (!string.IsNullOrWhiteSpace(profile.LocalShellWorkingDirectory))
        {
            parts.Add(localizer.Format("ConfirmExecutionDetailWorkingDirectory", MakeVisible(profile.LocalShellWorkingDirectory)));
        }

        return string.Join(ConfirmExecutionDetailSeparator, parts);
    }

    /// <summary>
    /// Makes a value shown in the trust prompt unable to break the line or imitate another
    /// field: a double quote is escaped (a backslash before it or at the end of the value is
    /// doubled first, so it cannot cancel the escape), then line breaks and tabs become visible
    /// escapes. <paramref name="closedByQuote"/> is false for the program, which the row shows
    /// bare: only the arguments and the working directory sit between quotes. Any other control, bidi, zero-width, blank-looking or line-separator character is
    /// then written out by <see cref="UntrustedText"/>, without truncation.
    /// </summary>
    private static string MakeVisible(string value, bool closedByQuote = true)
        => UntrustedText.MakeVisible(
            UntrustedText.EscapeForDoubleQuotes(value, closedByQuote)
                .Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal)
                .Replace("\t", "\\t", StringComparison.Ordinal),
            UntrustedText.NoLengthLimit);

    /// <summary>
    /// Confirms and best-effort persists trust for imported post-connect commands.
    /// </summary>
    /// <remarks>
    /// The header gives the count; the list under it holds every gated value of the profile, so
    /// accepting approves exactly what was shown. Declining is the default answer.
    /// </remarks>
    /// <param name="profile">The profile whose steps are about to run.</param>
    /// <param name="commandCount">How many steps would run.</param>
    /// <param name="linkedTitles">The titles of its linked Command Library entries, by entry id.</param>
    internal async Task<bool> ConfirmAndTrustPostConnectAsync(
        ServerProfileDto profile,
        int commandCount,
        IReadOnlyDictionary<string, string>? linkedTitles = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        ServerProfileDto shown = AsLoaded(profile);
        string body = _localizer.FormatCount(
            commandCount,
            "ConfirmPostConnectTrustBodyOne",
            "ConfirmPostConnectTrustBody",
            VisibleProfileName(shown),
            commandCount,
            ExecutionTrustDescriber.Describe(shown, linkedTitles ?? EmptyLinkedTitles, _localizer));
        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["ConfirmPostConnectImportedTitle"],
            body,
            "warning",
            _localizer["ConfirmExecutionTrustAllow"],
            _localizer["ConfirmExecutionTrustDecline"]);

        if (!confirmed)
        {
            return false;
        }

        profile.ExecutionConfirmed = true;
        await PersistExecutionTrustAsync(profile, shown);

        return true;
    }

    /// <summary>
    /// Asks whether a remote forward that came from a file may open, and records an approval on the
    /// stored profile the way the other connect-time questions do. A shared profile is asked every
    /// time and nothing is recorded: its trust is never kept on the profile itself.
    /// </summary>
    /// <remarks>
    /// The one flag approves every gated value of the profile, so the question lists them all
    /// (the forward among them). Declining is the default answer.
    /// </remarks>
    /// <param name="profile">The profile about to connect.</param>
    internal async Task<bool> ConfirmAndTrustRemoteForwardAsync(
        ServerProfileDto profile,
        IReadOnlyDictionary<string, string>? linkedTitles = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        ServerProfileDto shown = AsLoaded(profile);
        bool shared = SharedSessionIds.IsSharedProfile(profile);

        // The one flag approves every gated value of the profile, so a profile that carries
        // commands or a program as well is asked with the full list, the forward among its rows:
        // allowing must never approve a value that was not shown.
        if (ProfileExecutionTrust.CarriesPostConnectPayload(shown)
            || ProfileExecutionTrust.CarriesLocalExecutionPayload(shown))
        {
            int count = Math.Max(1, ProfileExecutionTrust.CountPostConnectPayloads(shown));
            return shared
                ? await ConfirmSharedPostConnectAsync(profile, count, linkedTitles)
                : await ConfirmAndTrustPostConnectAsync(profile, count, linkedTitles);
        }

        string body = _localizer.Format(
            shared ? SharedRemoteForwardBodyKey : RemoteForwardBodyKey,
            VisibleProfileName(shown),
            shown.RemoteBindPort,
            shown.RemoteLocalPort > 0 ? shown.RemoteLocalPort : shown.RemoteBindPort);
        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["ConfirmRemoteForwardTrustTitle"],
            body,
            "warning",
            _localizer["ConfirmExecutionTrustAllow"],
            _localizer["ConfirmExecutionTrustDecline"]);

        if (!confirmed || shared)
        {
            return confirmed;
        }

        profile.ExecutionConfirmed = true;
        await PersistExecutionTrustAsync(profile, shown);

        return true;
    }

    private const string RemoteForwardBodyKey = "ConfirmRemoteForwardTrustBody";

    private const string SharedRemoteForwardBodyKey = "ConfirmRemoteForwardSharedBody";

    /// <summary>
    /// Asks whether the post-connect commands of a shared session may run. Persists nothing: the
    /// caller records the approval against the commands it was given.
    /// </summary>
    /// <param name="profile">The shared profile.</param>
    /// <param name="commandCount">How many steps would run.</param>
    /// <param name="linkedTitles">The titles of its linked Command Library entries, by entry id.</param>
    internal Task<bool> ConfirmSharedPostConnectAsync(
        ServerProfileDto profile,
        int commandCount,
        IReadOnlyDictionary<string, string>? linkedTitles = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // Every value comes from a file other people can edit: the rows are the describer's, so a
        // line break, bidi or zero-width character cannot forge one and linked entries are listed.
        ServerProfileDto shown = AsLoaded(profile);
        string body = _localizer.FormatCount(
            commandCount,
            "ConfirmPostConnectSharedBodyOne",
            "ConfirmPostConnectSharedBody",
            VisibleProfileName(shown),
            commandCount,
            ExecutionTrustDescriber.Describe(shown, linkedTitles ?? EmptyLinkedTitles, _localizer));

        // The labeled overload: declining is the default answer and the one taken while the
        // application closes, where the plain overload would approve and the caller record it.
        return _dialogService.ShowConfirmAsync(
            _localizer["ConfirmPostConnectSharedTitle"],
            body,
            "warning",
            _localizer["ConfirmExecutionTrustAllow"],
            _localizer["ConfirmExecutionTrustDecline"]);
    }

    /// <summary>
    /// Records the approval on the stored profile, only if the stored profile still carries what
    /// <paramref name="shown"/> described.
    /// </summary>
    /// <remarks>
    /// When the stored profile changed while the question was open, nothing is written: the
    /// connection just allowed proceeds with what was shown, and the next connect asks again.
    /// </remarks>
    private async Task PersistExecutionTrustAsync(ServerProfileDto profile, ServerProfileDto shown)
    {
        string shownValues = GatedValues(shown);
        try
        {
            await _configManager.MutateServersAsync(servers =>
            {
                // The profile this session belongs to, as the profile itself records it. Read
                // from the shared property rather than re-derived here: the certificate question
                // applies the same rule from a different layer, and the two agreeing by
                // resemblance is how one of them shipped inverting the mint unconditionally.
                //
                // Deliberately not narrowed by `servers`. Reading the inventory looks like the
                // more careful answer and is the weaker one: a profile deleted while this
                // connection was still running is absent from it, and treating absence as
                // evidence of a mint is exactly what filed one profile's approval under another.
                string inventoryId = profile.InventoryProfileId;

                ServerProfileDto? stored = servers.FirstOrDefault(
                    server => string.Equals(server.Id, inventoryId, StringComparison.Ordinal));

                if (stored is null)
                {
                    return false;
                }

                if (!string.Equals(GatedValues(AsLoaded(stored)), shownValues, StringComparison.Ordinal))
                {
                    Core.Logging.FileLogger.Warn(
                        $"Execution-trust for {Core.Logging.LogIdentity.Profile(profile.InventoryProfileId)} not saved: the stored profile changed after the question was shown.");
                    return false;
                }

                stored.ExecutionConfirmed = true;
                return true;
            });
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"Failed to persist execution-trust for {Core.Logging.LogIdentity.Profile(profile.InventoryProfileId)}", ex);
        }
    }

    /// <summary>
    /// Populates the server list from loaded DTOs and settings.
    /// </summary>
    public void LoadServers(List<ServerProfileDto> serverDtos, AppSettings settings)
    {
        _currentSettings = settings;

        // The startup load read the shared sources from these settings; a later change is measured
        // against them.
        _sharedSourcesSignature ??= SharedSourcesSignature(settings);

        // Nothing selected yet is a fresh start: open on the session the previous run left
        // selected. A reload after a folder operation keeps whatever is selected now.
        var selectedServerId = EffectiveSelectedServerId ?? settings.LastSelectedServerId;
        _persistedSelectionId = settings.LastSelectedServerId;
        var projectMap = BuildProjectMap(settings);

        // Restore expand state from settings
        _expandedNodes.Clear();
        if (settings.TreeExpandedNodes.Count > 0)
        {
            foreach (var node in settings.TreeExpandedNodes)
            {
                _expandedNodes.Add(node);
            }
        }

        var gateways = SessionGatewayContext.FromSettings(settings);

        // Every row is rebuilt, and a new row starts on the grey "not probed yet" dot while the
        // next probe may be minutes away, so a move, an undo or a new folder used to grey out
        // every dot in the tree. The verdicts are carried over by server id instead.
        Dictionary<string, HealthState> healthById = new(StringComparer.Ordinal);
        foreach (ServerItemViewModel previous in _allServers)
        {
            if (!string.IsNullOrEmpty(previous.Id))
            {
                healthById[previous.Id] = previous.HealthState;
            }
        }

        _allServers = serverDtos
            .Select(dto => ServerItemViewModel.FromDto(
                dto,
                ResolveProject(projectMap, dto.ProjectId),
                RowStateFor(dto.Id).ToString(),
                gateways,
                _localizer))
            .ToList();
        _allServers.AddRange(BuildSharedRows(
            _allServers.Select(server => server.Id).ToHashSet(StringComparer.Ordinal),
            settings));
        foreach (ServerItemViewModel server in _allServers)
        {
            if (healthById.TryGetValue(server.Id, out HealthState? health))
            {
                server.HealthState = health;
            }
        }

        RebuildHealthServerIndex();
        OnPropertyChanged(nameof(SharedServerCount));

        RefreshLookupCollections(settings);
        IsSidebarVisible = !settings.SidebarCollapsed;
        ApplyPersistedViewPreferences(settings);
        RebuildStableTreeProjection();
        ApplyFilter(selectedServerId);

        // A shared session left selected may not be read yet: the sources load beside the tree.
        _pendingSharedSelectionId = EffectiveSelectedServerId is null && SharedSessionIds.IsShared(selectedServerId)
            ? selectedServerId
            : null;
    }

    public IReadOnlyList<ProjectTarget> GetProjectTargets(bool includeNoProject)
    {
        var targets = new List<ProjectTarget>();

        if (includeNoProject)
        {
            targets.Add(new ProjectTarget(
                string.Empty,
                _localizer["TreeNodeNoProject"],
                string.Empty,
                IsVirtualProject: true));
        }

        targets.AddRange(_projectTargets);
        return targets;
    }

    internal void RefreshLocalizedState()
    {
        RefreshTreeFilterChips();
        foreach (ServerItemViewModel server in _allServers)
        {
            server.RefreshLocalizedState();
        }

        foreach (StableFolderNode folder in EnumerateStableFolders(_stableTreeRoot))
        {
            folder.ViewModel!.RefreshLocalizedState();
        }

        OnPropertyChanged(nameof(SelectionCountText));
        OnPropertyChanged(nameof(BulkConnectText));
        OnPropertyChanged(nameof(FilterResultCountText));
        OnPropertyChanged(nameof(UndoTreeOrganizationText));
        NotifyToolDetailChanged();
        RefreshPropertiesSummary();
    }

    /// <summary>
    /// Every folder a server can be moved into.
    /// </summary>
    /// <remarks>
    /// This used to take a project id and return only the folders already used by servers in that
    /// project. Nothing on screen said so, so "Move to folder" quietly omitted folders the user
    /// could see in the tree, with no way to tell why. That was the one behavioural effect Project
    /// ever had, and it was invisible - which is a large part of why nobody could say what a
    /// project was for. The concept is gone; the narrowing goes with it.
    /// </remarks>
    public IReadOnlyList<GroupTarget> GetGroupTargets(bool includeNoGroup)
    {
        var targets = new List<GroupTarget>();

        if (includeNoGroup)
        {
            targets.Add(new GroupTarget(
                string.Empty,
                _localizer["TreeNodeNoGroup"],
                IsVirtualGroup: true));
        }

        // One row per folder, from both sources at once. A folder created in the tree is written
        // to EmptyGroups and stays there once a session moves into it, so the two sources overlap
        // and appending one after the other listed the same path twice, in two interchangeable
        // rows with nothing to tell them apart. Distinct keeps the first spelling seen, which is a
        // session's own - the one the tree displays - and sorting the union rather than only the
        // in-use half stops empty folders from piling up at the bottom in settings order.
        var groupTargets = _allServers
            .Where(server => !server.IsShared)
            .Select(server => server.Group)
            .Concat(_currentSettings?.EmptyGroups ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, DisplayNameOrdering.Comparer)
            .Select(path => new GroupTarget(path, path));

        targets.AddRange(groupTargets);

        return targets;
    }

    public Task ImportRdpFilesAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        return RunImportGuardedAsync(
            _localizer["DialogImportRdpTitle"],
            () => ImportRdpFilesCoreAsync(filePaths, cancellationToken));
    }

    private async Task ImportRdpFilesCoreAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken)
    {
        var paths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();

        if (paths.Length == 0)
        {
            return;
        }

        var result = await _profileImportService.ImportFromPathsAsync(paths, cancellationToken);
        if (result.IsFailure)
        {
            _dialogService.ShowError(
                _localizer["DialogImportRdpTitle"],
                result.ErrorMessage ?? _localizer["StatusImportFailed"]);
            return;
        }

        if (!result.HasChanges)
        {
            return;
        }

        if (!await TryReloadServersAfterImportAsync(_localizer["DialogImportRdpTitle"]))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(result.UserMessage))
        {
            StatusMessageRequested?.Invoke(result.UserMessage);
        }
    }

    public Task ImportOpenSshConfigAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return RunImportGuardedAsync(
            _localizer["DialogTitleImportOpenSshConfig"],
            () => ImportOpenSshConfigCoreAsync(filePath, cancellationToken));
    }

    private async Task ImportOpenSshConfigCoreAsync(string filePath, CancellationToken cancellationToken)
    {
        OpenSshParseResult parseResult;
        try
        {
            parseResult = await Task.Run(
                () => OpenSshConfigParser.ParseFile(filePath, cancellationToken: cancellationToken),
                cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            _dialogService.ShowError(
                _localizer["DialogTitleImportOpenSshConfig"],
                _localizer.Format("ErrorImportOpenSshConfigFileUnreadable", filePath));
            return;
        }
        catch (IOException)
        {
            _dialogService.ShowError(
                _localizer["DialogTitleImportOpenSshConfig"],
                _localizer.Format("ErrorImportOpenSshConfigFileUnreadable", filePath));
            return;
        }

        if (parseResult.Candidates.Count == 0 && parseResult.Diagnostics.Count == 0)
        {
            _dialogService.ShowInfo(
                _localizer["DialogTitleImportOpenSshConfig"],
                _localizer["ErrorImportOpenSshConfigEmpty"]);
            return;
        }

        var outcome = await _dialogService.ShowImportOpenSshConfigAsync(parseResult);
        if (outcome is null)
        {
            return;
        }

        if (!await TryReloadServersAfterImportAsync(_localizer["DialogTitleImportOpenSshConfig"]))
        {
            return;
        }

        var summary = ImportSummaryText.OpenSsh(
            _localizer,
            outcome.ImportedCount,
            outcome.SkippedDuplicates,
            outcome.WarningCount);

        string details = WithSanitizationWarnings(summary, outcome.Sanitization);
        if (outcome.ImportedCount > 0)
        {
            _dialogService.ShowInfo(_localizer["DialogTitleImportOpenSshConfig"], details);
            StatusMessageRequested?.Invoke(summary);
        }
        else
        {
            _dialogService.ShowWarning(_localizer["DialogTitleImportOpenSshConfig"], details);
        }
    }

    /// <summary>
    /// Runs one whole import flow (preview, dialogs, write, reload). The callers are
    /// <c>async void</c> handlers, where an escaping exception would surface as the generic
    /// unhandled-error dialog, so the failures a damaged or unreadable store produces are shown
    /// as an import failure instead.
    /// </summary>
    private async Task RunImportGuardedAsync(string dialogTitle, Func<Task> import)
    {
        try
        {
            await import();
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or System.Text.Json.JsonException
            or System.Security.SecurityException
            or ConfigurationValidationException
            or ConfigurationSchemaVersionException)
        {
            Core.Logging.FileLogger.ErrorDetailed("Importing sessions failed", ex);
            _dialogService.ShowError(dialogTitle, _localizer.Format("StatusImportFailed", ex.Message));
        }
    }

    /// <summary>
    /// Reloads settings and servers after an import wrote them. The import is already on disk
    /// here, so a failed reload is reported as such rather than as a failed import. The list is
    /// only touched once both files loaded.
    /// </summary>
    private async Task<bool> TryReloadServersAfterImportAsync(string dialogTitle)
    {
        AppSettings settings;
        List<ServerProfileDto> servers;
        try
        {
            settings = await _configManager.LoadSettingsAsync();
            servers = await _configManager.LoadServersAsync();
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or System.Text.Json.JsonException)
        {
            Core.Logging.FileLogger.ErrorDetailed("Reloading the server list after an import failed", ex);
            _dialogService.ShowError(dialogTitle, _localizer.Format("ErrorImportReloadFailed", ex.Message));
            return false;
        }

        LoadServers(servers, settings);
        return true;
    }

    /// <summary>
    /// The import summary followed by what the import boundary took away, profile by profile,
    /// so a dropped key path can be re-entered by a user who trusts it.
    /// </summary>
    private string WithSanitizationWarnings(string summary, ImportedProfileSanitizationReport sanitization)
    {
        IReadOnlyList<string> lines = ImportSummaryText.SanitizationWarnings(_localizer, sanitization);
        return lines.Count == 0 ? summary : string.Join(Environment.NewLine, [summary, .. lines]);
    }

    public Task ImportPuttySessionsAsync(CancellationToken cancellationToken = default)
    {
        return RunImportGuardedAsync(
            _localizer["DialogTitleImportPuttySessions"],
            () => ImportPuttySessionsCoreAsync(cancellationToken));
    }

    private async Task ImportPuttySessionsCoreAsync(CancellationToken cancellationToken)
    {
        var parseResult = await _puttySessionImporter.ReadAndParseAsync(cancellationToken);
        if (parseResult.Candidates.Count == 0)
        {
            _dialogService.ShowInfo(
                _localizer["DialogTitleImportPuttySessions"],
                _localizer["InfoImportPuttyNoSessionsFound"]);
            return;
        }

        var outcome = await _dialogService.ShowImportPuttySessionsAsync(parseResult);
        if (outcome is null)
        {
            return;
        }

        if (!await TryReloadServersAfterImportAsync(_localizer["DialogTitleImportPuttySessions"]))
        {
            return;
        }

        var summary = ImportSummaryText.Putty(
            _localizer,
            outcome.ImportedCount,
            outcome.SkippedDuplicates,
            outcome.SkippedInvalid,
            outcome.WarningCount);

        string details = WithSanitizationWarnings(summary, outcome.Sanitization);
        if (outcome.ImportedCount > 0)
        {
            _dialogService.ShowInfo(_localizer["DialogTitleImportPuttySessions"], details);
            StatusMessageRequested?.Invoke(summary);
        }
        else
        {
            _dialogService.ShowWarning(_localizer["DialogTitleImportPuttySessions"], details);
        }
    }

    [RelayCommand]
    private async Task ImportKnownHostsAsync(CancellationToken cancellationToken)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sshDirectory = string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : Path.Combine(userProfile, ".ssh");
        var dialog = new OpenFileDialog
        {
            Title = _localizer["DialogTitlePickKnownHostsFile"],
            Filter = "known_hosts (known_hosts)|known_hosts|All files (*.*)|*.*",
            CheckFileExists = true,
            CheckPathExists = true,
            Multiselect = false,
            FileName = "known_hosts"
        };

        if (!string.IsNullOrWhiteSpace(sshDirectory) && Directory.Exists(sshDirectory))
        {
            dialog.InitialDirectory = sshDirectory;
        }
        else if (!string.IsNullOrWhiteSpace(userProfile) && Directory.Exists(userProfile))
        {
            dialog.InitialDirectory = userProfile;
        }

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        KnownHostsParseResult parsed;
        try
        {
            parsed = await _knownHostsImporter.ParseFileAsync(dialog.FileName, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            _dialogService.ShowError(
                _localizer["DialogTitleImportKnownHosts"],
                _localizer.Format("ErrorImportKnownHostsReadFailed", Path.GetFileName(dialog.FileName)));
            return;
        }
        catch (IOException)
        {
            _dialogService.ShowError(
                _localizer["DialogTitleImportKnownHosts"],
                _localizer.Format("ErrorImportKnownHostsReadFailed", Path.GetFileName(dialog.FileName)));
            return;
        }

        if (parsed.Entries.Count == 0
            && parsed.Diagnostics.Count == 0
            && (parsed.PolicyEntries?.CertAuthorities.Count ?? 0) == 0
            && (parsed.PolicyEntries?.RevokedKeys.Count ?? 0) == 0)
        {
            _dialogService.ShowInfo(
                _localizer["DialogTitleImportKnownHosts"],
                _localizer["ErrorImportKnownHostsNoEntries"]);
            return;
        }

        var preview = await _knownHostsImporter.BuildPreviewAsync(parsed, cancellationToken);
        var outcome = await _dialogService.ShowImportKnownHostsAsync(preview);
        if (outcome is null)
        {
            return;
        }

        var warningCount = preview.Diagnostics.Count(diagnostic => diagnostic.Level == KnownHostsDiagnosticLevel.Warning);
        var summary = ImportSummaryText.KnownHosts(
            _localizer,
            outcome.Imported,
            outcome.SkippedExisting,
            outcome.SkippedConflict,
            warningCount,
            outcome.ImportedRules);
        StatusMessageRequested?.Invoke(summary);
    }

    private readonly HashSet<string> _connectingServerIds = new(StringComparer.Ordinal);

    [RelayCommand]
    private async Task ConnectAsync(ServerItemViewModel? server, CancellationToken cancellationToken)
    {
        if (server is null)
        {
            return;
        }

        await ConnectCoreAsync(server, cancellationToken);
    }

    [RelayCommand]
    private async Task ConnectEmbeddedAsync(ServerItemViewModel? server, CancellationToken cancellationToken)
    {
        if (server is null)
        {
            return;
        }

        await ConnectCoreAsync(server, cancellationToken, RdpModeOverride.ForceEmbedded);
    }

    [RelayCommand]
    private async Task ConnectExternalAsync(ServerItemViewModel? server, CancellationToken cancellationToken)
    {
        if (server is null)
        {
            return;
        }

        await ConnectCoreAsync(server, cancellationToken, RdpModeOverride.ForceExternal);
    }

    /// <summary>
    /// Restores a server session by stable inventory ID using the standard connection pipeline.
    /// Returns false when the server no longer exists or the connection fails.
    /// </summary>
    /// <param name="rdpModeOverride">
    /// The RDP mode the session being restored ran under. A reconnect keeps the mode the user
    /// forced on the tab; a restore at startup has no tab and follows the profile.
    /// </param>
    /// <param name="failureReport">How a failed attempt is reported to the user.</param>
    /// <param name="backgroundPrompts">
    /// Set by an automatic reconnect only. The connection then asks nothing: a sign-in answer, an
    /// agent confirmation or a host key decision is refused and noted here, and the attempt is
    /// reported as stopped on that question. Null keeps every dialog.
    /// </param>
    /// <param name="replacesClosedTab">
    /// Set by a reconnect, which has already closed the tab it replaces: it connects even while
    /// another connection of the same profile is under way.
    /// </param>
    /// <param name="allowCredentialPrompt">
    /// Set by the reconnect the user clicked, which may ask for a password like any connection
    /// asked for. A vault failure stays on the status line either way.
    /// </param>
    internal async Task<bool> RestoreServerAsync(
        string originalServerId,
        CancellationToken cancellationToken,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile,
        ConnectFailureReport failureReport = ConnectFailureReport.Dialog,
        BackgroundPromptRecorder? backgroundPrompts = null,
        bool replacesClosedTab = false,
        bool allowCredentialPrompt = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(originalServerId);

        // The full inventory, not the filtered projection: a reconnect has already closed the tab,
        // and a profile hidden by the search or a filter would otherwise be lost with it.
        var server = _allServers.FirstOrDefault(
            candidate => string.Equals(candidate.Id, originalServerId, StringComparison.OrdinalIgnoreCase))
            ?? await FindSharedServerItemAsync(originalServerId);

        if (server is null)
        {
            Core.Logging.FileLogger.Warn(
                $"RestoreServerAsync could not find server {Core.Logging.LogIdentity.Profile(originalServerId)}.");
            return false;
        }

        return await ConnectCoreAsync(
            server,
            cancellationToken,
            rdpModeOverride,
            allowCredentialPrompt,
            failureReport,
            backgroundPrompts,
            replacesClosedTab,
            quietVaultReport: true);
    }

    /// <summary>
    /// The row a shared profile stands for, built from the lookup; null for an identifier outside
    /// the shared namespace or a shared profile no source holds.
    /// </summary>
    /// <remarks>
    /// The tree's own row when it lists the session. Otherwise (the tree not loaded yet, or the
    /// source reloaded since) a row is built here: it carries the profile's identifier, and the
    /// connection resolves the profile itself through the lookup again.
    /// </remarks>
    internal async Task<ServerItemViewModel?> FindSharedServerItemAsync(string serverId)
    {
        if (SharedSessionIds.IsShared(serverId)
            && _allServers.FirstOrDefault(
                candidate => string.Equals(candidate.Id, serverId, StringComparison.Ordinal)) is { } listed)
        {
            return listed;
        }

        if (!SharedSessionIds.IsShared(serverId)
            || await _profileLookup.FindAsync(serverId) is not { } shared
            || !SharedSessionIds.IsSharedProfile(shared))
        {
            return null;
        }

        AppSettings settings = _profileLookup.EffectiveSettingsFor(
            shared,
            _currentSettings ?? await _configManager.LoadSettingsAsync());
        return ServerItemViewModel.FromDto(
            shared,
            ResolveProject(BuildProjectMap(settings), shared.ProjectId),
            _connectionSm.GetState(shared.Id).ToString(),
            SessionGatewayContext.FromSettings(settings),
            _localizer);
    }

    /// <inheritdoc />
    IEnumerable<ServerItemViewModel> ISessionRestoreHost.RestorableServers => Servers;

    /// <inheritdoc />
    async Task<IReadOnlyList<ServerItemViewModel>> ISessionRestoreServerResolver.ResolveAsync(
        IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        // The same lookup RestoreServerAsync uses: the full inventory, not the filtered projection,
        // then the shared sources.
        List<ServerItemViewModel> resolved = [];
        foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ServerItemViewModel? server = _allServers.FirstOrDefault(
                candidate => string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? await FindSharedServerItemAsync(id);
            if (server is not null)
            {
                resolved.Add(server);
            }
        }

        return resolved;
    }

    /// <inheritdoc />
    Task<bool> ISessionRestoreHost.RestoreServerAsync(
        string originalServerId,
        CancellationToken cancellationToken)
        => RestoreServerAsync(
            originalServerId,
            cancellationToken,
            failureReport: ConnectFailureReport.FailedTabOnly);

    /// <summary>
    /// Starts a connection without going through <see cref="ConnectCommand"/>, whose
    /// cancelable relay command cancels any connection already in progress: for every
    /// caller that does not check <c>CanExecute</c> first (scheduled tasks, the palette,
    /// Duplicate and Reopen closed tab).
    /// </summary>
    /// <param name="failureReport">
    /// <see cref="ConnectFailureReport.FailedTabOnly"/> for a connection nobody is waiting in front
    /// of: no dialog, and every failure is said on the status line.
    /// </param>
    internal Task<bool> ConnectAlongsideAsync(
        ServerItemViewModel server,
        ConnectFailureReport failureReport = ConnectFailureReport.Dialog)
    {
        ArgumentNullException.ThrowIfNull(server);
        return ConnectCoreAsync(
            server,
            CancellationToken.None,
            failureReport: failureReport,
            failureOnStatusLine: failureReport == ConnectFailureReport.FailedTabOnly);
    }

    /// <summary>
    /// <see cref="ConnectAlongsideAsync"/> for a connection the user asked for and that no caller
    /// awaits: what fails before the pipeline starts (an inventory or settings file that cannot be
    /// read) is shown, as <see cref="ConnectCommand"/> shows it.
    /// </summary>
    internal async Task<bool> ConnectAlongsideAndReportAsync(ServerItemViewModel server)
    {
        try
        {
            return await ConnectAlongsideAsync(server);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Core.Logging.FileLogger.Error($"ConnectAlongside failed: {SshDialogFailureText.LogDetail(ex)}");
            return ShowConnectionError(_localizer["ErrorConnectionTitle"], _localizer["ErrorConnectionFailed"]);
        }
    }

    /// <param name="allowCredentialPrompt">
    /// Whether this connection may put a credential question to the user. True for a
    /// connection someone just asked for; false when the application is reconnecting on
    /// its own, where a modal would arrive unbidden - and, on a restore of several
    /// sessions, arrive several times.
    /// </param>
    /// <param name="replacesClosedTab">
    /// Whether this is a reconnect, which the double-click guard must not drop: its tab is
    /// already closed.
    /// </param>
    /// <param name="quietVaultReport">
    /// Whether a vault failure is said on the status line only, whatever else may be asked.
    /// </param>
    private async Task<bool> ConnectCoreAsync(
        ServerItemViewModel server,
        CancellationToken cancellationToken,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile,
        bool allowCredentialPrompt = true,
        ConnectFailureReport failureReport = ConnectFailureReport.Dialog,
        BackgroundPromptRecorder? backgroundPrompts = null,
        bool replacesClosedTab = false,
        bool quietVaultReport = false,
        bool failureOnStatusLine = false)
    {
        // Prevent duplicate connections from rapid double-clicks. A reconnect goes on without
        // the guard when another connection of the profile holds it: each has its own session.
        bool holdsGuard = _connectingServerIds.Add(server.Id);
        if (!holdsGuard && !replacesClosedTab)
        {
            return false;
        }

        try
        {

            var serverDto = await _profileLookup.FindAsync(server.Id);

            if (serverDto is null)
            {
                return false;
            }

            // The inventory profile as read, before any credential resolution writes onto the
            // connection copy: the SFTP companion is decided and built from it.
            RememberInventoryProfile(serverDto, serverDto.CloneFaithfully());

            // Only a connection someone asked for may ask something back. A restore
            // reconnecting on its own must fail quietly rather than raise a modal - or
            // several, one per restored session. The copy is detached and never saved.
            serverDto.AllowCredentialPrompt = allowCredentialPrompt;

            // The same rule for the questions the handlers themselves would raise: an automatic
            // reconnect marks its copy so that none of them opens a dialog, and a copy made for a
            // connection the user asked for is cleared of any mark.
            if (backgroundPrompts is not null)
            {
                BackgroundConnectGate.Set(serverDto, backgroundPrompts);
            }
            else
            {
                BackgroundConnectGate.Clear(serverDto);
            }

            // A shared profile's gateways live in memory only: the connection gets a copy of the
            // settings holding them, and the canonical settings stay as they are on disk.
            var settings = _profileLookup.EffectiveSettingsFor(
                serverDto,
                await _configManager.LoadSettingsAsync());

            if (!await EnforceCredentialGuardAsync(
                    serverDto,
                    settings,
                    rdpModeOverride,
                    cancellationToken,
                    showMessage: failureReport == ConnectFailureReport.Dialog))
            {
                if (failureOnStatusLine)
                {
                    ReportScheduledFailure(server, _localizer["ErrorEmbeddedCredentialGuardRequired"]);
                }

                return false;
            }

            // Windows Hello gate: when enabled, require a successful biometric/PIN
            // verification before any stored credentials are resolved or used.
            if (!await EnsureWindowsHelloAsync(settings, cancellationToken))
            {
                return false;
            }

            // Apply group-level inherited defaults (gateway, SSH username, key path)
            // before preflight and connection. Server's own values take priority.
            Core.Configuration.GroupDefaultsDto.ApplyInherited(serverDto, settings.GroupDefaults);

            // Resolve credentials from external provider if configured and server
            // has no stored password. The retrieved password is DPAPI-encrypted into
            // the DTO so all downstream code (ConnectionService, EmbeddedRdpView) works
            // without modification. A restore or a reconnect may not show the vault's failure as a
            // dialog: one modal per restored session arrived unbidden. It goes on without the password, as before.
            // What it says still reaches the status line, so the cause is on screen.
            string? quietVaultFailure = null;
            _ = await TryResolveExternalCredentialsAsync(
                serverDto,
                settings,
                cancellationToken,
                skipOnFailure: quietVaultReport || failureReport != ConnectFailureReport.Dialog,
                reportQuietly: message =>
                {
                    quietVaultFailure = message;
                    StatusMessageRequested?.Invoke(message);
                },
                announceLookup: true);

            // After the gate and after the vault: a shared session takes the passwords its user
            // chose to remember, and is asked for the ones it needs and has no other way to get.
            SharedCredentialApplier.SharedCredentialPlan? sharedCredentials = null;
            if (_sharedCredentials is not null && SharedSessionIds.IsSharedProfile(serverDto))
            {
                sharedCredentials = await _sharedCredentials.ApplyAsync(
                    serverDto,
                    settings,
                    allowCredentialPrompt,
                    cancellationToken);
                if (sharedCredentials is null)
                {
                    StatusMessageRequested?.Invoke(_localizer["StatusSharedPasswordCancelled"]);
                    return false;
                }
            }

            // Generate a unique session ID so duplicate connections to the same server
            // get independent state tracking (tunnel lifecycle, error recovery)
            string sessionId = SessionIdCodec.Create(server.Id);

            // The short profile and gateway ids, never the display name, the host or the session id
            // (a quick-connect session id carries the typed host).
            Core.Logging.FileLogger.Info(
                $"ConnectAsync: {Core.Logging.LogIdentity.Profile(serverDto.InventoryProfileId)} type={serverDto.ConnectionType} {Core.Logging.LogIdentity.Gateway(serverDto.SshGatewayId)}");

            var originalId = serverDto.Id;

            // Tool entries bypass the connection pipeline entirely
            if (ConnectionTypeCatalog.IsToolConnectionType(serverDto.ConnectionType))
            {
                serverDto.Id = originalId;
                _connectionSm.TryTransition(sessionId, Core.Models.ConnectionState.Initializing);
                try
                {
                    var toolId = ConnectionTypeCatalog.StripToolPrefix(serverDto.ConnectionType);
                    var context = Services.ToolEntryContextFactory.ForConnectedEntry(serverDto, server.ProjectName);
                    ToolSessionRequested?.Invoke(toolId, server.DisplayName, context);
                    return true;
                }
                finally
                {
                    _connectionSm.Teardown(sessionId);
                }
            }

            var outcome = await RunConnectionPipelineAsync(
                serverDto,
                settings,
                sessionId,
                originalId,
                server,
                cancellationToken,
                rdpModeOverride);

            if (sharedCredentials is not null)
            {
                await SettleSharedCredentialsAsync(sharedCredentials, outcome);
            }

            // A question the attempt was not allowed to ask ended it: what the user sees is that
            // question, never the generic failure the refusal came back as. It is reported on the
            // failed tab even by an attempt that would have stayed silent, because the chain stops
            // here and no later attempt will say it.
            if (backgroundPrompts is not null
                && outcome.Status is BulkConnectOutcomeStatus.ConnectionFailed or BulkConnectOutcomeStatus.Cancelled
                && BackgroundPrompts.DescribeNeed(backgroundPrompts, _localizer, VisibleProfileName(serverDto))
                    is { } needMessage)
            {
                outcome = new BulkConnectOutcome(
                    BulkConnectOutcomeStatus.ConnectionFailed,
                    needMessage,
                    BackgroundPrompts.Diagnose(backgroundPrompts, needMessage));
                if (failureReport == ConnectFailureReport.Silent)
                {
                    failureReport = ConnectFailureReport.FailedTabOnly;
                }
            }

            // Rejecting a host key at the trust prompt, or cancelling the connection (a cancelled
            // Plink password prompt included), is an answer, not a fault: the failed tab says it,
            // and a modal on top would make the user dismiss their own choice.
            if (failureReport == ConnectFailureReport.Dialog
                && outcome.Status == BulkConnectOutcomeStatus.ConnectionFailed
                && IsHostKeyAnswerFailure(serverDto, outcome.Failure))
            {
                failureReport = ConnectFailureReport.FailedTabOnly;
            }

            bool connected = outcome.Status switch
            {
                BulkConnectOutcomeStatus.Success => true,
                BulkConnectOutcomeStatus.PreflightFailed => ReportConnectFailure(
                    failureReport,
                    serverDto,
                    sessionId,
                    originalId,
                    server,
                    outcome,
                    _localizer["ErrorPreflightTitle"],
                    outcome.ErrorMessage ?? _localizer["ErrorPreflightFailed"]),
                BulkConnectOutcomeStatus.ConnectionFailed => ReportConnectFailure(
                    failureReport,
                    serverDto,
                    sessionId,
                    originalId,
                    server,
                    outcome,
                    _localizer["ErrorConnectionTitle"],
                    outcome.ErrorMessage ?? _localizer["ErrorConnectionFailed"]),
                BulkConnectOutcomeStatus.Declined => ReportDeclinedConnect(serverDto),
                BulkConnectOutcomeStatus.Cancelled => false,
                BulkConnectOutcomeStatus.UnsupportedType => false,
                _ => false
            };

            if (failureOnStatusLine
                && outcome.Status is BulkConnectOutcomeStatus.PreflightFailed or BulkConnectOutcomeStatus.ConnectionFailed)
            {
                ReportScheduledFailure(server, outcome.ErrorMessage ?? _localizer["ErrorConnectionFailed"]);
            }

            // The connection that went ahead without the vault's password failed in turn, and its
            // own message ("connection refused", "authentication failed") replaced the vault's on
            // the status line. The vault failure is the cause, so it has the last word. The same
            // holds for the note that an unconfirmed session was not looked up at all.
            if (!connected && quietVaultFailure is not null
                && outcome.Status != BulkConnectOutcomeStatus.Declined)
            {
                StatusMessageRequested?.Invoke(quietVaultFailure);
            }

            return connected;
        }
        finally
        {
            if (holdsGuard)
            {
                _connectingServerIds.Remove(server.Id);
            }
        }
    }

    private void ReportScheduledFailure(ServerItemViewModel server, string message)
        => StatusMessageRequested?.Invoke(
            _localizer.Format("StatusScheduledConnectFailed", server.DisplayName, message));

    /// <summary>
    /// Fills a split or reconnected pane's connection copy with the passwords a tab connect would
    /// have found, asking nothing. The caller has passed the Windows Hello gate.
    /// </summary>
    /// <remarks>
    /// <see cref="ServerProfileDto.AllowCredentialPrompt"/> stays false: a pane adds no password
    /// question of its own. The lookup is not announced: the pane shows its own Connecting
    /// overlay, and nothing would replace the line once it is connected. A vault failure goes to the status line and is handed back, so the
    /// caller can say it again after the connect error.
    /// </remarks>
    internal async Task<PaneCredentials> PreparePaneCredentialsAsync(
        ServerProfileDto serverDto,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        // Before the lookup: an inherited user name is part of what the vault entry is found by.
        Core.Configuration.GroupDefaultsDto.ApplyInherited(serverDto, settings.GroupDefaults);

        string? vaultFailure = null;
        _ = await TryResolveExternalCredentialsAsync(
            serverDto,
            settings,
            cancellationToken,
            skipOnFailure: true,
            reportQuietly: message =>
            {
                vaultFailure = message;
                StatusMessageRequested?.Invoke(message);
            });

        SharedCredentialApplier.SharedCredentialPlan? sharedCredentials = null;
        if (_sharedCredentials is not null && SharedSessionIds.IsSharedProfile(serverDto))
        {
            sharedCredentials = await _sharedCredentials.ApplyAsync(
                serverDto,
                settings,
                allowPrompt: false,
                cancellationToken);
        }

        return new PaneCredentials(
            vaultFailure,
            result => sharedCredentials is null
                ? Task.CompletedTask
                : SettleSharedCredentialsAsync(sharedCredentials, PaneConnectOutcome(result)));
    }

    private static BulkConnectOutcome PaneConnectOutcome(ConnectionResult result)
        => result.Success
            ? new BulkConnectOutcome(
                BulkConnectOutcomeStatus.Success,
                null,
                Authenticated: result.Session is SshSessionResult or SftpSessionBundle,
                FallbackFrom: result.FallbackFrom)
            : new BulkConnectOutcome(
                BulkConnectOutcomeStatus.ConnectionFailed,
                result.ErrorMessage,
                result.Failure,
                FallbackFrom: result.FallbackFrom);

    /// <summary>
    /// Says on the status line that a connection was not made because the user declined the trust
    /// question. No modal: declining is a choice, not an error. A command too long to be listed
    /// was refused with its own error before any question, so it adds nothing.
    /// </summary>
    private bool ReportDeclinedConnect(ServerProfileDto serverDto)
    {
        if (!IsExternalCommandTooLong(serverDto))
        {
            StatusMessageRequested?.Invoke(
                _localizer.Format("StatusExecutionDeclined", VisibleProfileName(serverDto)));
        }

        return false;
    }

    /// <summary>
    /// Keeps or drops the shared passwords a connection used, from how it ended. One reading for
    /// the single connect and the batch, so the two cannot drift apart.
    /// </summary>
    internal static async Task SettleSharedCredentialsAsync(
        SharedCredentialApplier.SharedCredentialPlan plan,
        BulkConnectOutcome outcome)
    {
        bool succeeded = outcome.Status == BulkConnectOutcomeStatus.Success;
        try
        {
            await plan.SettleAsync(
                succeeded,
                outcome.Authenticated,
                outcome.Failure?.Code,
                outcome.Failure?.Stage == SessionFailureStage.SshGateway,
                outcome.FallbackFrom);
        }
        catch (Exception ex) when (succeeded && ex is not OperationCanceledException)
        {
            // The session is open: what fails here (a vault locked meanwhile, a store that
            // cannot be written) is not a failure of the connection, nor of the rest of a batch.
            Core.Logging.FileLogger.Warn(
                $"Shared session bookkeeping after a connection failed: {ex.GetType().Name}");
        }
    }

    internal async Task<bool> EnforceCredentialGuardAsync(
        ServerProfileDto server,
        AppSettings settings,
        RdpModeOverride rdpModeOverride,
        CancellationToken cancellationToken,
        bool showMessage)
    {
        // The mode no longer matters: the check covers embedded and external launches alike.
        if (!settings.RequireCredentialGuard
            || !string.Equals(server.ConnectionType, "RDP", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        CredentialGuardStatus credentialGuard =
            await _credentialGuardService.GetStatusAsync(cancellationToken);
        if (credentialGuard.State is CredentialGuardState.Active)
        {
            return true;
        }

        if (credentialGuard.State is CredentialGuardState.Indeterminate)
        {
            Core.Logging.FileLogger.Warn(
                _localizer.Format(
                    "LogCredentialGuardCheckFailed",
                    credentialGuard.FailureReason ?? "unknown error"));
        }

        Core.Logging.FileLogger.Warn(
            _localizer.Format(
                "LogEmbeddedCredentialGuardBlocked",
                Core.Logging.LogIdentity.Profile(server.InventoryProfileId)));
        if (showMessage)
        {
            _dialogService.ShowError(
                _localizer["ErrorConnectionTitle"],
                _localizer["ErrorEmbeddedCredentialGuardRequired"]);
        }

        return false;
    }

    internal async Task<BulkConnectOutcome> RunConnectionPipelineAsync(
        ServerProfileDto serverDto,
        AppSettings settings,
        string sessionId,
        string originalId,
        ServerItemViewModel server,
        CancellationToken cancellationToken,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
    {
        var preflight = _connectionService.RunPreflight(serverDto, settings);
        if (!preflight.Success)
        {
            server.ConnectionState = "Error";
            RefreshPropertiesSummary();
            string preflightMessage = TunnelFailureMessageResolver.ResolvePreflightMessage(preflight, _localizer);
            return new BulkConnectOutcome(
                BulkConnectOutcomeStatus.PreflightFailed,
                preflightMessage,
                string.Equals(serverDto.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
                    ? SshSessionDiagnosticFactory.FromPreflight(preflight, preflightMessage)
                    : null);
        }

        // Through AdoptSessionIdentity: the profile this connection belongs to is recorded here,
        // where it is still known, instead of being read back out of the key's text later.
        serverDto.AdoptSessionIdentity(sessionId);
        var sessionStartFired = false;
        CancellationTokenSource? sessionStartCts = null;
        var lifecycleHandedOff = false;

        try
        {
            _connectionSm.TryTransition(sessionId, Core.Models.ConnectionState.Initializing);
            ConnectionResult result;

            switch (serverDto.ConnectionType?.ToUpperInvariant())
            {
                case "RDP":
                    result = await _connectionService.ConnectRdpAsync(
                        serverDto, settings, cancellationToken, rdpModeOverride);
                    break;

                case "SSH":
                    CancellationToken sshCancellationToken = cancellationToken;
                    if (!string.Equals(serverDto.SshMode, "External", StringComparison.OrdinalIgnoreCase))
                    {
                        sessionStartCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        sessionStartFired = true;
                        SessionStarting?.Invoke(sessionId, originalId, server.DisplayName,
                            "SSH", serverDto, settings, sessionStartCts);
                        sshCancellationToken = sessionStartCts.Token;
                    }

                    result = await _connectionService.ConnectSshAsync(
                        serverDto, settings, sshCancellationToken);
                    break;

                case "SFTP":
                    result = await _connectionService.ConnectSftpAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "FTP":
                    result = await _connectionService.ConnectFtpAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "LOCAL":
                    result = await _connectionService.ConnectLocalShellAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "WINRM":
                    result = await _connectionService.ConnectWinRmAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "CITRIX":
                    result = await _connectionService.ConnectCitrixAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "VNC":
                    result = await _connectionService.ConnectVncAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "WEB":
                    result = await _connectionService.ConnectWebAsync(
                        serverDto, settings, cancellationToken);
                    break;

                case "TELNET":
                    result = await _connectionService.ConnectTelnetAsync(
                        serverDto, settings, cancellationToken);
                    break;

                default:
                    var unsupportedMessage = _localizer.Format(
                        "ErrorUnsupportedConnectionType",
                        serverDto.ConnectionType ?? "");
                    _connectionSm.SetError(sessionId, unsupportedMessage);
                    server.ConnectionState = "Error";
                    RefreshPropertiesSummary();
                    return new BulkConnectOutcome(
                        BulkConnectOutcomeStatus.UnsupportedType,
                        unsupportedMessage);
            }

            if (result.Success
                && sessionStartCts is { IsCancellationRequested: true }
                && !cancellationToken.IsCancellationRequested)
            {
                // The SSH placeholder alone was closed or cancelled while the handshake finished:
                // the session is closed rather than handed to a tab nobody is waiting for. A
                // cancelled caller keeps what already connected; if its tab is gone too, the
                // coordinator discards the session on arrival.
                SessionCoordinator.SafeDisposeSessionResult(result.Session);
                throw new OperationCanceledException(sessionStartCts.Token);
            }

            if (result.Success)
            {
                SessionReady?.Invoke(
                    sessionId,
                    originalId,
                    server.DisplayName,
                    serverDto.ConnectionType,
                    result.Session,
                    rdpModeOverride,
                    result.ExternalClientExited);
                lifecycleHandedOff = result.Session is not null;
                return new BulkConnectOutcome(
                    BulkConnectOutcomeStatus.Success,
                    null,
                    Authenticated: result.Session is SshSessionResult or SftpSessionBundle,
                    FallbackFrom: result.FallbackFrom);
            }

            if (result.Declined)
            {
                // A choice, not a failure: the row keeps the state it had (the finally block
                // tears down the attempt's own state) and no error is raised.
                if (sessionStartFired)
                {
                    SessionStartFailed?.Invoke(sessionId);
                }

                return new BulkConnectOutcome(BulkConnectOutcomeStatus.Declined, result.ErrorMessage);
            }

            server.ConnectionState = "Error";
            RefreshPropertiesSummary();
            if (sessionStartFired)
            {
                SessionStartFailed?.Invoke(sessionId);
            }

            return new BulkConnectOutcome(
                BulkConnectOutcomeStatus.ConnectionFailed,
                result.ErrorMessage ?? _localizer["ErrorConnectionFailed"],
                result.Failure,
                FallbackFrom: result.FallbackFrom);
        }
        catch (OperationCanceledException)
        {
            if (sessionStartFired)
            {
                SessionStartFailed?.Invoke(sessionId);
            }

            return new BulkConnectOutcome(BulkConnectOutcomeStatus.Cancelled, null);
        }
        catch (Exception ex)
        {
            var failure = Ssh.FailureClassifier.Classify(ex);
            if (sessionStartFired)
            {
                SessionStartFailed?.Invoke(sessionId);
            }

            _connectionSm.SetError(sessionId, failure.Message);
            server.ConnectionState = "Error";
            RefreshPropertiesSummary();
            return new BulkConnectOutcome(
                BulkConnectOutcomeStatus.ConnectionFailed,
                failure.Message,
                string.Equals(serverDto.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
                    ? SshSessionDiagnosticFactory.FromClassifiedFailure(failure)
                    : null);
        }
        finally
        {
            sessionStartCts?.Dispose();

            // SessionReady is raised synchronously, so anything still stored for this session was
            // never shown (cancelled placeholder, discarded or failed materialization): drop it.
            _connectionService.TakeConnectWarning(sessionId);
            serverDto.Id = originalId;
            if (!lifecycleHandedOff)
            {
                _connectionSm.Teardown(sessionId);
            }
        }
    }

    /// <summary>
    /// The inventory profile behind each SSH connection copy, taken at the read that produced the
    /// copy. Keyed by the copy and held weakly, so it lives exactly as long as the connection.
    /// </summary>
    /// <remarks>
    /// The <see cref="SessionStarting"/> event keeps its shape: it carries the connection copy, and
    /// this table carries what the copy no longer shows once the vault has written onto it.
    /// </remarks>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ServerProfileDto, ServerProfileDto> _inventoryProfiles = new();

    /// <summary>Notes the inventory profile a connection copy was read as, for SSH profiles.</summary>
    internal void RememberInventoryProfile(ServerProfileDto connectionCopy, ServerProfileDto inventoryProfile)
    {
        ArgumentNullException.ThrowIfNull(connectionCopy);
        ArgumentNullException.ThrowIfNull(inventoryProfile);
        if (string.Equals(connectionCopy.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase))
        {
            _inventoryProfiles.AddOrUpdate(connectionCopy, inventoryProfile);
        }
    }

    /// <summary>The inventory profile a connection copy was read as, or null when none was noted.</summary>
    internal ServerProfileDto? InventoryProfileOf(ServerProfileDto connectionCopy) =>
        _inventoryProfiles.TryGetValue(connectionCopy, out ServerProfileDto? inventory) ? inventory : null;

    internal static CredentialTarget? GetCredentialTarget(ServerProfileDto dto)
    {
        var connType = dto.ConnectionType?.ToUpperInvariant();

        // A profile that signs in with a key still gets the vault's password, as optional: the
        // SSH.NET path sends the key and the password together (SshHandler), so the password is
        // what signs in on a server that wants both or refuses the key. Leaving key profiles out
        // removed that fallback; reporting their misses warned on every connect of a profile
        // whose key alone was enough.
        if (connType is "SSH" or "SFTP" && string.IsNullOrEmpty(dto.SshPasswordEncrypted))
        {
            return new CredentialTarget(
                dto.SshPort, dto.SshUsername,
                encrypted => dto.SshPasswordEncrypted = encrypted,
                username => { if (string.IsNullOrEmpty(dto.SshUsername)) dto.SshUsername = username; },
                PasswordOptional: !string.IsNullOrWhiteSpace(dto.SshKeyPath)
                    || Dialogs.ServerDialogViewModel.SshModeTakesNoPassword(connType, dto.SshMode));
        }

        if (connType is "RDP" && string.IsNullOrEmpty(dto.RdpPasswordEncrypted))
        {
            return new CredentialTarget(
                dto.RemotePort, dto.RdpUsername,
                encrypted => dto.RdpPasswordEncrypted = encrypted,
                username => { if (string.IsNullOrEmpty(dto.RdpUsername)) dto.RdpUsername = username; });
        }

        if (connType is "WINRM"
            && dto.WinRmIdentityMode == Core.Configuration.WinRmIdentityMode.Credential
            && string.IsNullOrEmpty(dto.WinRmPasswordEncrypted))
        {
            return new CredentialTarget(
                dto.WinRmPort, dto.WinRmUsername,
                encrypted => dto.WinRmPasswordEncrypted = encrypted,
                username => { if (string.IsNullOrEmpty(dto.WinRmUsername)) dto.WinRmUsername = username; });
        }

        if (connType is "FTP" && string.IsNullOrEmpty(dto.FtpPasswordEncrypted))
        {
            return new CredentialTarget(
                dto.FtpPort, dto.FtpUsername,
                encrypted => dto.FtpPasswordEncrypted = encrypted,
                username => { if (string.IsNullOrEmpty(dto.FtpUsername)) dto.FtpUsername = username; });
        }

        if (connType is "VNC" && string.IsNullOrEmpty(dto.VncPassword))
        {
            // VncPassword is DPAPI-encrypted despite the name; VNC has no username field.
            return new CredentialTarget(
                dto.VncPort, null,
                encrypted => dto.VncPassword = encrypted,
                _ => { });
        }

        // A web console only uses an account to answer the browser's sign-in prompt, which it
        // does when the profile names a user. Without one the console signs in through a form in
        // the page, which is never filled, and asking the provider would only unlock a vault for
        // nothing on every visit.
        if (connType is "WEB"
            && !string.IsNullOrWhiteSpace(dto.WebUsername)
            && string.IsNullOrEmpty(dto.WebPasswordEncrypted))
        {
            return new CredentialTarget(
                dto.WebPort, dto.WebUsername,
                encrypted => dto.WebPasswordEncrypted = encrypted,
                _ => { });
        }

        return null;
    }

    /// <param name="PasswordOptional">
    /// Whether the connection can go ahead without this password (an SSH key, or an SSH client
    /// that cannot be given one), so that a vault that has none is not a failure to report.
    /// </param>
    internal readonly record struct CredentialTarget(
        int Port,
        string? Username,
        Action<string> SetPassword,
        Action<string> SetUsernameIfEmpty,
        bool PasswordOptional = false);

    /// <summary>
    /// Enforces the optional Windows Hello gate before any stored credentials are used.
    /// Returns true to allow the connect, false to abort it. Fail-closed: when the gate is
    /// enabled but Hello is unavailable / not enrolled, the connect is blocked. A successful
    /// verification is remembered for <see cref="AppSettings.WindowsHelloGraceMinutes"/>
    /// minutes (in-memory) so the user is not prompted on every connect.
    /// </summary>
    internal async Task<bool> EnsureWindowsHelloAsync(AppSettings settings, CancellationToken ct)
    {
        if (!settings.RequireWindowsHelloOnConnect)
        {
            return true;
        }

        // Grace window: a recent successful verification still counts. 0 minutes = always re-verify.
        if (_lastWindowsHelloVerifiedAt is { } last
            && DateTimeOffset.UtcNow - last < TimeSpan.FromMinutes(settings.WindowsHelloGraceMinutes))
        {
            return true;
        }

        if (!await _windowsHelloService.IsAvailableAsync().ConfigureAwait(true))
        {
            Core.Logging.FileLogger.Warn(
                "Windows Hello required but unavailable or not enrolled; blocking connect.");
            StatusMessageRequested?.Invoke(_localizer["ErrorWindowsHelloUnavailable"]);
            return false;
        }

        try
        {
            bool verified = await _windowsHelloService
                .VerifyAsync(_localizer["WindowsHelloVerifyReason"], ct)
                .ConfigureAwait(true);

            if (verified)
            {
                _lastWindowsHelloVerifiedAt = DateTimeOffset.UtcNow;
                return true;
            }

            StatusMessageRequested?.Invoke(_localizer["WarnWindowsHelloFailed"]);
            return false;
        }
        catch (OperationCanceledException)
        {
            // Clean abort via the status-text channel (no modal, no crash).
            StatusMessageRequested?.Invoke(_localizer["WarnWindowsHelloCancelled"]);
            return false;
        }
    }

    /// <summary>
    /// If the external credential provider is enabled and the server has no stored
    /// password for its connection type, executes the configured command to retrieve
    /// the password and injects it (DPAPI-encrypted) into the DTO. This allows all
    /// downstream code to work unchanged.
    /// </summary>
    /// <param name="skipOnFailure">
    /// Whether a failure is reported without a dialog and the server skipped (true returned).
    /// </param>
    /// <param name="reportQuietly">
    /// Where a failure that shows no dialog is still said, without a modal: the status line of a
    /// single connect. A restore and the failed tab's Reconnect button take this path, and with
    /// nothing said there a vault that timed out or held no entry looked like a server refusing
    /// the login. Null in a bulk connect, whose summary counts the skipped servers.
    /// </param>
    /// <param name="announceLookup">
    /// Whether the status line says the vault is being read while the command runs, which can
    /// take a few seconds for a database unlock with nothing else on screen moving.
    /// </param>
    internal async Task<bool> TryResolveExternalCredentialsAsync(
        ServerProfileDto serverDto,
        AppSettings settings,
        CancellationToken ct,
        bool skipOnFailure,
        Action<string>? reportQuietly = null,
        bool announceLookup = false)
    {
        if (!settings.UseExternalCredentialProvider)
        {
            return false;
        }

        // An imported profile names its own host, gateway and entry: until the user has confirmed
        // it, nothing is looked up for it, under any name. It goes on to the ordinary password
        // handling. Only an interactive connect says so; the quiet paths (restore, reconnect,
        // bulk connect) stay silent.
        if (!serverDto.CredentialLookupConfirmed && !SharedSessionIds.IsSharedProfile(serverDto))
        {
            // A protocol with no lookup has nothing to confirm and no menu action to clear a
            // note: stay silent. Nothing is sent to the provider either way.
            if (!CredentialLookupConfirmation.ProtocolHasLookup(serverDto.ConnectionType))
            {
                return false;
            }

            if (!skipOnFailure)
            {
                // Through the quiet-report channel when there is one, so a connection that then
                // fails or asks for a password does not leave the reason behind its own message.
                string reason = _localizer.Format("StatusCredentialLookupUnconfirmed", serverDto.DisplayName);
                if (reportQuietly is not null)
                {
                    reportQuietly(reason);
                }
                else
                {
                    StatusMessageRequested?.Invoke(reason);
                }
            }

            return false;
        }

        var provider = _credentialProviderFactory.Create(settings);

        if (!provider.IsAvailable)
        {
            return false;
        }

        var credTarget = GetCredentialTarget(serverDto);
        if (credTarget is null)
        {
            return false;
        }

        // A key profile asks the vault for a password it may not need: the key signs in, and the
        // password is a fallback for a server that also wants one or refuses the key. Its failure
        // is logged and never reported, and never skips the server.
        bool passwordOptional = credTarget.Value.PasswordOptional;

        try
        {
            var vaultTitle = CredentialLookupTitle(serverDto);

            if (announceLookup)
            {
                StatusMessageRequested?.Invoke(
                    _localizer.Format("StatusCredentialProviderLookup", serverDto.DisplayName));
            }

            var credential = await provider.GetCredentialAsync(
                serverDto.RemoteServer, credTarget.Value.Port,
                credTarget.Value.Username, vaultTitle, ct);

            if (credential is null)
            {
                Core.Logging.FileLogger.Warn(
                    $"External credential provider returned no result for {Core.Logging.LogIdentity.Profile(serverDto.InventoryProfileId)}");
                if (passwordOptional)
                {
                    return false;
                }

                string noResult = _localizer.Format("WarnCredentialProviderNoResult", serverDto.DisplayName);
                if (skipOnFailure)
                {
                    reportQuietly?.Invoke(noResult);
                    return true;
                }

                _dialogService.ShowWarning(_localizer["ErrorConnectionTitle"], noResult);
                return false;
            }

            var encrypted = CredentialProtector.Protect(credential.Password);
            credTarget.Value.SetPassword(encrypted);

            if (!string.IsNullOrEmpty(credential.Username))
            {
                credTarget.Value.SetUsernameIfEmpty(credential.Username);
            }

            Core.Logging.FileLogger.Info(
                $"External credential provider resolved password for {Core.Logging.LogIdentity.Profile(serverDto.InventoryProfileId)}");
            return false;
        }
        catch (OperationCanceledException)
        {
            // Propagate cancellation. The provider's own timeout is not one: it arrives below as a
            // CredentialProviderTimeoutException.
            throw;
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"External credential provider failed for {Core.Logging.LogIdentity.Profile(serverDto.InventoryProfileId)}", ex);
            if (passwordOptional)
            {
                return false;
            }

            string failure = DescribeCredentialProviderFailure(ex, serverDto.DisplayName, settings);
            if (skipOnFailure)
            {
                reportQuietly?.Invoke(failure);
                return true;
            }

            _dialogService.ShowError(_localizer["ErrorConnectionTitle"], failure);
            return false;
        }
    }

    /// <summary>The message a failed external credential lookup is reported with.</summary>
    internal string DescribeCredentialProviderFailure(Exception failure, string displayName, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(settings);

        return failure switch
        {
            CredentialProviderTimeoutException =>
                _localizer.Format("ErrorCredentialProviderTimeout", displayName, settings.CredentialProviderTimeoutMs),
            CredentialProviderLaunchException launch =>
                _localizer.Format("ErrorCredentialProviderNotFound", launch.Executable),
            CredentialProviderArgumentException argument => DescribeRefusedArgument(_localizer, argument),
            _ => _localizer.Format("ErrorCredentialProviderFailed", failure.Message),
        };
    }

    /// <summary>The status line a failed SSH key command is reported with, never the exception's own text.</summary>
    internal static string DescribeSshKeyCommandFailure(Exception failure, LocalizationManager localizer, string? targetHost)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(localizer);

        return SshDialogFailureText.Describe(failure, localizer, targetHost);
    }

    /// <summary>Tells the user which value the credential command refused and what to change.</summary>
    internal static string DescribeRefusedArgument(LocalizationManager localizer, CredentialProviderArgumentException failure)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(failure);

        string key = failure.Rejection.Reason == ArgumentRejection.LeadingDash
            ? "ErrorCredentialProviderArgumentLeadingDash"
            : "ErrorCredentialProviderArgumentNeedsQuotes";
        return localizer.Format(key, failure.Rejection.Token);
    }

    /// <summary>
    /// The entry name the external credential provider looks the password up by.
    /// </summary>
    /// <remarks>
    /// A shared profile is looked up by its host. Its display name and its host both come from a
    /// file other people edit, so a lookup by name would hand the vault entry of one machine to a
    /// session that names it and points at another. Keyed by host, a vault entry only ever reaches
    /// the host it is filed under, the rule the remembered shared passwords follow too.
    /// </remarks>
    internal static string CredentialLookupTitle(ServerProfileDto serverDto)
    {
        ArgumentNullException.ThrowIfNull(serverDto);

        if (SharedSessionIds.IsSharedProfile(serverDto))
        {
            return serverDto.RemoteServer;
        }

        return CredentialLookupPolicy.NameBasedTitle(serverDto);
    }

    private bool ShowConnectionError(string title, string message)
    {
        _dialogService.ShowError(title, message);
        return false;
    }

    /// <summary>
    /// Whether an SSH or SFTP attempt ended because the user rejected, or cancelled, the host key
    /// question. Keyed on the message key rather than the numeric code, which other protocols
    /// reuse for unrelated failures.
    /// </summary>
    private static bool IsHostKeyAnswerFailure(ServerProfileDto serverDto, SessionDiagnostic? failure) =>
        failure is not null
        && (string.Equals(serverDto.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            || string.Equals(serverDto.ConnectionType, "SFTP", StringComparison.OrdinalIgnoreCase))
        && (string.Equals(failure.MessageKey, SshLocalizationKeys.ErrorHostKeyMismatch, StringComparison.Ordinal)
            || string.Equals(failure.MessageKey, SshLocalizationKeys.ErrorSshCancelled, StringComparison.Ordinal));

    private bool ReportConnectFailure(
        ConnectFailureReport failureReport,
        ServerProfileDto serverDto,
        string sessionId,
        string originalId,
        ServerItemViewModel server,
        BulkConnectOutcome outcome,
        string title,
        string message)
    {
        if (failureReport == ConnectFailureReport.Silent)
        {
            // Not final: an automatic reconnect chain reports once, on its last attempt. Only the
            // failure kind is logged (stage, message key, code): the message carries the host.
            SessionDiagnostic? failure = outcome.Failure;
            Core.Logging.FileLogger.Info(
                $"ConnectAsync: attempt failed, not reported yet (a later attempt or the end of the chain reports it): " +
                $"status={outcome.Status} stage={failure?.Stage.ToString() ?? "none"} " +
                $"key={failure?.MessageKey ?? "none"} code={failure?.Code?.ToString() ?? "none"}");
            return false;
        }

        PublishFailedSession(serverDto, sessionId, originalId, server, outcome);
        return failureReport == ConnectFailureReport.Dialog
            ? ShowConnectionError(title, message)
            : false;
    }

    private void PublishFailedSession(
        ServerProfileDto serverDto,
        string sessionId,
        string originalId,
        ServerItemViewModel server,
        BulkConnectOutcome outcome)
    {
        if (outcome.Failure is null)
        {
            return;
        }

        SessionFailed?.Invoke(
            sessionId,
            originalId,
            server.DisplayName,
            serverDto.ConnectionType,
            outcome.ErrorMessage ?? _localizer["ErrorConnectionFailed"],
            outcome.Failure);
    }

    [RelayCommand]
    private async Task AddServerAsync(ServerDialogSeed? seed, CancellationToken cancellationToken)
    {
        var dialogVm = new ServerDialogViewModel
        {
            DialogTitle = _localizer["DialogTitleAddServer"],
            Group = seed?.GroupName ?? string.Empty,
            SelectedProjectId = seed?.ProjectId ?? string.Empty
        };

        var settings = await _configManager.LoadSettingsAsync();
        dialogVm.SshMode = settings.SshDefaultMode;

        // The RDP default was offered in Settings, badged "applies to connections opened after
        // Save", and read by nothing: every new RDP session started as Embedded.
        dialogVm.RdpMode = settings.RdpDefaultMode;
        PopulateServerDialogOptions(dialogVm, settings);
        dialogVm.Settings = settings;

        // Reset dirty state after initialization (gateway pre-selection is not a user change)
        dialogVm.IsDirty = false;

        var result = await _dialogService.ShowServerDialogAsync(dialogVm);

        if (result is not { Saved: true })
        {
            return;
        }

        settings = await RereadSettingsAfterDialogAsync();

        // Persist the selected gateway as last-used for future Add Server dialogs
        var savedGatewayId = result.Server.SshGatewayId;
        if (!string.Equals(settings.LastUsedGatewayId, savedGatewayId, StringComparison.Ordinal))
        {
            await _configManager.MergeSettingAsync(s => s.LastUsedGatewayId = savedGatewayId);
        }

        result.Server.Id = Guid.NewGuid().ToString();
        result.Server.Origin = ProfileOrigin.Manual;
        await _configManager.MutateServersAsync(servers =>
        {
            servers.Add(result.Server);
            return result.Server;
        });

        _allServers.Add(ServerItemViewModel.FromDto(
            result.Server,
            ResolveProject(BuildProjectMap(settings), result.Server.ProjectId),
            _connectionSm.GetState(result.Server.Id).ToString(),
            SessionGatewayContext.FromSettings(settings),
            _localizer));
        RebuildHealthServerIndex();

        RefreshLookupCollections(settings);
        RebuildStableTreeProjection();
        ApplyFilter(result.Server.Id);
        OnPropertyChanged(nameof(Servers));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private async Task SaveAdHocAsProfileAsync(ServerProfileDto? template, CancellationToken cancellationToken)
    {
        if (template is null)
        {
            return;
        }

        // Saving through the Add dialog, where the user sees the name and the host, is what
        // confirms the new profile. A typed ad hoc template carries nothing the execution gate
        // counts, so it is confirmed and the dialog writes that value back. A template that does
        // carry a program, an ICA file or post-connect commands keeps its flag, and the dialog
        // shows the notice for it.
        var dialogVm = ServerDialogViewModel.FromDto(template);
        dialogVm.ExecutionConfirmed = template.ExecutionConfirmed
            || !(ProfileExecutionTrust.CarriesLocalExecutionPayload(template)
                || ProfileExecutionTrust.CarriesPostConnectPayload(template));
        dialogVm.DialogTitle = _localizer["DialogTitleAddServer"];
        dialogVm.IsEditMode = false;
        dialogVm.Origin = ProfileOrigin.Manual;

        var settings = await _configManager.LoadSettingsAsync();
        PopulateServerDialogOptions(dialogVm, settings);
        dialogVm.Settings = settings;

        // Reset dirty state after initialization so saving is an explicit user choice.
        dialogVm.IsDirty = false;

        var result = await _dialogService.ShowServerDialogAsync(dialogVm);

        if (result is not { Saved: true })
        {
            return;
        }

        settings = await RereadSettingsAfterDialogAsync();

        var savedGatewayId = result.Server.SshGatewayId;
        if (!string.Equals(settings.LastUsedGatewayId, savedGatewayId, StringComparison.Ordinal))
        {
            await _configManager.MergeSettingAsync(s => s.LastUsedGatewayId = savedGatewayId);
        }

        result.Server.Id = Guid.NewGuid().ToString();
        result.Server.Origin = ProfileOrigin.Manual;
        await _configManager.MutateServersAsync(servers =>
        {
            servers.Add(result.Server);
            return result.Server;
        });

        _allServers.Add(ServerItemViewModel.FromDto(
            result.Server,
            ResolveProject(BuildProjectMap(settings), result.Server.ProjectId),
            _connectionSm.GetState(result.Server.Id).ToString(),
            SessionGatewayContext.FromSettings(settings),
            _localizer));
        RebuildHealthServerIndex();

        RefreshLookupCollections(settings);
        RebuildStableTreeProjection();
        ApplyFilter(result.Server.Id);
        OnPropertyChanged(nameof(Servers));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private async Task EditServerAsync(ServerItemViewModel? server, CancellationToken cancellationToken)
    {
        if (server is null || !EnsureNoSharedRows([server]))
        {
            return;
        }

        if (string.Equals(_propertiesEdit?.ServerId, server.Id, StringComparison.Ordinal))
        {
            await ResolveDetachedPropertiesEditAsync(DetachPropertiesEdit()!);
        }

        var servers = await _configManager.LoadServersAsync();
        var serverDto = servers.FirstOrDefault(
            s => string.Equals(s.Id, server.Id, StringComparison.Ordinal));

        if (serverDto is null)
        {
            // A shared session is edited in MobaXterm, in the file it comes from: said so rather
            // than doing nothing, which reads as a broken button.
            if (SharedSessionIds.IsShared(server.Id))
            {
                StatusMessageRequested?.Invoke(_localizer["StatusSharedSessionReadOnly"]);
            }

            return;
        }

        // Tools use a simplified edit flow (name + host) instead of the full ServerDialog
        if (ConnectionTypeCatalog.IsToolConnectionType(serverDto.ConnectionType))
        {
            var newName = await _dialogService.ShowInputAsync(
                _localizer["AddToolDialogTitle"],
                _localizer["AddToolDialogName"],
                serverDto.DisplayName);
            if (string.IsNullOrWhiteSpace(newName)) return;

            var newHost = await _dialogService.ShowInputAsync(
                _localizer["AddToolDialogTitle"],
                _localizer["AddToolDialogHost"],
                serverDto.RemoteServer ?? "");

            // Null is a cancel; an empty answer confirmed with OK still clears the host.
            if (newHost is null) return;

            string updatedName = newName.Trim();
            string updatedHost = newHost.Trim();
            bool updated = await _configManager.MutateServersAsync(inventory =>
            {
                ServerProfileDto? persisted = inventory.FirstOrDefault(
                    candidate => string.Equals(candidate.Id, serverDto.Id, StringComparison.Ordinal));
                if (persisted is null)
                {
                    return false;
                }

                persisted.DisplayName = updatedName;
                persisted.RemoteServer = updatedHost;
                return true;
            });

            if (!updated)
            {
                return;
            }

            server.DisplayName = updatedName;
            server.RemoteServer = updatedHost;
            ResortStableTreeProjection();
            ApplyFilter(server.Id);
            return;
        }

        var dialogVm = ServerDialogViewModel.FromDto(serverDto);
        dialogVm.DialogTitle = _localizer["DialogTitleEditServer"];

        var settings = await _configManager.LoadSettingsAsync();
        PopulateServerDialogOptions(dialogVm, settings);
        dialogVm.Settings = settings;

        var result = await _dialogService.ShowServerDialogAsync(dialogVm);

        if (result is not { Saved: true })
        {
            return;
        }

        result.Server.Id = serverDto.Id;

        settings = await RereadSettingsAfterDialogAsync();

        // Persist the selected gateway as last-used for future Add Server dialogs
        var savedGatewayId = result.Server.SshGatewayId;
        if (!string.Equals(settings.LastUsedGatewayId, savedGatewayId, StringComparison.Ordinal))
        {
            await _configManager.MergeSettingAsync(s => s.LastUsedGatewayId = savedGatewayId);
        }

        bool saved = await _configManager.MutateServersAsync(inventory =>
        {
            int index = inventory.FindIndex(
                candidate => string.Equals(candidate.Id, serverDto.Id, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            inventory[index] = result.Server;
            return true;
        });

        if (!saved)
        {
            return;
        }

        ApplyEditedProfile(server, result.Server, settings, server.Id);
    }

    /// <summary>
    /// Brings a row and the tree up to date with a profile that has just been written: the row
    /// takes the stored values, the lookups are rebuilt, and the tree regroups.
    /// </summary>
    /// <param name="server">The row of the edited profile.</param>
    /// <param name="profile">The profile as written.</param>
    /// <param name="settings">The settings the row's project and gateway are resolved against.</param>
    /// <param name="preferredSelectedServerId">The session to keep selected, or null to leave the selection alone.</param>
    private void ApplyEditedProfile(
        ServerItemViewModel server,
        ServerProfileDto profile,
        AppSettings settings,
        string? preferredSelectedServerId)
    {
        server.UpdateFromDto(
            profile,
            ResolveProject(BuildProjectMap(settings), profile.ProjectId),
            SessionGatewayContext.FromSettings(settings),
            _localizer);

        RefreshLookupCollections(settings);
        RebuildStableTreeProjection();
        ApplyFilter(preferredSelectedServerId);
    }

    internal async Task<bool> EditServerByIdAsync(string serverId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);

        // A shared session is in the tree now, so it is answered before its row is found.
        if (SharedSessionIds.IsShared(serverId))
        {
            StatusMessageRequested?.Invoke(_localizer["StatusSharedSessionReadOnly"]);
            return true;
        }

        var server = _allServers.FirstOrDefault(
            candidate => string.Equals(candidate.Id, serverId, StringComparison.Ordinal));

        if (server is null)
        {
            // The disconnect overlay's "Edit profile" on a shared session: answered, not ignored.
            if (SharedSessionIds.IsShared(serverId))
            {
                StatusMessageRequested?.Invoke(_localizer["StatusSharedSessionReadOnly"]);
                return true;
            }

            return false;
        }

        await EditServerAsync(server, cancellationToken);
        return true;
    }

    [RelayCommand]
    private async Task DeleteServerAsync(ServerItemViewModel? server, CancellationToken cancellationToken)
    {
        if (server is null || !EnsureNoSharedRows([server]))
        {
            return;
        }

        // A tool entry is not a connection profile, and the menu item that gets here says
        // "Remove", not "Delete". Asking whether to delete a session names something the user
        // did not click and cannot see, which reads as having hit the wrong entry.
        bool isTool = ConnectionTypeCatalog.IsToolConnectionType(server.ConnectionType);
        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer[isTool ? "DialogTitleRemoveTool" : "DialogTitleDeleteServer"],
            _localizer.Format(
                isTool ? "ConfirmRemoveTool" : "ConfirmDeleteServer",
                server.DisplayName),
            "danger",
            _localizer[isTool ? "TreeCtxRemoveTool" : "BtnDelete"],
            _localizer["BtnCancel"]);

        if (!confirmed)
        {
            return;
        }

        await DeleteServersCoreAsync([server], cancellationToken);
    }

    [RelayCommand]
    private async Task DuplicateServerAsync(ServerItemViewModel? server, CancellationToken cancellationToken)
    {
        if (server is null || !EnsureNoSharedRows([server]))
        {
            return;
        }

        await DuplicateServersCoreAsync([server], cancellationToken);
    }

    [RelayCommand]
    private async Task MoveToProjectAsync(ServerMoveToProjectRequest? request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return;
        }

        await MoveServerToProjectCoreAsync(request.Server, request.ProjectId, cancellationToken);
    }

    [RelayCommand]
    private async Task MoveToGroupAsync(ServerMoveToGroupRequest? request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return;
        }

        await MoveServerToGroupCoreAsync(request.Server, request.GroupName, cancellationToken);
    }

    /// <summary>
    /// Moves a server to the specified project, persists the change, and refreshes
    /// the filtered tree in place without rebuilding the backing view-model
    /// instances. No-op when the server is already in the target project. The
    /// caller is responsible for any status text surfaced after a successful move.
    /// </summary>
    /// <param name="server">The server view model being moved.</param>
    /// <param name="targetProjectId">Destination project identifier (null or whitespace = no project).</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns><c>true</c> if the server was moved and the model rebuilt; <c>false</c> otherwise.</returns>
    public async Task<bool> MoveServerToProjectAsync(
        ServerItemViewModel server,
        string? targetProjectId,
        CancellationToken cancellationToken = default)
    {
        return await MoveServerToProjectCoreAsync(server, targetProjectId, cancellationToken);
    }

    /// <summary>
    /// Moves a server to the specified group (folder path), persists the change,
    /// and refreshes the filtered tree in place without rebuilding the backing
    /// <see cref="ServerItemViewModel"/> instances. No-op when the server is
    /// already in the target group (case-insensitive). The caller is responsible
    /// for any status text surfaced after a successful move.
    /// </summary>
    /// <param name="server">The server view model being moved.</param>
    /// <param name="targetGroup">Destination folder path (null or whitespace = root).</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns><c>true</c> if the server was moved and the model rebuilt; <c>false</c> otherwise.</returns>
    public async Task<bool> MoveServerToGroupAsync(
        ServerItemViewModel server,
        string? targetGroup,
        CancellationToken cancellationToken = default)
    {
        return await MoveServerToGroupCoreAsync(server, targetGroup, cancellationToken);
    }

    [RelayCommand]
    private void CopyHostname(ServerItemViewModel? server)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        Clipboard.SetText(server.RemoteServer);
        StatusMessageRequested?.Invoke(
            _localizer.Format("StatusCopiedToClipboard", server.RemoteServer));
    }

    [RelayCommand]
    private void CopyUsername(ServerItemViewModel? server)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.Username))
        {
            return;
        }

        Clipboard.SetText(server.Username);
        StatusMessageRequested?.Invoke(
            _localizer.Format("StatusCopiedToClipboard", server.Username));
    }

    [RelayCommand]
    private void CopyAddress(ServerItemViewModel? server)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        var address = BuildAddress(server);
        Clipboard.SetText(address);
        StatusMessageRequested?.Invoke(
            _localizer.Format("StatusCopiedToClipboard", address));
    }

    [RelayCommand]
    private void CopySshCommand(ServerItemViewModel? server)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        var command = BuildSshCommand(server);
        Clipboard.SetText(command);
        StatusMessageRequested?.Invoke(
            _localizer.Format("StatusCopiedToClipboard", command));
    }

    [RelayCommand]
    private async Task DeploySshPublicKeyAsync(ServerItemViewModel? server)
    {
        if (server is null
            || !string.Equals(server.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        try
        {
            var settings = await _configManager.LoadSettingsAsync().ConfigureAwait(true);
            var targetDto = await _profileLookup.FindAsync(server.Id).ConfigureAwait(true);
            if (targetDto is null)
            {
                return;
            }

            settings = _profileLookup.EffectiveSettingsFor(targetDto, settings);

            var loadedKeys = await Task.Run(() =>
                SshAgentInspector.ListLoadedKeys(SshAgentRegistry.CreateDefault(settings.SshAgentPreference)))
                .ConfigureAwait(true);

            var choices = new List<string> { _localizer["TreeCtxDeploySshKeyBrowsePubFile"] };
            foreach (var key in loadedKeys)
            {
                choices.Add(string.IsNullOrWhiteSpace(key.Comment)
                    ? $"{key.AgentName}: {key.KeyType} ({key.Fingerprint})"
                    : $"{key.AgentName}: {key.KeyType} - {key.Comment} ({key.Fingerprint})");
            }

            string? publicKeyLine = null;
            if (choices.Count == 1)
            {
                publicKeyLine = PromptForPublicKeyFile();
            }
            else
            {
                var picked = await _dialogService.ShowChoiceAsync(
                    _localizer["TreeCtxDeploySshKeyPickTitle"],
                    _localizer.Format("TreeCtxDeploySshKeyPickPrompt", targetDto.DisplayName),
                    choices,
                    defaultIndex: 0,
                    cancelLabel: _localizer["BtnCancel"]).ConfigureAwait(true);

                if (picked is not int choiceIndex || choiceIndex < 0)
                {
                    return;
                }

                publicKeyLine = choiceIndex == 0
                    ? PromptForPublicKeyFile()
                    : loadedKeys[choiceIndex - 1].PublicKeyOpenSsh;
            }

            if (string.IsNullOrWhiteSpace(publicKeyLine))
            {
                return;
            }

            var services = (Application.Current as App)?.Services;
            await SshPublicKeyDeployUiHelper.DeployToServerAsync(
                    services,
                    targetDto,
                    settings,
                    publicKeyLine,
                    _localizer,
                    status => StatusMessageRequested?.Invoke(status))
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Context-menu SSH public key deploy failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            StatusMessageRequested?.Invoke(_localizer.Format("ToolSshKeyGenDeployFailed", DescribeSshKeyCommandFailure(ex, _localizer, server.RemoteServer)));
        }
    }

    [RelayCommand]
    private async Task RotateSshKeyAsync(ServerItemViewModel? server)
    {
        if (server is null
            || !string.Equals(server.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        if (SharedSessionIds.IsShared(server.Id))
        {
            StatusMessageRequested?.Invoke(_localizer["SshKeyRotateSharedRefused"]);
            return;
        }

        try
        {
            var services = (Application.Current as App)?.Services;
            if (services is null)
            {
                return;
            }

            var settings = await _configManager.LoadSettingsAsync().ConfigureAwait(true);
            var targetDto = await _profileLookup.FindAsync(server.Id).ConfigureAwait(true);
            if (targetDto is null)
            {
                return;
            }

            settings = _profileLookup.EffectiveSettingsFor(targetDto, settings);

            var vm = new ViewModels.Dialogs.SshKeyRotationDialogViewModel(services, targetDto, settings, _localizer);
            var dialog = new Views.Dialogs.SshKeyRotationDialog
            {
                DataContext = vm,
                Owner = Application.Current?.MainWindow
            };
            dialog.ShowDialog();

            if (vm.Succeeded)
            {
                var updatedDto = await _profileLookup.FindAsync(server.Id).ConfigureAwait(true);
                if (updatedDto is not null)
                {
                    server.UpdateFromDto(
                        updatedDto,
                        ResolveProject(BuildProjectMap(settings), updatedDto.ProjectId),
                        SessionGatewayContext.FromSettings(settings),
                        _localizer);
                }

                // Other profiles that moved to the new key changed on disk too.
                foreach (string movedId in vm.MovedProfileIds)
                {
                    ServerItemViewModel? movedRow = _allServers.FirstOrDefault(s =>
                        string.Equals(s.Id, movedId, StringComparison.Ordinal));
                    var movedDto = movedRow is null
                        ? null
                        : await _profileLookup.FindAsync(movedId).ConfigureAwait(true);
                    if (movedRow is not null && movedDto is not null)
                    {
                        movedRow.UpdateFromDto(
                            movedDto,
                            ResolveProject(BuildProjectMap(settings), movedDto.ProjectId),
                            SessionGatewayContext.FromSettings(settings),
                            _localizer);
                    }
                }

                StatusMessageRequested?.Invoke(vm.StatusMessage);
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Context-menu SSH key rotation failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            StatusMessageRequested?.Invoke(_localizer.Format("SshKeyRotateFailed", DescribeSshKeyCommandFailure(ex, _localizer, server.RemoteServer)));
        }
    }

    [RelayCommand]
    private async Task ManageAuthorizedKeysAsync(ServerItemViewModel? server)
    {
        if (server is null
            || !string.Equals(server.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        try
        {
            var services = (Application.Current as App)?.Services;
            if (services is null)
            {
                return;
            }

            var settings = await _configManager.LoadSettingsAsync().ConfigureAwait(true);
            var targetDto = await _profileLookup.FindAsync(server.Id).ConfigureAwait(true);
            if (targetDto is null)
            {
                return;
            }

            settings = _profileLookup.EffectiveSettingsFor(targetDto, settings);

            var vm = new ViewModels.Dialogs.SshAuthorizedKeysDialogViewModel(services, targetDto, settings, _localizer);
            var dialog = new Views.Dialogs.SshAuthorizedKeysDialog
            {
                DataContext = vm,
                Owner = Application.Current?.MainWindow
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Context-menu SSH authorized_keys manager failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            StatusMessageRequested?.Invoke(DescribeSshKeyCommandFailure(ex, _localizer, server.RemoteServer));
        }
    }

    [RelayCommand]
    private void ManageFleetAuthorizedKeys()
    {
        try
        {
            var services = (Application.Current as App)?.Services;
            if (services is null)
            {
                return;
            }

            var vm = new ViewModels.Dialogs.SshFleetAuthorizedKeysDialogViewModel(services, _configManager, _localizer);
            var dialog = new Views.Dialogs.SshFleetAuthorizedKeysDialog
            {
                DataContext = vm,
                Owner = Application.Current?.MainWindow
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Fleet SSH authorized_keys manager failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            StatusMessageRequested?.Invoke(DescribeSshKeyCommandFailure(ex, _localizer, null));
        }
    }

    private string? PromptForPublicKeyFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = _localizer["TreeCtxDeploySshKeyPickTitle"],
            Filter = _localizer["TreeCtxDeploySshKeyPubFilter"],
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        var content = File.ReadAllText(dialog.FileName).Trim();
        var firstNonEmptyLine = content
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(static line => !string.IsNullOrWhiteSpace(line));
        return firstNonEmptyLine?.Trim();
    }

    [RelayCommand]
    private async Task TestReachabilityAsync(ServerItemViewModel? server)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            return;
        }

        var host = server.RemoteServer;
        var port = server.EffectivePort;

        // Do not guess a port: a server without one cannot be probed deterministically.
        if (port <= 0)
        {
            StatusMessageRequested?.Invoke(
                _localizer.Format("StatusReachabilityNoPort", host));
            return;
        }

        StatusMessageRequested?.Invoke(
            _localizer.Format("StatusReachabilityTesting", host, port));

        var result = await TcpReachabilityProbe.ProbeAsync(
            host, port, TcpReachabilityProbe.DefaultTimeoutMs).ConfigureAwait(true);

        StatusMessageRequested?.Invoke(result.Reachable
            ? _localizer.Format("StatusReachabilitySuccess", host, port, result.LatencyMs.ToString("F0"))
            : _localizer.Format("StatusReachabilityFailed", host, port, result.Error ?? string.Empty));
    }

    /// <summary>
    /// Formats a server address as <c>host</c> when no port is configured, otherwise
    /// <c>host:port</c>. Pure helper (no clipboard) so it can be unit tested directly.
    /// </summary>
    internal static string BuildAddress(ServerItemViewModel server)
    {
        return server.EffectivePort > 0
            ? $"{server.RemoteServer}:{server.EffectivePort}"
            : server.RemoteServer;
    }

    /// <summary>
    /// Builds an <c>ssh</c> command line for a server: prefixes the username when present
    /// (<c>user@host</c>) and appends <c>-p port</c> only for a non-default port. Pure
    /// helper (no clipboard) so it can be unit tested directly.
    /// </summary>
    internal static string BuildSshCommand(ServerItemViewModel server)
    {
        var target = string.IsNullOrWhiteSpace(server.Username)
            ? server.RemoteServer
            : $"{server.Username}@{server.RemoteServer}";

        var portSuffix = server.EffectivePort > 0 && server.EffectivePort != DefaultSshPort
            ? $" -p {server.EffectivePort}"
            : string.Empty;

        return $"ssh {target}{portSuffix}";
    }

    /// <summary>
    /// Single implementation for moving a server between groups from the tree UX.
    /// Persists the DTO update once, mutates the existing view-model instance in
    /// place, then rebuilds the filtered projections without calling <see cref="LoadServers"/>.
    /// </summary>
    private async Task<bool> MoveServerToGroupCoreAsync(
        ServerItemViewModel server,
        string? targetGroup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!EnsureNoSharedRows([server]))
        {
            return false;
        }

        return await MoveServersToGroupCoreAsync([server], targetGroup, cancellationToken);
    }

    private async Task<bool> MoveServerToProjectCoreAsync(
        ServerItemViewModel server,
        string? targetProjectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!EnsureNoSharedRows([server]))
        {
            return false;
        }

        return await MoveServersToProjectCoreAsync([server], targetProjectId, cancellationToken) > 0;
    }

    private static string? NormalizeGroupForPersistence(string? groupName)
    {
        return string.IsNullOrWhiteSpace(groupName) ? null : groupName;
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        IsSidebarVisible = !IsSidebarVisible;
    }

    /// <summary>
    /// Tracks expand/collapse state changes on folder nodes and schedules
    /// a debounced save of TreeExpandedNodes to settings. Only a toggle the
    /// user made with no filter on screen reaches that save.
    /// </summary>
    private void OnFolderExpandedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FolderViewModel.IsExpanded) || sender is not FolderViewModel folder)
        {
            return;
        }

        if (_applyingFilterExpansion)
        {
            // The filter pass opened or restored this branch. It ends with its own selection
            // synchronisation, and none of what it did belongs in the saved state.
            return;
        }

        var key = folder.ExpansionKey;
        if (!folder.IsExpanded || _hiddenSelection is not null)
        {
            // A collapse may hide the selection; an expand may show one a collapse hid.
            SynchronizeSelection(null);
        }

        if (AppliedFilterSpec.IsActive)
        {
            // Every branch on screen is open because the filter opened it, so closing one says
            // something about the filtered view, not about the tree the user returns to. Honour it
            // until the filter clears, then forget it.
            if (folder.IsExpanded)
            {
                _filterCollapsedFolders.Remove(key);
            }
            else
            {
                _filterCollapsedFolders.Add(key);
            }

            return;
        }

        if (folder.IsExpanded)
        {
            _expandedNodes.Add(key);
        }
        else
        {
            _expandedNodes.Remove(key);
        }

        ScheduleExpandStateSave();
    }

    /// <summary>
    /// Debounced save of the tree state - the expanded nodes and the selected session - that
    /// waits 500ms after the last toggle before writing to disk, to avoid spamming settings.json
    /// on rapid clicks.
    /// </summary>
    private void ScheduleExpandStateSave()
    {
        ImmutableArray<string> expandedNodes = [.. _expandedNodes];
        string? selectedId = EffectiveSelectedServerId;
        lock (_expandSaveSync)
        {
            long version = ++_expandSaveVersion;
            _expandStateSavePending = true;
            _expandSaveTimer?.Dispose();
            _expandSaveTimer = null;

            if (_expandStateFlushInProgress)
            {
                return;
            }

            _expandSaveTimer = _timeProvider.CreateTimer(
                _ => StartExpandStateSave(version, expandedNodes, selectedId),
                null,
                ExpandStateSaveDelay,
                Timeout.InfiniteTimeSpan);
        }
    }

    private void StartExpandStateSave(
        long version,
        ImmutableArray<string> expandedNodes,
        string? selectedId)
    {
        lock (_expandSaveSync)
        {
            if (version != _expandSaveVersion || _expandStateFlushInProgress)
            {
                return;
            }

            _expandSaveTimer?.Dispose();
            _expandSaveTimer = null;
            _expandStateSavePending = false;
            _expandSaveTask = SaveExpandStateAfterAsync(_expandSaveTask, expandedNodes, selectedId);
        }
    }

    private async Task SaveExpandStateAfterAsync(
        Task precedingSave,
        ImmutableArray<string> expandedNodes,
        string? selectedId)
    {
        try
        {
            await precedingSave.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error(
                "Previous tree expand-state persistence failed", ex);
        }

        try
        {
            await SaveExpandStateCoreAsync(expandedNodes, selectedId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error(
                "Queued tree expand-state persistence failed", ex);
        }
    }

    /// <summary>
    /// Cancels the expand-state debounce, drains any active persistence callback,
    /// and best-effort persists the latest pending snapshot before interactive close.
    /// </summary>
    /// <remarks>
    /// The selection rides along: it is written with the next snapshot, and when no expansion
    /// change is pending but the selection differs from what the settings hold, the flush writes
    /// for the selection alone. Nothing is written when neither changed.
    /// </remarks>
    internal async Task FlushExpandStateForCloseAsync()
    {
        string? selectedId = EffectiveSelectedServerId;
        bool selectionChanged = !string.Equals(selectedId, _persistedSelectionId, StringComparison.Ordinal);

        lock (_expandSaveSync)
        {
            _expandStateFlushInProgress = true;
            _expandSaveVersion++;
            _expandSaveTimer?.Dispose();
            _expandSaveTimer = null;
        }

        while (true)
        {
            Task activeSave;
            bool hasPendingSnapshot;
            ImmutableArray<string> expandedNodes = [];
            lock (_expandSaveSync)
            {
                activeSave = _expandSaveTask;
                hasPendingSnapshot = _expandStateSavePending || selectionChanged;
                if (hasPendingSnapshot)
                {
                    expandedNodes = [.. _expandedNodes];
                    _expandStateSavePending = false;
                    selectionChanged = false;
                }
            }

            await activeSave.ConfigureAwait(false);
            if (hasPendingSnapshot)
            {
                await SaveExpandStateBestEffortAsync(expandedNodes, selectedId).ConfigureAwait(false);
            }

            lock (_expandSaveSync)
            {
                if (!_expandStateSavePending && _expandSaveTask.IsCompleted)
                {
                    _expandStateFlushInProgress = false;
                    return;
                }
            }
        }
    }

    private async Task SaveExpandStateCoreAsync(ImmutableArray<string> expandedNodes, string? selectedId)
    {
        await _configManager.MergeSettingAsync(settings =>
        {
            settings.TreeExpandedNodes = [.. expandedNodes];
            settings.LastSelectedServerId = selectedId;
        }).ConfigureAwait(false);
        _persistedSelectionId = selectedId;
    }

    private async Task SaveExpandStateBestEffortAsync(ImmutableArray<string> expandedNodes, string? selectedId)
    {
        try
        {
            await SaveExpandStateCoreAsync(expandedNodes, selectedId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Failed to save tree expand state: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    private void RefreshLookupCollections(AppSettings settings)
    {
        _projectTargets = settings.Projects
            .Where(project => !string.IsNullOrWhiteSpace(project.Id) && !string.IsNullOrWhiteSpace(project.Name))
            .OrderBy(project => project.Name, DisplayNameOrdering.Comparer)
            .Select(project => new ProjectTarget(project.Id, project.Name, project.Color ?? string.Empty))
            .ToList();

        Projects = new ObservableCollection<string>(_projectTargets.Select(project => project.Name));

        Groups = new ObservableCollection<string>(
            _allServers
                .Where(server => !server.IsShared && !string.IsNullOrWhiteSpace(server.Group))
                .Select(server => server.Group)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, DisplayNameOrdering.Comparer));
    }

    /// <summary>
    /// Re-reads settings after a server dialog closes, because the dialog may have changed them.
    /// </summary>
    /// <remarks>
    /// The snapshot taken to POPULATE the dialog stops describing the configuration the moment
    /// the dialog can write to it, and its Network tab has been able to create a gateway since
    /// 2026-08-25. Everything rebuilt afterwards resolves ids against that snapshot, so a gateway
    /// chosen inside the dialog resolved to nothing and the row read "gateway missing (guid)"
    /// over data that was intact on disk. Found in a live session the same day.
    ///
    /// This guards DISPLAY only. The writes on these paths go through MergeSettingAsync and
    /// MutateServersAsync, which re-read under a lock and were never at risk - which is why the
    /// defect lost nothing and still looked like data loss.
    ///
    /// It exists as one named method rather than three inline reloads so the three dialog paths
    /// share the decision instead of three copies of it.
    ///
    /// It refreshes <see cref="_currentSettings"/> as well as returning the fresh instance, and
    /// that second half is not incidental. Reloading only into a local would fix the row the
    /// dialog just saved and leave the field a session-long copy of the pre-dialog state, because
    /// this view model does not subscribe to <c>SettingsChanged</c>. Renaming that same server
    /// inline reads the field (<c>ApplyInlineServerRename</c>), so the badge would come back on
    /// the next F2 - a fix that looks right on the path it was tested on and reappears elsewhere.
    /// The folder rename path and the bulk path already assign the field; only the server rename
    /// path read one nobody refreshed.
    /// </remarks>
    private async Task<AppSettings> RereadSettingsAfterDialogAsync()
    {
        AppSettings settings = await _configManager.LoadSettingsAsync();
        _currentSettings = settings;
        return settings;
    }

    private void PopulateServerDialogOptions(ServerDialogViewModel dialogVm, AppSettings settings)
    {
        dialogVm.AvailableGateways = new(BuildGatewayOptions(settings.SshGateways));

        // The tab that CHOOSES a gateway can now create one. The dialog owns no
        // configuration stack, so the shell hands it the same creation path the Add menu
        // and the tree context menu use - one owner for the sequence, not a third copy.
        dialogVm.CreateGatewayRequested = async () =>
        {
            _gatewayCreation ??= new GatewayCreationService(_configManager, _dialogService);
            SshGatewayDto? created = await _gatewayCreation.CreateAsync();
            if (created is null)
            {
                return null;
            }

            AppSettings refreshed = await _configManager.LoadSettingsAsync();
            return BuildGatewayOptions(refreshed.SshGateways)
                .FirstOrDefault(option =>
                    string.Equals(option.Id, created.Id, StringComparison.OrdinalIgnoreCase));
        };
        dialogVm.EditGatewayRequested = EditGatewayFromSessionDialogAsync;

        // Pre-select the last-used gateway for new servers (not edit mode)
        if (!dialogVm.IsEditMode
            && string.IsNullOrWhiteSpace(dialogVm.SelectedGatewayId)
            && !string.IsNullOrWhiteSpace(settings.LastUsedGatewayId)
            && dialogVm.AvailableGateways.Any(gw =>
                string.Equals(gw.Id, settings.LastUsedGatewayId, StringComparison.OrdinalIgnoreCase)))
        {
            dialogVm.SelectedGatewayId = settings.LastUsedGatewayId;
        }
    }

    private static Dictionary<string, ProjectDto> BuildProjectMap(AppSettings settings)
    {
        return settings.Projects
            .Where(project => !string.IsNullOrWhiteSpace(project.Id))
            .GroupBy(project => project.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Edits a gateway from the session dialog and returns the gateway options as they stand
    /// afterwards, or <see langword="null"/> when nothing was saved.
    /// </summary>
    internal async Task<IReadOnlyList<GatewayOption>?> EditGatewayFromSessionDialogAsync(string gatewayId)
    {
        try
        {
            AppSettings settings = await _configManager.LoadSettingsAsync();
            SshGatewayDto? gateway = settings.SshGateways.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, gatewayId, StringComparison.OrdinalIgnoreCase));
            if (gateway is null)
            {
                _dialogService.ShowError(
                    _localizer["GatewayDialogTitleEdit"],
                    _localizer.Format("ErrorGatewayNotFoundForEdit", gatewayId));
                return BuildGatewayOptions(settings.SshGateways).ToList();
            }

            GatewayDialogViewModel dialogViewModel = GatewayDialogViewModel.FromDto(gateway);
            dialogViewModel.AvailableParents = GatewayParentEligibility.BuildOptions(settings.SshGateways, gateway.Id);
            GatewayDialogResult? result = await _dialogService.ShowGatewayDialogAsync(dialogViewModel);
            if (result?.Saved != true)
            {
                return null;
            }

            // The dialog is modal, so the snapshot it was opened from can be minutes old. The
            // position is resolved against the list MergeSettingAsync reloads under its lock,
            // and an edit to a gateway deleted meanwhile is reported instead of dropped.
            bool applied = false;
            bool parentChangeRefused = false;
            await _configManager.MergeSettingAsync(current =>
                applied = GatewayEditCommit.Apply(current, gateway.Id, result.Gateway, out parentChangeRefused));
            if (!applied)
            {
                _dialogService.ShowError(
                    _localizer["GatewayDialogTitleEdit"],
                    _localizer.Format("ErrorGatewayDeletedWhileEditing", gateway.Name));
            }
            else if (parentChangeRefused)
            {
                _dialogService.ShowWarning(
                    _localizer["GatewayParentChangeRefusedTitle"],
                    _localizer.Format("GatewayParentChangeRefusedMessage", result.Gateway.Name));
            }

            AppSettings refreshed = await _configManager.LoadSettingsAsync();
            return BuildGatewayOptions(refreshed.SshGateways).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Core.Logging.FileLogger.Error("Editing a gateway from the session dialog failed", ex);
            _dialogService.ShowError(
                _localizer["GatewayDialogTitleEdit"],
                _localizer.Format("ErrorGatewayEditFailed", ex.Message));
            return null;
        }
    }

    private static IEnumerable<GatewayOption> BuildGatewayOptions(IEnumerable<SshGatewayDto> gateways)
    {
        var gatewayList = gateways.ToList();
        var gatewayMap = gatewayList
            .Where(gateway => !string.IsNullOrWhiteSpace(gateway.Id))
            .GroupBy(gateway => gateway.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        return gatewayList.Select(gateway => new GatewayOption(
            gateway.Id,
            FormatGatewayDisplayText(gateway),
            gateway.Name,
            gateway.Host,
            gateway.Port,
            BuildGatewayRouteText(gateway, gatewayMap)));
    }

    private static string BuildGatewayRouteText(
        SshGatewayDto gateway,
        IReadOnlyDictionary<string, SshGatewayDto> gatewayMap)
    {
        var route = new List<string>();
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        var current = gateway;

        while (current is not null && !string.IsNullOrWhiteSpace(current.Id) && visited.Add(current.Id))
        {
            route.Insert(0, FormatGatewayDisplayText(current));

            if (string.IsNullOrWhiteSpace(current.ParentGatewayId) ||
                !gatewayMap.TryGetValue(current.ParentGatewayId, out current))
            {
                break;
            }
        }

        return string.Join(" -> ", route);
    }

    private static string FormatGatewayDisplayText(SshGatewayDto gateway)
    {
        return $"{gateway.Name} ({gateway.Host}:{gateway.Port})";
    }

    private static ProjectDto? ResolveProject(IReadOnlyDictionary<string, ProjectDto> projectMap, string? projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return null;
        }

        return projectMap.TryGetValue(projectId, out var project) ? project : null;
    }

    private static void ApplyProjectMetadata(ServerItemViewModel server, ProjectDto? project)
    {
        server.ProjectName = project?.Name ?? string.Empty;
        server.ProjectColor = project?.Color ?? string.Empty;
    }

    private static string ResolveProjectNodeName(
        IGrouping<string, ServerItemViewModel> projectGroup,
        string noProjectLabel)
    {
        var projectName = projectGroup.FirstOrDefault()?.ProjectName;
        return string.IsNullOrWhiteSpace(projectName) ? noProjectLabel : projectName;
    }

    private static string ResolveGroupNodeName(
        IGrouping<string, ServerItemViewModel> group,
        string noGroupLabel)
    {
        var groupName = group.FirstOrDefault()?.Group;
        return string.IsNullOrWhiteSpace(groupName) ? noGroupLabel : groupName;
    }

    /// <summary>
    /// Starts a connection that belongs to <paramref name="inventoryId"/>'s row under a key that
    /// does not say so, and takes the first step every protocol handler expects.
    /// </summary>
    /// <remarks>
    /// The SFTP pane opened beside an SSH session is keyed <c>sftp-&lt;ssh key&gt;-&lt;guid&gt;</c>, which
    /// nothing can read a profile back from, and it went straight to its handler, whose first
    /// transition the machine only accepts from Initializing. Its whole connection was refused
    /// without a word and never reached the row: the row followed the terminal pane alone, and
    /// went dark when the terminal was disconnected while the file pane still worked.
    /// </remarks>
    internal void BeginAttributedSession(string sessionId, string inventoryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(inventoryId);

        _inventoryIdBySessionId[sessionId] = inventoryId;
        _connectionSm.TryTransition(sessionId, ConnectionState.Initializing);
    }

    private void OnConnectionStateChanged(ConnectionStateChange change)
    {
        // State machine events may fire from background threads; marshal to UI thread.
        // Always queued; direct fast-path would re-enter selection / binding updates.
        _ = _uiDispatcher.InvokeAsync(() =>
        {
            string serverId = change.ServerId;
            var server = _allServers.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, serverId, StringComparison.Ordinal));
            string inventoryId = serverId;

            // A raw inventory ID takes precedence because a valid profile ID may
            // itself end with an underscore and eight hexadecimal characters.
            if (server is null)
            {
                var trackedProfile = _sessionStatesByInventoryId.FirstOrDefault(entry =>
                    entry.Value.ContainsKey(serverId));
                if (_inventoryIdBySessionId.TryGetValue(serverId, out string? attributedInventoryId))
                {
                    inventoryId = attributedInventoryId;
                }
                else if (trackedProfile.Value is not null)
                {
                    inventoryId = trackedProfile.Key;
                }
                else if (SessionIdCodec.TryGetInventoryId(
                             serverId,
                             out string decodedInventoryId))
                {
                    inventoryId = decodedInventoryId;
                }

                server = _allServers.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, inventoryId, StringComparison.Ordinal));
            }

            StateAggregationResult aggregation = UpdateProfileSessionState(
                inventoryId,
                serverId,
                change.NewState,
                change.Revision);

            if (!aggregation.Applied)
            {
                return;
            }

            if (server is null)
            {
                return;
            }

            bool wasConnected = ConnectionStateSets.IsConnected(server.ConnectionState);
            server.ConnectionState = aggregation.AggregateState.ToString();
            bool isConnected = ConnectionStateSets.IsConnected(aggregation.AggregateState);
            if (wasConnected != isConnected)
            {
                RefreshPropertiesSummary();
                _propertiesEdit?.RefreshOpenState();
            }

            // Refresh the stable projection exactly once when this server
            // crosses the connected-filter boundary. Other state changes only
            // update the row's visual state.
            if (ConnectedFilterEnabled && wasConnected != isConnected)
            {
                ConnectedMembershipRefreshCount++;
                ApplyFilter();
            }

            // Record successful reach: feeds RDP-DISC-04 (palette protocol bias)
            // and RDP-DISC-05 (Recents). External launch and remote handoff count
            // because the user-initiated session reached its successful boundary.
            if (ConnectionStateSets.IsConnected(change.NewState))
            {
                _recentConnections.Record(server.RemoteServer, server.ConnectionType);
            }
        });
    }

    /// <summary>
    /// The state a rebuilt row of this profile shows. Live sessions are tracked under their own
    /// ids, so asking the state machine for the profile id answers "disconnected" for them.
    /// </summary>
    private ConnectionState RowStateFor(string inventoryId)
    {
        if (!_sessionStatesByInventoryId.TryGetValue(
                inventoryId,
                out Dictionary<string, SessionStateRevision>? sessionStates))
        {
            return _connectionSm.GetState(inventoryId);
        }

        foreach (SessionStateRevision sessionState in sessionStates.Values)
        {
            if (ConnectionStateSets.IsConnected(sessionState.State))
            {
                return sessionState.State;
            }
        }

        return sessionStates.Values.First().State;
    }

    private StateAggregationResult UpdateProfileSessionState(
        string inventoryId,
        string sessionId,
        ConnectionState newState,
        long revision)
    {
        bool isTeardown =
            newState is ConnectionState.Disconnected or ConnectionState.Error;

        _sessionStatesByInventoryId.TryGetValue(
            inventoryId,
            out Dictionary<string, SessionStateRevision>? sessionStates);

        if (sessionStates is not null
            && sessionStates.TryGetValue(sessionId, out SessionStateRevision current)
            && revision <= current.Revision)
        {
            return StateAggregationResult.Stale;
        }

        if (_lastTerminalSessionRevisionByInventoryId.TryGetValue(
                inventoryId,
                out TerminalSessionRevision lastTerminalRevision)
            && string.Equals(lastTerminalRevision.SessionId, sessionId, StringComparison.Ordinal)
            && revision <= lastTerminalRevision.Revision)
        {
            return StateAggregationResult.Stale;
        }

        if (isTeardown)
        {
            sessionStates?.Remove(sessionId);
            _lastTerminalSessionRevisionByInventoryId[inventoryId] =
                new TerminalSessionRevision(sessionId, revision);
        }
        else
        {
            if (sessionStates is null)
            {
                sessionStates = new Dictionary<string, SessionStateRevision>(StringComparer.Ordinal);
                _sessionStatesByInventoryId.Add(inventoryId, sessionStates);
            }

            sessionStates[sessionId] = new SessionStateRevision(newState, revision);
            if (_lastTerminalSessionRevisionByInventoryId.TryGetValue(
                    inventoryId,
                    out TerminalSessionRevision terminalRevision)
                && string.Equals(terminalRevision.SessionId, sessionId, StringComparison.Ordinal))
            {
                _lastTerminalSessionRevisionByInventoryId.Remove(inventoryId);
            }
        }

        if (sessionStates is null || sessionStates.Count == 0)
        {
            _sessionStatesByInventoryId.Remove(inventoryId);
            return new StateAggregationResult(true, newState);
        }

        foreach (SessionStateRevision sessionState in sessionStates.Values)
        {
            if (ConnectionStateSets.IsConnected(sessionState.State))
            {
                return new StateAggregationResult(true, sessionState.State);
            }
        }

        if (sessionStates.TryGetValue(sessionId, out SessionStateRevision currentSessionState))
        {
            return new StateAggregationResult(true, currentSessionState.State);
        }

        return new StateAggregationResult(true, sessionStates.Values.First().State);
    }

    private readonly record struct SessionStateRevision(ConnectionState State, long Revision);

    private readonly record struct TerminalSessionRevision(string SessionId, long Revision);

    private readonly record struct StateAggregationResult(bool Applied, ConnectionState AggregateState)
    {
        public static StateAggregationResult Stale { get; } =
            new(false, ConnectionState.Disconnected);
    }
}

public sealed record ServerDialogSeed(string? ProjectId, string? GroupName);

public sealed record ServerMoveToProjectRequest(ServerItemViewModel Server, string? ProjectId);

public sealed record ServerMoveToGroupRequest(ServerItemViewModel Server, string? GroupName);

public sealed record ProjectTarget(
    string Id,
    string Name,
    string Color,
    bool IsVirtualProject = false);

public sealed record GroupTarget(
    string GroupName,
    string DisplayName,
    bool IsVirtualGroup = false);

internal enum BulkConnectOutcomeStatus
{
    Success,
    PreflightFailed,
    ConnectionFailed,
    Cancelled,
    UnsupportedType,

    /// <summary>
    /// The user answered the trust question with "do not run": a choice, so the row keeps the
    /// state it had and nothing reports an error.
    /// </summary>
    Declined
}

/// <summary>How a failed connection attempt is put in front of the user.</summary>
internal enum ConnectFailureReport
{
    /// <summary>A failed-session tab and an error dialog: the user asked for this connection.</summary>
    Dialog,

    /// <summary>
    /// A failed-session tab only: the application reconnected on its own and reports the
    /// outcome once, without a modal per failure.
    /// </summary>
    FailedTabOnly,

    /// <summary>Logged only: another attempt follows and will report for this one.</summary>
    Silent
}

/// <param name="Status">How the attempt ended.</param>
/// <param name="ErrorMessage">Why it failed, in words; null on success.</param>
/// <param name="Failure">The structured failure, when the handler classified one.</param>
/// <param name="Authenticated">
/// Whether the server accepted the credentials before the attempt returned. A Plink or an external
/// terminal returns once the process started, before it signed in, so its success says nothing of
/// the password.
/// </param>
/// <param name="FallbackFrom">
/// The refusal the embedded SSH client met before the attempt retried through Plink; null when no
/// such retry ran. Set on a success too: the Plink terminal started, the refused password is still
/// wrong.
/// </param>
internal readonly record struct BulkConnectOutcome(
    BulkConnectOutcomeStatus Status,
    string? ErrorMessage,
    SessionDiagnostic? Failure = null,
    bool Authenticated = false,
    Ssh.SshFailureCode? FallbackFrom = null);
