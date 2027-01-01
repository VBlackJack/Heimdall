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
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Extensions;
using Heimdall.App.Services;
using Heimdall.App.Services.CloseGuard;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.Services.SessionSnapshot;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Scheduled;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.ViewModels.Shell;
using Heimdall.App.ViewModels.Sidebar;
using Heimdall.App.ViewModels.ToolsTab;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Sftp;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.ViewModels;

/// <summary>
/// Root ViewModel orchestrating the application shell: tabs, status bar,
/// and coordination between child ViewModels.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable, ITunnelsHost
{
    private readonly IConfigManager _configManager;
    private readonly LocalizationManager _localizer;
    private readonly ApplicationStatusMachine _appStatus;
    private readonly HostKeyStore _hostKeyStore;
    private readonly IDialogService _dialogService;
    private readonly IEmbeddedSessionManager _embeddedSessionManager;
    private readonly HeimdallThemeService _themeService;
    private readonly ISessionRestoreCoordinator _sessionRestore;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly WorkspaceLockService _workspaceLock;

    private bool _disposed;
    private bool _isSettingLocalizedApplicationStatus;
    private string? _localizedApplicationStatusKey;
    private bool _statusTextIsSessionDerived;
    private SessionTabViewModel? _observedSession;
    private PropertyChangedEventHandler? _observedSessionHandler;
    private Action? _onConfigurationChanged;
    private Action? _onServerInventoryChanged;
    private Action<string, string, Core.Models.ToolContext>? _onToolSessionRequested;
    private Action<string>? _onStatusMessageRequested;
    private Action? _onFolderLayoutChanged;

    /// <summary>Set while the tab grouping choice is being taken from the settings, so it is not written back.</summary>
    private bool _applyingTabGroupingPreference;
    private System.ComponentModel.PropertyChangedEventHandler? _connectionPropertyChangedHandler;

    private AppSettings? _currentSettings;

    /// <summary>Split/merge service handling all pane operations.</summary>
    public SplitService Split { get; }

    /// <summary>Owns the close protocol's bookkeeping; shared by every close path.</summary>
    private readonly IPaneCloseArbiter _closeArbiter;

    /// <summary>Runs the close protocol for a single pane; see <see cref="PaneCloseCoordinator"/>.</summary>
    private readonly PaneCloseCoordinator _paneCloseCoordinator;

    /// <summary>
    /// The one arbiter every close path shares, so a clearance obtained in one gesture is honoured
    /// wherever that gesture continues - including in a detached window.
    /// </summary>
    internal IPaneCloseArbiter CloseArbiter => _closeArbiter;

    // Exposed for split pane session creation and context menu building from code-behind
    internal IConfigManager ConfigManager => _configManager;
    internal IDialogService DialogService => _dialogService;
    internal IEmbeddedSessionManager EmbeddedSessionManager => _embeddedSessionManager;
    internal AppSettings? CurrentSettings => _currentSettings;
    AppSettings? ITunnelsHost.CurrentSettings => _currentSettings;

    IReadOnlyList<SshGatewayDto> ITunnelsHost.SharedGateways => ServerList.ProfileLookup.SharedSessions.Gateways;

    Task<bool> ITunnelsHost.ConfirmAsync(string title, string message) =>
        _dialogService.ShowConfirmAsync(title, message, "warning");

    void ITunnelsHost.RunOnUi(Action action)
    {
        if (_uiDispatcher.CheckAccess())
        {
            action();
            return;
        }

        _uiDispatcher.InvokeAsync(action).SafeFireAndForget();
    }

    [ObservableProperty]
    private string _windowTitle = "";

    [ObservableProperty]
    private string _statusText = "";

    partial void OnStatusTextChanged(string value)
    {
        if (!_isSettingLocalizedApplicationStatus)
        {
            _localizedApplicationStatusKey = null;
            _statusTextIsSessionDerived = false;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerCountText))]
    private int _serverCount;

    /// <summary>
    /// The session count on the status bar, worded by its number: the local sessions, then the
    /// shared ones when the tree lists any.
    /// </summary>
    public string ServerCountText => FormatServerCount(_localizer, ServerCount, ServerList?.SharedServerCount ?? 0);

    /// <summary>The words of the status bar count for <paramref name="local"/> and <paramref name="shared"/> sessions.</summary>
    internal static string FormatServerCount(LocalizationManager localizer, int local, int shared)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        string localText = localizer.FormatCount(local, "StatusServerCountOne", "StatusServerCount", local);
        return shared <= 0
            ? localText
            : localizer.Format(
                "StatusServerCountWithShared",
                localText,
                localizer.FormatCount(shared, "StatusSharedServerCountOne", "StatusSharedServerCount", shared));
    }

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// Monotonic counter bumped after every theme swap. Bound as a trigger value
    /// by <c>MultiBinding</c>s that need to re-run their brush-resolving converters
    /// when the active theme changes (see e.g. <c>ConnectionTypeToColorConverter</c>
    /// in the server TreeView).
    /// </summary>
    [ObservableProperty]
    private int _themeRevision;

    [ObservableProperty]
    private string _selectedTab = ShellTab.Sessions;

    [ObservableProperty]
    private SessionTabViewModel? _dragDisplaySession;

    private string _previousTab = ShellTab.Sessions;
    private bool _suppressTabChangeGuard;

    /// <summary>True when the Sessions tab is selected.</summary>
    public bool IsSessionsTabSelected => string.Equals(SelectedTab, ShellTab.Sessions, StringComparison.Ordinal);

    /// <summary>
    /// Session currently rendered in the main content area. During a tab drag,
    /// this freezes on the original merge target so the visible content does
    /// not follow WPF's transient tab selection changes.
    /// </summary>
    public SessionTabViewModel? DisplayedSession => DragDisplaySession ?? Connection.ActiveSession;

    /// <summary>True when the Tunnels tab is selected.</summary>
    public bool IsTunnelsTabSelected => string.Equals(SelectedTab, ShellTab.Tunnels, StringComparison.Ordinal);

    /// <summary>True when the Scheduled tab is selected.</summary>
    public bool IsScheduledTabSelected => string.Equals(SelectedTab, ShellTab.Scheduled, StringComparison.Ordinal);

    /// <summary>True when the Settings tab is selected.</summary>
    public bool IsSettingsTabSelected => string.Equals(SelectedTab, ShellTab.Settings, StringComparison.Ordinal);

    /// <summary>True when the Tools tab is selected.</summary>
    public bool IsToolsTabSelected => string.Equals(SelectedTab, ShellTab.Tools, StringComparison.Ordinal);

    /// <summary>True when the About tab is selected.</summary>
    public bool IsAboutTabSelected => string.Equals(SelectedTab, ShellTab.About, StringComparison.Ordinal);

    partial void OnSelectedTabChanged(string value)
    {
        Heimdall.Core.Logging.FileLogger.Info($"MainViewModel SelectedTab changed to {value}");

        // Guard: prompt to save unsaved settings when leaving Settings tab.
        // Revert immediately and handle the dialog asynchronously to avoid
        // blocking the WPF dispatcher (the previous .GetAwaiter().GetResult()
        // pattern caused deadlocks when the dialog posted back to the UI thread).
        ShellTabNavigationDecision decision = ShellTabNavigation.Decide(
            _previousTab,
            value,
            Settings.IsDirty,
            _suppressTabChangeGuard);

        if (decision == ShellTabNavigationDecision.PromptBeforeLeavingSettings)
        {
            _suppressTabChangeGuard = true;
            SelectedTab = ShellTab.Settings;
            _suppressTabChangeGuard = false;
            HandleUnsavedSettingsGuardAsync(value).SafeFireAndForget();
            return;
        }

        ApplyTabChange(value);
    }

    partial void OnDragDisplaySessionChanged(SessionTabViewModel? value)
    {
        OnPropertyChanged(nameof(DisplayedSession));
        ObserveDisplayedSession();
    }

    /// <summary>
    /// Shows the save/discard/cancel dialog asynchronously when leaving the
    /// Settings tab with unsaved changes, then navigates to the target tab
    /// if the user chose Discard or the requested save completed successfully.
    /// </summary>
    private async Task HandleUnsavedSettingsGuardAsync(string targetTab)
    {
        if (!await ResolveUnsavedSettingsAsync())
        {
            return;
        }

        // Navigate to the originally intended tab
        _suppressTabChangeGuard = true;
        SelectedTab = targetTab;
        _suppressTabChangeGuard = false;
    }

    /// <summary>
    /// Asks what to do about unsaved settings, acts on the answer, and reports whether
    /// the caller may now navigate away.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Extracted so the two ways of leaving the Settings tab cannot answer the question
    /// differently. They already did: this method's caller has always shown a three-way
    /// save / discard / cancel dialog, while the shell's own tab buttons went through a
    /// second copy in the code-behind that asked a yes/no question titled "Apply them
    /// before leaving?" and threw the changes away on yes. Two surfaces owning one rule
    /// is how that survived: each was correct on its own terms and nothing compared them.
    /// </para>
    /// <para>
    /// Returns <see langword="true" /> when the user chose Discard, or chose Save and the
    /// save succeeded; <see langword="false" /> on Cancel, and on a save that failed - in
    /// which case the user has been told why they are being held.
    /// </para>
    /// </remarks>
    internal async Task<bool> ResolveUnsavedSettingsAsync()
    {
        var title = _localizer["SettingsUnsavedWarningTitle"];
        var message = _localizer["SettingsUnsavedWarning"];
        var result = await _dialogService.ShowSaveDiscardCancelAsync(title, message);

        if (result is null)
        {
            // Cancel: stay on Settings (already reverted)
            return false;
        }

        if (result == true)
        {
            // Save
            bool settingsSaved = await Settings.TrySaveAsync();
            if (!settingsSaved)
            {
                // Holding the user on the Settings tab. Without this they are held there
                // with no statement of why, and every further attempt to leave repeats
                // the same silent refusal.
                _dialogService.ShowWarning(
                    Localize("SettingsCloseSaveFailedTitle"),
                    Localize("SettingsCloseSaveFailedMessage"));
                return false;
            }

            return true;
        }

        // Discard
        await Settings.DiscardChangesAsync();
        return true;
    }

    /// <summary>
    /// Applies the post-navigation side effects for a tab change:
    /// updates <c>_previousTab</c>, raises property-changed notifications,
    /// and refreshes tab-specific data.
    /// </summary>
    private void ApplyTabChange(string value)
    {
        _previousTab = value;

        OnPropertyChanged(nameof(IsSessionsTabSelected));
        OnPropertyChanged(nameof(IsTunnelsTabSelected));
        OnPropertyChanged(nameof(IsScheduledTabSelected));
        OnPropertyChanged(nameof(IsToolsTabSelected));
        OnPropertyChanged(nameof(IsSettingsTabSelected));
        OnPropertyChanged(nameof(IsAboutTabSelected));

        // Refresh tunnel list when switching to Tunnels tab
        if (IsTunnelsTabSelected)
        {
            Tunnels.RefreshList();
        }

        // Reload scheduled tasks when switching to Scheduled tab
        if (IsScheduledTabSelected && _currentSettings is not null)
        {
            Scheduled.Load(_currentSettings);
        }
    }

    /// <summary>
    /// Child ViewModel for the server list and filtering.
    /// </summary>
    public ServerListViewModel ServerList { get; }

    /// <summary>
    /// Child ViewModel for active embedded sessions (tabs).
    /// </summary>
    public ConnectionViewModel Connection { get; }

    /// <summary>
    /// Child ViewModel for application settings.
    /// </summary>
    public SettingsViewModel Settings { get; }

    public UpdateBannerViewModel Update { get; }

    /// <summary>Centralized tool registry shared with MainWindow for menus.</summary>
    public ToolRegistry ToolRegistry { get; }

    /// <summary>Decides whether each tool may be listed and opened, from its pack, the user's settings and the machine policy.</summary>
    public IToolAvailability ToolAvailability { get; }

    /// <summary>Sidebar (Sessions / Tools tabs) state and commands.</summary>
    public SidebarViewModel Sidebar { get; }

    /// <summary>Full-page Tools tab (top tab-strip) state and commands.</summary>
    public ToolsTabViewModel ToolsTab { get; }

    /// <summary>Ctrl+K Command Palette state, commands and fuzzy search.</summary>
    public CommandPaletteViewModel CommandPalette { get; }

    /// <summary>Active tunnels list + retractable panel state + route resolver.</summary>
    public TunnelsViewModel Tunnels { get; }

    /// <summary>Scheduled tasks list + scheduler lifecycle + add/edit/delete commands.</summary>
    public ScheduledTasksViewModel Scheduled { get; }

    /// <summary>Session lifecycle hub: broadcast, reconnect, SFTP auto-open, workspace restore.</summary>
    public SessionCoordinator Session { get; }

    /// <summary>"Copy output, secrets masked": the one flow behind the tab menu, the shortcut and the palette.</summary>
    public MaskedTerminalCopyService MaskedCopy { get; }

    /// <summary>"Export the last recording": exports the .cast recording kept when its session ended.</summary>
    public LastCastRecordingExportService LastCastExport { get; }

    private readonly LastCastRecordingStore _lastCastStore = LastCastRecordingStore.Shared;

    /// <summary>Recently used tool IDs (most recent first, bounded).</summary>
    private readonly RecentToolList _recentTools = new();

    /// <summary>Returns the current list of recently used tool IDs.</summary>
    internal IReadOnlyList<string> RecentToolIds => _recentTools.Ids;

    /// <summary>Returns the favorite tool IDs from persisted settings.</summary>
    internal List<string> FavoriteToolIds => _currentSettings?.FavoriteToolIds ?? [];

    /// <summary>
    /// Raised after a tool favorite toggle is persisted. Carries the normalized tool ID.
    /// </summary>
    internal event Action<string>? FavoritesChanged;

    /// <summary>Toggles a tool's favorite status and persists the change.</summary>
    internal async Task ToggleFavoriteToolAsync(string toolId)
    {
        if (_currentSettings is null) return;

        FavoriteToolToggle toggle = FavoriteToolSet.Toggle(_currentSettings.FavoriteToolIds, toolId);

        // Persisted before anything in memory changes. MergeSettingAsync reloads from disk, writes,
        // and only then raises SettingsChanged, which is what replaces _currentSettings with the
        // stored clone. Editing the live list first - as this did - left every surface that reads
        // FavoriteToolIds describing a toggle that had not reached disk, and kept describing it
        // when the write failed.
        await _configManager.MergeSettingAsync(
            s => s.FavoriteToolIds = new List<string>(toggle.Favorites));

        Heimdall.Core.Logging.FileLogger.Debug(
            $"Favorite tools updated: {toggle.NormalizedId} => {(toggle.Added ? "added" : "removed")}");
        FavoritesChanged?.Invoke(toggle.NormalizedId);
    }

    public MainViewModel(
        IConfigManager configManager,
        LocalizationManager localizer,
        ApplicationStatusMachine appStatus,
        HostKeyStore hostKeyStore,
        IDialogService dialogService,
        IEmbeddedSessionManager embeddedSessionManager,
        HeimdallThemeService themeService,
        ISessionRestoreCoordinator sessionRestore,
        IPostConnectSequenceRunner postConnectSequenceRunner,
        IPostConnectStepResolver postConnectStepResolver,
        ToolRegistry toolRegistry,
        SplitService splitService,
        ToolsTabPopulationService toolsTabPopulation,
        IToolContextProvider toolContextProvider,
        IUiDispatcher uiDispatcher,
        WorkspaceLockService workspaceLock,
        ServerListViewModel serverList,
        ConnectionViewModel connection,
        SettingsViewModel settings,
        UpdateBannerViewModel update,
        IPaneCloseArbiter closeArbiter,
        ICommandPaletteViewModelFactory commandPaletteFactory,
        ITunnelsViewModelFactory tunnelsFactory,
        IClipboardService clipboard,
        IToolAvailability toolAvailability)
    {
        _closeArbiter = closeArbiter ?? throw new ArgumentNullException(nameof(closeArbiter));
        _configManager = configManager;
        _workspaceLock = workspaceLock;
        _localizer = localizer;
        _appStatus = appStatus;
        _hostKeyStore = hostKeyStore;
        _dialogService = dialogService;
        MaskedCopy = new MaskedTerminalCopyService(
            dialogService,
            localizer,
            clipboard,
            message => StatusText = message,
            () => _workspaceLock.IsWorkspaceLocked);
        LastCastExport = new LastCastRecordingExportService(
            dialogService,
            localizer,
            _lastCastStore,
            message => StatusText = message);
        _embeddedSessionManager = embeddedSessionManager;
        _themeService = themeService;
        _sessionRestore = sessionRestore;
        _uiDispatcher = uiDispatcher;
        ToolRegistry = toolRegistry;
        ToolAvailability = toolAvailability ?? throw new ArgumentNullException(nameof(toolAvailability));
        Split = splitService;

        // Built from the SAME arbiter instance every other close path uses: a clearance obtained in
        // one gesture has to be honoured wherever that gesture continues.
        _paneCloseCoordinator = new PaneCloseCoordinator(
            splitService.ClosePane,
            _closeArbiter,
            dialogService,
            localizer);
        ServerList = serverList;
        ServerList.ToolDescriptorResolver = toolRegistry.GetById;
        Connection = connection;

        // The manager creates the session views; this view model owns the collection they live
        // in. Handing the collection back is what lets a Command Library broadcast see tabs
        // other than the one it was opened from.
        _embeddedSessionManager.ActiveSessionsProvider = () => Connection.ActiveSessions;

        // A Command Library docked beside a terminal reads the facts of that terminal's profile;
        // the whole inventory, not the tree's filtered view, as for the tab tooltip.
        _embeddedSessionManager.ProfileResolver = profileId => ServerList.AllServers
            .FirstOrDefault(server => string.Equals(server.Id, profileId, StringComparison.Ordinal))
            ?.SourceProfile;
        Settings = settings;
        Update = update;
        Sidebar = new SidebarViewModel(this, localizer, configManager, toolsTabPopulation, toolContextProvider, _uiDispatcher);
        ToolsTab = new ToolsTabViewModel(this, localizer, toolContextProvider);
        CommandPalette = commandPaletteFactory.Create(this);
        Tunnels = tunnelsFactory.Create(this);
        Scheduled = new ScheduledTasksViewModel(this, localizer, dialogService, configManager, _uiDispatcher);
        Session = new SessionCoordinator(this, localizer, configManager, embeddedSessionManager, postConnectSequenceRunner, postConnectStepResolver, _uiDispatcher);

        // Workspace lock: mask the session host + show the re-unlock overlay on lock,
        // disconnect sessions on lock when the policy requires it (D3).
        IsWorkspaceLocked = _workspaceLock.IsWorkspaceLocked;
        _workspaceLock.SetSessionDisconnector(DisconnectAllSessionsForLock);
        _workspaceLock.LockStateChanged += OnWorkspaceLockStateChanged;
        _workspaceLock.CanLockChanged += OnWorkspaceCanLockChanged;

        _appStatus.StatusChanged += OnApplicationStatusChanged;
        _localizer.LocaleChanged += OnLocaleChanged;
        _lastCastStore.Changed += OnLastCastRecordingChanged;
        _lastCastStore.EmptyRecordingDropped += OnEmptyCastRecordingDropped;

        // Keep _currentSettings in sync when settings are saved elsewhere
        _configManager.SettingsChanged += OnSettingsChanged;

        // A settings save: nothing is pending any more, so the panel reloads with everything else.
        _onConfigurationChanged = async () => await ReloadConfigurationFromStoreAsync();
        Settings.ConfigurationChanged += _onConfigurationChanged;

        // Saved sessions rewritten or imported from the settings panel: the list follows, the panel
        // does not, because the panel is holding the user's pending edits.
        _onServerInventoryChanged = async () => await ReloadServerInventoryAsync();
        Settings.ServerInventoryChanged += _onServerInventoryChanged;
        Settings.GatewayReferenceMutationHandler = async (request, cancellationToken) =>
            await ServerList.UpdateGatewayReferencesAsync(
                request.ServerIds,
                request.TargetGatewayId,
                cancellationToken);

        // Wire cross-tool navigation so tools can open other tool tabs
        // These opens never recorded a recent tool (a tool opening another tool, a command captured
        // from a terminal), and still do not.
        // Every caller passes the plain label of the tool it opens, so the tab is worded again from
        // the descriptor after a language switch.
        _embeddedSessionManager.OpenToolCallback = (toolId, title, ctx) =>
            OpenToolTabAsync(toolId, title, ctx, recordRecent: false, titleWording: ToolLabelWording(toolId));

        // Wire the session opener so a tool can connect to a host it discovered.
        _embeddedSessionManager.OpenSessionCallback = ConnectAdHocSessionAsync;
        _embeddedSessionManager.AddServerCallback = AddDiscoveredServerAsync;

        // Instant theme preview when the user changes the Settings combo.
        // Actual persistence triggers a second apply via IConfigManager.SettingsChanged,
        // which is a no-op because HeimdallThemeService is idempotent.
        Settings.ThemeChanged += OnSettingsThemePreview;
        Settings.AccentTintChanged += OnSettingsAccentTintPreview;

        // Track the theme revision counter so MultiBinding triggers fire on swap.
        // Initial sync covers the startup apply that happened before this subscription.
        _themeService.ThemeChanged += OnThemeServiceThemeChanged;
        ThemeRevision = _themeService.ThemeRevision;

        // Wire server list tool navigation events to the connection tab manager
        // (SessionReady is handled by SessionCoordinator, not here)
        _onToolSessionRequested = (toolId, title, ctx) =>
        {
            OpenToolTabAsync(toolId, title, ctx).SafeFireAndForget();
        };
        ServerList.ToolSessionRequested += _onToolSessionRequested;
        _onStatusMessageRequested = message => StatusText = message;
        ServerList.StatusMessageRequested += _onStatusMessageRequested;
        ServerList.PropertyChanged += OnServerListPropertyChanged;

        // Session tabs grouped by folder read their group from the tree, and follow it.
        Connection.TabGroupResolver = ServerList.ResolveTabGroup;
        Connection.TabGroupNameResolver = ServerList.ResolveTabGroupName;
        _onFolderLayoutChanged = () =>
        {
            if (_uiDispatcher.CheckAccess())
            {
                Connection.RefreshTabGroups();
                return;
            }

            _ = _uiDispatcher.InvokeAsync(Connection.RefreshTabGroups);
        };
        ServerList.FolderLayoutChanged += _onFolderLayoutChanged;

        _connectionPropertyChangedHandler = (_, e) =>
        {
            if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.ActiveSession), StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(DisplayedSession));
                ObserveDisplayedSession();
            }
            else if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.GroupTabsByFolder), StringComparison.Ordinal))
            {
                PersistTabGroupingPreference(Connection.GroupTabsByFolder);
            }
            else if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.TabGroupsOnOwnRow), StringComparison.Ordinal))
            {
                PersistTabGroupsOnOwnRowPreference(Connection.TabGroupsOnOwnRow);
            }
            else if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.SessionTabGroupNaming), StringComparison.Ordinal))
            {
                PersistSessionTabGroupNamingPreference(Connection.SessionTabGroupNaming);
            }
        };
        Connection.PropertyChanged += _connectionPropertyChangedHandler;

        SetLocalizedApplicationStatus("StatusReady");
    }

    // ── Workspace lock ───────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionHostVisible))]
    private bool _isWorkspaceLocked;

    /// <summary>
    /// Whether the embedded session host is visible. Hidden while locked so its
    /// Win32 (RDP ActiveX) and WebView2 (terminal/VNC) child HWNDs are masked - a
    /// WPF overlay alone cannot cover those, so the host must be collapsed.
    /// </summary>
    public bool IsSessionHostVisible => !IsWorkspaceLocked && !IsOnboardingActive && !IsRdpImportDragActive;

    /// <summary>
    /// Whether the onboarding overlay is up. The session host is collapsed meanwhile: the overlay
    /// is a WPF visual and the RDP / WebView2 child windows would paint over it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionHostVisible))]
    private bool _isOnboardingActive;

    /// <summary>
    /// Whether an .rdp file is being dragged over the window. The session host is collapsed
    /// meanwhile so the drop overlay is not painted under the child windows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionHostVisible))]
    private bool _isRdpImportDragActive;

    /// <summary>The re-unlock ViewModel bound by the lock overlay (null while unlocked).</summary>
    [ObservableProperty]
    private VaultUnlockDialogViewModel? _lockOverlayViewModel;

    [RelayCommand(CanExecute = nameof(CanExportLastCastRecording))]
    private void ExportLastCastRecording() => _ = LastCastExport.StartAsync();

    private bool CanExportLastCastRecording() => LastCastExport.CanRun();

    /// <summary>
    /// The kept unsaved remote edits: whether the dialog can open, and the dialog itself. Set by the
    /// application once the container has built it; null in a view model built anywhere else, where
    /// the command is never available.
    /// </summary>
    internal RecoveredEditsService? RecoveredEdits { get; set; }

    [RelayCommand(CanExecute = nameof(CanOpenRecoveredEdits))]
    private async Task OpenRecoveredEditsAsync()
    {
        RecoveredEditsService? service = RecoveredEdits;
        if (service is null)
        {
            return;
        }

        await service.OpenAsync();

        // The user may have saved or discarded the last one while the dialog was open.
        OpenRecoveredEditsCommand.NotifyCanExecuteChanged();
    }

    // Decided from memory and the lock state: the disk is never touched to show or hide the entry.
    private bool CanOpenRecoveredEdits() => RecoveredEdits?.CanOpen() == true;

    /// <summary>
    /// Reads the availability of the recovered edits command again. Safe from any thread: the
    /// notification is posted to the UI thread when the caller is not on it.
    /// </summary>
    internal void RefreshRecoveredEditsAvailability()
    {
        if (_uiDispatcher.CheckAccess())
        {
            OpenRecoveredEditsCommand.NotifyCanExecuteChanged();
            return;
        }

        _ = _uiDispatcher.InvokeAsync(OpenRecoveredEditsCommand.NotifyCanExecuteChanged);
    }

    // The store raises Changed on whichever thread stopped a recording; the hint and the command
    // state belong to the UI thread.
    private void OnLastCastRecordingChanged(object? sender, EventArgs e)
    {
        _uiDispatcher.InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            ExportLastCastRecordingCommand.NotifyCanExecuteChanged();
            if (_lastCastStore.Current is not null)
            {
                StatusText = _localizer["CastKeptStatus"];
            }
        }).SafeFireAndForget();
    }

    // A stopped recording without any event is refused by the store on whichever thread stopped it;
    // the status text belongs to the UI thread.
    private void OnEmptyCastRecordingDropped(object? sender, EventArgs e)
    {
        _uiDispatcher.InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            StatusText = _localizer["CastRecordEmptyNotKept"];
        }).SafeFireAndForget();
    }

    [RelayCommand(CanExecute = nameof(CanLockWorkspace))]
    private void LockWorkspace() => _workspaceLock.Lock();

    private bool CanLockWorkspace() => _workspaceLock.CanLock;

    private void OnWorkspaceCanLockChanged()
    {
        if (_uiDispatcher.CheckAccess())
        {
            LockWorkspaceCommand.NotifyCanExecuteChanged();
            return;
        }

        _uiDispatcher.InvokeAsync(() => LockWorkspaceCommand.NotifyCanExecuteChanged()).SafeFireAndForget();
    }

    private void OnWorkspaceLockStateChanged()
    {
        _uiDispatcher.Invoke(() =>
        {
            IsWorkspaceLocked = _workspaceLock.IsWorkspaceLocked;
            LockWorkspaceCommand.NotifyCanExecuteChanged();

            // A dialog of kept edits that is open closes, and the entry that opens it goes (or
            // comes back) with the lock.
            RecoveredEdits?.OnWorkspaceLockStateChanged();
            OpenRecoveredEditsCommand.NotifyCanExecuteChanged();
            Settings.OnWorkspaceLockStateChanged(IsWorkspaceLocked);

            if (IsWorkspaceLocked)
            {
                // The overlay covers the main window only: the floating session windows are
                // hidden, not closed, so the sessions survive when disconnect-on-lock is off.
                Connection.SessionWindows.HideDetachedWindows();

                // A masked copy review open over a terminal closes: its text is what the lock hides.
                MaskedCopy.OnWorkspaceLocked();

                // The palette is a popup, above the overlay: it lists hosts and can act.
                CommandPalette.CloseCommand.Execute(null);

                // Reuse the unlock VM for the overlay; in-memory (non-persisted) lockout.
                LockOverlayViewModel = CreateLockOverlayViewModel();
            }
            else
            {
                Connection.SessionWindows.ShowDetachedWindows();
                LockOverlayViewModel = null;
                Session.ResumeDeferredReconnects();
                Tunnels.ResumeReconnectsAwaitingUnlock();
                Scheduled.ResumeTasksDeferredWhileLockedAsync().SafeFireAndForget();
            }
        });
    }

    private VaultUnlockDialogViewModel CreateLockOverlayViewModel()
    {
        bool showHelloUnlock = _currentSettings is not null
            && VaultHelloUnlockOfferPolicy.ShouldOfferHelloUnlock(_currentSettings, DateTimeOffset.UtcNow);

        return new VaultUnlockDialogViewModel(
            password => _workspaceLock.UnlockAsync(password),
            new PinManager(),
            _localizer,
            migrationInProgress: false,
            () => _workspaceLock.UnlockWithHelloAsync(),
            showHelloUnlock,
            () => _dialogService.ShowConfirmAsync(
                _localizer["VaultHelloReenrollTitle"],
                _localizer["VaultHelloReenrollPrompt"],
                "warning"),
            () => _workspaceLock.EnrollHelloAsync(),
            () => _dialogService.ShowWarning(
                _localizer["VaultHelloReenrollTitle"],
                _localizer["VaultHelloReenrollError"]));
    }

    /// <summary>
    /// Tears every session down because the workspace locked, the ones detached to their own
    /// window included.
    /// </summary>
    /// <remarks>
    /// Silent: a lock must actually lock. Prompting would leave a dialog on a workspace the user
    /// just secured, and a guard withholding a session would leave it open and connected behind
    /// the lock screen - the opposite of what locking is for.
    /// </remarks>
    private void DisconnectAllSessionsForLock()
    {
        // Before the teardowns start: they are fire and forget, and a disposal that runs after the
        // unlock must still know the pane was torn down by the lock.
        Connection.NoteLockTeardown();

        foreach (var tab in Connection.AllOpenSessions.ToList())
        {
            Connection.CloseSessionAsync(
                tab,
                DisconnectReason.UserAction,
                confirm: false,
                CloseIntent.Silent)
                .SafeFireAndForget();
        }
    }

    /// <summary>
    /// Loads settings, server inventory, and initializes the UI state.
    /// Called after the window is shown.
    /// </summary>
    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        using var _ = _appStatus.BeginOperation("Loading");

        try
        {
            var settings = await LoadNewestSettingsAsync();
            var servers = await _configManager.LoadServersAsync();

            // Started now and awaited just before the session restore below, which may reconnect a
            // shared session. The local tree does not wait for it: a source on a share out of reach
            // takes the SMB timeout to fail, and the tree follows the provider once it is read. A
            // source that cannot be read is reported in its own state, never thrown here.
            Task sharedSessionsLoad = ServerList.ProfileLookup.SharedSessions.LoadAsync(settings, cancellationToken);

            ServerCount = servers.Count;
            Tunnels.RefreshList();

            // Load host keys from gateway configurations into the TOFU store
            var hostKeyEntries = settings.SshGateways
                .Where(g => !string.IsNullOrEmpty(g.HostKeyFingerprint))
                .Select(g => (g.Host, g.Port, (string?)g.HostKeyFingerprint));

            _hostKeyStore.LoadFromConfig(hostKeyEntries);

            // A save can be published while the servers load: an echo then already holds a newer
            // snapshot, which the document read above must not overwrite.
            settings = NewestSettingsOr(settings);
            _currentSettings = settings;
            await Tunnels.ResolveAndApplyPanelStateAsync();
            settings = NewestSettingsOr(settings);
            ServerList.LoadServers(servers, settings);
            ApplyTabGroupingPreference(settings);
            Settings.LoadFromSettings(settings);
            await Settings.RefreshVaultStatusAsync();
            Scheduled.Load(settings);

            await sharedSessionsLoad;
            await _sessionRestore.RestoreAsync(ServerList, cancellationToken);

            // OperationScope.Dispose() handles the Ready transition
            SetLocalizedApplicationStatus("StatusReady");
            WindowTitle = _localizer.Format("WindowTitle", ServerCount);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Collects the currently open top-level remote sessions for restore-on-launch.
    /// Tool tabs are intentionally excluded.
    /// </summary>
    public IReadOnlyList<SessionSnapshotEntry> GetSessionSnapshotEntries()
        => SessionSnapshotProjection.FromSessions(Connection.ActiveSessions);

    private void OnSettingsChanged(AppSettings echo)
    {
        // The event describes the moment of its own write, and the echo of an earlier save can
        // still be on its way after a newer one was published: the published snapshot is the
        // truth, and the argument stands in only for a manager that keeps none.
        AppSettings settings = _configManager.CurrentSettings ?? echo;
        _currentSettings = settings;
        _ = _uiDispatcher.InvokeAsync(() => ApplyTabGroupingPreference(settings));
        SleepPrevention.Enabled = settings.PreventSleepDuringSession;
        SleepPrevention.IntervalSeconds =
            SettingRanges.Of(nameof(AppSettings.SleepPreventionIntervalSeconds)).Clamp(settings.SleepPreventionIntervalSeconds);

        // The settings panel seeds its gateway buffer once and nothing reseeds it on the way in,
        // so a gateway created from a session dialog was on disk and in the tree while the panel
        // still read "no gateway configured". Absorbing rather than reloading is deliberate: the
        // panel buffers so that Cancel can discard, and a wholesale reseed here would throw away
        // edits in progress. Marshalled because Gateways is bound to the UI, and not awaited
        // because the raiser runs this inline for every subscriber - blocking it on the UI
        // thread would make an observer's cost the writer's problem.
        _ = _uiDispatcher.InvokeAsync(() => Settings.AbsorbExternallyCreatedGateways(settings));
    }

    /// <summary>Takes the tab grouping choice without writing it back.</summary>
    /// <remarks>
    /// Reads the published snapshot when it runs rather than the one it was handed: a post queued
    /// by an earlier echo would otherwise regroup the tabs with an old choice until the next echo
    /// lands. The argument stands in only for a manager that keeps no snapshot.
    /// </remarks>
    private void ApplyTabGroupingPreference(AppSettings fallback)
    {
        AppSettings settings = _configManager.CurrentSettings ?? fallback;
        _applyingTabGroupingPreference = true;
        try
        {
            Connection.SessionTabGroupNaming = settings.SessionTabGroupNaming;
            Connection.GroupTabsByFolder = settings.GroupSessionTabsByFolder;
            Connection.TabGroupsOnOwnRow = settings.SessionTabGroupsOnOwnRow;
        }
        finally
        {
            _applyingTabGroupingPreference = false;
        }
    }

    /// <summary>Saves the tab grouping choice made from the tab strip.</summary>
    private void PersistTabGroupingPreference(bool value)
    {
        if (_applyingTabGroupingPreference)
        {
            return;
        }

        PersistTabGroupingPreferenceAsync(value).SafeFireAndForget();
    }

    private async Task PersistTabGroupingPreferenceAsync(bool value)
    {
        try
        {
            await _configManager.MergeSettingAsync(
                settings => settings.GroupSessionTabsByFolder = value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("Failed to save the tab grouping preference", ex);
        }
    }

    /// <summary>Saves the choice, made from the tab strip, to show the folders on their own row.</summary>
    private void PersistTabGroupsOnOwnRowPreference(bool value)
    {
        if (_applyingTabGroupingPreference)
        {
            return;
        }

        PersistTabGroupsOnOwnRowPreferenceAsync(value).SafeFireAndForget();
    }

    private async Task PersistTabGroupsOnOwnRowPreferenceAsync(bool value)
    {
        try
        {
            await _configManager.MergeSettingAsync(
                settings => settings.SessionTabGroupsOnOwnRow = value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("Failed to save the tab group row preference", ex);
        }
    }

    /// <summary>Saves the choice, made from the tab strip, of what a folder shows on its tabs.</summary>
    private void PersistSessionTabGroupNamingPreference(SessionTabGroupNaming value)
    {
        if (_applyingTabGroupingPreference)
        {
            return;
        }

        PersistSessionTabGroupNamingPreferenceAsync(value).SafeFireAndForget();
    }

    private async Task PersistSessionTabGroupNamingPreferenceAsync(SessionTabGroupNaming value)
    {
        try
        {
            await _configManager.MergeSettingAsync(
                settings => settings.SessionTabGroupNaming = value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("Failed to save the tab group naming preference", ex);
        }
    }

    private void OnApplicationStatusChanged(ApplicationStatus previous, ApplicationStatus current)
    {
        var metadata = ApplicationStatusMachine.GetMetadata(current);
        SetLocalizedApplicationStatus(metadata.DisplayKey);
        IsBusy = !metadata.AllowsUserAction;
    }

    private void OnLocaleChanged(string locale)
    {
        if (!_uiDispatcher.CheckAccess())
        {
            _ = _uiDispatcher.InvokeAsync(RefreshLocalizedShellState);
            return;
        }

        RefreshLocalizedShellState();
    }

    private void RefreshLocalizedShellState()
    {
        // Read before the panes are reworded: rewording the displayed tab's title or status re-derives
        // the status bar from the session, which would wipe an application status (a refusal, "saving").
        string? statusKey = _localizedApplicationStatusKey;
        bool sessionDerived = _statusTextIsSessionDerived;
        string statusText = StatusText;

        RefreshToolPaneWording();
        Connection.RefreshLocalizedText();

        if (statusKey is not null)
        {
            SetLocalizedApplicationStatus(statusKey);
        }
        else if (sessionDerived)
        {
            RefreshSessionStatusText();
        }
        else if (!string.Equals(StatusText, statusText, StringComparison.Ordinal))
        {
            // A sentence some feature wrote itself: the rewording must not replace it.
            StatusText = statusText;
        }

        OnPropertyChanged(nameof(DropToMergeText));
        OnPropertyChanged(nameof(ServerCountText));
        OnPropertyChanged(nameof(DeleteSessionTooltip));
        OnPropertyChanged(nameof(DetailActionHintsText));
        WindowTitle = _localizer.Format("WindowTitle", ServerCount);
        Session.RefreshLocalizedText();
    }

    /// <summary>
    /// Words the title and the ready status of every tool pane again, in every tab and every
    /// detached window. A pane whose title or status was written by anyone else since is left alone,
    /// and a name the user typed for the tab still wins through its display title.
    /// </summary>
    private void RefreshToolPaneWording()
    {
        foreach (SessionTabViewModel tab in Connection.AllOpenSessions.ToList())
        {
            SessionPaneModel primary = tab.PrimaryPane;
            foreach (SessionPaneModel pane in SplitTreeHelper.EnumerateLeaves(tab.RootContent).ToList())
            {
                try
                {
                    bool isPrimary = ReferenceEquals(pane, primary);

                    if (pane.ReworkedTitle() is { } title)
                    {
                        // The tab's own setter tells the header and the floating window.
                        if (isPrimary)
                        {
                            tab.Title = title;
                        }
                        else
                        {
                            pane.Title = title;
                        }
                    }

                    if (pane.ReworkedStatus() is { } status)
                    {
                        if (isPrimary)
                        {
                            tab.Status = status;
                        }
                        else
                        {
                            pane.Status = status;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // One broken wording must not stop the other panes or the rest of the refresh.
                    Core.Logging.FileLogger.Warn("Failed to reword a tool pane after a language change", ex);
                }
            }
        }
    }

    /// <summary>
    /// Follows whichever session is on screen, so the status bar can be re-derived when its
    /// condition changes rather than when someone remembers to say so.
    /// </summary>
    /// <remarks>
    /// The bar used to be written once, at connection, and never revised. A session that
    /// dropped left the sentence "Connected to: X" standing over a panel already announcing
    /// the disconnection. Adding one more write on the VNC drop path would have fixed VNC
    /// and left every other path exactly as wrong.
    /// </remarks>
    private void ObserveDisplayedSession()
    {
        SessionTabViewModel? session = DisplayedSession;
        if (ReferenceEquals(session, _observedSession))
        {
            return;
        }

        if (_observedSession is not null && _observedSessionHandler is not null)
        {
            _observedSession.PropertyChanged -= _observedSessionHandler;
        }

        _observedSession = session;

        if (session is not null)
        {
            _observedSessionHandler ??= (_, e) =>
            {
                if (string.Equals(e.PropertyName, nameof(SessionTabViewModel.Status), StringComparison.Ordinal)
                    || string.Equals(e.PropertyName, nameof(SessionTabViewModel.Title), StringComparison.Ordinal))
                {
                    RefreshSessionStatusText();
                }
            };
            session.PropertyChanged += _observedSessionHandler;
        }

        RefreshSessionStatusText();
    }

    /// <summary>
    /// States the displayed session's condition in the status bar, from the session itself.
    /// </summary>
    /// <remarks>
    /// An established session keeps the wording it has always had. Any other condition is
    /// named with the same short label the tab header uses, through the shared resolver, so
    /// the two surfaces cannot drift apart. A pane carrying a free-form failure reason shows
    /// that reason, because hiding a diagnostic behind "Error" helps nobody.
    /// </remarks>
    private void RefreshSessionStatusText()
    {
        SessionTabViewModel? session = DisplayedSession;
        if (session is null)
        {
            SetLocalizedApplicationStatus("StatusReady");
            return;
        }

        // Title, not DisplayTitle: the latter carries suffixes that would change the
        // sentence this bar has always shown for a connected session.
        string displayName = session.Title ?? string.Empty;
        string text;

        if (SessionStatusDisplay.IsEstablished(session.Status))
        {
            text = _localizer.Format("StatusConnected", displayName);
        }
        else
        {
            string? key = SessionStatusDisplay.ResolveKey(session.Status);
            string condition = key is null ? session.Status ?? string.Empty : _localizer[key];
            text = _localizer.Format("StatusSessionState", displayName, condition);
        }

        _isSettingLocalizedApplicationStatus = true;
        try
        {
            StatusText = text;
            _localizedApplicationStatusKey = null;
            _statusTextIsSessionDerived = true;
        }
        finally
        {
            _isSettingLocalizedApplicationStatus = false;
        }
    }

    private void SetLocalizedApplicationStatus(string localizationKey)
    {
        _isSettingLocalizedApplicationStatus = true;
        try
        {
            StatusText = _localizer[localizationKey];
            _localizedApplicationStatusKey = localizationKey;
        }
        finally
        {
            _isSettingLocalizedApplicationStatus = false;
        }
    }

    /// <summary>
    /// Forwards the instant-preview theme change from the Settings combo to
    /// the centralized <see cref="HeimdallThemeService"/>. The service performs the
    /// actual dictionary swap, DWM title bar update, and event broadcast.
    /// </summary>
    private void OnSettingsThemePreview(string themeName)
    {
        _themeService.ApplyTheme(themeName);
    }

    /// <summary>
    /// Forwards the instant-preview accent change from the Settings combo to
    /// the centralized <see cref="HeimdallThemeService"/>.
    /// </summary>
    private void OnSettingsAccentTintPreview(string accentTint)
    {
        _themeService.ApplyAccentTint(accentTint);
    }

    /// <summary>
    /// Mirrors <see cref="HeimdallThemeService.ThemeRevision"/> into <see cref="ThemeRevision"/>
    /// so XAML <c>MultiBinding</c>s re-run their brush-resolving converters after a swap.
    /// </summary>
    private void OnThemeServiceThemeChanged(string themeName)
    {
        ThemeRevision = _themeService.ThemeRevision;
    }

    /// <summary>
    /// Stops the scheduler. Called by <c>App.OnExit</c> during application
    /// shutdown. Thin forwarder to <see cref="ScheduledTasksViewModel.Dispose"/>
    /// so the existing external call site does not need to change.
    /// </summary>
    public void StopScheduler() => Scheduled.Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _workspaceLock.LockStateChanged -= OnWorkspaceLockStateChanged;
        _workspaceLock.CanLockChanged -= OnWorkspaceCanLockChanged;
        _appStatus.StatusChanged -= OnApplicationStatusChanged;
        _localizer.LocaleChanged -= OnLocaleChanged;
        _lastCastStore.Changed -= OnLastCastRecordingChanged;
        _lastCastStore.EmptyRecordingDropped -= OnEmptyCastRecordingDropped;
        Sidebar.Dispose();
        ToolsTab.Dispose();
        Tunnels.Dispose();
        Scheduled.Dispose();
        Session.Dispose();
        _configManager.SettingsChanged -= OnSettingsChanged;
        Settings.ConfigurationChanged -= _onConfigurationChanged;
        Settings.ServerInventoryChanged -= _onServerInventoryChanged;
        Settings.GatewayReferenceMutationHandler = null;
        Settings.ThemeChanged -= OnSettingsThemePreview;
        Settings.AccentTintChanged -= OnSettingsAccentTintPreview;
        Settings.Dispose();
        _themeService.ThemeChanged -= OnThemeServiceThemeChanged;
        ServerList.ToolSessionRequested -= _onToolSessionRequested;
        ServerList.StatusMessageRequested -= _onStatusMessageRequested;
        ServerList.PropertyChanged -= OnServerListPropertyChanged;
        ServerList.FolderLayoutChanged -= _onFolderLayoutChanged;
        Connection.PropertyChanged -= _connectionPropertyChangedHandler;
    }

    // ── Split operations (delegated to SplitService) ─────────────────

    public async Task SplitSessionWithServerAsync(
        SessionTabViewModel session,
        string serverId,
        Core.Models.SplitOrientation orientation,
        string? paneId = null)
    {
        await Split.SplitSessionWithServerAsync(session, serverId, orientation, paneId);
    }

    // --- Connect as... (transient ad-hoc protocol switch) ---

    /// <summary>
    /// Connects the given server's host using a chosen protocol as a transient
    /// ad-hoc session, carrying the username only (no password is propagated across
    /// protocols; credential autofill / external vault / prompt resolve the rest).
    /// Mirrors the Command Palette ad-hoc connect flow without persisting a profile.
    /// </summary>
    /// <param name="server">Carries the host and, when the protocol has one, the user name.</param>
    /// <param name="protocol">Connection type to open.</param>
    /// <param name="port">
    /// Port to reach, or null for the protocol's default. A discovered host is
    /// often listening somewhere other than the default, and the caller knows
    /// which port it found open.
    /// </param>
    public async Task ConnectServerAsProtocolAsync(
        ServerItemViewModel server,
        string protocol,
        int? port = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (string.IsNullOrWhiteSpace(protocol))
        {
            return;
        }

        var dto = BuildTransientProfile(server, protocol, port);
        var connType = dto.ConnectionType;
        var settings = await _configManager.LoadSettingsAsync();

        // Credential-safe logging: protocol only, never the typed host or the credentials.
        Core.Logging.FileLogger.Info($"Connect as {connType} ({Core.Logging.LogIdentity.QuickConnect})");

        var connectionService = ServerList.ConnectionService;
        ConnectionResult result = connType switch
        {
            "RDP" => await connectionService.ConnectRdpAsync(dto, settings),
            "SFTP" => await connectionService.ConnectSftpAsync(dto, settings),
            "VNC" => await connectionService.ConnectVncAsync(dto, settings),
            "TELNET" => await connectionService.ConnectTelnetAsync(dto, settings),
            _ => await connectionService.ConnectSshAsync(dto, settings),
        };

        string? connectWarning = connectionService.TakeConnectWarning(dto.Id);

        if (result.Success && result.Session is not null)
        {
            var tab = Connection.AddSession(
                dto.Id,
                dto.DisplayName,
                connType,
                settings.MaxEmbeddedSessions);

            tab.MarkAsAdHoc(dto);

            try
            {
                tab.HostControl = _embeddedSessionManager.CreateHostControl(
                    tab, dto.DisplayName, connType, result.Session, settings);
            }
            catch
            {
                Connection.CloseFailedMaterialization(tab);
                SessionCoordinator.SafeDisposeSessionResult(result.Session);
                throw;
            }
            tab.Status = SessionStatusTokens.Connected;
            StatusText = ConnectionService.WithConnectWarning(
                _localizer.Format(
                    "StatusConnected",
                    !string.IsNullOrWhiteSpace(dto.DisplayName) ? dto.DisplayName : dto.RemoteServer),
                connectWarning);
        }
        else if (result.Success)
        {
            // External mode: a process was launched; keep a lightweight ad-hoc tab.
            var tab = Connection.AddSession(dto.Id, dto.DisplayName, connType);
            tab.MarkAsAdHoc(dto);
            tab.Status = SessionStatusTokens.LaunchedExternalClient;
            Session.FollowExternalClient(tab, result.ExternalClientExited).SafeFireAndForget();
            StatusText = ConnectionService.WithConnectWarning(
                _localizer["StatusLaunchedExternalClient"],
                connectWarning);
        }
        else
        {
            StatusText = result.ErrorMessage ?? _localizer["ErrorConnectionFailed"];
        }
    }

    /// <summary>
    /// Builds a transient (never persisted) <see cref="ServerProfileDto"/> that connects
    /// the server's host with the chosen protocol. Carries the host and protocol default
    /// port, plus the username when that protocol supports a profile username. No password
    /// is set. The Id is prefixed <c>adhoc-</c> so the session is treated as ad-hoc. Pure helper (no
    /// connection) for unit testing.
    /// </summary>
    internal static ServerProfileDto BuildTransientProfile(
        ServerItemViewModel server,
        string protocol,
        int? port = null)
    {
        var connType = protocol.ToUpperInvariant();
        var host = server.RemoteServer ?? string.Empty;
        var username = server.Username ?? string.Empty;
        var displayName = !string.IsNullOrWhiteSpace(host) ? host : server.DisplayName;

        var dto = new ServerProfileDto
        {
            Id = AdHocProfileIds.Prefix + Guid.NewGuid().ToString("N"),
            DisplayName = displayName,
            RemoteServer = host,
            ConnectionType = connType,
        };
        // A fresh identifier per launch, so an RDP certificate approval keyed on it would never
        // be found again; the mark makes the check key on the host instead.
        dto.MarkAsTypedDestination();

        switch (connType)
        {
            case "RDP":
                dto.RemotePort = port ?? DefaultPorts.Rdp;
                dto.RdpUsername = username;
                break;
            case "SFTP":
                dto.SshPort = port ?? DefaultPorts.Sftp;
                dto.SshUsername = username;
                break;
            case "VNC":
                // VNC has no username field; it authenticates with a password resolved at connect.
                dto.VncPort = port ?? DefaultPorts.Vnc;
                break;
            case "TELNET":
                dto.TelnetPort = port ?? DefaultPorts.Telnet;
                break;
            default: // SSH
                dto.SshPort = port ?? DefaultPorts.Ssh;
                dto.SshUsername = username;
                break;
        }

        return dto;
    }

    /// <summary>
    /// Opens a session for a host a tool discovered, with no saved profile behind it.
    /// </summary>
    /// <remarks>
    /// The request has already been validated by
    /// <see cref="SessionLaunchRequest.TryParse"/>; what arrives here is a known
    /// protocol, an address or host name, and a port in range. Deciding whether the
    /// user wants it is the caller's job, because the document carrying the link may
    /// have come from anywhere.
    /// </remarks>
    public Task ConnectAdHocSessionAsync(SessionLaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var server = new ServerItemViewModel
        {
            RemoteServer = request.Host,
            DisplayName = request.Host,
            Username = request.Username ?? string.Empty,
            ConnectionType = request.Protocol
        };

        return ConnectServerAsProtocolAsync(server, request.Protocol, request.Port);
    }

    /// <summary>
    /// Files a host a tool discovered as a saved server, through the ordinary Add
    /// Server dialog so the user confirms it and can change anything before it is
    /// written.
    /// </summary>
    /// <remarks>
    /// This is the persistent counterpart of <see cref="ConnectAdHocSessionAsync"/>:
    /// the same validated request, kept rather than dialled. The profile handed to
    /// the dialog is the transient one, which carries the host and the protocol's
    /// port in the field that protocol reads; the command that receives it assigns a
    /// fresh identifier and marks the origin manual before anything is persisted.
    /// </remarks>
    /// <param name="request">The session the discovered host offers.</param>
    /// <param name="displayName">Name to file it under, or null to use the host.</param>
    public Task AddDiscoveredServerAsync(SessionLaunchRequest request, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(request);

        var server = new ServerItemViewModel
        {
            RemoteServer = request.Host,
            DisplayName = request.Host,
            Username = request.Username ?? string.Empty,
            ConnectionType = request.Protocol
        };

        var template = BuildTransientProfile(server, request.Protocol, request.Port);
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            template.DisplayName = displayName;
        }

        return ServerList.SaveAdHocAsProfileCommand.ExecuteAsync(template);
    }

    public void MergeExistingSession(
        SessionTabViewModel target,
        string sourceSessionId,
        Core.Models.SplitOrientation orientation,
        string? targetPaneId = null)
    {
        Split.MergeExistingSession(target, sourceSessionId, orientation, targetPaneId);
    }

    public Task SwapSplitPanesAsync(SessionTabViewModel session, string? paneId = null)
    {
        return Split.SwapSplitPanesAsync(session, paneId);
    }

    public void ToggleSplitOrientation(SessionTabViewModel session, string? paneId = null)
    {
        Split.ToggleSplitOrientation(session, paneId);
    }

    [RelayCommand]
    private async Task CloseSecondaryPane(SessionTabViewModel? session)
    {
        if (session is null || !session.IsSplit) return;

        SessionPaneModel? secondaryPane = session.SecondaryPaneOrNull;
        if (secondaryPane is not null)
        {
            await ClosePaneAsync(session, secondaryPane.PaneId);
        }
    }

    /// <summary>
    /// Closes one pane, honouring its close guard.
    /// </summary>
    /// <remarks>
    /// The protocol itself lives in <see cref="PaneCloseCoordinator"/>, beside the arbiter it
    /// negotiates with. This stays as the shell's entry point because the views call it.
    /// </remarks>
    public Task<PaneCloseResult> ClosePaneAsync(
        SessionTabViewModel session,
        string paneId,
        DisconnectReason reason = DisconnectReason.UserAction,
        CloseIntent intent = CloseIntent.Interactive)
        => _paneCloseCoordinator.ClosePaneAsync(session, paneId, reason, intent);

    [RelayCommand]
    private async Task ReconnectSecondaryAsync(SessionTabViewModel? session)
    {
        if (session is null || !session.IsSplit) return;

        SessionPaneModel? secondaryPane = session.SecondaryPaneOrNull;
        if (secondaryPane is not null)
        {
            await ReconnectPaneAsync(session, secondaryPane.PaneId);
        }
    }

    public async Task ReconnectPaneAsync(SessionTabViewModel session, string paneId)
    {
        await Split.ReconnectPaneAsync(session, paneId);
    }

    public void CleanupOrphanedPane(string serverId)
    {
        Split.CleanupOrphanedPane(serverId);
    }

    /// <summary>
    /// Localized button text for the secondary pane reconnect button.
    /// </summary>
    public string ReconnectSecondaryButtonText => _localizer["SplitReconnectSecondary"];

    /// <summary>
    /// Localized button text for the secondary pane close button.
    /// </summary>
    public string CloseSecondaryButtonText => _localizer["SplitCloseSecondary"];

    /// <summary>
    /// Localized text for the drag-to-split drop zone.
    /// </summary>
    public string DropToMergeText => _localizer["SplitDropToMerge"];

    /// <summary>
    /// Tooltip of the detail pane's Delete button, naming the gesture with the context menus' label.
    /// </summary>
    /// <remarks>
    /// The gesture texts below take their key labels as arguments instead of spelling them out:
    /// the menus were corrected to plain Delete while these went on teaching Ctrl+Del, and one
    /// label read in one place cannot disagree with itself.
    /// </remarks>
    public string DeleteSessionTooltip =>
        _localizer.Format("TooltipDelete", _localizer["TreeCtxGestureDelete"]);

    /// <summary>The hint line under the detail pane's buttons.</summary>
    public string DetailActionHintsText =>
        _localizer.Format(
            "DetailActionHints",
            _localizer["TreeCtxGestureEdit"],
            _localizer["TreeCtxGestureDelete"]);

    /// <summary>The body of the F1 keyboard shortcut help.</summary>
    public string HelpShortcutsText =>
        _localizer.Format(
            "HelpShortcutsContent",
            _localizer["TreeCtxGestureAddServer"],
            _localizer["TreeCtxGestureEdit"],
            _localizer["TreeCtxGestureDelete"]);

    /// <summary>
    /// Tracks a tool ID as recently used for the palette's "recent tools" section.
    /// </summary>
    public void TrackRecentTool(string toolId) => _recentTools.Track(toolId);

    public string Localize(string key)
    {
        return _localizer[key];
    }

    /// <summary>
    /// Provides access to the localization manager for components that need
    /// to resolve i18n keys outside the view model (e.g., floating windows).
    /// </summary>
    public LocalizationManager GetLocalizer() => _localizer;

    /// <summary>The sessions the tree lists, local and shared, change the status bar count.</summary>
    private void OnServerListPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ServerListViewModel.SharedServerCount))
        {
            OnPropertyChanged(nameof(ServerCountText));
        }
        else if (e.PropertyName == nameof(ServerListViewModel.LocalServerCount))
        {
            ServerCount = ServerList.LocalServerCount;
        }
    }

    /// <summary>Reloads the whole configuration from the store after a settings save.</summary>
    /// <remarks>
    /// The servers are read first, so that no await separates the choice of the settings snapshot
    /// from its application: a save published during the servers read is then the one applied.
    /// </remarks>
    internal async Task ReloadConfigurationFromStoreAsync()
    {
        List<ServerProfileDto> servers = await _configManager.LoadServersAsync();
        await ReloadConfigurationAsync(await LoadNewestSettingsAsync(), servers);
    }

    /// <summary>
    /// Loads the settings and returns the newest snapshot the manager has published since.
    /// </summary>
    /// <remarks>
    /// A load can return a document older than an echo already raised, when a save completes while
    /// it reads. The snapshot read after the load is never older than the load itself.
    /// </remarks>
    private async Task<AppSettings> LoadNewestSettingsAsync()
    {
        AppSettings loaded = await _configManager.LoadSettingsAsync();
        return NewestSettingsOr(loaded);
    }

    /// <summary>
    /// The manager's published snapshot, or <paramref name="fallback"/> for a manager that keeps none.
    /// </summary>
    /// <remarks>
    /// Read again after every await that sits between a settings read and its application: an
    /// echo can publish a newer snapshot meanwhile, and the older one must not overwrite it.
    /// </remarks>
    private AppSettings NewestSettingsOr(AppSettings fallback)
        => _configManager.CurrentSettings ?? fallback;

    /// <summary>Reloads the whole configuration from the settings and servers given.</summary>
    /// <remarks>
    /// <c>_currentSettings</c>, the session list, the settings panel and the scheduled tasks take
    /// <paramref name="settings"/> as given. The tab grouping choice does not: it follows the
    /// manager's published snapshot when one exists (see <see cref="ApplyTabGroupingPreference"/>),
    /// and takes the argument only from a manager that keeps none. The reload after a settings
    /// save goes through <see cref="ReloadConfigurationFromStoreAsync"/>.
    /// </remarks>
    internal async Task ReloadConfigurationAsync(AppSettings settings, List<ServerProfileDto>? servers = null)
    {
        _currentSettings = settings;
        var currentServers = servers ?? await _configManager.LoadServersAsync();

        ServerCount = currentServers.Count;
        ServerList.LoadServers(currentServers, settings);
        ApplyTabGroupingPreference(settings);
        Settings.LoadFromSettings(settings);
        await Settings.RefreshVaultStatusAsync();
        Scheduled.Load(settings);
        WindowTitle = _localizer.Format("WindowTitle", ServerCount);
    }

    /// <summary>
    /// Reloads the saved sessions and nothing else.
    /// </summary>
    /// <remarks>
    /// The sibling of <see cref="ReloadConfigurationAsync"/> for writes made from inside the settings
    /// panel. That one reseeds the panel from disk too, which discards whatever the user has not
    /// saved yet.
    /// </remarks>
    internal async Task ReloadServerInventoryAsync()
    {
        AppSettings settings = _currentSettings ?? await _configManager.LoadSettingsAsync();
        List<ServerProfileDto> servers = await _configManager.LoadServersAsync();

        ServerCount = servers.Count;
        ServerList.LoadServers(servers, settings);
        WindowTitle = _localizer.Format("WindowTitle", ServerCount);
    }

    // ── Tool tabs ────────────────────────────────────────────────

    /// <summary>
    /// Opens a non-connection tool as a session tab, bypassing
    /// ConnectionService and ConnectionStateMachine entirely.
    /// </summary>
    /// <remarks>
    /// A tool whose pack is switched off, or forbidden by policy, is refused before anything else:
    /// no session is added, no existing tab is focused, and the status bar names the reason. A
    /// successful open or focus records the tool as recently used unless <paramref name="recordRecent"/>
    /// is false, so no caller records it itself. A tool whose open fails is never recorded.
    /// </remarks>
    /// <param name="recordRecent">Whether a successful open or focus counts as a recent use; the routes that never recorded pass false.</param>
    /// <param name="titleWording">How the title is worded again after a language change; null when the title is a name the user or the inventory gave, which a language change must not touch.</param>
    /// <returns>What happened to the request; <see cref="ToolOpenOutcome.Refused"/> is not an error.</returns>
    internal async Task<ToolOpenOutcome> OpenToolTabAsync(string toolId, string title, ToolContext? context, bool recordRecent = true, Func<string>? titleWording = null)
    {
        await Task.CompletedTask;

        if (TryRefuseTool(toolId))
        {
            return ToolOpenOutcome.Refused;
        }

        var connectionType = $"TOOL:{toolId.ToUpperInvariant()}";

        // The tab of a recipe tool says what it is whichever route opened it: the recipe's own name,
        // then the word "Recipe" and its author, marked as unverified.
        title = TitleOfToolTab(ToolRegistry.GetById(toolId), title, _localizer.GetString);

        // A command captured from a terminal lands in the library tab already open rather than
        // in a second one. The capture carries the session's host, which would otherwise make
        // it an open "with context" below, and every capture would add a tab.
        if (CommandCapture.FromContext(context) is { } capture
            && string.Equals(toolId, ToolRegistry.CommandLibraryToolId, StringComparison.OrdinalIgnoreCase))
        {
            var openLibrary = Connection.ActiveSessions
                .FirstOrDefault(s => s.ConnectionType == connectionType && s.HostControl is ICommandCaptureTarget);
            if (openLibrary?.HostControl is ICommandCaptureTarget target)
            {
                Connection.ActiveSession = openLibrary;
                target.PrefillNewAction(capture);
                TrackRecentToolWhen(recordRecent, toolId);
                return ToolOpenOutcome.FocusedExisting;
            }
        }

        // Singleton behavior: reuse existing tab for tools that have no context
        // (e.g., Password Generator, UUID, Chmod). Network tools or tools opened
        // with a specific argument are allowed to have multiple instances.
        var isNetworkTool = ToolRegistry.IsNetworkTool(toolId);
        // A document body handed over is context too: focusing an open tab would drop it.
        var hasContext = !string.IsNullOrWhiteSpace(context?.TargetHost)
            || !string.IsNullOrWhiteSpace(context?.Argument)
            || !string.IsNullOrEmpty(context?.DocumentContent);

        if (!isNetworkTool && !hasContext)
        {
            // A tab whose recipe was replaced or removed since it was opened is not the tool any
            // more: it stays for the user to close, and opening the tool makes a fresh one.
            // Nor is a recipe tab aimed at a session host: it would run against that host while
            // this request names none.
            bool isRecipe = ToolRegistry.GetById(toolId) is { IsRecipe: true };
            var existing = Connection.ActiveSessions
                .FirstOrDefault(s => s.ConnectionType == connectionType
                    && s.HostControl is not IStaleToolView { IsStale: true }
                    && !(isRecipe && s.PrimaryPane.OpenedForSessionHost));
            if (existing is not null)
            {
                Connection.ActiveSession = existing;

                // Bridge case: an already-open Command Library tab is focused
                // rather than re-created, so apply the requested preselection to
                // the live instance (a fresh open handles it via Initialize).
                if (!string.IsNullOrWhiteSpace(context?.InitialActionId)
                    && existing.HostControl is Views.Tools.CommandLibraryView commandLibraryView)
                {
                    commandLibraryView.PreselectAction(context.InitialActionId!);
                }

                TrackRecentToolWhen(recordRecent, toolId);
                return ToolOpenOutcome.FocusedExisting;
            }
        }

        var sessionId = $"tool-{toolId.ToLowerInvariant()}-{Guid.NewGuid():N}";

        var tab = Connection.AddSession(sessionId, title, connectionType);
        tab.PrimaryPane.OpenedForSessionHost = !string.IsNullOrWhiteSpace(context?.TargetHost);

        // A recipe tab always carries the descriptor's own wording; any other tab is reworded only
        // when its route said how, never by guessing from what the title happens to equal.
        ToolDescriptor? opened = ToolRegistry.GetById(toolId);
        Func<string>? wording = opened is { IsRecipe: true }
            ? () => RecipeToolText.TabTitle(opened, _localizer.GetString)
            : titleWording;
        if (wording is not null)
        {
            tab.PrimaryPane.UseTitleWording(wording);
        }

        try
        {
            tab.HostControl = _embeddedSessionManager.CreateToolControl(
                tab, toolId, context, _currentSettings);
            // Deliberately free text rather than a state token: a tool pane is not a session, and
            // the connected-session census must not count it as one.
            tab.Status = _localizer["StatusReady"];
            tab.PrimaryPane.UseStatusWording(() => _localizer["StatusReady"]);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error($"Failed to create tool control: {toolId}", ex);
            Connection.CloseFailedMaterialization(tab);
            throw;
        }

        TrackRecentToolWhen(recordRecent, toolId);
        return ToolOpenOutcome.Opened;
    }

    /// <summary>
    /// A wording that says the plain label of the tool <paramref name="toolId"/> in the current
    /// language, or null for a tool the registry does not know.
    /// </summary>
    private Func<string>? ToolLabelWording(string toolId)
    {
        ToolDescriptor? descriptor = ToolRegistry.GetById(toolId);
        return descriptor is null ? null : () => RecipeToolText.TabTitle(descriptor, _localizer.GetString);
    }

    /// <summary>
    /// The title of a tool tab: the one the route asked for, except for a recipe tool, whose tab
    /// always says what it is whichever route opened it.
    /// </summary>
    internal static string TitleOfToolTab(ToolDescriptor? descriptor, string requestedTitle, Func<string, string> localize)
        => descriptor is { IsRecipe: true } ? RecipeToolText.TabTitle(descriptor, localize) : requestedTitle;

    private void TrackRecentToolWhen(bool recordRecent, string toolId)
    {
        if (recordRecent)
        {
            TrackRecentTool(toolId.ToUpperInvariant());
        }
    }

    /// <summary>
    /// Refuses a tool whose pack is switched off or forbidden by policy, telling the user why
    /// through the status bar. An unknown id is not refused: it keeps its placeholder tab.
    /// </summary>
    /// <returns>True when the tool was refused.</returns>
    private bool TryRefuseTool(string toolId)
    {
        ToolAvailabilityState state = ToolAvailability.GetState(toolId);
        if (!ToolUnavailableException.IsRefusal(state))
        {
            return false;
        }

        // A recipe is named the way its tab names it, so a refusal never shows its name without its author.
        ToolDescriptor? refused = ToolRegistry.GetById(toolId);
        string label = refused is null ? toolId : RecipeToolText.TabTitle(refused, _localizer.GetString);
        StatusText = _localizer.Format(ToolUnavailableException.MessageKeyFor(state), label);
        Core.Logging.FileLogger.Info($"Tool '{toolId}' refused: {state}.");
        return true;
    }
}
