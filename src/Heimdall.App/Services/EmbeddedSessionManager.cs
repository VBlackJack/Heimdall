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

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;
using Heimdall.Rdp.Display;
using Heimdall.Sftp;
using Heimdall.Ssh;
using WinForms = System.Windows.Forms;

namespace Heimdall.App.Services;

/// <summary>
/// Creates visual hosts for connection sessions so the shell can render
/// embedded protocol surfaces without teaching the ViewModel layer about WPF.
/// </summary>
public sealed class EmbeddedSessionManager : IEmbeddedSessionManager, IDisposable
{
    internal const int DefaultRdpResizeEnableDelayMs = AppSettings.DefaultRdpResizeEnableDelayMs;
    private static readonly ConditionalWeakTable<SessionTabViewModel, PendingReconnectState>
        PendingReconnectStates = new ConditionalWeakTable<SessionTabViewModel, PendingReconnectState>();

    private readonly LocalizationManager _localizer;
    private readonly SharedCredentialApplier? _sharedCredentials;
    private readonly IDialogService _dialogService;
    private readonly HostKeyStore _hostKeyStore;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly ToolRegistry _toolRegistry;
    private readonly IToolAvailability _toolAvailability;
    private readonly ITunnelService _tunnelService;
    private readonly ISessionLogService _sessionLogService;
    private readonly ISessionEventLog _sessionEventLog;

    /// <summary>
    /// One pool for the life of the application, so a session that follows another can
    /// inherit its RDP control. Creating a control that ever connects costs a measured 66
    /// kernel handles the operating system never returns; reusing one costs about 3.
    /// </summary>
    /// <remarks>
    /// Its capacity and idle expiry are read from the live settings on every release and
    /// trim, so the settings screen applies without a restart; a manager built without a
    /// configuration source runs on the pool's own defaults. Disposed with the manager, which
    /// the application does before its first exit await, so the idle controls do not outlive
    /// the sessions they served.
    /// </remarks>
    private readonly PooledRdpHostProvider _rdpHostProvider;
    private bool _disposed;

    // The live SFTP panes, held weakly so a closed pane is never kept alive by the manager: the
    // sudo button of each one is refreshed when the sudo setting changes.
    private readonly object _sftpViewModelsLock = new();
    private readonly List<WeakReference<EmbeddedSftpViewModel>> _sftpViewModels = [];
    private readonly ISessionOperationLog _sessionOperationLog;
    private readonly ConfigManager _configManager;

    /// <summary>
    /// The live effective mode of the SFTP root-fallback setting (the setting capped by the
    /// organisation policy), handed to every file pane so it reads it at each act.
    /// </summary>
    private readonly Func<SftpSudoFallbackMode>? _sftpSudoFallbackProvider;

    /// <summary>
    /// The pins of web console certificates. The app's singleton, so a trust given in one tab
    /// holds in the next and is persisted; a fresh in-memory one when none is supplied.
    /// </summary>
    private readonly WebCertificateTrust _webCertificateTrust;
    private readonly WebZoomMemory _webZoomMemory;
    private ConfigGatewayInventory? _gatewayInventory;

    /// <summary>
    /// Optional callback invoked when a terminal view broadcasts input.
    /// Parameters: (byte[] data, object? senderView).
    /// Wired by MainViewModel to relay keystrokes to all other terminals.
    /// </summary>
    public Action<byte[], object?>? BroadcastCallback { get; set; }

    /// <summary>
    /// Optional callback invoked when an embedded view's Split button is clicked.
    /// Parameters: (SessionTabViewModel session).
    /// Wired by MainWindow code-behind to show the split picker context menu.
    /// </summary>
    public Action<SessionTabViewModel>? SplitRequestedCallback { get; set; }

    /// <summary>
    /// Func that returns the current broadcast mode state.
    /// Wired by MainViewModel so newly created views show the badge immediately.
    /// </summary>
    public Func<bool>? IsBroadcastActive { get; set; }

    /// <summary>
    /// Optional callback invoked when an embedded session view requests reconnection.
    /// Parameters: (SessionTabViewModel session, string serverId, string connectionType).
    /// Wired by MainViewModel to restart the connection using the original server.
    /// </summary>
    public Action<SessionTabViewModel, string, string>? ReconnectRequestedCallback { get; set; }

    /// <summary>
    /// Optional callback invoked when an embedded split-pane view requests reconnection.
    /// Parameters: (SessionTabViewModel session, SessionPaneModel pane).
    /// Wired by MainViewModel to reconnect only the owning pane.
    /// </summary>
    public Action<SessionTabViewModel, SessionPaneModel>? ReconnectPaneRequestedCallback { get; set; }

    /// <inheritdoc />
    public Action<SessionTabViewModel, SessionPaneModel?>? HostReconnectRequestedCallback { get; set; }

    /// <inheritdoc />
    public Action<SessionTabViewModel, SessionPaneModel?>? HostCloseRequestedCallback { get; set; }

    /// <summary>
    /// Optional callback invoked when an embedded view requests user-driven disconnect.
    /// Parameters: (SessionTabViewModel session, SessionPaneModel pane, DisconnectReason reason).
    /// Wired by MainViewModel to close the owning pane or tab through the shared lifecycle path.
    /// </summary>
    public Action<SessionTabViewModel, SessionPaneModel, DisconnectReason>? DisconnectRequestedCallback { get; set; }

    /// <summary>
    /// Optional callback invoked when an embedded RDP view requests server profile editing.
    /// Parameters: (string serverId).
    /// Wired by MainViewModel to open the existing server edit flow.
    /// </summary>
    public Action<string>? EditServerRequestedCallback { get; set; }

    /// <summary>
    /// Optional callback invoked when an embedded view's disconnect overlay
    /// requests the tab itself be closed (the user clicked "Close" rather than
    /// "Reconnect" or "Dismiss"). Parameters: (SessionTabViewModel session).
    /// Wired by <c>SessionCoordinator</c> to call
    /// <c>ConnectionViewModel.CloseSessionAsync</c>.
    /// </summary>
    public Action<SessionTabViewModel>? CloseRequestedCallback { get; set; }

    /// <summary>
    /// Optional callback invoked when the user drops local files onto a connected SSH terminal.
    /// Parameters: (SessionTabViewModel tab, EmbeddedSshView view, IReadOnlyList&lt;string&gt; localPaths, string? remoteCwd).
    /// </summary>
    public Action<SessionTabViewModel, EmbeddedSshView, IReadOnlyList<string>, string?>? TerminalFilesDroppedCallback { get; set; }

    /// <summary>
    /// Optional callback for cross-tool navigation. Allows tool views to open other tools.
    /// Parameters: (string toolId, string title, ToolContext? context).
    /// Wired by MainViewModel to delegate to <c>OpenToolTabAsync</c>.
    /// </summary>
    public Func<string, string, ToolContext?, Task>? OpenToolCallback { get; set; }

    /// <summary>
    /// Optional callback that opens a session against a host that is not a saved
    /// server. Lets a tool act on what it discovered: a node of an exported
    /// network diagram carries the host it drew, and activating it connects.
    /// Wired by MainViewModel to delegate to <c>ConnectAdHocSessionAsync</c>.
    /// </summary>
    public Func<SessionLaunchRequest, Task>? OpenSessionCallback { get; set; }

    /// <summary>
    /// Optional callback that files a discovered host as a saved server. The
    /// session says how to reach it, the name says what to call it, and the user
    /// still confirms in the Add Server dialog.
    /// Wired by MainViewModel to delegate to <c>AddDiscoveredServerAsync</c>.
    /// </summary>
    public Func<SessionLaunchRequest, string?, Task>? AddServerCallback { get; set; }

    /// <summary>
    /// Where every terminal view notes the size its page reports, so a connect with no measurable
    /// view can fall back on it. Set by the session coordinator, which also reads it.
    /// </summary>
    internal TerminalSizeHints? SizeHints { get; set; }

    /// <summary>
    /// What keeps the text of an unsaved inline edit when a file pane is torn down without the
    /// user's consent. A property, as <see cref="SizeHints"/> is, and set by the container that
    /// builds the manager: the constructor is pinned, and a manager built without it (a test)
    /// leaves every pane to tear down as it always did.
    /// </summary>
    internal InlineEditRecovery? EditRecovery { get; set; }

    public EmbeddedSessionManager(
        LocalizationManager localizer,
        IDialogService dialogService,
        HostKeyStore hostKeyStore,
        ConnectionStateMachine connectionSm,
        ToolRegistry toolRegistry,
        ITunnelService tunnelService,
        ISessionLogService sessionLogService,
        ISessionEventLog sessionEventLog,
        ISessionOperationLog sessionOperationLog,
        ConfigManager configManager,
        IToolAvailability toolAvailability,
        WebCertificateTrust? webCertificateTrust = null,
        WebZoomMemory? webZoomMemory = null,
        SharedCredentialApplier? sharedCredentials = null,
        Func<SftpSudoFallbackMode>? sftpSudoFallbackProvider = null)
    {
        _sftpSudoFallbackProvider = sftpSudoFallbackProvider;
        _sharedCredentials = sharedCredentials;
        _webCertificateTrust = webCertificateTrust ?? new WebCertificateTrust();
        _webZoomMemory = webZoomMemory ?? new WebZoomMemory();
        _localizer = localizer;
        _dialogService = dialogService;
        _hostKeyStore = hostKeyStore;
        _connectionSm = connectionSm;
        _toolRegistry = toolRegistry;
        _toolAvailability = toolAvailability;
        _tunnelService = tunnelService;
        _sessionLogService = sessionLogService;
        _sessionEventLog = sessionEventLog;
        _sessionOperationLog = sessionOperationLog;
        _configManager = configManager;
        _rdpHostProvider = new PooledRdpHostProvider(
            () => PooledRdpHostProvider.ResolveCapacity(_configManager?.CurrentSettings),
            () => PooledRdpHostProvider.ResolveIdleExpiry(_configManager?.CurrentSettings));
        SubscribeToSettings();
    }

    // Tests build the manager without a configuration source, hence the guard.
    private void SubscribeToSettings()
    {
        if (_configManager is not null)
        {
            _configManager.SettingsChanged += OnSettingsChanged;
        }
    }

    /// <summary>
    /// Registers an SFTP pane so its sudo button follows the setting; the registration is weak.
    /// </summary>
    internal void TrackSftpViewModel(EmbeddedSftpViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        lock (_sftpViewModelsLock)
        {
            _ = _sftpViewModels.RemoveAll(static reference => !reference.TryGetTarget(out _));
            _sftpViewModels.Add(new WeakReference<EmbeddedSftpViewModel>(viewModel));
        }
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        _ = settings;

        List<EmbeddedSftpViewModel> live = [];
        lock (_sftpViewModelsLock)
        {
            _ = _sftpViewModels.RemoveAll(static reference => !reference.TryGetTarget(out _));
            foreach (WeakReference<EmbeddedSftpViewModel> reference in _sftpViewModels)
            {
                if (reference.TryGetTarget(out EmbeddedSftpViewModel? viewModel))
                {
                    live.Add(viewModel);
                }
            }
        }

        // Each pane reads the setting live and marshals the change to its own UI dispatcher.
        foreach (EmbeddedSftpViewModel viewModel in live)
        {
            viewModel.RefreshSudoModeAvailability();
        }
    }

    /// <summary>The pool the RDP session views draw their controls from. Exposed for diagnostics and tests.</summary>
    internal PooledRdpHostProvider RdpHostProvider => _rdpHostProvider;

    /// <summary>Releases the idle RDP controls. Idempotent.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_configManager is not null)
        {
            _configManager.SettingsChanged -= OnSettingsChanged;
        }

        lock (_sftpViewModelsLock)
        {
            _sftpViewModels.Clear();
        }

        _rdpHostProvider.Dispose();
    }

    /// <summary>
    /// Builds the RDP session view and hands it the shared host pool.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="CreateHostControl"/>, and internal, so the provider a session
    /// ends up holding can be observed without acquiring an ActiveX control. The view's own
    /// default provider is the transient one, which builds and destroys a control per session at
    /// a measured 66 kernel handles each; losing the assignment below would revert pooling with
    /// nothing to notice it.
    /// </remarks>
    internal EmbeddedRdpView CreateRdpView()
    {
        return new EmbeddedRdpView
        {
            HostProvider = _rdpHostProvider,
            SessionEventLog = _sessionEventLog,
            // Read the LIVE global toggle at the seam (ConfigManager.CurrentSettings is replaced
            // on Save/Merge/Load), so enabling session logging takes effect without a restart.
            SessionLoggingEnabledProvider = () =>
                _configManager.CurrentSettings?.SessionLoggingEnabled ?? false
        };
    }

    /// <summary>
    /// The header actions of a Citrix view: Split goes to the split the tab menu uses, Close to
    /// the shared pane lifecycle, and an ended session reaches the status and the state machine.
    /// </summary>
    private void WireCitrixView(EmbeddedCitrixView view, SessionTabViewModel sessionTab)
    {
        view.RequestSplit += (_) => SplitRequestedCallback?.Invoke(sessionTab);
        view.CloseRequested += () => RequestHostClose(sessionTab, view.OwningPane);
        view.RunningChanged += (running) =>
        {
            // Running again after an end (the application window appeared after the sign-in window
            // closed): Disconnected only leads back through Initializing. Only a tracked session
            // walks, so a torn-down one is not brought back.
            string serverId = view.OwningPane?.ServerId ?? sessionTab.ServerId;
            if (running && _connectionSm.GetStateData(serverId)?.CurrentState == ConnectionState.Disconnected)
            {
                _connectionSm.TryTransition(serverId, ConnectionState.Initializing);
                _connectionSm.TryTransition(serverId, ConnectionState.ValidatingConfig);
                _connectionSm.TryTransition(serverId, ConnectionState.LaunchingCitrix);
            }

            _connectionSm.TryTransition(
                view.OwningPane?.ServerId ?? sessionTab.ServerId,
                running ? ConnectionState.Connected : ConnectionState.Disconnected);
            string status = running ? SessionStatusTokens.Connected : SessionStatusTokens.Disconnected;
            WriteHostStatus(sessionTab, view.OwningPane, status);
        };
    }

    public object CreateHostControl(
        SessionTabViewModel sessionTab,
        string displayName,
        string connectionType,
        ISessionResult session,
        AppSettings? settings = null,
        string? initialRemotePath = null)
    {
        ArgumentNullException.ThrowIfNull(sessionTab);
        ArgumentNullException.ThrowIfNull(session);

        var antiIdleInterval = settings?.AntiIdleIntervalSeconds ?? 60;
        var sshKeepAliveInterval = settings?.SshTmoutResetIntervalSeconds ?? AppSettings.DefaultSshTmoutResetIntervalSeconds;

        if (string.Equals(connectionType, "RDP", StringComparison.OrdinalIgnoreCase) &&
            session is RdpSessionResult rdp)
        {
            var view = CreateRdpView();
            var rdpSettings = settings ?? new AppSettings();
            var (runtimeServer, multimonFallbackStatusKey) = ResolveEmbeddedRdpRuntimeServer(rdp.Server);
            view.SessionLoggingOverride = runtimeServer.SessionLoggingOverride;

            // The route the tunnel carrying this connection was dialled through, composed at the
            // dial and kept apart from the materialisation snapshot below. Only the certificate
            // question reads it, and only to name the gateway the certificate actually arrived
            // through: rdpSettings is a later clone and carries any gateway edited while the
            // tunnel was still being established.
            view.GatewayRoute = rdp.GatewayRoute;
            var globalResizeDelay = settings?.RdpResizeEnableDelayMs ?? DefaultRdpResizeEnableDelayMs;
            if (globalResizeDelay < 0)
            {
                Core.Logging.FileLogger.Warn(
                    $"EmbeddedSessionManager.RdpResizeEnableDelayMs invalid global value={globalResizeDelay}; fallback={DefaultRdpResizeEnableDelayMs}");
            }

            var resizeDelay = ResolveRdpResizeEnableDelayMs(runtimeServer.RdpResizeEnableDelayMs, globalResizeDelay);
            view.InitializeSession(
                runtimeServer,
                sessionTab,
                rdpSettings,
                antiIdleInterval,
                _localizer,
                rdp.TunnelPort,
                resizeDelay,
                _connectionSm,
                multimonFallbackStatusKey,
                _tunnelService.GetRecentForwardedPortFailure);
            WireSplitRequested(view, sessionTab);
            view.ReconnectRequested += () => RequestHostReconnect(sessionTab, view.OwningPane);
            view.DisconnectRequested += () =>
                DisconnectRequestedCallback?.Invoke(
                    sessionTab,
                    view.OwningPane ?? sessionTab.PrimaryPane,
                    DisconnectReason.UserAction);
            view.EditServerRequested += serverId => EditServerRequestedCallback?.Invoke(serverId);
            view.CloseRequested += () => RequestHostClose(sessionTab, view.OwningPane);
            return view;
        }

        if (string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase) &&
            session is SshSessionResult sshResult)
        {
            // Legacy SSH materialization path. The normal SSH pipeline now mounts
            // the view earlier via CreateConnectingSshHostControl and attaches here
            // only as a defensive fallback if SessionStarting was bypassed.
            return CreateSshView(
                sessionTab,
                sshResult.Session,
                displayName,
                sshKeepAliveInterval,
                settings,
                sshResult.SessionLoggingOverride);
        }

        if (string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase) &&
            session is TerminalSessionResult termResult)
        {
            return CreateTerminalSshView(
                sessionTab,
                termResult.Session,
                displayName,
                sshKeepAliveInterval,
                settings,
                endpoint: termResult.Endpoint,
                sessionLoggingOverride: termResult.SessionLoggingOverride,
                credentialFreeLaunch: termResult.CredentialFreeLaunch);
        }

        if (string.Equals(connectionType, "LOCAL", StringComparison.OrdinalIgnoreCase) &&
            session is LocalShellBundle localBundle)
        {
            // External elevated window: no embedded terminal, show info panel
            if (localBundle.IsExternal)
            {
                var infoPanel = new System.Windows.Controls.TextBlock
                {
                    Text = _localizer?["LocalShellExternalElevated"] ?? "Elevated shell launched in external window.",
                    FontSize = (double)Application.Current.FindResource("FontSizeBodyLarge"),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Foreground = GetBrush("TextSecondaryBrush", System.Windows.Media.Brushes.Gray),
                    TextWrapping = System.Windows.TextWrapping.Wrap,
                    TextAlignment = System.Windows.TextAlignment.Center
                };
                return infoPanel;
            }

            // Without an endpoint the view falls back to its "via Plink" label, which is what a
            // local shell was announcing: there is no Plink and no remote host in this path at
            // all. The executable is what the operator chose, so it is what the header says.
            var termView = CreateTerminalSshView(
                sessionTab,
                localBundle.Session!,
                displayName,
                0,
                settings,
                localBundle.IsElevated,
                endpoint: DescribeLocalShellEndpoint(localBundle.ShellExecutable),
                sessionLoggingOverride: localBundle.SessionLoggingOverride);
            termView.IsPowerShellShell = ClassifyLocalShell(localBundle.ShellExecutable);

            // Auto-attach local file browser panel in a vertical split
            var fileBrowser = new Views.LocalFileBrowserView(
                localBundle.WorkingDirectory, _localizer, settings?.ExternalEditorPath);

            fileBrowser.NavigateToPathRequested += (path) =>
            {
                var cdCommand = FormatCdCommand(localBundle.ShellExecutable, path);
                localBundle.Session!.Write(System.Text.Encoding.UTF8.GetBytes(cdCommand));
            };

            fileBrowser.RunInShellRequested += (path) =>
            {
                var command = FormatRunCommand(localBundle.ShellExecutable, path);
                localBundle.Session!.Write(System.Text.Encoding.UTF8.GetBytes(command));
            };

            // Edit in embedded editor: swap file browser with AvalonEdit editor
            var isEditInEditorHandlerAttached = false;
            Action<string> editInEditorRequestedHandler = OnEditInEditorRequested;

            fileBrowser.Loaded += OnFileBrowserLoaded;
            fileBrowser.Unloaded += OnFileBrowserUnloaded;
            AttachEditInEditorHandler();

            async void OnEditInEditorRequested(string path)
            {
                var editorView = new Views.EmbeddedEditorView();
                await editorView.OpenFile(path);

                // When editor closes, restore the file browser. The close handler follows the
                // view's Loaded and Unloaded, like the browser's own handler above: detached on
                // Unloaded alone, it never came back after a detachment into a floating window,
                // and the editor's Close button was inert from then on.
                bool isCloseHandlerAttached = false;
                editorView.Loaded += OnEditorLoaded;
                editorView.Unloaded += OnEditorUnloaded;
                AttachEditorCloseRequestedHandler();

                void OnEditorLoaded(object? sender, RoutedEventArgs e)
                {
                    AttachEditorCloseRequestedHandler();
                }

                void OnEditorCloseRequested()
                {
                    editorView.Loaded -= OnEditorLoaded;
                    editorView.Unloaded -= OnEditorUnloaded;
                    DetachEditorCloseRequestedHandler();

                    var browserPane = Heimdall.Core.Models.SplitTreeHelper.FindPaneByHostControl(
                        sessionTab.RootContent, editorView);
                    if (browserPane is not null)
                    {
                        browserPane.HostControl = fileBrowser;
                    }

                    fileBrowser.RefreshCurrentDirectory();
                }

                void OnEditorUnloaded(object? sender, RoutedEventArgs e)
                {
                    DetachEditorCloseRequestedHandler();
                }

                void AttachEditorCloseRequestedHandler()
                {
                    if (isCloseHandlerAttached)
                    {
                        return;
                    }

                    editorView.CloseRequested += OnEditorCloseRequested;
                    isCloseHandlerAttached = true;
                }

                void DetachEditorCloseRequestedHandler()
                {
                    if (!isCloseHandlerAttached)
                    {
                        return;
                    }

                    // Detach to prevent handler leak identified by audit-2026-04-22 (PERF-01).
                    editorView.CloseRequested -= OnEditorCloseRequested;
                    isCloseHandlerAttached = false;
                }

                var editorPane = Heimdall.Core.Models.SplitTreeHelper.FindPaneByHostControl(
                    sessionTab.RootContent, fileBrowser);
                if (editorPane is not null)
                {
                    editorPane.HostControl = editorView;
                }
            }

            void OnFileBrowserLoaded(object? sender, RoutedEventArgs e)
            {
                AttachEditInEditorHandler();
            }

            void OnFileBrowserUnloaded(object? sender, RoutedEventArgs e)
            {
                DetachEditInEditorHandler();
            }

            void AttachEditInEditorHandler()
            {
                if (isEditInEditorHandlerAttached)
                {
                    return;
                }

                fileBrowser.EditInEditorRequested += editInEditorRequestedHandler;
                isEditInEditorHandlerAttached = true;
            }

            void DetachEditInEditorHandler()
            {
                if (!isEditInEditorHandlerAttached)
                {
                    return;
                }

                // Detach to prevent handler leak identified by audit-2026-04-22 (PERF-01).
                fileBrowser.EditInEditorRequested -= editInEditorRequestedHandler;
                isEditInEditorHandlerAttached = false;
            }

            // Wrap the terminal view's pane with a file browser in a vertical split
            var fileBrowserPane = new Heimdall.Core.Models.SessionPaneModel
            {
                ConnectionType = "LOCAL",
                Title = displayName,
                Status = "Connected"
            };
            fileBrowserPane.HostControl = fileBrowser;

            var currentRoot = sessionTab.RootContent;
            sessionTab.RootContent = new Heimdall.Core.Models.SplitContainerModel
            {
                First = currentRoot,
                Second = fileBrowserPane,
                Orientation = Heimdall.Core.Models.SplitOrientation.Vertical,
                SplitRatio = 0.5
            };

            return termView;
        }

        if (string.Equals(connectionType, "SFTP", StringComparison.OrdinalIgnoreCase) &&
            session is SftpSessionBundle bundle)
        {
            return CreateSftpView(
                sessionTab,
                bundle.Browser,
                displayName,
                bundle.SshParams,
                initialRemotePath,
                settings,
                bundle.SessionLoggingOverride);
        }

        if (string.Equals(connectionType, "FTP", StringComparison.OrdinalIgnoreCase) &&
            session is FtpSessionBundle ftpBundle)
        {
            return CreateSftpView(
                sessionTab,
                ftpBundle.Browser,
                displayName,
                null,
                initialRemotePath,
                settings,
                ftpBundle.SessionLoggingOverride);
        }

        if (string.Equals(connectionType, "CITRIX", StringComparison.OrdinalIgnoreCase)
            && session is CitrixSessionResult citrix)
        {
            var view = new EmbeddedCitrixView
            {
                SessionEventLog = _sessionEventLog,
                // Read the LIVE global toggle at the seam (mirrors the RDP/VNC wiring), so enabling
                // session logging takes effect without a restart.
                SessionLoggingEnabledProvider = () =>
                    _configManager.CurrentSettings?.SessionLoggingEnabled ?? false
            };
            view.SessionLoggingOverride = citrix.SessionLoggingOverride;
            view.InitializeSession(citrix, sessionTab, displayName, _localizer, _dialogService);
            view.SetConnectionInfo(citrix.StoreFrontUrl, citrix.AppName, citrix.Mode);
            WireCitrixView(view, sessionTab);
            return view;
        }

        if (string.Equals(connectionType, "VNC", StringComparison.OrdinalIgnoreCase)
            && session is VncSessionResult vnc)
        {
            var view = new EmbeddedVncView
            {
                SessionEventLog = _sessionEventLog,
                // Read the LIVE global toggle at the seam (mirrors the RDP wiring), so enabling
                // session logging takes effect without a restart.
                SessionLoggingEnabledProvider = () =>
                    _configManager.CurrentSettings?.SessionLoggingEnabled ?? false
            };
            view.SessionLoggingOverride = vnc.SessionLoggingOverride;
            WireVncPassword(view, vnc, sessionTab);
            view.SessionConnected += (serverId) =>
            {
                _connectionSm.TryTransition(serverId, ConnectionState.Connected);
                WriteHostStatus(sessionTab, view.OwningPane, SessionStatusTokens.Connected);
                Core.Logging.FileLogger.Info($"VNC connected: {Core.Logging.LogIdentity.Session(serverId)}");
            };
            view.SessionDisconnected += (serverId) =>
            {
                _connectionSm.TryTransition(serverId, ConnectionState.Disconnected);
                WriteHostStatus(sessionTab, view.OwningPane, SessionStatusTokens.Disconnected);
                Core.Logging.FileLogger.Info($"VNC disconnected: {Core.Logging.LogIdentity.Session(serverId)}");
            };
            view.SessionError += (serverId, errorMsg) =>
                ReportVncSessionError(sessionTab, view, serverId, errorMsg);
            WireVncSplitRequested(view, sessionTab);
            WireVncReconnectRequested(view, sessionTab);
            _ = view.InitializeSessionAsync(vnc, sessionTab, displayName, _localizer)
                .ContinueWith(t =>
                {
                    if (t.Exception is not null)
                    {
                        // The message can name a host: log type and HResult, keep the stack for diagnosis.
                        var baseEx = t.Exception.GetBaseException();
                        Core.Logging.FileLogger.Error(
                            $"VNC init failed for {Core.Logging.LogIdentity.Session(sessionTab.ServerId)}: {Heimdall.Core.Logging.ExceptionLogText.DescribeWithStack(baseEx)}");
                    }
                },
                    TaskContinuationOptions.OnlyOnFaulted);
            return view;
        }

        if (string.Equals(connectionType, "WEB", StringComparison.OrdinalIgnoreCase)
            && session is WebSessionResult web)
        {
            var view = new EmbeddedWebView
            {
                CertificateTrust = _webCertificateTrust,
                ZoomMemory = _webZoomMemory,
            };
            view.SessionConnected += (serverId) =>
            {
                _connectionSm.TryTransition(serverId, ConnectionState.Connected);
                WriteHostStatus(sessionTab, view.OwningPane, SessionStatusTokens.Connected);
                Core.Logging.FileLogger.Info($"Web console loaded: {Core.Logging.LogIdentity.Session(serverId)}");
            };
            view.SessionError += (serverId, errorMsg) =>
            {
                _connectionSm.SetError(serverId, errorMsg);
                WriteHostStatus(sessionTab, view.OwningPane, errorMsg);
                Core.Logging.FileLogger.Warn($"Web console error for {Core.Logging.LogIdentity.Session(serverId)}: length={errorMsg?.Length ?? 0}");
            };
            view.SessionRetrying += (serverId) =>
            {
                // Error only leads back through Initializing; walk the path a fresh connect takes.
                _connectionSm.TryTransition(serverId, ConnectionState.Initializing);
                _connectionSm.TryTransition(serverId, ConnectionState.ValidatingConfig);
                _connectionSm.TryTransition(serverId, ConnectionState.LaunchingWeb);
                WriteHostStatus(sessionTab, view.OwningPane, SessionStatusTokens.Connecting);
            };
            view.RequestSplit += (_) => SplitRequestedCallback?.Invoke(sessionTab);
            _ = view.InitializeSessionAsync(web, sessionTab, displayName, _localizer)
                .ContinueWith(t =>
                {
                    if (t.Exception is not null)
                    {
                        // The message can name a host: log type and HResult, keep the stack for diagnosis.
                        var baseEx = t.Exception.GetBaseException();
                        Core.Logging.FileLogger.Error(
                            $"Web console init failed for {Core.Logging.LogIdentity.Session(sessionTab.ServerId)}: {Heimdall.Core.Logging.ExceptionLogText.DescribeWithStack(baseEx)}");
                    }
                },
                    TaskContinuationOptions.OnlyOnFaulted);
            return view;
        }

        if (string.Equals(connectionType, "TELNET", StringComparison.OrdinalIgnoreCase)
            && session is TerminalSessionResult telnetResult)
        {
            return CreateTerminalSshView(
                sessionTab,
                telnetResult.Session,
                displayName,
                0,
                settings,
                endpoint: telnetResult.Endpoint,
                sessionLoggingOverride: telnetResult.SessionLoggingOverride);
        }

        if (string.Equals(connectionType, "WINRM", StringComparison.OrdinalIgnoreCase)
            && session is TerminalSessionResult winRmResult)
        {
            var winRmView = CreateTerminalSshView(
                sessionTab,
                winRmResult.Session,
                displayName,
                0,
                settings,
                endpoint: winRmResult.Endpoint,
                connectedStatus: "RemoteSessionHandedOff",
                sessionLoggingOverride: winRmResult.SessionLoggingOverride,
                trackWinRmLifecycle: true);
            winRmView.IsPowerShellShell = true;
            return winRmView;
        }

        return new DisposablePlaceholderView(displayName, connectionType, session);
    }

    internal static int ResolveRdpResizeEnableDelayMs(int? profileValue, int globalValue)
    {
        if (profileValue.HasValue)
        {
            return Math.Max(0, profileValue.Value);
        }

        return globalValue >= 0 ? globalValue : DefaultRdpResizeEnableDelayMs;
    }

    private static (ServerProfileDto Server, string? StatusKey) ResolveEmbeddedRdpRuntimeServer(
        ServerProfileDto server)
        => ResolveEmbeddedRdpRuntimeServer(server, GetRdpHostCapabilities());

    /// <summary>
    /// Decides whether the requested multi-monitor layout can be honoured, and returns the profile
    /// the session should actually run with.
    /// </summary>
    /// <param name="server">The configured profile. Never mutated.</param>
    /// <param name="host">
    /// What the host reports about its monitors. Injected so the decision can be exercised without
    /// the machine the tests happen to run on deciding the outcome.
    /// </param>
    /// <returns>
    /// The original profile when no fallback is needed, so the common path allocates nothing, or an
    /// independent copy carrying the coerced display settings.
    /// </returns>
    internal static (ServerProfileDto Server, string? StatusKey) ResolveEmbeddedRdpRuntimeServer(
        ServerProfileDto server,
        RdpDisplayCapabilities host)
    {
        var requested = new RdpDisplaySettings(
            server.RdpResolutionMode,
            UseMultimon: server.RdpResolutionMode == RdpResolutionMode.Multimon,
            SelectedMonitorIndices: server.RdpSelectedMonitorIndices);
        var validation = RdpDisplayResolver.ValidateMultimon(host, requested);

        if (!validation.ShouldFallback)
        {
            return (server, null);
        }

        Core.Logging.FileLogger.Warn(
            "EmbeddedSessionManager.RdpMultimonFallback "
            + $"reason={validation.Reason} requestedMode={requested.ResolutionMode} requestedUseMultimon={requested.UseMultimon} "
            + $"selectedMonitors={FormatMonitorIndices(requested.SelectedMonitorIndices)} monitorCount={host.MonitorCount} "
            + $"monitorGeometry={FormatMonitorGeometry(host.MonitorBounds)} "
            + $"coercedMode={validation.CoercedSettings.ResolutionMode} coercedUseMultimon={validation.CoercedSettings.UseMultimon}");

        var runtimeServer = CloneServerProfile(server);
        runtimeServer.RdpResolutionMode = validation.CoercedSettings.ResolutionMode;
        runtimeServer.RdpMultiMonitor = validation.CoercedSettings.UseMultimon;
        runtimeServer.RdpSelectedMonitorIndices = [.. validation.CoercedSettings.SelectedMonitorIndices];

        return (runtimeServer, ResolveMultimonFallbackStatusKey(validation.Reason));
    }

    /// <summary>
    /// What the host reports about its monitors, or an empty topology when it cannot be read.
    /// </summary>
    /// <remarks>
    /// The bounds are what makes a disconnected selection detectable at all. An enumeration failure
    /// yields no monitors, which the validation reads as a host that cannot offer multi-monitor,
    /// rather than as a host whose geometry happens to be unknown.
    /// </remarks>
    private static RdpDisplayCapabilities GetRdpHostCapabilities()
    {
        try
        {
            return RdpDisplayCapabilities.FromMonitorBounds(
                [.. WinForms.Screen.AllScreens.Select(screen => screen.Bounds)]);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSessionManager.RdpMultimonFallback monitor enumeration failed: {SshDialogFailureText.LogDetail(ex)}");
            return RdpDisplayCapabilities.FromMonitorBounds([]);
        }
    }

    private static string FormatMonitorIndices(IReadOnlyList<int> indices)
        => indices.Count == 0 ? "all" : string.Join(',', indices);

    /// <summary>
    /// The host layout, so a fallback can be understood from the log alone.
    /// </summary>
    private static string FormatMonitorGeometry(IReadOnlyList<Rectangle> monitorBounds)
        => monitorBounds.Count == 0
            ? "unknown"
            : string.Join(
                ' ',
                monitorBounds.Select(bounds =>
                    $"{bounds.Width}x{bounds.Height}+{bounds.X}+{bounds.Y}"));

    /// <summary>
    /// The message shown for a fallback, or nothing when the session was not coerced.
    /// </summary>
    /// <remarks>
    /// Internal rather than private so a test can walk the reasons and prove each one has a
    /// message. A reason with no key coerces the session silently, which is the failure this
    /// feature exists to remove.
    /// </remarks>
    internal static string? ResolveMultimonFallbackStatusKey(MultimonFallbackReason reason)
        => reason switch
        {
            MultimonFallbackReason.SingleMonitorHost => "RdpMultimonFallbackSingleMonitor",
            MultimonFallbackReason.InvalidMonitorIndex => "RdpMultimonFallbackInvalidSelection",
            MultimonFallbackReason.NonContiguousSelection => "RdpMultimonFallbackNonContiguous",
            _ => null
        };

    /// <summary>
    /// Independent copy of the profile for a runtime override, through the single fidelity
    /// primitive rather than a hand-written assignment list.
    /// </summary>
    /// <remarks>
    /// The list this replaced had drifted: it omitted the session logging override - which is the
    /// defect the multimon fallback exhibits - along with the vault entry name and the whole WinRM
    /// group, and it assigned the key passphrase unconditionally, fabricating its presence flag on a
    /// clone whose source had none.
    /// </remarks>
    private static ServerProfileDto CloneServerProfile(ServerProfileDto server)
        => server.CloneFaithfully();

    public void DisconnectSession(SessionPaneModel pane, DisconnectReason reason)
    {
        ArgumentNullException.ThrowIfNull(pane);

        Core.Logging.FileLogger.Info(
            $"EmbeddedSessionManager.DisconnectSession started paneId={pane.PaneId} connectionType={pane.ConnectionType} reason={reason}");

        switch (pane.HostControl)
        {
            case EmbeddedRdpView rdpView:
                rdpView.DisconnectForTeardown(reason);
                break;

            case IDisposable disposable:
                try
                {
                    Core.Logging.FileLogger.Info(
                        $"EmbeddedSessionManager.DisconnectSession disposing host paneId={pane.PaneId} reason={reason} hostType={disposable.GetType().FullName}");
                    disposable.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    Core.Logging.FileLogger.Info(
                        $"EmbeddedSessionManager.DisconnectSession host already disposed paneId={pane.PaneId} reason={reason}");
                }
                catch (Exception ex)
                {
                    // The stack is kept: this catch is the only record of a host teardown fault. The message is left
                    // out because it can name a host or profile.
                    Core.Logging.FileLogger.Warn(
                        $"EmbeddedSessionManager.DisconnectSession host dispose failed paneId={pane.PaneId} reason={reason}: {Heimdall.Core.Logging.ExceptionLogText.DescribeWithStack(ex)}");
                }
                break;

            case null:
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSessionManager.DisconnectSession no host paneId={pane.PaneId} reason={reason}");
                break;

            default:
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSessionManager.DisconnectSession non-disposable host paneId={pane.PaneId} reason={reason} hostType={pane.HostControl.GetType().FullName}");
                break;
        }

        Core.Logging.FileLogger.Info(
            $"EmbeddedSessionManager.DisconnectSession completed paneId={pane.PaneId} reason={reason}");
    }

    /// <summary>
    /// Creates an <see cref="EmbeddedSshView"/> mounted in the "Connecting"
    /// state before <c>SshHandler.ConnectAsync</c> has produced a session.
    /// Use <see cref="AttachSshSession"/> once the session is available.
    /// </summary>
    public EmbeddedSshView CreateConnectingSshHostControl(
        SessionTabViewModel sessionTab,
        string displayName,
        ServerProfileDto server,
        AppSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(sessionTab);
        ArgumentNullException.ThrowIfNull(server);

        var view = new EmbeddedSshView
        {
            Localizer = _localizer,
            TerminalSettings = settings,
            SessionLoggingOverride = server.SessionLoggingOverride,
            SessionLogService = _sessionLogService,
            Osc52ClipboardAllowedProvider = () =>
                _configManager?.CurrentSettings?.TerminalAllowOsc52Clipboard == true
        };
        view.TerminalSizeReport.Hints = SizeHints;
        view.InitializeConnecting(sessionTab, displayName, BuildSshEndpointLabel(server));
        ApplyQueuedReconnectAttempt(view, sessionTab);

        WireBroadcast(view);
        WireSaveToLibrary(view, sessionTab);
        WireSplitRequested(view, sessionTab);
        WireReconnectRequested(view, sessionTab);
        WireSessionEnded(view, sessionTab);

        return view;
    }

    /// <summary>
    /// Attaches a freshly-connected SSH session result to a tab whose host
    /// control was previously created by <see cref="CreateConnectingSshHostControl"/>.
    /// </summary>
    public void AttachSshSession(
        SessionTabViewModel sessionTab,
        ISessionResult sessionResult,
        AppSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(sessionTab);
        ArgumentNullException.ThrowIfNull(sessionResult);

        if (sessionTab.HostControl is not EmbeddedSshView view)
        {
            throw new InvalidOperationException(
                "AttachSshSession expects the tab's HostControl to be an EmbeddedSshView created by CreateConnectingSshHostControl.");
        }

        var keepAlive = settings?.SshTmoutResetIntervalSeconds ?? AppSettings.DefaultSshTmoutResetIntervalSeconds;
        switch (sessionResult)
        {
            case SshSessionResult sshResult:
                view.SessionLoggingOverride = sshResult.SessionLoggingOverride;
                view.AttachSession(sshResult.Session, keepAlive);
                break;
            case TerminalSessionResult terminalResult:
                view.SessionLoggingOverride = terminalResult.SessionLoggingOverride;
                bool autoReconnectOnProcessExit = TerminalReconnectPolicy.ReconnectsOnProcessExit(
                    sessionTab.ConnectionType);
                view.AttachTerminalSession(
                    terminalResult.Session,
                    keepAlive,
                    autoReconnectOnProcessExit: autoReconnectOnProcessExit,
                    credentialFreeLaunch: terminalResult.CredentialFreeLaunch);
                break;
            default:
                throw new InvalidOperationException(
                    $"AttachSshSession expects an SSH session result, got {sessionResult.GetType().Name}.");
        }
    }

    private static string BuildSshEndpointLabel(ServerProfileDto server)
    {
        var user = string.IsNullOrWhiteSpace(server.SshUsername) ? "?" : server.SshUsername;
        var host = string.IsNullOrWhiteSpace(server.RemoteServer) ? "?" : server.RemoteServer;
        var port = server.SshPort > 0 ? server.SshPort : 22;
        return $"{user}@{host}:{port}";
    }

    private EmbeddedSshView CreateSshView(
        SessionTabViewModel tab,
        SshShellSession session,
        string displayName,
        int keepAliveIntervalSeconds,
        AppSettings? settings = null,
        bool? sessionLoggingOverride = null)
    {
        var view = new EmbeddedSshView
        {
            Localizer = _localizer,
            TerminalSettings = settings,
            SessionLoggingOverride = sessionLoggingOverride,
            SessionLogService = _sessionLogService,
            Osc52ClipboardAllowedProvider = () =>
                _configManager?.CurrentSettings?.TerminalAllowOsc52Clipboard == true
        };
        view.TerminalSizeReport.Hints = SizeHints;

        // Before the view is initialized: the count it starts from is part of how it is built.
        ApplyQueuedReconnectAttempt(view, tab);
        view.InitializeSession(session, tab, displayName, string.Empty, keepAliveIntervalSeconds);
        WireBroadcast(view);
        WireSaveToLibrary(view, tab);
        WireSplitRequested(view, tab);
        WireReconnectRequested(view, tab);
        WireSessionEnded(view, tab);
        return view;
    }

    private EmbeddedSshView CreateTerminalSshView(
        SessionTabViewModel tab,
        Heimdall.Terminal.ITerminalSession terminalSession,
        string displayName,
        int keepAliveIntervalSeconds,
        AppSettings? settings = null,
        bool isElevated = false,
        string? endpoint = null,
        string connectedStatus = "Connected",
        bool? sessionLoggingOverride = null,
        bool trackWinRmLifecycle = false,
        bool credentialFreeLaunch = false)
    {
        var view = new EmbeddedSshView
        {
            Localizer = _localizer,
            TerminalSettings = settings,
            SessionLoggingOverride = sessionLoggingOverride,
            SessionLogService = _sessionLogService,
            Osc52ClipboardAllowedProvider = () =>
                _configManager?.CurrentSettings?.TerminalAllowOsc52Clipboard == true
        };
        view.TerminalSizeReport.Hints = SizeHints;
        bool autoReconnectOnProcessExit = TerminalReconnectPolicy.ReconnectsOnProcessExit(
            tab.ConnectionType);
        ApplyQueuedReconnectAttempt(view, tab);
        view.InitializeTerminalSession(
            terminalSession,
            tab,
            displayName,
            keepAliveIntervalSeconds,
            endpoint,
            connectedStatus,
            autoReconnectOnProcessExit,
            credentialFreeLaunch);
        if (isElevated)
        {
            view.SetElevatedIndicator(true);
        }
        else
        {
            view.ShowElevateButton(true);
        }

        WireBroadcast(view);
        WireSaveToLibrary(view, tab);
        WireSplitRequested(view, tab);
        WireReconnectRequested(view, tab);
        WireSessionEnded(view, tab);
        if (trackWinRmLifecycle)
        {
            WireWinRmTerminalProcessExited(view, tab);
        }
        return view;
    }

    private void WireWinRmTerminalProcessExited(EmbeddedSshView view, SessionTabViewModel tab)
    {
        view.TerminalProcessExited += () =>
        {
            SessionPaneModel? pane = view.OwningPane;
            if (pane is null && !tab.IsSplit)
            {
                pane = tab.PrimaryPane;
            }

            if (pane is null)
            {
                Core.Logging.FileLogger.Warn(
                    "WINRM terminal exited before its split-pane ownership was assigned.");
                return;
            }

            if (_connectionSm.GetStateData(pane.ServerId) is null)
            {
                return;
            }

            try
            {
                // Taken, not read: this runs on the process's exit thread while a pane close
                // may be releasing the same port on the UI thread, and only one of them may.
                if (_connectionSm.TryTakeTunnelLocalPort(pane.ServerId, out int localPort, out long leaseId))
                {
                    _tunnelService.ReleaseTunnelReference(localPort, leaseId);
                }
            }
            finally
            {
                _connectionSm.Teardown(pane.ServerId);
            }
        };
    }

    private void WireBroadcast(EmbeddedSshView view)
    {
        var callback = BroadcastCallback;
        if (callback is not null)
        {
            view.BroadcastInput += (bytes) => callback(bytes, view);
        }

        // Show broadcast badge if broadcast mode is already active
        if (IsBroadcastActive?.Invoke() == true)
        {
            view.SetBroadcastIndicator(true);
        }
    }

    private void WireSaveToLibrary(EmbeddedSshView view, SessionTabViewModel tab)
    {
        view.SaveToLibraryRequested += selection => _ = OpenLibraryWithCaptureAsync(tab, view.OwningPane, selection);
    }

    /// <summary>
    /// Opens the Command Library editor prefilled with text selected in a terminal of
    /// <paramref name="tab"/>, through <see cref="OpenToolCallback"/>.
    /// </summary>
    /// <param name="tab">The session tab the terminal belongs to.</param>
    /// <param name="pane">The terminal's pane, or null when the tab is not split.</param>
    /// <param name="selection">The selection as the terminal page posted it.</param>
    internal async Task OpenLibraryWithCaptureAsync(SessionTabViewModel tab, SessionPaneModel? pane, string selection)
    {
        var callback = OpenToolCallback;
        if (callback is null)
        {
            return;
        }

        ToolContext? context = BuildCaptureContext(tab, pane, selection);
        if (context is null)
        {
            return;
        }

        var descriptor = _toolRegistry.GetById(ToolRegistry.CommandLibraryToolId);
        string title = descriptor is null ? ToolRegistry.CommandLibraryToolId : descriptor.ResolveLabel(_localizer.GetString);
        try
        {
            await callback(ToolRegistry.CommandLibraryToolId, title, context);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSessionManager could not open the library with a capture: {SshDialogFailureText.LogDetail(ex)}");
        }
    }

    /// <summary>
    /// The context a capture opens the library with: the session facts of the terminal's own
    /// profile, as <see cref="CreateToolControl"/> gives a library docked beside it, plus the
    /// selection as one command line for the platform the session resolves to.
    /// </summary>
    /// <returns>Null when the selection holds nothing but whitespace.</returns>
    internal ToolContext? BuildCaptureContext(SessionTabViewModel tab, SessionPaneModel? pane, string selection)
    {
        ArgumentNullException.ThrowIfNull(tab);

        var context = WithSessionProfile(new ToolContext(), ResolveSessionProfile(tab, pane)) ?? new ToolContext();
        if (string.IsNullOrWhiteSpace(context.ConnectionType))
        {
            string? connectionType = pane?.ConnectionType;
            context = context with
            {
                ConnectionType = string.IsNullOrWhiteSpace(connectionType) ? tab.ConnectionType : connectionType
            };
        }

        RemoteOs platform = CommandCapture.ResolvePlatform(context.RemoteOs, context.ConnectionType);
        string commandLine = CommandCapture.ToCommandLine(selection, platform);
        return commandLine.Length == 0 ? null : context with { InitialCommandText = commandLine };
    }

    private EmbeddedSftpView CreateSftpView(
        SessionTabViewModel tab,
        IRemoteBrowser browser,
        string displayName,
        SshConnectionParams? sshParams,
        string? initialRemotePath = null,
        AppSettings? settings = null,
        bool? sessionLoggingOverride = null)
    {
        var view = new EmbeddedSftpView
        {
            ExternalEditorPath = settings?.ExternalEditorPath,
            SessionOperationLog = _sessionOperationLog,
            // Read the LIVE global toggle at the seam (mirrors the RDP/VNC/Citrix wiring), so enabling
            // session logging takes effect without a restart.
            SessionLoggingEnabledProvider = () =>
                _configManager.CurrentSettings?.SessionLoggingEnabled ?? false,
            SessionLoggingOverride = sessionLoggingOverride,
            SftpSudoFallbackProvider = _sftpSudoFallbackProvider
        };

        // What keeps the text of an unsaved edit when this pane is torn down without consent.
        view.EditRecovery = EditRecovery;
        EditRecovery?.Register(view);
        view.InitializeSession(
            browser, tab, displayName, string.Empty,
            _localizer, _dialogService, _hostKeyStore, sshParams, initialRemotePath);
        view.SetFollowSshDirectoryEnabled(
            browser is SftpBrowser && settings?.SftpFollowSshDirectory == true);

        // Wire "Open in Terminal" to send a cd command to any SSH terminal
        // in the same tab's split tree.
        view.OpenInTerminalRequested += (path) =>
        {
            foreach (var pane in Heimdall.Core.Models.SplitTreeHelper.EnumerateLeaves(tab.RootContent))
            {
                if (pane.HostControl is EmbeddedSshView sshView)
                {
                    sshView.WriteCommand(TerminalCommandFormatter.FormatRemoteCd(path));
                    break;
                }
            }
        };

        TrackSftpViewModel(view.ViewModel);
        WireSplitRequested(view, tab);
        WireReconnectRequested(view, tab);
        WireSessionEnded(view, tab);
        return view;
    }

    private void WireSessionEnded(EmbeddedSshView view, SessionTabViewModel tab)
    {
        view.SessionEnded += reason => EndPaneSession(tab, view.OwningPane, reason);
    }

    private void WireSessionEnded(EmbeddedSftpView view, SessionTabViewModel tab)
    {
        view.SessionEnded += reason => EndPaneSession(tab, view.OwningPane, reason);
    }

    /// <summary>
    /// Moves the session of a terminal or file pane out of Connected when it ends while the pane
    /// stays open, as the VNC, RDP and Web hosts already did for theirs.
    /// </summary>
    /// <remarks>
    /// Only the pane's own session moves: the row of a split whose other pane is still connected
    /// stays connected, which the session tree's aggregate decides from the remaining entries.
    /// Left in Connected, the tree, its connected filter and the status bar count kept a session
    /// whose pane said Disconnected until the tab was closed.
    /// </remarks>
    private void EndPaneSession(SessionTabViewModel tab, SessionPaneModel? owningPane, string? reason)
    {
        // A host not yet given its pane can only be the single pane of its tab: in a split it
        // cannot be told apart from its siblings, and ending one of them would be a guess.
        SessionPaneModel? pane = owningPane ?? (tab.IsSplit ? null : tab.PrimaryPane);
        if (pane is null || string.IsNullOrEmpty(pane.ServerId))
        {
            return;
        }

        if (_connectionSm.TryEndSession(pane.ServerId, reason))
        {
            Core.Logging.FileLogger.Info(
                $"Session ended with its pane open: {Core.Logging.LogIdentity.Session(pane.ServerId)} " +
                $"({(reason is null ? ConnectionState.Disconnected : ConnectionState.Error)}).");
        }
    }

    private void WireReconnectRequested(EmbeddedSshView view, SessionTabViewModel tab)
    {
        view.EditProfileRequested += () => EditServerRequestedCallback?.Invoke(
            view.OwningPane?.ProfileLookupServerId ?? tab.ProfileLookupServerId);
        view.ReconnectContextRequested += context =>
        {
            StoreReconnectRequest(tab, context);
            RequestHostReconnect(tab, TerminalRoutingPane(tab, view.OwningPane));
        };
        view.CloseRequested += () => RequestHostClose(tab, TerminalRoutingPane(tab, view.OwningPane));
        view.CurrentDirectoryChanged += path => FollowSftpToCurrentDirectory(tab, view.OwningPane, path);
        view.BellReceived += () => tab.NotifyBell();
        view.FilesDroppedRequested += (paths, cwd) => TerminalFilesDroppedCallback?.Invoke(tab, view, paths, cwd);
    }

    /// <summary>
    /// The pane a terminal host's Reconnect and Close act on, or null for its whole tab.
    /// </summary>
    /// <remarks>
    /// A terminal still primary in the tab it was opened in, with nothing beside it but its own SFTP
    /// companion, is that tab: Close closes both, and Reconnect goes through the tab path, which keeps
    /// the automatic retry chain and reopens the companion. That is the default layout, since the
    /// companion opens with every SSH session. Anywhere else - swapped, merged, detached, or beside
    /// another server - the host acts on its own pane, so another live session is never closed with it.
    /// </remarks>
    internal static SessionPaneModel? TerminalRoutingPane(SessionTabViewModel createdFor, SessionPaneModel? pane)
    {
        ArgumentNullException.ThrowIfNull(createdFor);
        if (pane is null || !ReferenceEquals(createdFor.PrimaryPane, pane))
        {
            return pane;
        }

        bool onlyItsCompanionBeside = SplitTreeHelper.EnumerateLeaves(createdFor.RootContent)
            .Where(leaf => !ReferenceEquals(leaf, pane))
            .All(leaf => string.Equals(leaf.ConnectionType, "SFTP", StringComparison.OrdinalIgnoreCase)
                && string.Equals(leaf.ProfileLookupServerId, pane.ProfileLookupServerId, StringComparison.Ordinal));
        return onlyItsCompanionBeside ? null : pane;
    }

    internal static void ForwardReconnectRequest(
        SessionTabViewModel tab,
        ReconnectRequestContext context,
        Action<SessionTabViewModel, string, string>? callback)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (callback is null)
        {
            return;
        }

        StoreReconnectRequest(tab, context);
        callback(tab, tab.ProfileLookupServerId, tab.ConnectionType);
    }

    private static void StoreReconnectRequest(SessionTabViewModel tab, ReconnectRequestContext context)
    {
        PendingReconnectState state = PendingReconnectStates.GetOrCreateValue(tab);
        lock (state.SyncRoot)
        {
            state.Request = context;
        }
    }

    /// <summary>
    /// Moves a reconnect request recorded against one tab to another, for a host that has moved
    /// to a tab other than the one it was created for.
    /// </summary>
    internal static void MoveReconnectRequest(SessionTabViewModel from, SessionTabViewModel to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        StoreReconnectRequest(to, TakeReconnectRequest(from));
    }

    // A host's Reconnect and Close used to name only the tab it was created for. In a split
    // that acted on the whole tab: the secondary SSH pane of an RDP + SSH tab dropped, and its
    // reconnect closed the tab and reconnected the RDP server, while the pane itself never came
    // back. After a merge or a detach the tab was not even the one the host was in. The pane
    // travels with the request now, and the receiver works out where it is.
    private void RequestHostReconnect(SessionTabViewModel tab, SessionPaneModel? pane)
    {
        if (HostReconnectRequestedCallback is { } routed)
        {
            routed(tab, pane);
            return;
        }

        if (tab.IsSplit && pane is not null)
        {
            ReconnectPaneRequestedCallback?.Invoke(tab, pane);
            return;
        }

        ReconnectRequestedCallback?.Invoke(tab, tab.ProfileLookupServerId, tab.ConnectionType);
    }

    private void RequestHostClose(SessionTabViewModel tab, SessionPaneModel? pane)
    {
        if (HostCloseRequestedCallback is { } routed)
        {
            routed(tab, pane);
            return;
        }

        CloseRequestedCallback?.Invoke(tab);
    }

    internal static ReconnectRequestContext TakeReconnectRequest(SessionTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!PendingReconnectStates.TryGetValue(tab, out PendingReconnectState? state))
        {
            return ReconnectRequestContext.Manual;
        }

        lock (state.SyncRoot)
        {
            ReconnectRequestContext context = state.Request ?? ReconnectRequestContext.Manual;
            state.Request = null;
            return context;
        }
    }

    internal static void QueueReconnectAttempt(SessionTabViewModel tab, int attempt)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentOutOfRangeException.ThrowIfNegative(attempt);
        PendingReconnectState state = PendingReconnectStates.GetOrCreateValue(tab);
        lock (state.SyncRoot)
        {
            state.Attempt = attempt;
        }
    }

    /// <summary>
    /// Queues the attempt of an automatic reconnect for the view about to be created on the tab,
    /// under the one rule every path shares: only an attempt past zero, and only for a session
    /// the terminal view takes (a session whose kind is not known yet, null, is the pre-mounted
    /// SSH tab, which always ends in such a view).
    /// </summary>
    internal static bool TryQueueReconnectSeed(
        SessionTabViewModel tab,
        int attempt,
        ISessionResult? session)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (attempt <= 0 || session is not (null or TerminalSessionResult or SshSessionResult))
        {
            return false;
        }

        QueueReconnectAttempt(tab, attempt);
        return true;
    }

    /// <summary>
    /// Drops an attempt that was queued and not applied, so no later host of the tab (a pane
    /// reconnect keeps the tab) starts from a count that belonged to a connect that did not land.
    /// </summary>
    internal static void ClearQueuedReconnectAttempt(SessionTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!PendingReconnectStates.TryGetValue(tab, out PendingReconnectState? state))
        {
            return;
        }

        lock (state.SyncRoot)
        {
            state.Attempt = null;
        }
    }

    internal static void ApplyQueuedReconnectAttempt(
        EmbeddedSshView view,
        SessionTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(tab);
        if (!PendingReconnectStates.TryGetValue(tab, out PendingReconnectState? state))
        {
            return;
        }

        lock (state.SyncRoot)
        {
            if (state.Attempt is not int attempt)
            {
                return;
            }

            state.Attempt = null;
            view.SeedAutoReconnectAttempt(attempt);
        }
    }

    private sealed class PendingReconnectState
    {
        internal object SyncRoot { get; } = new object();

        internal ReconnectRequestContext? Request { get; set; }

        internal int? Attempt { get; set; }
    }

    private void FollowSftpToCurrentDirectory(
        SessionTabViewModel createdFor,
        SessionPaneModel? speakingPane,
        string path)
    {
        var pane = ResolveFollowTarget(
            createdFor,
            speakingPane,
            static hostControl => hostControl is EmbeddedSftpView);
        if (pane?.HostControl is EmbeddedSftpView sftpView)
        {
            sftpView.FollowDirectory(path);
        }
    }

    /// <summary>
    /// The tab a host's pane sits in now (a merge, a split or a detach moves it). Supplied by the
    /// session coordinator, which knows the open tabs.
    /// </summary>
    public Func<SessionTabViewModel, SessionPaneModel?, SessionTabViewModel>? HostOwnerResolver { get; set; }

    /// <summary>The SFTP pane that follows what <paramref name="speakingPane"/> reports.</summary>
    internal SessionPaneModel? ResolveFollowTarget(
        SessionTabViewModel createdFor,
        SessionPaneModel? speakingPane,
        Func<object?, bool> isSftpHost)
    {
        ArgumentNullException.ThrowIfNull(createdFor);

        SessionTabViewModel tab = HostOwnerResolver?.Invoke(createdFor, speakingPane) ?? createdFor;
        return ResolveSftpFollowPane(tab.RootContent, speakingPane, isSftpHost);
    }

    /// <summary>
    /// A follow-enabled SFTP pane of the server that spoke: another server, a local shell or a
    /// pane with no profile never drives it.
    /// </summary>
    internal static SessionPaneModel? ResolveSftpFollowPane(
        ISplitContent? root,
        SessionPaneModel? speakingPane,
        Func<object?, bool> isSftpHost)
    {
        ArgumentNullException.ThrowIfNull(isSftpHost);

        string? profileId = speakingPane?.ProfileLookupServerId;
        if (string.IsNullOrEmpty(profileId))
        {
            return null;
        }

        foreach (var pane in Heimdall.Core.Models.SplitTreeHelper.EnumerateLeaves(root))
        {
            if (pane.SftpFollowSshDirectory
                && isSftpHost(pane.HostControl)
                && string.Equals(pane.ProfileLookupServerId, profileId, StringComparison.Ordinal))
            {
                return pane;
            }
        }

        return null;
    }

    private void WireReconnectRequested(EmbeddedSftpView view, SessionTabViewModel tab)
    {
        view.EditProfileRequested += () => EditServerRequestedCallback?.Invoke(
            view.OwningPane?.ProfileLookupServerId ?? tab.ProfileLookupServerId);
        view.ReconnectRequested += () => RequestHostReconnect(tab, view.OwningPane);
        view.CloseRequested += () => RequestHostClose(tab, view.OwningPane);
    }

    private void WireSplitRequested(EmbeddedSshView view, SessionTabViewModel tab)
    {
        view.SplitRequested += () => SplitRequestedCallback?.Invoke(tab);
    }

    private void WireSplitRequested(EmbeddedRdpView view, SessionTabViewModel tab)
    {
        view.SplitRequested += () => SplitRequestedCallback?.Invoke(tab);
    }

    private void WireSplitRequested(EmbeddedSftpView view, SessionTabViewModel tab)
    {
        view.SplitRequested += () => SplitRequestedCallback?.Invoke(tab);
    }

    private void WireVncSplitRequested(EmbeddedVncView view, SessionTabViewModel tab)
    {
        view.RequestSplit += (_) => SplitRequestedCallback?.Invoke(tab);
    }

    /// <summary>
    /// Gives a shared VNC session the way to type, keep and drop its password, and every other
    /// profile the way to its own; walks the state machine back to connecting when the view
    /// retries in place with a typed password.
    /// </summary>
    internal void WireVncPassword(EmbeddedVncView view, VncSessionResult vnc, SessionTabViewModel tab)
    {
        view.PasswordKeeper = _sharedCredentials?.VncPasswordFor(vnc.ProfileId, vnc.Host, vnc.Port);

        // A shared profile is read-only: its overlay offers the password instead.
        view.EditProfileAvailable = () =>
        {
            string profileId = view.OwningPane?.ProfileLookupServerId ?? tab.ProfileLookupServerId;
            return !string.IsNullOrEmpty(profileId) && !SharedSessionIds.IsShared(profileId);
        };
        view.EditProfileRequested += () => EditServerRequestedCallback?.Invoke(
            view.OwningPane?.ProfileLookupServerId ?? tab.ProfileLookupServerId);
        view.SessionRetrying += (serverId) =>
        {
            // Error and Disconnected only lead back through Initializing; walk the path a fresh
            // connect takes, as the web view does.
            _connectionSm.TryTransition(serverId, ConnectionState.Initializing);
            _connectionSm.TryTransition(serverId, ConnectionState.ValidatingConfig);
            _connectionSm.TryTransition(serverId, ConnectionState.LaunchingVnc);
            WriteHostStatus(tab, view.OwningPane, SessionStatusTokens.Connecting);
        };
    }

    private void WireVncReconnectRequested(EmbeddedVncView view, SessionTabViewModel tab)
    {
        // Through the pane, as RDP, SSH and SFTP do: in a split, the tab-level callbacks closed the
        // whole tab with its other sessions and reconnected the primary's server instead of this one.
        view.RequestReconnect += (_) => RequestHostReconnect(tab, view.OwningPane);
        view.RequestClose += (_) => RequestHostClose(tab, view.OwningPane);
    }

    private void ReportVncSessionError(
        SessionTabViewModel sessionTab,
        EmbeddedVncView view,
        string serverId,
        string errorMsg)
    {
        _connectionSm.SetError(serverId, errorMsg);

        // Free-form on purpose, as on the other failure paths: the pane shows the reason
        // already worded by EmbeddedVncView, passed through unchanged.
        WriteHostStatus(sessionTab, view.OwningPane, errorMsg);
        Core.Logging.FileLogger.Error($"VNC error for {Core.Logging.LogIdentity.Session(serverId)}: length={errorMsg?.Length ?? 0}");
    }

    /// <summary>
    /// Writes a host's status on its own pane when that pane is not its tab's primary, and on the
    /// tab otherwise - the rule the SSH, SFTP and RDP views follow.
    /// </summary>
    internal static void WriteHostStatus(SessionTabViewModel tab, SessionPaneModel? pane, string status)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (pane is not null && !ReferenceEquals(tab.PrimaryPane, pane))
        {
            pane.Status = status;
        }
        else
        {
            tab.Status = status;
        }
    }

    /// <summary>
    /// Builds the correct <c>cd</c> command for the detected shell type.
    /// PowerShell uses <c>cd 'path'</c>, cmd uses <c>cd /d "path"</c>,
    /// and bash/wsl uses <c>cd 'path'</c>.
    /// </summary>
    private static string FormatCdCommand(string shellExecutable, string path)
    {
        return TerminalCommandFormatter.FormatCd(shellExecutable, path);
    }

    /// <summary>
    /// Builds the correct run/execute command for the detected shell type.
    /// PowerShell uses <c>&amp; 'path'</c>, cmd uses <c>"path"</c>,
    /// and bash/wsl uses <c>'path'</c>.
    /// </summary>
    private static string FormatRunCommand(string shellExecutable, string path)
    {
        return TerminalCommandFormatter.FormatRun(shellExecutable, path);
    }

    private static Brush GetBrush(string resourceKey, Brush fallback)
    {
        return Application.Current.TryFindResource(resourceKey) as Brush ?? fallback;
    }

    private sealed class DisposablePlaceholderView : Border, IDisposable
    {
        private readonly IDisposable? _session;
        private bool _disposed;

        public DisposablePlaceholderView(string displayName, string connectionType, ISessionResult session)
        {
            _session = session as IDisposable;

            Background = GetBrush("BackgroundBrush", Brushes.Transparent);
            Child = BuildContent(displayName, connectionType);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            try
            {
                _session?.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by the session engine.
            }
        }

        private static FrameworkElement BuildContent(string displayName, string connectionType)
        {
            var message = string.Equals(connectionType, "SFTP", StringComparison.OrdinalIgnoreCase)
                ? "The SFTP session is connected, but the embedded browser view is not wired yet."
                : string.Format(
                    "The {0} session is connected, but no embedded view is available yet.",
                    connectionType);

            var outer = new Border
            {
                Margin = new Thickness(24),
                Padding = new Thickness(24),
                CornerRadius = new CornerRadius(16),
                Background = GetBrush("CardBrush", Brushes.Black),
                BorderBrush = GetBrush("BorderBrush", Brushes.DimGray),
                BorderThickness = new Thickness(1),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };

            var stack = new StackPanel
            {
                MaxWidth = 460
            };

            stack.Children.Add(new TextBlock
            {
                Text = displayName,
                FontSize = (double)Application.Current.FindResource("FontSizeTitle"),
                FontWeight = FontWeights.SemiBold,
                Foreground = GetBrush("TextPrimaryBrush", Brushes.White)
            });

            stack.Children.Add(new TextBlock
            {
                Margin = new Thickness(0, 10, 0, 0),
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = GetBrush("TextSecondaryBrush", Brushes.Gainsboro)
            });

            outer.Child = stack;
            return outer;
        }
    }

    /// <summary>
    /// Creates a host control for a tool tab (non-connection UI surface).
    /// Uses the centralized <see cref="ToolRegistry"/> to instantiate the correct view.
    /// </summary>
    public object CreateToolControl(
        SessionTabViewModel sessionTab,
        string toolId,
        ToolContext? context,
        AppSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(sessionTab);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolId);

        var descriptor = _toolRegistry.GetById(toolId);
        if (descriptor is null)
        {
            Core.Logging.FileLogger.Warn($"Unknown tool ID: {toolId}");
            return new TextBlock
            {
                Text = _localizer.Format("ErrorEmbeddedToolUnknown", toolId),
                FontSize = (double)Application.Current.FindResource("FontSizeLarge"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Foreground = GetBrush("TextPrimaryBrush", Brushes.White)
            };
        }

        // Backstop: the entry points refuse a switched-off or forbidden tool before they get here,
        // so this builds no view and touches no application resource.
        ToolAvailabilityState availability = _toolAvailability.GetState(toolId);
        if (ToolUnavailableException.IsRefusal(availability))
        {
            throw new ToolUnavailableException(toolId, availability);
        }

        var view = _toolRegistry.CreateView(toolId);

        // The gateways a tool lists and dials follow the settings from here on, through one
        // inventory shared by every tool tab. The snapshot list below is kept as the seed for a
        // context built without the inventory.
        _gatewayInventory ??= new ConfigGatewayInventory(_configManager, () => _configManager.CurrentSettings);
        // Views ask the availability service, through this predicate, before offering an action
        // that opens another tool.
        context = (context ?? new ToolContext()) with
        {
            GatewayInventory = _gatewayInventory,
            IsToolAvailable = relatedToolId => _toolAvailability.IsListed(relatedToolId)
        };

        // Enrich context with SSH gateways so tools can offer "Route via" tunnel support
        if (settings?.SshGateways is { Count: > 0 } gateways)
        {
            context = (context ?? new ToolContext()) with
            {
                SshGateways = (System.Collections.IList)gateways
            };
        }

        // Inject cross-tool navigation callback so tools can open other tools
        if (OpenToolCallback is not null)
        {
            context = (context ?? new ToolContext()) with
            {
                OpenToolAction = OpenToolCallback
            };
        }

        // Inject the session opener so a tool can connect to what it discovered.
        if (OpenSessionCallback is not null)
        {
            context = (context ?? new ToolContext()) with
            {
                OpenSessionAction = OpenSessionCallback
            };
        }

        // Inject the server filer so a tool can keep what it discovered.
        if (AddServerCallback is not null)
        {
            context = (context ?? new ToolContext()) with
            {
                AddServerAction = AddServerCallback
            };
        }

        // A library docked beside a terminal learns the session it serves - host, user, protocol
        // and declared operating system - from that session's profile. Limited to the library:
        // it is the one tool that reads them as facts about the session it writes into, and
        // prefilling every other docked tool would change what those tools open with.
        if (string.Equals(toolId, ToolRegistry.CommandLibraryToolId, StringComparison.OrdinalIgnoreCase))
        {
            context = WithSessionProfile(context, ResolveSessionProfile(sessionTab));
        }

        // Inject busy state callback so tools can signal long-running operations.
        // Inject send-to-terminal callback for command injection into sibling terminals.
        context = (context ?? new ToolContext()) with
        {
            SetBusyAction = busy => sessionTab.IsBusy = busy,
            SendCommandAction = command => TrySendCommandToSession(sessionTab, command),
            InsertTextAction = text => TryInsertTextIntoSession(sessionTab, text),
            CanSendToTerminal = () => SessionHasTerminalSink(sessionTab),
            CommandBroadcaster = new SessionBroadcaster(this, sessionTab)
        };

        view.Initialize(context, _localizer);
        return view;
    }

    /// <inheritdoc />
    public Func<string, ServerProfileDto?>? ProfileResolver { get; set; }

    /// <summary>
    /// The profile behind the terminal a docked tool writes into, or null when the tab is a tool
    /// tab, has no profile, or no resolver is wired.
    /// </summary>
    /// <remarks>
    /// The pane chosen is the first terminal sink, the same one
    /// <see cref="TrySendCommandToFirstSink"/> writes to, so the host a command is recorded
    /// against is the host it reaches. A tab without a terminal yet falls back to its primary
    /// pane.
    /// </remarks>
    private ServerProfileDto? ResolveSessionProfile(SessionTabViewModel sessionTab)
    {
        var sinkPane = SplitTreeHelper.EnumerateLeaves(sessionTab.RootContent)
            .FirstOrDefault(pane => pane.HostControl is ITerminalCommandSink);
        return ResolveSessionProfile(sessionTab, sinkPane);
    }

    /// <summary>
    /// The profile behind <paramref name="pane"/> of <paramref name="sessionTab"/>; the tab's
    /// primary pane when <paramref name="pane"/> is null.
    /// </summary>
    private ServerProfileDto? ResolveSessionProfile(SessionTabViewModel sessionTab, SessionPaneModel? pane)
    {
        if (ConnectionTypeCatalog.IsToolConnectionType(sessionTab.ConnectionType))
        {
            return null;
        }

        if (sessionTab.IsAdHoc && sessionTab.AdHocProfileSnapshot is { } snapshot)
        {
            return snapshot;
        }

        var profileId = sessionTab.ProfileLookupServerIdFor(pane);
        return string.IsNullOrWhiteSpace(profileId) ? null : ProfileResolver?.Invoke(profileId);
    }

    /// <summary>
    /// Fills the session facts a context does not already carry from <paramref name="profile"/>:
    /// the host, the user, the connection type and the declared operating system.
    /// </summary>
    /// <remarks>
    /// What the caller put in the context wins: a context built for a specific host is about
    /// that host, whatever tab it is opened in.
    /// </remarks>
    internal static ToolContext? WithSessionProfile(ToolContext? context, ServerProfileDto? profile)
    {
        if (profile is null)
        {
            return context;
        }

        context ??= new ToolContext();
        var username = ServerItemViewModel.GetUsername(profile);
        return context with
        {
            TargetHost = string.IsNullOrWhiteSpace(context.TargetHost)
                ? NullIfBlank(profile.RemoteServer)
                : context.TargetHost,
            Username = string.IsNullOrWhiteSpace(context.Username) ? NullIfBlank(username) : context.Username,
            ConnectionType = string.IsNullOrWhiteSpace(context.ConnectionType)
                ? NullIfBlank(profile.ConnectionType)
                : context.ConnectionType,
            RemoteOs = context.RemoteOs != RemoteOs.Auto ? context.RemoteOs : profile.RemoteOs,
        };

        static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <inheritdoc />
    public bool TrySendCommandToSession(SessionTabViewModel session, string command)
    {
        if (session is null) return false;

        return TrySendCommandToFirstSink(session.RootContent, command);
    }

    /// <summary>
    /// Types text at the prompt of the session's first terminal without submitting it, the same
    /// terminal <see cref="TrySendCommandToSession"/> writes to.
    /// </summary>
    /// <returns><c>true</c> when a terminal received the text.</returns>
    public bool TryInsertTextIntoSession(SessionTabViewModel session, string text)
    {
        if (session is null) return false;

        return TryInsertTextIntoFirstSink(session.RootContent, text);
    }

    /// <summary>
    /// Pure helper that forwards text to the first terminal sink of the split tree, unsubmitted.
    /// </summary>
    /// <returns>
    /// <c>true</c> when a sink was found and written to; <c>false</c> when there is none.
    /// </returns>
    internal static bool TryInsertTextIntoFirstSink(ISplitContent? root, string text)
    {
        var sink = FindFirstTerminalSink(root);
        if (sink is null) return false;

        sink.WriteText(text);
        return true;
    }

    /// <summary>
    /// Reports whether the given session tab currently hosts at least one
    /// injectable terminal (an <see cref="ITerminalCommandSink"/>) anywhere in
    /// its split tree. Drives the Command Library Send button's enabled state:
    /// being attached to a session is not enough; the tab must contain a
    /// terminal pane that can actually receive the command.
    /// </summary>
    /// <param name="session">The session tab to inspect.</param>
    /// <returns>
    /// <c>true</c> when a terminal sink exists in the tab's split tree;
    /// otherwise <c>false</c> (including when <paramref name="session"/> is null).
    /// </returns>
    public bool SessionHasTerminalSink(SessionTabViewModel session)
    {
        if (session is null) return false;

        return HasTerminalSink(session.RootContent);
    }

    /// <summary>
    /// Pure helper that walks the split tree and forwards the command to the
    /// first leaf whose host control is an <see cref="ITerminalCommandSink"/>.
    /// </summary>
    /// <param name="root">The root of the split pane tree (may be null).</param>
    /// <param name="command">The command to inject (forwarded as-is).</param>
    /// <returns>
    /// <c>true</c> when a sink was found and written to; <c>false</c> when
    /// <paramref name="root"/> is <c>null</c> or no sink exists in the tree.
    /// </returns>
    internal static bool TrySendCommandToFirstSink(ISplitContent? root, string command)
    {
        var sink = FindFirstTerminalSink(root);
        if (sink is null) return false;

        sink.WriteCommand(command);
        return true;
    }

    /// <summary>
    /// Pure helper that reports whether the split tree contains at least one
    /// <see cref="ITerminalCommandSink"/> leaf, reusing the same traversal as
    /// <see cref="TrySendCommandToFirstSink"/>.
    /// </summary>
    internal static bool HasTerminalSink(ISplitContent? root) => FindFirstTerminalSink(root) is not null;

    /// <summary>
    /// Walks the split tree depth-first and returns the first leaf host control
    /// that is an <see cref="ITerminalCommandSink"/>, or <c>null</c> when none
    /// exists. Single source of the sink-lookup traversal.
    /// </summary>
    private static ITerminalCommandSink? FindFirstTerminalSink(ISplitContent? root)
    {
        foreach (var pane in SplitTreeHelper.EnumerateLeaves(root))
        {
            if (pane.HostControl is ITerminalCommandSink sink)
            {
                return sink;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public Func<IReadOnlyList<SessionTabViewModel>>? ActiveSessionsProvider { get; set; }

    /// <summary>
    /// Every terminal pane a command can be written to, in tab order and then in split order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The unit is the <b>pane</b>, not the tab. A split tab holds two terminals and they are two
    /// separate machines as often as not; enumerating tabs and writing to the first sink reached
    /// the first of them and silently skipped the second, while reporting the tab as delivered.
    /// It also puts this on the same footing as the terminal broadcast mode, which has resolved
    /// per pane through <c>BroadcastTargetResolver</c> since it shipped.
    /// </para>
    /// <para>
    /// A pane without a terminal sink - an RDP surface, a file browser, one still connecting - is
    /// not a target rather than a target that fails. Offering it and then reporting it as a
    /// failure would put a red line in the summary for something the operator never chose.
    /// </para>
    /// </remarks>
    internal IReadOnlyList<(SessionTabViewModel Session, SessionPaneModel Pane)> BroadcastCandidates()
        => EnumerateBroadcastPanes(ActiveSessionsProvider?.Invoke());

    /// <summary>
    /// Pure helper behind <see cref="BroadcastCandidates"/>, so the enumeration can be tested
    /// without standing up a manager and its ten dependencies.
    /// </summary>
    internal static IReadOnlyList<(SessionTabViewModel Session, SessionPaneModel Pane)>
        EnumerateBroadcastPanes(IReadOnlyList<SessionTabViewModel>? sessions)
    {
        if (sessions is null || sessions.Count == 0)
        {
            return [];
        }

        return
        [
            .. from session in sessions
               from pane in SplitTreeHelper.EnumerateLeaves(session.RootContent)
               where pane.HostControl is ITerminalCommandSink
               select (session, pane)
        ];
    }

    /// <summary>
    /// Names a terminal pane for the broadcast list: the tab's title, and the pane's own title
    /// after it once the tab holds more than one terminal.
    /// </summary>
    /// <remarks>
    /// Two rows reading "web-01" with no way to tell which half of the split each one is would be
    /// worse than one row that silently dropped a pane, because the operator would believe they
    /// had chosen.
    /// </remarks>
    /// <summary>
    /// The endpoint a local shell shows in its header: the shell it is running, with no path.
    /// </summary>
    /// <remarks>
    /// A local shell has no endpoint in the sense the SSH views mean, and passing none made the
    /// view fall back to "via Plink" - a remote transport that is not involved.
    /// </remarks>
    internal static string DescribeLocalShellEndpoint(string? executable)
        => string.IsNullOrWhiteSpace(executable)
            ? string.Empty
            : System.IO.Path.GetFileName(executable.Trim());

    /// <summary>
    /// What a local shell is, for the broadcast filter: <c>true</c> for PowerShell, <c>false</c>
    /// for a shell the formatter positively recognises as cmd or a POSIX shell, <c>null</c> for
    /// anything else (an elevation wrapper, an unknown program), which the broadcast then treats
    /// as PowerShell.
    /// </summary>
    internal static bool? ClassifyLocalShell(string? shellExecutable)
    {
        if (string.IsNullOrWhiteSpace(shellExecutable))
        {
            return null;
        }

        if (Handlers.LocalShellHandler.IsPowerShellExecutable(shellExecutable))
        {
            return true;
        }

        return TerminalCommandFormatter.IsCmdOrPosixShell(shellExecutable) ? false : null;
    }

    /// <summary>
    /// True when the pane is a PowerShell or WinRM terminal, judged from the pane's own
    /// connection type and the tab's only when the pane has none.
    /// </summary>
    /// <remarks>
    /// The pane, not the tab: a tab holds one connection type, but a split can put a WinRM
    /// session beside an SSH one. A local shell is PowerShell unless its view says it is not.
    /// </remarks>
    internal static bool IsPowerShellBroadcastPane(SessionTabViewModel session, SessionPaneModel pane)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pane);

        string connectionType = string.IsNullOrWhiteSpace(pane.ConnectionType)
            ? session.ConnectionType
            : pane.ConnectionType;

        if (string.Equals(connectionType, "WINRM", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.Equals(connectionType, "LOCAL", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool? shellIsPowerShell = (pane.HostControl as Views.EmbeddedSshView)?.IsPowerShellShell;
        return shellIsPowerShell != false;
    }

    internal static string DescribeBroadcastPane(
        SessionTabViewModel session, SessionPaneModel pane, bool sessionIsSplit)
    {
        string tabTitle = session.DisplayTitle;

        if (!sessionIsSplit || string.IsNullOrWhiteSpace(pane.Title))
        {
            return tabTitle;
        }

        return string.Equals(tabTitle, pane.Title, StringComparison.Ordinal)
            ? tabTitle
            : $"{tabTitle} - {pane.Title}";
    }

    /// <summary>
    /// The one pane a broadcast treats as its origin: the first terminal of the originating tab,
    /// which is the pane the Send button would have reached.
    /// </summary>
    /// <remarks>
    /// The origin is a <b>pane</b>, not a tab. Comparing the tab pre-ticked every terminal in it,
    /// so a split holding a second server arrived pre-selected and one glance at the count was
    /// enough to run a command on a machine the operator never chose. It also made the stated
    /// justification false: Send stops at the first sink in the tab
    /// (<see cref="TrySendCommandToFirstSink"/>), so it reaches one pane while the pre-tick
    /// reached all of them.
    /// </remarks>
    internal static SessionPaneModel? ResolveOriginPane(
        IReadOnlyList<(SessionTabViewModel Session, SessionPaneModel Pane)> candidates,
        SessionTabViewModel? origin)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (origin is null)
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            if (ReferenceEquals(candidate.Session, origin))
            {
                return candidate.Pane;
            }
        }

        return null;
    }

    /// <summary>
    /// Numbers any label that appears more than once, so no two rows in the broadcast list read
    /// the same.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The per-pane suffix is not enough on its own. Three shapes defeat it, all reachable: a tab
    /// split with the <b>same</b> server as its primary, where the pane title equals the tab title
    /// and the suffix is suppressed as a repeat; a three-way split holding two panes on one
    /// server; and two separate tabs on one profile, or renamed to the same custom title, which
    /// the per-session suffix never sees because it is computed within a tab.
    /// </para>
    /// <para>
    /// Two rows reading "web-01" are worse than a dropped pane: the operator believes they chose
    /// between them. The connection type cannot disambiguate either - it is the tab's, so it is
    /// identical for every pane of a tab.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string> DisambiguateBroadcastLabels(IReadOnlyList<string> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);

        var totals = labels
            .GroupBy(label => label, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<string>(labels.Count);

        foreach (var label in labels)
        {
            if (totals[label] == 1)
            {
                result.Add(label);
                continue;
            }

            seen[label] = seen.TryGetValue(label, out int previous) ? previous + 1 : 1;
            result.Add($"{label} #{seen[label]}");
        }

        return result;
    }

    /// <summary>
    /// Resolves broadcast ids against the live pane list, so a pane closed since the list was
    /// drawn stops resolving instead of resolving to whatever took its place.
    /// </summary>
    private sealed class SessionBroadcaster(EmbeddedSessionManager manager, SessionTabViewModel origin)
        : ICommandBroadcaster
    {
        public IReadOnlyList<CommandBroadcastTarget> GetTargets()
        {
            var candidates = manager.BroadcastCandidates();

            SessionPaneModel? originPane = ResolveOriginPane(candidates, origin);

            // "Split" here means more than one TERMINAL in the tab, not more than one pane: a
            // terminal beside a file browser needs no disambiguating suffix.
            var terminalsPerSession = candidates
                .GroupBy(candidate => candidate.Session)
                .ToDictionary(group => group.Key, group => group.Count());

            var labels = candidates
                .Select(candidate => DescribeBroadcastPane(
                    candidate.Session,
                    candidate.Pane,
                    terminalsPerSession[candidate.Session] > 1))
                .ToList();

            var names = DisambiguateBroadcastLabels(labels);

            return
            [
                .. candidates.Select((candidate, index) => new CommandBroadcastTarget(
                    candidate.Pane.PaneId,
                    names[index],
                    candidate.Session.ConnectionType,
                    ReferenceEquals(candidate.Pane, originPane))
                {
                    IsPowerShell = IsPowerShellBroadcastPane(candidate.Session, candidate.Pane)
                })
            ];
        }

        public bool Send(string targetId, string command)
        {
            if (string.IsNullOrEmpty(targetId))
            {
                return false;
            }

            // Writing to the resolved pane's own sink, not to the first sink in its tab: the two
            // differ exactly when the tab is split, which is the case this change exists for.
            var target = manager.BroadcastCandidates()
                .FirstOrDefault(candidate => string.Equals(
                    candidate.Pane.PaneId, targetId, StringComparison.Ordinal));

            if (target.Pane?.HostControl is not ITerminalCommandSink sink)
            {
                return false;
            }

            sink.WriteCommand(command);
            return true;
        }
    }
}
