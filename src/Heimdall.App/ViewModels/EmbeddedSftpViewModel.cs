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
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Heimdall.Ssh;
using Renci.SshNet.Common;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel for the embedded SFTP/FTP file browser. Owns directory and
/// navigation state, the listing, filtering and sorting, file operations
/// (create / rename / delete / chmod), transfer orchestration with sudo
/// fallbacks, and status. The partner view <c>EmbeddedSftpView</c> retains only
/// view-coupled wiring (see its remarks).
/// </summary>
public sealed partial class EmbeddedSftpViewModel : ObservableObject
{
    /// <summary>Why the visible listing is empty, so the view tells an empty folder from a hiding filter.</summary>
    public enum SftpEmptyState
    {
        /// <summary>The listing is not empty.</summary>
        None,

        /// <summary>The directory holds nothing.</summary>
        EmptyDirectory,

        /// <summary>The directory holds entries, and the text filter hides every one.</summary>
        NoFilterMatch,

        /// <summary>The directory holds entries, and only hidden ones.</summary>
        HiddenEntriesOnly,

        /// <summary>The directory holds entries, and every one has a name Heimdall refuses to display.</summary>
        RefusedEntriesOnly,
    }

    private enum TransferStartState
    {
        Started,
        Busy,
        Unavailable
    }

    /// <summary>Outcome of a planned upload run, including sources and destinations refused up front.</summary>
    internal readonly record struct UploadPlanOutcome(
        bool Completed,
        IReadOnlyList<string> SkippedUnsupportedTargets,
        IReadOnlyList<string> SkippedLocalReparsePoints,
        IReadOnlyList<string> SkippedUnavailableSources);

    /// <summary>Identity of the column the listing is sorted by until the user picks another.</summary>
    internal const string SortColumnName = "Name";

    private const int SudoStreamBufferSize = 81_920;
    private const int MaximumCapturedSudoStandardErrorBytes = 65_536;

    /// <summary>
    /// Generous but finite bound on one privileged control command: the mkdir, chmod, mv, rm and ls
    /// bodies, and the rename probes.
    /// </summary>
    /// <remarks>
    /// <para>SSH.NET leaves <c>SshCommand.CommandTimeout</c> at
    /// <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>, so a server that accepts the exec
    /// channel and then never answers wedges the operation with nothing left to end it. The
    /// caller's token does not cover that gap on its own: several sudo call sites pass no token at
    /// all, and a token cannot interrupt a delegate that has already started running.</para>
    /// <para>The privileged transfer's control bound, shared rather than copied: ten minutes,
    /// matching the server-side copy bound in the SFTP browser, long enough for a recursive delete
    /// over a large tree, short enough that an unproductive channel gives up by itself rather than
    /// holding the operation open forever. Reaching it surfaces the failure to the user as a
    /// failure, which is what an unproductive exec channel is.</para>
    /// </remarks>
    internal static readonly TimeSpan SudoCommandTimeout = PrivilegedFileTransfer.ControlCommandTimeout;

    private readonly Stack<string> _navigationHistory = new();
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IRemoteClipboardService _remoteClipboard;
    private readonly IFileConflictDialogPresenter _fileConflictDialogPresenter;
    private Func<string, CancellationToken, Task<SudoRenameCommandResult>>? _sudoRenameCommandExecutor;
    private Func<string, CancellationToken, Task>? _sudoDeleteCommandExecutor = null;
    private Func<string, CancellationToken, Task>? _sudoChmodCommandExecutor;
    private Func<string, CancellationToken, Task>? _sudoMkdirCommandExecutor = null;
    private ISftpBrowserStateStore? _stateStore;
    private IRemoteBrowser? _browser;
    // Emits operation records for the SFTP sudo fallbacks (which bypass the decorated browser).
    private SessionOperationEmitter _sudoEmitter = SessionOperationEmitter.Disabled;
    private SshConnectionParams? _sshParams;

    // The login shell of the sudo connections: probed once, then remembered; every sudo operation
    // sends quoted paths through it, and fish is refused (see LoginShellQuotingProbe).
    private readonly LoginShellCheck _sudoLoginShellCheck = new();
    private HostKeyStore _hostKeyStore = null!;
    private IHostKeyVerifier _hostKeyVerifier = null!;
    private LocalizationManager? _localizer;
    private IDialogService? _dialogService;
    private readonly object _loadCtsGate = new();
    private CancellationTokenSource? _loadCts;
    private string? _pendingSelectPath;

    // Set when the filter or the hidden-files switch changed while a listing was running.
    private bool _viewChangedWhileLoading;
    private readonly object _lifecycleCtsGate = new();
    private readonly object _transferCtsGate = new();
    private CancellationTokenSource? _lifecycleCts = new();
    private CancellationTokenSource? _transferCts;

    /// <summary>The locale key of the security notice, re-rendered when the locale changes.</summary>
    private string? _securityNoticeKey;
    private bool _localeChangeObserved;

    /// <summary>Serialises directory loads: an atomic gate, where two reads of IsLoading raced.</summary>
    private int _loadGate;

    /// <summary>How many entry names the listing now shown refused; set with the listing, never by a filter.</summary>
    private int _listingRefusedCount;

    /// <summary>The navigation a double-click started, observable by tests.</summary>
    internal Task PendingNavigation { get; private set; } = Task.CompletedTask;

    /// <summary>Files uploaded so far and planned, for the message of a batch that fails part way.</summary>
    private (int Uploaded, int Total) _uploadBatchProgress;
    private string _endpointKey = string.Empty;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedSftpViewModel"/> class.
    /// </summary>
    public EmbeddedSftpViewModel(IUiDispatcher uiDispatcher)
        : this(uiDispatcher, new RemoteClipboardService())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedSftpViewModel"/> class.
    /// </summary>
    public EmbeddedSftpViewModel(
        IUiDispatcher uiDispatcher,
        IRemoteClipboardService remoteClipboard)
        : this(uiDispatcher, remoteClipboard, new WpfFileConflictDialogPresenter())
    {
    }

    internal EmbeddedSftpViewModel(
        IUiDispatcher uiDispatcher,
        IRemoteClipboardService remoteClipboard,
        IFileConflictDialogPresenter fileConflictDialogPresenter)
    {
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _remoteClipboard = remoteClipboard ?? throw new ArgumentNullException(nameof(remoteClipboard));
        _fileConflictDialogPresenter = fileConflictDialogPresenter
            ?? throw new ArgumentNullException(nameof(fileConflictDialogPresenter));
        _remoteClipboard.Changed += OnRemoteClipboardChanged;
        RootActivity = new SftpRootActivityLog();
        _sudoGate = new SftpSudoFallbackGate(AskSudoQuestionAsync);
        _privilegedActs = new SftpPrivilegedActRecorder(SessionOperationEmitter.Disabled, RootActivity);
        RootActivity.Changed += OnRootActivityChanged;
        Files = [];
        PathSegments.ReplaceAll(BuildPathSegments(_currentPath));
        Bookmarks = [];
        UnfilteredEntries = [];
        HomeDirectory = "/";
    }

    /// <summary>The current remote directory path.</summary>
    [ObservableProperty]
    private string _currentPath = "/";

    /// <summary>The editable path bar text mirrored from the current path.</summary>
    [ObservableProperty]
    private string _pathBarText = "/";

    /// <summary>Whether backward navigation is available.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanNavigateBack))]
    private bool _canGoBack;

    /// <summary>Whether a remote directory listing is currently running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToolbarEnabled))]
    [NotifyPropertyChangedFor(nameof(CanNavigateBack))]
    private bool _isLoading;

    /// <summary>The current status text displayed by the view.</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// Whether the current status represents an error. The error stays on screen until the next
    /// status replaces it: it used to fade after a few seconds, which a user looking elsewhere missed.
    /// </summary>
    [ObservableProperty]
    private bool _isErrorStatus;

    /// <summary>
    /// Whether the current status is an operation warning (for example names refused and skipped).
    /// It stays until a user operation sets a new status; background updates leave it in place.
    /// </summary>
    [ObservableProperty]
    private bool _isWarningStatus;

    /// <summary>Whether the active session has a persistent security notice.</summary>
    [ObservableProperty]
    private bool _isSecurityNoticeVisible;

    /// <summary>Localized text shown in the persistent security notice badge.</summary>
    [ObservableProperty]
    private string _securityNoticeText = string.Empty;

    /// <summary>Whether a file transfer is currently running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTransferPanel))]
    private bool _isTransferInProgress;

    /// <summary>The current transfer progress label.</summary>
    [ObservableProperty]
    private string _transferStatusText = string.Empty;

    /// <summary>The current transfer progress percentage.</summary>
    [ObservableProperty]
    private double _transferProgressValue;

    /// <summary>Whether hidden entries should be shown.</summary>
    [ObservableProperty]
    private bool _showHidden = true;

    /// <summary>Whether sudo directory listing mode is enabled.</summary>
    [ObservableProperty]
    private bool _sudoMode;

    /// <summary>The active sort column name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDescription))]
    private string _sortColumn = SortColumnName;

    /// <summary>The active sort direction.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDescription))]
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;

    /// <summary>
    /// The sort order in words ("Sorted by Name, ascending"), exposed to assistive technology: the
    /// order used to be shown only as an arrow glyph appended to a column header.
    /// </summary>
    public string SortDescription => LF(
        SortDirection == ListSortDirection.Ascending ? "SftpSortAscending" : "SftpSortDescending",
        L10n($"SftpCol{SortColumn}"));

    /// <summary>The text shown in the item counter area.</summary>
    [ObservableProperty]
    private string _itemCountText = string.Empty;

    /// <summary>The text shown for the current selection summary.</summary>
    [ObservableProperty]
    private string _selectionInfoText = string.Empty;

    /// <summary>Whether the empty-state overlay should be visible.</summary>
    [ObservableProperty]
    private bool _showEmptyDirectory;

    /// <summary>Why the visible listing is empty.</summary>
    [ObservableProperty]
    private SftpEmptyState _emptyState;

    /// <summary>The message the empty-state overlay shows.</summary>
    [ObservableProperty]
    private string _emptyStateText = string.Empty;

    /// <summary>The label of the empty-state action, or empty when the state offers none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyStateAction))]
    private string _emptyStateActionText = string.Empty;

    /// <summary>Whether the empty-state overlay offers an action.</summary>
    public bool HasEmptyStateAction => EmptyStateActionText.Length > 0;

    /// <summary>
    /// How many entries of the shown folder were left out of the listing because their names are
    /// refused. Zero when the listing source cannot count them.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefusedEntries))]
    private int _refusedEntryCount;

    /// <summary>Whether the shown folder holds entries the pane does not list.</summary>
    public bool HasRefusedEntries => RefusedEntryCount > 0;

    /// <summary>The status-bar text saying how many entries are not shown, or empty when none.</summary>
    [ObservableProperty]
    private string _refusedEntriesText = string.Empty;

    /// <summary>The explanation of the not-shown entries, for the tooltip and the accessible help text.</summary>
    [ObservableProperty]
    private string _refusedEntriesReason = string.Empty;

    /// <summary>Whether the remote browser is currently connected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToolbarEnabled))]
    [NotifyPropertyChangedFor(nameof(CanNavigateBack))]
    [NotifyPropertyChangedFor(nameof(IsDisconnected))]
    [NotifyPropertyChangedFor(nameof(HasClipboard))]
    [NotifyPropertyChangedFor(nameof(CanDownloadSelected))]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    private bool _isConnected;

    /// <summary>The current text filter applied to file names.</summary>
    [ObservableProperty]
    private string _filterText = string.Empty;

    partial void OnCurrentPathChanged(string value)
    {
        PathBarText = value;
        PathSegments.ReplaceAll(BuildPathSegments(value));
    }

    /// <summary>
    /// The folders of the current path from the root down, each with the path it stands for: the
    /// breadcrumb the path bar shows while it is not being edited.
    /// </summary>
    public BulkObservableCollection<SftpPathSegment> PathSegments { get; } = [];

    /// <summary>Splits a remote path into its clickable segments, the root first.</summary>
    internal static IReadOnlyList<SftpPathSegment> BuildPathSegments(string? path)
    {
        List<SftpPathSegment> segments = [new SftpPathSegment("/", "/")];
        if (string.IsNullOrWhiteSpace(path))
        {
            return segments;
        }

        string accumulated = string.Empty;
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            accumulated += "/" + part;
            segments.Add(new SftpPathSegment(part, accumulated));
        }

        return segments;
    }

    /// <summary>
    /// Whether the toolbar and the path bar accept input. A listing in flight does not disable them:
    /// WPF takes the focus away from a control that becomes disabled and never gives it back, so
    /// pressing Enter in the path bar lost the keyboard after every navigation, and the buttons
    /// flickered grey at every folder. A command that arrives while a listing runs is ignored by
    /// the load gate instead.
    /// </summary>
    public bool IsToolbarEnabled => IsConnected;

    /// <summary>Whether the back button can act: connected, with a place to go back to.</summary>
    public bool CanNavigateBack => IsConnected && CanGoBack;

    public bool IsDisconnected => !IsConnected;

    /// <summary>Gets or sets whether native rename resolves symbolic-link sources to their targets.</summary>
    internal bool RenameFollowsSymlinkTarget { get; set; }

    /// <summary>The currently visible remote entries.</summary>
    public BulkObservableCollection<SftpFileInfo> Files { get; }

    /// <summary>
    /// Raised just before the listing is replaced, so the view can remember where it was scrolled.
    /// </summary>
    public event Action? FilesReplacing;

    /// <summary>
    /// Raised after the listing is replaced, with the entries of the previous selection (and of any
    /// entry asked to be selected) that are still listed, so the view can select them again.
    /// </summary>
    public event Action<IReadOnlyList<SftpFileInfo>>? SelectionRestoreRequested;

    /// <summary>The remote home directory captured during initialization.</summary>
    public string HomeDirectory { get; private set; }

    /// <summary>The owning session tab for status synchronization.</summary>
    public SessionTabViewModel? SessionTab { get; private set; }

    /// <summary>
    /// The pane this browser lives in. When it is not the tab's primary pane, the browser's
    /// connection state is that pane's own.
    /// </summary>
    internal SessionPaneModel? OwnerPane { get; set; }

    /// <summary>
    /// Writes the connection state where it belongs. A companion or split SFTP pane used to write
    /// the tab's status, which is the primary pane's: disconnecting the SFTP pane turned the SSH
    /// header to Disconnected while the terminal worked, and browsing after the SSH session dropped
    /// turned it back to Connected.
    /// </summary>
    private void PublishConnectionStatus()
    {
        string status = IsConnected ? SessionStatusTokens.Connected : SessionStatusTokens.Disconnected;
        if (OwnerPane is not null && !ReferenceEquals(SessionTab?.PrimaryPane, OwnerPane))
        {
            OwnerPane.Status = status;
        }
        else if (SessionTab is not null)
        {
            SessionTab.Status = status;
        }
    }

    /// <summary>Bookmarks associated with the remote browser.</summary>
    public List<string> Bookmarks { get; }

    /// <summary>The full unfiltered listing for the current directory.</summary>
    public List<SftpFileInfo> UnfilteredEntries { get; internal set; }

    /// <summary>The primary selected remote entry.</summary>
    public SftpFileInfo? SelectedFile { get; private set; }

    /// <summary>The selected remote entries.</summary>
    public IReadOnlyList<SftpFileInfo> SelectedFiles { get; private set; } = [];

    /// <summary>The normalized host:port:user key for the active remote endpoint.</summary>
    public string EndpointKey => _endpointKey;

    /// <summary>
    /// Raised when the user requests a split action from the embedded view.
    /// </summary>
    public event Action? SplitRequested;

    /// <summary>
    /// Raised when the user requests opening a path in the terminal.
    /// </summary>
    public event Action<string>? OpenInTerminalRequested;

    /// <summary>
    /// Stores session-scoped dependencies used by the view model.
    /// </summary>
    public void Initialize(
        IRemoteBrowser browser,
        SessionTabViewModel sessionTab,
        string displayName,
        string endpoint,
        LocalizationManager localizer,
        IDialogService dialogService,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        SshConnectionParams? sshParams = null,
        ISessionOperationLog? operationLog = null,
        Func<bool>? sessionLoggingEnabledProvider = null,
        string? operationProtocol = null,
        string? operationHost = null,
        bool? sessionLoggingOverride = null,
        Func<SftpSudoFallbackMode>? sftpSudoFallbackProvider = null)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(sessionTab);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);

        bool firstInitialization = _browser is null;
        _browser = browser;
        _sudoEmitter = operationLog is not null
            && !string.IsNullOrWhiteSpace(operationProtocol)
            && !string.IsNullOrWhiteSpace(operationHost)
            ? new SessionOperationEmitter(
                operationLog,
                sessionLoggingEnabledProvider ?? (static () => false),
                operationProtocol,
                operationHost,
                sessionLoggingOverride)
            : SessionOperationEmitter.Disabled;
        _privilegedActs = new SftpPrivilegedActRecorder(_sudoEmitter, RootActivity);
        _sudoGate.SetModeProvider(sftpSudoFallbackProvider);
        SessionTab = sessionTab;
        _localizer = localizer;
        ObserveLocaleChanges();
        RefreshSudoModeAvailability();
        _dialogService = dialogService;
        _sshParams = sshParams;
        _sudoLoginShellCheck.Reset();
        _hostKeyStore = hostKeyStore;
        _hostKeyVerifier = hostKeyVerifier;
        SetEndpointKey(RemoteClipboardEndpointKey.FromConnection(browser, endpoint, sshParams));
        LoadBookmarksFromStore();

        if (firstInitialization)
        {
            HomeDirectory = browser.CurrentDirectory;
            CurrentPath = browser.CurrentDirectory;
        }

        IsConnected = true;
        UpdateBackgroundStatus(_localizer["SftpStatusConnected"]);
    }

    /// <summary>
    /// Updates the dialog service instance used by the view model.
    /// </summary>
    internal void SetDialogService(IDialogService? dialogService)
    {
        _dialogService = dialogService;
    }

    /// <summary>Overrides the privileged rename command channel for focused tests.</summary>
    internal void SetSudoRenameCommandExecutor(
        Func<string, CancellationToken, Task<SudoRenameCommandResult>> commandExecutor)
    {
        _sudoRenameCommandExecutor = commandExecutor
            ?? throw new ArgumentNullException(nameof(commandExecutor));
    }

    /// <summary>Overrides the privileged chmod command channel for focused tests.</summary>
    internal void SetSudoChmodCommandExecutor(Func<string, CancellationToken, Task> commandExecutor)
    {
        _sudoChmodCommandExecutor = commandExecutor
            ?? throw new ArgumentNullException(nameof(commandExecutor));
    }

    /// <summary>
    /// Marks the view model as disposed so future async operations short-circuit.
    /// </summary>
    internal void MarkDisposed()
    {
        _disposed = true;
        lock (_lifecycleCtsGate)
        {
            _lifecycleCts?.Cancel();
            _lifecycleCts?.Dispose();
            _lifecycleCts = null;
        }

        lock (_transferCtsGate)
        {
            _transferCts?.Cancel();
            _transferCts?.Dispose();
            _transferCts = null;
            IsTransferInProgress = false;
            _closeGuardEpoch++;
        }

        CancelQueuedJobs();
        IsConnected = false;
        _remoteClipboard.Changed -= OnRemoteClipboardChanged;
        DetachRootActivity();
        if (_localizer is not null && _localeChangeObserved)
        {
            _localizer.LocaleChanged -= OnLocaleChanged;
            _localeChangeObserved = false;
        }

        // The shared clipboard is a process-wide singleton and held this pane's browser for the
        // life of the process. The entries stay, so a same-endpoint paste in another pane still
        // works; the browser goes, so a cross-endpoint paste reports the source session gone
        // instead of calling into a disposed client.
        if (_remoteClipboard.Current is { } content && ReferenceEquals(content.SourceBrowser, _browser))
        {
            _remoteClipboard.Set(content with { SourceBrowser = null });
        }
    }

    private bool TryCaptureLifecycleToken(out CancellationToken token)
    {
        lock (_lifecycleCtsGate)
        {
            if (_disposed || _lifecycleCts is null)
            {
                token = CancellationToken.None;
                return false;
            }

            try
            {
                token = _lifecycleCts.Token;
                return true;
            }
            catch (ObjectDisposedException)
            {
                token = CancellationToken.None;
                return false;
            }
        }
    }

    /// <summary>
    /// Change stamp over the transfer state, written only under <c>_transferCtsGate</c>. Never read
    /// as a quantity: the close protocol only compares it for equality across its two phases.
    /// </summary>
    private long _closeGuardEpoch;

    private TransferStartState TryBeginTransfer(out CancellationTokenSource? transferCts)
    {
        lock (_transferCtsGate)
        {
            transferCts = null;
            if (_disposed || _browser is null)
            {
                return TransferStartState.Unavailable;
            }

            if (IsTransferInProgress)
            {
                return TransferStartState.Busy;
            }

            _transferCts?.Cancel();
            _transferCts?.Dispose();
            _transferCts = new CancellationTokenSource();
            transferCts = _transferCts;
            IsTransferInProgress = true;
            _closeGuardEpoch++;
            return TransferStartState.Started;
        }
    }

    private void CompleteTransfer(CancellationTokenSource transferCts)
    {
        lock (_transferCtsGate)
        {
            if (ReferenceEquals(_transferCts, transferCts))
            {
                _transferCts = null;
            }

            transferCts.Dispose();
            IsTransferInProgress = false;
            TransferProgressValue = 0;
            IsTransferIndeterminate = false;
            _closeGuardEpoch++;
        }

        // A batch handed in while this one ran, or while a paste held the slot, runs now.
        ResumeTransferQueue();
    }

    /// <summary>
    /// One atomic read of the transfer state for the close protocol.
    /// </summary>
    /// <remarks>
    /// Taken under the same gate as every writer, so the flag and the epoch always describe the
    /// same instant: the protocol compares the epoch across its two phases to tell "the work
    /// finished" from "different work started", and a torn read would make that comparison
    /// meaningless. The epoch moves on every start and every completion, which is exactly the
    /// change the protocol needs to see.
    /// </remarks>
    internal (bool IsTransferInProgress, long Epoch) SampleTransferState()
    {
        lock (_transferCtsGate)
        {
            return (IsTransferInProgress, _closeGuardEpoch);
        }
    }

    /// <summary>
    /// Loads a remote directory listing and updates the filtered file view.
    /// </summary>
    public Task LoadDirectoryAsync(string path)
    {
        return LoadDirectoryCoreAsync(path, pushToHistory: true);
    }

    /// <summary>
    /// Applies the current hidden-file, text filter, and sort settings.
    /// </summary>
    public void ApplyFilterAndSort()
    {
        HashSet<string> selectedPaths = new(StringComparer.Ordinal);
        foreach (SftpFileInfo selected in SelectedFiles)
        {
            selectedPaths.Add(selected.FullPath);
        }

        if (_pendingSelectPath is { } pendingPath)
        {
            selectedPaths.Clear();
            selectedPaths.Add(pendingPath);
            _pendingSelectPath = null;
        }

        IReadOnlyList<SftpFileInfo> afterHiddenPolicy = ShowHidden
            ? UnfilteredEntries
            : UnfilteredEntries.Where(f => !f.Name.StartsWith('.')).ToList();
        IEnumerable<SftpFileInfo> filtered = afterHiddenPolicy;

        string filterText = FilterText?.Trim() ?? string.Empty;
        if (filterText.Length > 0)
        {
            filtered = filtered.Where(f =>
                f.Name.Contains(filterText, StringComparison.OrdinalIgnoreCase));
        }

        IEnumerable<SftpFileInfo> sorted = SortColumn switch
        {
            "Size" => SortDirection == ListSortDirection.Ascending
                ? filtered.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.Size)
                : filtered.OrderByDescending(f => f.IsDirectory).ThenByDescending(f => f.Size),
            "Modified" => SortDirection == ListSortDirection.Ascending
                ? filtered.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.LastModified)
                : filtered.OrderByDescending(f => f.IsDirectory).ThenByDescending(f => f.LastModified),
            "Permissions" => SortDirection == ListSortDirection.Ascending
                ? filtered.OrderByDescending(f => f.IsDirectory).ThenBy(PermissionSortKey)
                : filtered.OrderByDescending(f => f.IsDirectory).ThenByDescending(PermissionSortKey),
            "Owner" => SortDirection == ListSortDirection.Ascending
                ? filtered.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.Owner)
                : filtered.OrderByDescending(f => f.IsDirectory).ThenByDescending(f => f.Owner),
            _ => SortDirection == ListSortDirection.Ascending
                ? filtered.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                : filtered.OrderByDescending(f => f.IsDirectory).ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase),
        };

        List<SftpFileInfo> sortedEntries = sorted.ToList();
        FilesReplacing?.Invoke();
        Files.ReplaceAll(sortedEntries);
        UpdateRefusedEntries();
        UpdateEmptyState(afterHiddenPolicy.Count, filterText);

        if (selectedPaths.Count > 0)
        {
            List<SftpFileInfo> restored = sortedEntries
                .Where(entry => selectedPaths.Contains(entry.FullPath))
                .ToList();
            if (restored.Count > 0)
            {
                SelectionRestoreRequested?.Invoke(restored);
            }
        }

        int totalCount = UnfilteredEntries.Count;
        int visibleCount = Files.Count;
        ItemCountText = visibleCount == totalCount
            ? LF("SftpItemCount", totalCount.ToString())
            : LF("SftpItemCountFiltered", visibleCount.ToString(), totalCount.ToString());
    }

    /// <summary>
    /// The mode a permission string stands for, so the Permissions column sorts by mode rather than
    /// alphabetically by the rwx letters (an unreadable string sorts first).
    /// </summary>
    private static int PermissionSortKey(SftpFileInfo entry)
        => SftpPermissionMode.TryParseSymbolic(entry.Permissions, out int mode) ? mode : -1;

    /// <summary>
    /// Publishes the count of entries the last listing refused. It is recomputed from the listing,
    /// never from the filter, so filtering and sorting leave it alone.
    /// </summary>
    private void UpdateRefusedEntries()
    {
        int refused = _listingRefusedCount;
        RefusedEntryCount = refused;
        if (refused > 0)
        {
            RefusedEntriesText = LFC(
                refused,
                "SftpRefusedEntriesNotShownOne",
                "SftpRefusedEntriesNotShown",
                refused.ToString(CultureInfo.CurrentCulture));
            RefusedEntriesReason = LFC(
                refused,
                "SftpRefusedEntriesReasonOne",
                "SftpRefusedEntriesReason",
                refused.ToString(CultureInfo.CurrentCulture));
        }
        else
        {
            RefusedEntriesText = string.Empty;
            RefusedEntriesReason = string.Empty;
        }
    }

    /// <summary>
    /// Works out why the listing is empty: an empty folder, a text filter that hides every entry,
    /// or a folder whose entries are all hidden. They used to share one "this directory is empty"
    /// message, which was false for the last two.
    /// </summary>
    private void UpdateEmptyState(int entriesAfterHiddenPolicy, string filterText)
    {
        SftpEmptyState state;
        if (Files.Count > 0)
        {
            state = SftpEmptyState.None;
        }
        else if (UnfilteredEntries.Count == 0)
        {
            state = _listingRefusedCount > 0
                ? SftpEmptyState.RefusedEntriesOnly
                : SftpEmptyState.EmptyDirectory;
        }
        else if (entriesAfterHiddenPolicy == 0)
        {
            state = SftpEmptyState.HiddenEntriesOnly;
        }
        else
        {
            state = SftpEmptyState.NoFilterMatch;
        }

        EmptyState = state;
        ShowEmptyDirectory = state != SftpEmptyState.None;
        (EmptyStateText, EmptyStateActionText) = state switch
        {
            SftpEmptyState.EmptyDirectory => (L10n("SftpEmptyDirectory"), string.Empty),
            SftpEmptyState.NoFilterMatch => (LF("SftpEmptyNoFilterMatch", filterText), L10n("SftpEmptyClearFilter")),
            SftpEmptyState.HiddenEntriesOnly => (L10n("SftpEmptyHiddenOnly"), L10n("SftpEmptyShowHidden")),
            SftpEmptyState.RefusedEntriesOnly => (L10n("SftpEmptyRefusedOnly"), string.Empty),
            _ => (string.Empty, string.Empty),
        };
    }

    /// <summary>Runs the action the empty-state overlay offers: clear the filter, or show hidden entries.</summary>
    [RelayCommand]
    private void RunEmptyStateAction()
    {
        switch (EmptyState)
        {
            case SftpEmptyState.NoFilterMatch:
                ClearFilter();
                break;
            case SftpEmptyState.HiddenEntriesOnly:
                ShowHidden = true;
                break;
        }
    }

    /// <summary>Clears the text filter.</summary>
    [RelayCommand]
    public void ClearFilter() => FilterText = string.Empty;

    /// <summary>
    /// Asks for an entry to be selected, and brought into view, by the next listing: the folder
    /// just created or the entry just renamed.
    /// </summary>
    internal void RequestSelectAfterRefresh(string fullPath) => _pendingSelectPath = fullPath;

    /// <summary>Stops a directory listing that is still running.</summary>
    [RelayCommand]
    public void CancelLoad()
    {
        lock (_loadCtsGate)
        {
            try
            {
                _loadCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The load finished between the check and the cancel: nothing left to stop.
            }
        }
    }

    /// <summary>
    /// Navigates to the previous directory in history.
    /// </summary>
    [RelayCommand]
    public async Task NavigateBack()
    {
        // Peek, load, then pop: the entry was popped BEFORE the load, which can return without
        // listing (busy, disconnected, refused), and the place the user wanted back was gone.
        if (!_navigationHistory.TryPeek(out string? previousPath))
        {
            return;
        }

        LoadDirectoryOutcome outcome = await LoadDirectoryCoreAsync(previousPath, pushToHistory: false)
            .ConfigureAwait(false);
        if (outcome != LoadDirectoryOutcome.Listed)
        {
            return;
        }

        await RunOnUiAsync(() =>
        {
            if (_navigationHistory.TryPeek(out string? top) && string.Equals(top, previousPath, StringComparison.Ordinal))
            {
                _navigationHistory.Pop();
            }

            CanGoBack = _navigationHistory.Count > 0;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Navigates to the parent directory of the current path.
    /// </summary>
    [RelayCommand]
    public Task NavigateUp()
    {
        string parent = GetParentPath(CurrentPath);
        return string.Equals(parent, CurrentPath, StringComparison.Ordinal)
            ? Task.CompletedTask
            : LoadDirectoryCoreAsync(parent, pushToHistory: true);
    }

    /// <summary>
    /// Navigates to the captured home directory.
    /// </summary>
    [RelayCommand]
    public Task NavigateHome()
    {
        return LoadDirectoryCoreAsync(HomeDirectory, pushToHistory: true);
    }

    /// <summary>
    /// Reloads the current directory without pushing navigation history.
    /// </summary>
    [RelayCommand]
    public Task Refresh()
    {
        return LoadDirectoryCoreAsync(CurrentPath, pushToHistory: false);
    }

    /// <summary>
    /// Reloads the current directory after an operation of the pane. The user did not ask for this
    /// listing, so it never raises the question of listing as root.
    /// </summary>
    /// <returns><see langword="false"/> when the folder was asked for and could not be listed.</returns>
    internal async Task<bool> RefreshAfterOperationAsync()
    {
        LoadDirectoryOutcome outcome = await LoadDirectoryCoreAsync(
            CurrentPath,
            pushToHistory: false,
            initiator: SftpSudoInitiator.Background).ConfigureAwait(false);
        return outcome != LoadDirectoryOutcome.Failed;
    }

    // Listing first: the refresh writes its own status over whatever came before it. No success
    // message over a listing that failed, though: its error is what says the list is out of date.
    private async Task ReportSuccessAfterRefreshAsync(string statusKey)
    {
        if (await RefreshAfterOperationAsync().ConfigureAwait(false))
        {
            await RunOnUiAsync(() => UpdateStatus(L10n(statusKey))).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Navigates to the path entered in the path bar.
    /// </summary>
    public Task NavigateToPath(string? path)
    {
        return NavigateToPathCore(path, redactPathInLogs: false);
    }

    /// <summary>
    /// Navigates to a remote path that originated from terminal output. The path
    /// is still surfaced through the normal SFTP status path, but logs stay
    /// redacted because terminal cwd values are untrusted remote input.
    /// </summary>
    /// <returns><see langword="false"/> when another load held the pane, so this one never ran.</returns>
    internal Task<bool> NavigateToUntrustedPath(string? path)
    {
        return NavigateToPathCore(path, redactPathInLogs: true);
    }

    private async Task<bool> NavigateToPathCore(string? path, bool redactPathInLogs)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        // A path read from the terminal output is not something the user typed: it never asks for root.
        LoadDirectoryOutcome outcome = await LoadDirectoryCoreAsync(
                path.Trim(),
                pushToHistory: true,
                redactPathInLogs: redactPathInLogs,
                initiator: redactPathInLogs ? SftpSudoInitiator.Background : SftpSudoInitiator.User)
            .ConfigureAwait(false);
        return outcome != LoadDirectoryOutcome.Busy;
    }

    /// <summary>
    /// Loads the first directory for a newly mounted SFTP view.
    /// </summary>
    public async Task NavigateInitialAsync(string? preferredPath)
    {
        string homePath = HomeDirectory;
        string? targetPath = string.IsNullOrWhiteSpace(preferredPath)
            ? null
            : preferredPath.Trim();

        if (!string.IsNullOrWhiteSpace(targetPath)
            && !string.Equals(targetPath, homePath, StringComparison.Ordinal))
        {
            await LoadDirectoryCoreAsync(
                targetPath,
                pushToHistory: false,
                suppressErrorStatus: true,
                initiator: SftpSudoInitiator.Background).ConfigureAwait(false);
            if (string.Equals(CurrentPath, targetPath, StringComparison.Ordinal))
            {
                return;
            }

            Core.Logging.FileLogger.Info(
                $"EmbeddedSFTP initial path restore failed for '{targetPath}', falling back to '{homePath}'.");
        }

        await LoadDirectoryCoreAsync(homePath, pushToHistory: false, initiator: SftpSudoInitiator.Background)
            .ConfigureAwait(false);
    }

    [RelayCommand]
    private Task GoToPath() => NavigateToPath(PathBarText);

    /// <summary>Gives the path bar back the folder actually shown, discarding what was typed.</summary>
    public void RevertPathBar() => PathBarText = CurrentPath;

    /// <summary>
    /// Handles double-click behavior for a listed remote entry.
    /// </summary>
    public bool HandleFileDoubleClick(SftpFileInfo file)
    {
        if (file.Kind == RemoteEntryKind.SymbolicLink)
        {
            // The listing does not say what a link points at. Listing it tells: a link to a
            // directory navigates, a link to anything else says so. It used to do nothing at all.
            PendingNavigation = NavigateIntoLinkAsync(file);
            return true;
        }

        if (!file.IsDirectory)
        {
            return false;
        }

        PendingNavigation = LoadDirectoryAsync(file.FullPath);
        return true;
    }

    private async Task NavigateIntoLinkAsync(SftpFileInfo link)
    {
        LoadDirectoryOutcome outcome = await LoadDirectoryCoreAsync(
                link.FullPath,
                pushToHistory: true,
                suppressErrorStatus: true)
            .ConfigureAwait(false);

        // Only a listing the server refused says anything about the link. A load that never ran,
        // because another one held the gate, used to be reported as "not a directory" too.
        string? statusKey = outcome switch
        {
            LoadDirectoryOutcome.Failed => "SftpStatusLinkNotADirectory",
            LoadDirectoryOutcome.Busy => "SftpStatusLinkNavigationBusy",
            _ => null,
        };
        if (statusKey is not null && _localizer is { } localizer)
        {
            await RunOnUiAsync(() => UpdateStatus(localizer.Format(statusKey, link.Name))).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Updates the selection summary text for the current selection.
    /// </summary>
    public void UpdateSelectionInfo(IReadOnlyList<SftpFileInfo> selectedFiles)
    {
        if (selectedFiles.Count <= 1)
        {
            SelectionInfoText = string.Empty;
            return;
        }

        long totalSize = selectedFiles
            .Where(f => !f.IsDirectory)
            .Sum(f => f.Size);

        SelectionInfoText = LFC(
            selectedFiles.Count,
            "SftpSelectedCountOne",
            "SftpSelectedCount",
            selectedFiles.Count.ToString());

        if (totalSize > 0)
        {
            SelectionInfoText += $" ({FormatSize(totalSize)})";
        }
    }

    /// <summary>
    /// Stores the current file-list selection and updates its summary text.
    /// </summary>
    public void SetSelection(IReadOnlyList<SftpFileInfo> selected, SftpFileInfo? primary)
    {
        SelectedFiles = selected;
        SelectedFile = primary;
        UpdateSelectionInfo(selected);
        OnPropertyChanged(nameof(CanDownloadSelected));
    }

    /// <summary>Whether a download can start now: connected, with something downloadable selected.</summary>
    public bool CanDownloadSelected => IsConnected && CanDownloadSelection(SelectedFiles);

    [RelayCommand]
    private Task RenameSelected()
    {
        return SelectedFile is { } file ? RenameEntryAsync(file) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task DeleteSelected()
    {
        return DeleteEntriesAsync(SelectedFiles);
    }

    [RelayCommand]
    private Task ChmodSelected()
    {
        return ChmodEntriesAsync(SelectedFiles);
    }

    [RelayCommand]
    private void ShowSelectedProperties()
    {
        if (SelectedFile is { } file)
        {
            ShowProperties(file);
        }
    }

    [RelayCommand]
    private void OpenSelectedInTerminal()
    {
        string targetDir = CurrentPath;
        if (SelectedFile is { IsDirectory: true } directory)
        {
            targetDir = directory.FullPath;
        }

        RequestOpenInTerminal(targetDir);
    }

    /// <summary>
    /// Updates the active sort column and applies the new sort order.
    /// </summary>
    public void ToggleSortColumn(string columnName)
    {
        if (string.Equals(SortColumn, columnName, StringComparison.Ordinal))
        {
            SortDirection = SortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
        }
        else
        {
            SortColumn = columnName;
            SortDirection = ListSortDirection.Ascending;
        }

        ApplyFilterAndSort();
    }

    /// <summary>
    /// Toggles sudo listing mode and refreshes the current directory.
    /// </summary>
    [RelayCommand]
    public async Task ToggleSudoMode()
    {
        // The button can be switched off while the setting is Never, never on.
        if (!SudoMode && !IsSudoModeAvailable)
        {
            await RunOnUiAsync(() => UpdateStatus(L10n(SftpSudoConsentLocaleKeys.ModeNeverTooltip)));
            return;
        }

        bool turnedOff = false;
        await RunOnUiAsync(() =>
        {
            SudoMode = !SudoMode;
            turnedOff = !SudoMode;
            UpdateStatus(L10n(SudoMode ? "SftpSudoModeEnabled" : "SftpSudoModeDisabled"));
        });

        // Turning the button off never asks: the listing that follows is not a request for root.
        if (turnedOff)
        {
            await RefreshAfterOperationAsync().ConfigureAwait(false);
            return;
        }

        await Refresh().ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the shared status text and session connection state.
    /// </summary>
    public void UpdateStatus(string text)
    {
        StatusText = text;
        IsErrorStatus = false;
        IsWarningStatus = false;
        IsConnected = _browser?.IsConnected == true;

        PublishConnectionStatus();
    }

    /// <summary>
    /// Updates the status from a refresh, a listing load or another background event. A pending
    /// operation warning stays on screen until the next user operation replaces it: such an update
    /// only refreshes the connection state, so a warning is never wiped by a reload the user did not
    /// ask for. Without a pending warning it behaves exactly like <see cref="UpdateStatus"/>.
    /// </summary>
    public void UpdateBackgroundStatus(string text)
    {
        if (!IsWarningStatus)
        {
            UpdateStatus(text);
            return;
        }

        IsConnected = _browser?.IsConnected == true;
        PublishConnectionStatus();
    }

    /// <summary>
    /// Shows an already-localized non-blocking operation warning without marking the operation as failed.
    /// The warning is shown as a warning, not as a plain status.
    /// </summary>
    public void ShowOperationWarning(string message)
    {
        UpdateStatus(message);
        IsWarningStatus = true;
    }

    /// <summary>
    /// Shows a persistent security notice for the active browser session.
    /// </summary>
    /// <summary>
    /// Shows a security notice by its locale key and keeps it in the current language: shown by
    /// value, the notice stayed in the language of the connect for the whole session.
    /// </summary>
    public void ShowSecurityNoticeKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        _securityNoticeKey = key;
        ObserveLocaleChanges();

        ShowSecurityNotice(_localizer?[key] ?? key);
    }

    private void ObserveLocaleChanges()
    {
        if (_localizer is not null && !_localeChangeObserved)
        {
            _localizer.LocaleChanged += OnLocaleChanged;
            _localeChangeObserved = true;
        }
    }

    private void OnLocaleChanged(string locale)
    {
        _ = locale;
        if (_securityNoticeKey is { } key && _localizer is not null)
        {
            _ = RunOnUiAsync(() => ShowSecurityNotice(_localizer[key]));
        }

        RefreshSudoModeAvailability();
    }

    public void ShowSecurityNotice(string message)
    {
        SecurityNoticeText = message;
        IsSecurityNoticeVisible = true;
    }

    /// <summary>
    /// Sets an error status message and returns it for caller-side styling.
    /// </summary>
    public string SetErrorStatus(string message)
    {
        StatusText = message;
        IsErrorStatus = true;
        IsWarningStatus = false;
        IsConnected = _browser?.IsConnected == true;

        PublishConnectionStatus();

        return message;
    }

    /// <summary>
    /// Returns a localized transfer error message while keeping raw exception details in logs.
    /// </summary>
    /// <param name="ex">The failure to describe.</param>
    /// <param name="logUnrecognised">
    /// Whether an exception with no message of its own is logged here, with its raw text. A caller
    /// that logs the failure itself, and must not write a remote message that can name an account,
    /// passes <see langword="false"/>.
    /// </param>
    public string DescribeTransferError(Exception ex, bool logUnrecognised = true)
    {
        ArgumentNullException.ThrowIfNull(ex);

        if (ex is SftpSudoNotRunException notRun)
        {
            return DescribeSudoNotRun(notRun, DescribeTransferError(notRun.Refusal, logUnrecognised));
        }

        if (ex is SudoBatchStoppedException stopped)
        {
            return DescribeTransferError(stopped.StoppingFailure, logUnrecognised);
        }

        if (ex is SudoDestinationExistsException { RemotePath: { } takenPath })
        {
            return LF("SftpErrorMkdirExists", ExecutionTrustDescriber.Visible(takenPath));
        }

        if (ex is LocalDestinationExistsException or RemoteDestinationExistsException)
        {
            return L10n("SftpErrorDestinationChanged");
        }

        if (ex is RemoteNameRefusedException nameRefusal)
        {
            return DescribeNameRefusal(nameRefusal.Reason, nameRefusal.EntryName);
        }

        if (ex is RemoteNoClobberPublishUnavailableException)
        {
            return L10n("SftpErrorExclusiveUploadUnconfirmed");
        }

        if (ex is SudoAuthenticationException sudoException)
        {
            return GetSudoAuthenticationErrorMessage(sudoException.Kind);
        }

        if (ex is PrivilegedWriteFailedException writeFailure)
        {
            return writeFailure.Kind switch
            {
                PrivilegedWriteFailureKind.PasswordRejected => GetSudoAuthenticationErrorMessage(SudoFailureKind.PasswordRejected),
                PrivilegedWriteFailureKind.PasswordUnavailable => GetSudoAuthenticationErrorMessage(SudoFailureKind.PasswordUnavailable),
                PrivilegedWriteFailureKind.NotPermitted => L10n("ErrorSudoNotPermitted"),
                PrivilegedWriteFailureKind.SudoMissing => L10n("ErrorSudoMissing"),
                PrivilegedWriteFailureKind.StagingFailed => L10n("SftpErrorSudoStagingFailed"),
                _ => L10n("ErrorSudoAuthenticationFailed"),
            };
        }

        if (ex is SudoToolingUnavailableException)
        {
            return L10n("SftpErrorSudoToolingUnavailable");
        }

        if (ex is SudoMetadataNotPreservedException)
        {
            return L10n("SftpErrorSudoMetadataNotPreserved");
        }

        if (ex is RemoteLoginShellUnsupportedException)
        {
            return L10n("SftpErrorLoginShellUnsupported");
        }

        if (ex is PrivilegedTransferRefusedException transferRefusal)
        {
            return DescribeTransferRefusal(transferRefusal.Reason, transferRefusal.RemotePath);
        }

        if (ex is SudoEntryRefusedException entryRefusal)
        {
            string shownPath = entryRefusal.RemotePath;
            return entryRefusal.Reason switch
            {
                EntryRefusalReason.PathLink or EntryRefusalReason.HardLink =>
                    DescribeTransferRefusal(entryRefusal.Reason, shownPath),
                EntryRefusalReason.Changed =>
                    LF("SftpRootRefusedChanged", ExecutionTrustDescriber.Visible(shownPath)),
                _ => LF("SftpRootRefusedEntry", ExecutionTrustDescriber.Visible(shownPath)),
            };
        }

        if (ex is SudoEditFileTooLargeException tooLargeException)
        {
            string fileSize = FormatSize(tooLargeException.FileSizeBytes);
            string maxSize = FormatSize(tooLargeException.MaxSizeBytes);
            return LF("SftpErrorSudoEditFileTooLarge", fileSize, maxSize);
        }

        if (ex is LocalUploadFileValidationException localUploadException)
        {
            return localUploadException.Failure switch
            {
                LocalUploadFileValidationFailure.Missing =>
                    L10n("SftpErrorLocalUploadFileMissing"),
                LocalUploadFileValidationFailure.NotRegularFile =>
                    L10n("SftpErrorLocalUploadNotRegularFile"),
                _ => L10n("SftpErrorUnknown"),
            };
        }

        if (ex is RemoteUploadTargetUnsupportedException)
        {
            return L10n("SftpErrorRemoteUploadTargetNotRegularFile");
        }

        if (ex is EditorWorkingDirectoryUnprotectedException unprotected)
        {
            return L10n(unprotected.MessageKey);
        }

        // The local disk, not the server: "Transfer failed" gave no hint that the folder or the
        // drive was the problem.
        if (ex is UnauthorizedAccessException)
        {
            return L10n("SftpErrorLocalAccessDenied");
        }

        if (IsLocalDiskFull(ex))
        {
            return L10n("SftpErrorLocalDiskFull");
        }

        // Reached only where no privileged fallback took the refusal over, such as the external
        // editor's auto-upload. "Transfer failed" gave no hint that nothing would change on retry.
        if (ex is SftpPermissionDeniedException)
        {
            return L10n("SftpErrorRemotePermissionDenied");
        }

        // Eight localized refusals, each naming the metadata at stake and a remedy, were
        // carried by this exception and read by nothing: every one showed "Transfer failed".
        if (ex is SftpMetadataPreservationException preservationRefusal)
        {
            return LF(preservationRefusal.MessageKey, preservationRefusal.RemotePath);
        }

        if (ex is RemoteUploadInventoryException inventoryFailure)
        {
            return LF("SftpErrorUploadInventoryFailed", inventoryFailure.RemoteDirectory);
        }

        // Two different refusals, two different reasons. FTP has no safe publish at all; SFTP has one
        // but could not reach it. Collapsing them would tell an SFTP user to switch to SFTP.
        if (ex is RemoteCopyUnsupportedException copyRefusal)
        {
            return copyRefusal.Outcome is null
                ? L10n("SftpErrorFtpCopyRefusedNoNoClobberCommit")
                : L10n("SftpErrorSftpCopyRefusedServerSideUnavailable");
        }

        if (logUnrecognised)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP transfer failed [{ex.GetType().Name}] 0x{ex.HResult:X8}");
        }

        return L10n("SftpStatusTransferFailed");
    }

    private string DescribeNameRefusal(RemoteNameRefusalReason reason, string entryName)
    {
        string key = reason switch
        {
            RemoteNameRefusalReason.RepeatedName => "SftpErrorNameRepeated",
            RemoteNameRefusalReason.DestinationInsideSource => "SftpErrorDestinationInsideSource",
            RemoteNameRefusalReason.EntryChanged => "SftpErrorEntryNoLongerAFile",
            _ => "SftpErrorNameNotSendable",
        };
        return LF(key, ExecutionTrustDescriber.Visible(entryName));
    }

    /// <summary>
    /// Sets a localized transfer error status, including typed sudo authentication failures.
    /// </summary>
    public string SetTransferError(Exception ex)
    {
        return SetErrorStatus(DescribeTransferError(ex));
    }

    /// <summary>
    /// Reports the outcome of an operation that ended in an exception: a cancellation is the user's
    /// own act and is not an error.
    /// </summary>
    private void ReportOperationOutcome(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            UpdateStatus(L10n("SftpStatusTransferCancelled"));
            return;
        }

        SetTransferError(ex);
    }

    /// <summary>
    /// The lifecycle token for a one-shot remote operation, or none once the view model is disposed:
    /// a batch delete used to keep issuing commands after the pane had been torn down.
    /// </summary>
    private CancellationToken LifecycleTokenOrNone()
        => TryCaptureLifecycleToken(out CancellationToken token) ? token : CancellationToken.None;

    /// <summary>
    /// Raises the split request event.
    /// </summary>
    [RelayCommand]
    public void RequestSplit()
    {
        SplitRequested?.Invoke();
    }

    /// <summary>
    /// Raises the open-in-terminal request event.
    /// </summary>
    public void RequestOpenInTerminal(string path)
    {
        OpenInTerminalRequested?.Invoke(path);
    }

    /// <summary>
    /// Adds the current path to bookmarks if not already present.
    /// </summary>
    [RelayCommand]
    public void AddBookmark()
    {
        // The store is asked first: the pane's own list may be behind what another pane stored.
        if (HasBookmarkStore)
        {
            bool alreadyStored = _stateStore!.TryLoadBookmarks(_endpointKey)?.Contains(CurrentPath) == true;
            if (_stateStore.AddBookmark(_endpointKey, CurrentPath) is not { } stored)
            {
                ReportBookmarkNotSaved();
                return;
            }

            ReplaceBookmarks(stored);
            if (alreadyStored)
            {
                return;
            }
        }
        else if (Bookmarks.Contains(CurrentPath))
        {
            return;
        }
        else
        {
            Bookmarks.Add(CurrentPath);
        }

        UpdateStatus(LF("SftpBookmarkAdded", CurrentPath));
    }

    /// <summary>Removes a bookmark. The menu used to promise a management it did not offer.</summary>
    public void RemoveBookmark(string path)
    {
        if (HasBookmarkStore)
        {
            if (_stateStore!.RemoveBookmark(_endpointKey, path) is not { } stored)
            {
                ReportBookmarkNotSaved();
                return;
            }

            ReplaceBookmarks(stored);
        }
        else if (!Bookmarks.Remove(path))
        {
            return;
        }

        UpdateStatus(LF("SftpBookmarkRemoved", path));
    }

    /// <summary>
    /// Hands the pane the store its bookmarks and last download folder live in. Without one they
    /// last as long as the pane.
    /// </summary>
    internal void AttachStateStore(ISftpBrowserStateStore? store) => _stateStore = store;

    /// <summary>The folder the last download went to, when the store knows one that still exists.</summary>
    internal string? RememberedDownloadFolder
    {
        get
        {
            string? folder = _stateStore?.LoadLastDownloadFolder();
            return !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) ? folder : null;
        }
    }

    /// <summary>Remembers where a download went, so the next folder picker opens there.</summary>
    internal void RememberDownloadFolder(string folder) => _stateStore?.SaveLastDownloadFolder(folder);

    private bool HasBookmarkStore => _stateStore is not null && !string.IsNullOrWhiteSpace(_endpointKey);

    /// <summary>
    /// Takes the stored bookmarks, which another pane on the same server may have changed. A store
    /// that cannot be read leaves the list of the pane as it is.
    /// </summary>
    internal void LoadBookmarksFromStore()
    {
        if (HasBookmarkStore && _stateStore!.TryLoadBookmarks(_endpointKey) is { } stored)
        {
            ReplaceBookmarks(stored);
        }
    }

    // The list goes back to what is stored, so nothing shows that a later load would take away.
    private void ReportBookmarkNotSaved()
    {
        LoadBookmarksFromStore();
        SetErrorStatus(L10n("SftpBookmarkNotSaved"));
    }

    private void ReplaceBookmarks(IReadOnlyList<string> stored)
    {
        Bookmarks.Clear();
        Bookmarks.AddRange(stored);
    }

    /// <summary>
    /// Uploads local files to the current remote directory. Thin wrapper over
    /// <see cref="UploadEntriesAsync"/> that targets <see cref="CurrentPath"/>, so the toolbar Upload
    /// button and the "upload here" command share the single recursive upload path.
    /// </summary>
    /// <remarks>Must be invoked on the UI thread.</remarks>
    public Task UploadFilesAsync(IReadOnlyList<string> localPaths)
        => UploadEntriesAsync(localPaths, CurrentPath);

    /// <summary>
    /// Plans the dropped tree with <see cref="RemoteUploadTreePlanner"/> and executes the resulting
    /// ordered operations against the (decorated, journaling) browser: <c>CreateDirectoryAsync</c> for
    /// each directory and <c>UploadFileAsync</c> for each file, keeping the sudo permission fallback.
    /// </summary>
    /// <summary>
    /// Enumerates the children of a local directory for the upload planner. The default is the
    /// real filesystem walk, which is synchronous: the decision to leave the calling thread
    /// belongs to the call site, not here, so that the offload stays in production code no
    /// matter which enumerator is in use. Settable so a test can inject a gated or counting one.
    /// </summary>
    internal Func<string, ICollection<string>, CancellationToken, Task<IReadOnlyList<LocalUploadEntry>>>
        LocalChildEnumerator
    { get; set; } = static (localDirectory, skippedLocalReparsePoints, _) => Task.FromResult(
        EnumerateLocalChildren(localDirectory, skippedLocalReparsePoints));

    /// <summary>
    /// Runs the upload planning and execution path with an explicit token, bypassing the
    /// transfer coordinator. Exists so the cancellation and non-blocking contracts are
    /// reachable from a test without driving the whole upload command.
    /// </summary>
    internal Task<UploadPlanOutcome> PlanAndUploadEntriesAsync(
        IReadOnlyList<string> localPaths,
        string targetRemoteDir,
        CancellationToken ct)
        => UploadPlannedEntriesAsync(localPaths, targetRemoteDir, ct);

    private async Task<UploadPlanOutcome> UploadPlannedEntriesAsync(
        IReadOnlyList<string> localPaths,
        string targetRemoteDir,
        CancellationToken ct,
        SftpSudoConsentScope? consentScope = null)
    {
        // One scope for the whole job: it asks at most once, and a failure that cannot change from
        // one file to the next stops root for the files after it.
        SftpSudoConsentScope sudoScope = consentScope
            ?? new SftpSudoConsentScope(SftpRootActKind.Upload, SftpSudoScopeKind.Job, targetRemoteDir);
        List<string> skippedUnsupportedTargets = [];
        List<string> skippedLocalReparsePoints = [];
        List<string> skippedUnavailableSources = [];

        if (_browser is null)
        {
            return new UploadPlanOutcome(
                false,
                skippedUnsupportedTargets,
                skippedLocalReparsePoints,
                skippedUnavailableSources);
        }

        List<LocalUploadEntry> roots = new(localPaths.Count);
        foreach (string path in localPaths)
        {
            bool isDirectory = Directory.Exists(path);
            bool isFile = !isDirectory && File.Exists(path);
            // Read attributes only for a path a probe reported present. A path both probes call
            // absent is never uploaded, so its type cannot matter, while the probes swallow the
            // access and malformed-path errors that the attribute read raises. Reading it
            // unconditionally would let such a path abort the whole drop instead of being
            // skipped on its own and reported as unavailable.
            FileAttributes? attributes = isDirectory || isFile
                ? ReadLocalRootAttributesOrNullIfMissing(path, File.GetAttributes)
                : null;
            LocalUploadEntry? root = ClassifyLocalUploadRoot(
                path,
                isDirectory,
                isFile,
                attributes,
                skippedLocalReparsePoints);
            if (root is null)
            {
                // A drop can race a delete on the source side, and the probes also report a path
                // they could not access as absent. Such a root is skipped but reported, so the
                // job does not end as a plain success. A refused reparse root also lands here,
                // already counted and logged, and an undetermined type is logged by the classifier.
                if (IsUnavailableUploadRoot(isDirectory, isFile, attributes))
                {
                    skippedUnavailableSources.Add(path);
                    if (!isDirectory && !isFile)
                    {
                        Core.Logging.FileLogger.Warn(
                            $"EmbeddedSFTP did not upload local root '{path}': it no longer exists " +
                            "or could not be accessed.");
                    }
                }

                continue;
            }

            roots.Add(root);
        }

        if (roots.Count == 0)
        {
            return new UploadPlanOutcome(
                true,
                skippedUnsupportedTargets,
                skippedLocalReparsePoints,
                skippedUnavailableSources);
        }

        // The tree walk is synchronous filesystem work and can be arbitrarily slow on a network
        // share or a spun-down drive. Run it off the calling thread so it cannot hold the UI for
        // its whole duration; the planner itself stays pure and offloads nothing.
        IReadOnlyList<RemoteUploadOp> ops = await Task.Run(
            () => RemoteUploadTreePlanner.PlanAsync(
                roots,
                targetRemoteDir,
                (localDirectory, token) => LocalChildEnumerator(
                    localDirectory,
                    skippedLocalReparsePoints,
                    token),
                ct),
            ct);
        // A folder only root can list is listed as root, on the job's own question and answer.
        IRemoteBrowser inventoryBrowser = _browser;
        Dictionary<string, IReadOnlyList<SftpFileInfo>> listedParents = new(StringComparer.Ordinal);
        RemoteUploadConflictInventory inventory = await BuildRemoteUploadConflictInventoryAsync(
            (path, listCt) => ListUploadParentAsync(inventoryBrowser, path, listedParents, sudoScope, listCt),
            ops,
            ct);
        List<RemoteUploadOp> plannedOps = new(ops.Count);
        foreach (RemoteUploadOp op in ops)
        {
            if (inventory.IsUnsupportedTarget(op.RemotePath))
            {
                skippedUnsupportedTargets.Add(op.RemotePath);
                continue;
            }

            plannedOps.Add(op);
        }

        if (plannedOps.Count == 0)
        {
            return new UploadPlanOutcome(
                true,
                skippedUnsupportedTargets,
                skippedLocalReparsePoints,
                skippedUnavailableSources);
        }

        IReadOnlyList<FileConflictAnalysisItem> conflictAnalysis = FileConflictPlanner.Analyze(
            plannedOps.Select(op => new FileConflictPlanItem(
                op.LocalPath,
                op.RemotePath,
                op.Kind == RemoteUploadOpKind.MakeDirectory
                    ? FileConflictItemKind.Directory
                    : FileConflictItemKind.File))
                .ToList(),
            inventory.GetTargetKind,
            inventory.PathComparer);
        IReadOnlyList<FileConflictAnalysisItem> conflicts = conflictAnalysis
            .Where(item => item.HasConflict)
            .ToList();

        IReadOnlyList<FileConflictDecision> decisions = [];
        if (conflicts.Count > 0)
        {
            FileConflictDialogViewModel dialogViewModel = new(
                conflicts,
                _localizer,
                item => DescribeUploadCollision(item, inventory));
            FileConflictDialogResult? dialogResult = await _fileConflictDialogPresenter
                .ShowAsync(dialogViewModel, ct);
            if (dialogResult is null)
            {
                return new UploadPlanOutcome(
                    false,
                    skippedUnsupportedTargets,
                    skippedLocalReparsePoints,
                    skippedUnavailableSources);
            }

            decisions = dialogResult.Decisions;
        }

        IReadOnlyList<FileConflictResolvedItem> resolvedOps = FileConflictPlanner.Resolve(
            conflictAnalysis,
            decisions,
            inventory.TargetExists,
            inventory.PathComparer);

        List<FileConflictResolvedItem> uploadSteps = resolvedOps
            .Where(item => item.Action != FileConflictEffectiveAction.Skip
                && plannedOps[item.Index].Kind == RemoteUploadOpKind.UploadFile)
            .ToList();
        int totalFiles = uploadSteps.Count;
        int uploadedFiles = 0;
        _uploadBatchProgress = (0, totalFiles);
        TransferProgressTracker tracker = BeginBatchProgress(
            isUpload: true,
            uploadSteps.Sum(step => LocalFileLengthOrZero(plannedOps[step.Index].LocalPath)),
            totalFiles);

        // Replacing many files of one folder reads it once for the early checks of the batch.
        IRemoteUploadScope? uploadScope = (_browser as IRemoteUploadScopeCapability)?.OpenUploadScope();
        foreach (FileConflictResolvedItem resolved in resolvedOps)
        {
            ct.ThrowIfCancellationRequested();
            if (resolved.Action == FileConflictEffectiveAction.Skip)
            {
                continue;
            }

            RemoteUploadOp op = plannedOps[resolved.Index];

            if (op.Kind == RemoteUploadOpKind.MakeDirectory)
            {
                try
                {
                    // A folder the listing already shows is a merge: it never asks for root.
                    await CreateDirectoryWithSudoFallbackAsync(
                        _browser,
                        resolved.EffectiveTargetPath,
                        sudoScope,
                        inventory.DirectoryExists(resolved.EffectiveTargetPath),
                        ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // mkdir fails either because the directory already exists (re-dropping into an
                    // existing tree, which must MERGE) or for a real reason (permission, quota). The
                    // transports expose no typed already-exists error - SSH.NET raises SftpException
                    // with the generic message "Failure" - so consult the pre-transfer inventory:
                    // tolerate only a directory that was already known to exist.
                    if (!inventory.DirectoryExists(resolved.EffectiveTargetPath))
                    {
                        throw;
                    }

                    Core.Logging.FileLogger.Info(
                        $"EmbeddedSFTP upload merge: remote directory already exists, continuing: {resolved.EffectiveTargetPath}");
                }

                continue;
            }

            uploadedFiles++;
            string fileName = Path.GetFileName(op.LocalPath);
            tracker.BeginFile(fileName, LocalFileLengthOrZero(op.LocalPath));
            RenderBatchProgress(fileName);

            try
            {
                await (uploadScope?.UploadFileAsync(op.LocalPath, resolved.EffectiveTargetPath, resolved.Overwrite, ct)
                    ?? _browser.UploadFileAsync(op.LocalPath, resolved.EffectiveTargetPath, resolved.Overwrite, ct));
            }
            catch (Exception ex) when (_sshParams is not null
                && (IsPermissionDenied(ex) || IsReplacementOnlyRootCanMake(ex)))
            {
                await RequireSudoAsync(
                    resolved.Overwrite ? SftpRootActKind.Overwrite : SftpRootActKind.Upload,
                    resolved.EffectiveTargetPath,
                    sudoScope,
                    ex,
                    ct);
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSFTP upload refused, falling back to sudo ({InlineSaveFailureReporter.Tag(ex)}) for {fileName}");
                try
                {
                    await UploadViaSudoAsync(
                        op.LocalPath,
                        resolved.EffectiveTargetPath,
                        ct,
                        resolved.Overwrite,
                        resolved.Overwrite ? SftpRootActKind.Overwrite : SftpRootActKind.Upload);
                }
                catch (Exception sudoException) when (sudoException is not OperationCanceledException)
                {
                    sudoScope.Guard.Record(sudoException);
                    throw;
                }
            }

            tracker.CompleteFile();
            _uploadBatchProgress = (uploadedFiles, totalFiles);
            RenderBatchProgress(fileName);
        }

        return new UploadPlanOutcome(
            true,
            skippedUnsupportedTargets,
            skippedLocalReparsePoints,
            skippedUnavailableSources);
    }

    /// <summary>The size of a local file, or zero when it cannot be read (it is then sent unmeasured).</summary>
    private static long LocalFileLengthOrZero(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>The size and date of a local file against the remote file it would replace.</summary>
    private static FileConflictComparison? DescribeUploadCollision(
        FileConflictAnalysisItem item,
        RemoteUploadConflictInventory inventory)
    {
        if (item.PlannedKind != FileConflictItemKind.File
            || inventory.GetExistingFile(item.TargetPath) is not { } existing)
        {
            return null;
        }

        try
        {
            FileInfo incoming = new(item.SourceIdentity);
            return incoming.Exists
                ? new FileConflictComparison(
                    new FileConflictSideInfo(incoming.Length, incoming.LastWriteTimeUtc),
                    new FileConflictSideInfo(existing.Size, ToUtc(existing.LastModified)))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Lists one planned parent for the upload inventory, with the root fallback of the download walk.
    /// </summary>
    /// <remarks>
    /// Every parent is listed plainly first: a server may find a folder under a name its parent's
    /// listing spells differently (Unicode form). Only the root fallback is skipped, over SFTP,
    /// for a folder the listed parent does not hold, ignoring case: under a private folder the
    /// server answers "permission denied" for a path that does not exist, and the root listing of
    /// it fails.
    /// </remarks>
    private async Task<IReadOnlyList<SftpFileInfo>> ListUploadParentAsync(
        IRemoteBrowser browser,
        string path,
        Dictionary<string, IReadOnlyList<SftpFileInfo>> listedParents,
        SftpSudoConsentScope scope,
        CancellationToken ct)
    {
        string parent = GetParentPath(path);
        string name = path[(path.LastIndexOf('/') + 1)..];
        bool absent = _sshParams is not null
            && !string.Equals(parent, path, StringComparison.Ordinal)
            && listedParents.TryGetValue(parent, out IReadOnlyList<SftpFileInfo>? siblings)
            && !siblings.Any(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));

        IReadOnlyList<SftpFileInfo> entries =
            (await ListDirectoryUnlessAbsentAsync(browser, path, ct, scope, absent).ConfigureAwait(false)).Entries;
        listedParents[path] = entries;
        return entries;
    }

    /// <summary>
    /// Lists each distinct planned parent once and materializes all remote conflict probes in memory.
    /// </summary>
    internal static Task<RemoteUploadConflictInventory> BuildRemoteUploadConflictInventoryAsync(
        IRemoteBrowser browser,
        IReadOnlyList<RemoteUploadOp> ops,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(browser);

        return BuildRemoteUploadConflictInventoryAsync(
            (path, listCt) => browser.ListDirectoryAsync(path, listCt),
            ops,
            ct);
    }

    private static async Task<RemoteUploadConflictInventory> BuildRemoteUploadConflictInventoryAsync(
        Func<string, CancellationToken, Task<IReadOnlyList<SftpFileInfo>>> listDirectory,
        IReadOnlyList<RemoteUploadOp> ops,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ops);

        IEnumerable<string> parentDirectories = ops
            .Select(op => GetParentPath(op.RemotePath))
            .Distinct(StringComparer.Ordinal);
        List<(string Parent, IReadOnlyList<SftpFileInfo> Entries)> listings = [];

        foreach (string parentDirectory in parentDirectories)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                IReadOnlyList<SftpFileInfo> entries = await listDirectory(parentDirectory, ct)
                    .ConfigureAwait(false);
                listings.Add((parentDirectory, entries));
            }
            catch (Exception ex) when (RemotePathAbsence.IsPathNotFound(ex))
            {
                // A missing planned parent has no existing children and therefore no conflicts.
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or RemoteNameRefusedException
                or SftpSudoNotRunException or SudoBatchStoppedException or SudoAuthenticationException
                or RemoteLoginShellUnsupportedException))
            {
                // Anything else says nothing about what the destination holds. It used to be
                // read as "no conflicts", and every file went out as a replacement. A refused name
                // leaves as it is: checking the connection would not help.
                throw new RemoteUploadInventoryException(parentDirectory, ex);
            }
        }

        // Case-insensitive unless a listing proves otherwise: a prompt too many costs a click, a
        // prompt too few costs a file. A server that lists two names differing only by case has
        // shown it tells them apart.
        StringComparer pathComparer = ChooseRemoteNameComparer(listings.Select(listing => listing.Entries));
        Dictionary<string, FileConflictItemKind> targetKinds = new(pathComparer);
        Dictionary<string, SftpFileInfo> existingFiles = new(pathComparer);
        HashSet<string> existingDirectories = new(pathComparer);
        HashSet<string> unsupportedTargets = new(pathComparer);

        foreach ((string parentDirectory, IReadOnlyList<SftpFileInfo> entries) in listings)
        {
            // A listing that returned entries proves the directory; an empty one does not. An
            // FTP LIST on an absent path often answers empty, and a parent "proved" that way let
            // a real mkdir failure pass as "already exists".
            if (entries.Count > 0)
            {
                existingDirectories.Add(parentDirectory);
            }

            foreach (SftpFileInfo entry in entries)
            {
                string targetPath = CombineRemotePath(parentDirectory, entry.Name);
                switch (entry.Kind)
                {
                    case RemoteEntryKind.Directory:
                        targetKinds[targetPath] = FileConflictItemKind.Directory;
                        break;
                    case RemoteEntryKind.File:
                        targetKinds[targetPath] = FileConflictItemKind.File;
                        existingFiles[targetPath] = entry;
                        break;
                    // The default arm is the point: a value this switch does not enumerate used to
                    // land in neither collection, so the destination was neither a known conflict
                    // nor unsupported and the upload went ahead against it.
                    case RemoteEntryKind.Unknown:
                    case RemoteEntryKind.SymbolicLink:
                    case RemoteEntryKind.Fifo:
                    case RemoteEntryKind.Socket:
                    case RemoteEntryKind.Device:
                    default:
                        unsupportedTargets.Add(targetPath);
                        break;
                }
            }
        }

        return new RemoteUploadConflictInventory(
            targetKinds,
            existingDirectories,
            unsupportedTargets,
            pathComparer,
            existingFiles);
    }

    /// <summary>
    /// Ordinal when any single listing holds two names that differ only by case, which proves
    /// the server distinguishes them; case-insensitive otherwise.
    /// </summary>
    internal static StringComparer ChooseRemoteNameComparer(IEnumerable<IReadOnlyList<SftpFileInfo>> listings)
    {
        ArgumentNullException.ThrowIfNull(listings);

        foreach (IReadOnlyList<SftpFileInfo> listing in listings)
        {
            HashSet<string> folded = new(StringComparer.OrdinalIgnoreCase);
            foreach (SftpFileInfo entry in listing)
            {
                if (!folded.Add(entry.Name))
                {
                    return StringComparer.Ordinal;
                }
            }
        }

        return StringComparer.OrdinalIgnoreCase;
    }

    /// <summary>In-memory remote inventory used by upload analysis and execution.</summary>
    internal sealed class RemoteUploadConflictInventory
    {
        private readonly IReadOnlyDictionary<string, FileConflictItemKind> _targetKinds;
        private readonly IReadOnlyDictionary<string, SftpFileInfo> _existingFiles;
        private readonly IReadOnlySet<string> _existingDirectories;
        private readonly IReadOnlySet<string> _unsupportedTargets;
        private readonly StringComparison _pathComparison;

        internal RemoteUploadConflictInventory(
            IReadOnlyDictionary<string, FileConflictItemKind> targetKinds,
            IReadOnlySet<string> existingDirectories,
            IReadOnlySet<string> unsupportedTargets,
            StringComparer pathComparer,
            IReadOnlyDictionary<string, SftpFileInfo>? existingFiles = null)
        {
            _existingFiles = existingFiles ?? new Dictionary<string, SftpFileInfo>();
            _targetKinds = targetKinds;
            _existingDirectories = existingDirectories;
            _unsupportedTargets = unsupportedTargets;
            PathComparer = pathComparer;
            _pathComparison = ReferenceEquals(pathComparer, StringComparer.Ordinal)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
        }

        /// <summary>The comparer the destination server was shown to use for names.</summary>
        internal StringComparer PathComparer { get; }

        /// <summary>
        /// Gets whether the target path is, or lives under, a remote entry that is neither a
        /// regular file nor a directory. Heimdall cannot write such a destination, and it will
        /// not traverse it either.
        /// </summary>
        internal bool IsUnsupportedTarget(string targetPath)
        {
            if (_unsupportedTargets.Contains(targetPath))
            {
                return true;
            }

            foreach (string unsupported in _unsupportedTargets)
            {
                if (targetPath.StartsWith(unsupported + "/", _pathComparison))
                {
                    return true;
                }
            }

            return false;
        }

        internal FileConflictItemKind? GetTargetKind(string targetPath)
        {
            if (_targetKinds.TryGetValue(targetPath, out FileConflictItemKind targetKind))
            {
                return targetKind;
            }

            return _existingDirectories.Contains(targetPath)
                ? FileConflictItemKind.Directory
                : null;
        }

        /// <summary>The listing entry of an existing remote file, for its size and date, or null when unknown.</summary>
        internal SftpFileInfo? GetExistingFile(string targetPath)
            => _existingFiles.TryGetValue(targetPath, out SftpFileInfo? file) ? file : null;

        internal bool TargetExists(string targetPath) => GetTargetKind(targetPath) is not null;

        internal bool DirectoryExists(string targetPath)
            => GetTargetKind(targetPath) == FileConflictItemKind.Directory;
    }

    // Reads a local directory's immediate children into planner entries. The impure walk lives here;
    // the planner stays pure and is driven through this delegate.
    private static IReadOnlyList<LocalUploadEntry> EnumerateLocalChildren(
        string localDirectory,
        ICollection<string> skippedLocalReparsePoints)
    {
        List<LocalUploadEntry> children = [];
        foreach (string entry in Directory.EnumerateFileSystemEntries(localDirectory))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            LocalUploadEntry? child = ClassifyLocalUploadChild(
                entry,
                attributes,
                skippedLocalReparsePoints);
            if (child is not null)
            {
                children.Add(child);
            }
        }

        return children;
    }

    /// <summary>
    /// Rejects an explicitly selected upload root that is a reparse point, applying the same
    /// fail-closed rule as <see cref="ClassifyLocalUploadChild"/>. The existence probes follow
    /// links, so a junction or symbolic link selected as a root would otherwise be walked and
    /// its target's content uploaded from outside the selection.
    /// </summary>
    /// <remarks>
    /// The existence check runs first on purpose. A source that disappeared between the probe
    /// and this call is still not counted as a refused link, so it never surfaces as a spurious
    /// link warning; the caller reports it as an unavailable source instead.
    /// <para>
    /// Absent attributes mean the type could not be determined, which is not the same as
    /// "not a link". An existence probe that succeeded and an attribute read that did not can
    /// disagree, because the two observations happen at different instants. Producing an entry
    /// on an undetermined type would let a link be walked whenever the read lost that race, so
    /// uncertainty refuses the root instead. The path is not reported among the refused links:
    /// nothing established that it was one.
    /// </para>
    /// </remarks>
    internal static LocalUploadEntry? ClassifyLocalUploadRoot(
        string localPath,
        bool directoryExists,
        bool fileExists,
        FileAttributes? attributes,
        ICollection<string> skippedLocalReparsePoints)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(skippedLocalReparsePoints);

        if (!directoryExists && !fileExists)
        {
            return null;
        }

        if (attributes is null)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP did not upload local root '{localPath}': its type was not " +
                "established, most often because the source was removed after the existence " +
                "probe. Containment cannot be guaranteed on an undetermined type.");
            return null;
        }

        if ((attributes.Value & FileAttributes.ReparsePoint) != 0)
        {
            skippedLocalReparsePoints.Add(localPath);
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP refused local reparse point root '{localPath}' during upload planning.");
            return null;
        }

        return ToLocalUploadEntry(localPath, directoryExists);
    }

    /// <summary>
    /// Tells whether <see cref="ClassifyLocalUploadRoot"/> returned no entry because the selected
    /// root could not be used, as opposed to being refused as a reparse point.
    /// </summary>
    /// <remarks>
    /// Two cases qualify: both existence probes reported absent (the source vanished, or the probes
    /// swallowed an access or malformed-path error), and a probe succeeded but the attribute read
    /// then found the source missing. A reparse point has attributes, so it never qualifies and
    /// stays counted among the refused links instead.
    /// </remarks>
    internal static bool IsUnavailableUploadRoot(
        bool directoryExists,
        bool fileExists,
        FileAttributes? attributes)
        => !(directoryExists || fileExists) || attributes is null;

    /// <summary>
    /// Reads the attributes of a selected upload root, reporting a vanished source as no
    /// attributes and letting every other failure reach the existing error path.
    /// </summary>
    /// <remarks>
    /// Only a disappearance is swallowed, and only because a drop can race a delete on the
    /// source side. A denied or failing read is a different thing: it leaves the type unknown
    /// while the path may well still be there, so it must not be quietly downgraded to
    /// "no attributes" and it must not be turned into "not a link" either. Those failures
    /// propagate to the caller's existing error handling instead.
    /// </remarks>
    /// <param name="localPath">Selected upload root.</param>
    /// <param name="readAttributes">
    /// Attribute reader. Required rather than defaulted so a test drives the same code path
    /// production uses, with no bypass around it.
    /// </param>
    internal static FileAttributes? ReadLocalRootAttributesOrNullIfMissing(
        string localPath,
        Func<string, FileAttributes> readAttributes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(readAttributes);

        try
        {
            return readAttributes(localPath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Rejects reparse points discovered below an explicitly selected upload root.
    /// </summary>
    internal static LocalUploadEntry? ClassifyLocalUploadChild(
        string localPath,
        FileAttributes attributes,
        ICollection<string> skippedLocalReparsePoints)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(skippedLocalReparsePoints);

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            skippedLocalReparsePoints.Add(localPath);
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP skipped local reparse point '{localPath}' during upload planning.");
            return null;
        }

        return ToLocalUploadEntry(
            localPath,
            (attributes & FileAttributes.Directory) != 0);
    }

    private static LocalUploadEntry ToLocalUploadEntry(string localPath, bool isDirectory)
    {
        string name = Path.GetFileName(localPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return new LocalUploadEntry(localPath, name, isDirectory);
    }

    // Probes whether a remote directory exists by listing it through the (decorated) browser. Used to
    // tell an already-exists mkdir (merge) apart from a genuine failure without relying on the
    // transport's error text. Cancellation propagates; any other listing failure means "absent".
    private async Task<bool> RemoteDirectoryExistsAsync(string path, CancellationToken ct)
    {
        if (_browser is null)
        {
            return false;
        }

        return await RemoteDirectoryExistsAsync(_browser, path, ct).ConfigureAwait(false);
    }

    private static async Task<bool> RemoteDirectoryExistsAsync(
        IRemoteBrowser browser,
        string path,
        CancellationToken ct)
    {
        try
        {
            await browser.ListDirectoryAsync(path, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates an authenticated SSH client using the session connection settings.
    /// </summary>
    internal async Task<Renci.SshNet.SshClient> CreateSudoSshClientAsync(CancellationToken ct = default)
    {
        if (_sshParams is null)
        {
            throw new InvalidOperationException("SSH params not available for sudo.");
        }

        var pinnedVerifier = await SshConnectionFactory.ResolveHostKeyAsync(
                _sshParams,
                _hostKeyStore,
                _hostKeyVerifier,
                ct)
            .ConfigureAwait(false);

        var ssh = SshConnectionFactory.CreateSshClient(_sshParams);

        SshConnectionFactory.AttachPinnedHostKeyVerification(
            ssh,
            _sshParams,
            pinnedVerifier);

        try
        {
            // Not Task.Run around Connect(): its token is checked once, before the handshake, and
            // never again. This one reaches the handshake.
            await PrivilegedFileTransfer.ConnectAsync(ssh, ct).ConfigureAwait(false);

            // Every sudo operation writes quoted paths for the login shell; a fish one is refused
            // before any of them is sent, and the client is disposed below.
            await _sudoLoginShellCheck.EnsureSupportedAsync(
                    async (probe, token) =>
                    {
                        using Renci.SshNet.SshCommand probeCommand = ssh.CreateCommand(probe);
                        probeCommand.CommandTimeout = SudoCommandTimeout;
                        await probeCommand.ExecuteAsync(token).ConfigureAwait(false);
                        return probeCommand.ExitStatus;
                    },
                    ct)
                .ConfigureAwait(false);
        }
        catch
        {
            ssh.Dispose();
            throw;
        }

        return ssh;
    }

    /// <summary>
    /// Executes a single sudo privileged body over SSH (chmod, mv, rm, mkdir, etc.).
    /// </summary>
    internal async Task RunSudoCommandAsync(string privilegedBody, CancellationToken ct = default)
    {
        using Renci.SshNet.SshClient ssh = await CreateSudoSshClientAsync(ct).ConfigureAwait(false);
        try
        {
            using Renci.SshNet.SshCommand cmd = await ExecuteSudoBodyAsync(
                    ssh,
                    privilegedBody,
                    ct)
                .ConfigureAwait(false);

            EnsureSudoSucceeded(cmd, "command");
        }
        finally
        {
            SafeDisconnect(ssh);
        }
    }

    private async Task<Renci.SshNet.SshCommand> ExecuteSudoBodyAsync(
        Renci.SshNet.SshClient ssh,
        string privilegedBody,
        CancellationToken ct = default)
    {
        string? password = _sshParams?.Password;
        bool authenticateViaStdin = !string.IsNullOrEmpty(password);
        string commandText = BuildSudoInvocation(privilegedBody, authenticateViaStdin);

        if (!authenticateViaStdin)
        {
            // Not RunCommand: it builds the command internally, so there is no object to bound
            // before it blocks, and the token handed to a Task.Run cannot interrupt a delegate
            // that has already started. Created here, the command carries its own bound and the
            // await honours the token for as long as the command runs.
            Renci.SshNet.SshCommand command = ssh.CreateCommand(commandText);
            command.CommandTimeout = SudoCommandTimeout;
            try
            {
                await command.ExecuteAsync(ct).ConfigureAwait(false);
                return command;
            }
            catch
            {
                command.Dispose();
                throw;
            }
        }

        return await ExecuteSudoBodyWithPasswordAsync(
                ssh,
                commandText,
                password!,
                ct)
            .ConfigureAwait(false);
    }

    private static async Task<Renci.SshNet.SshCommand> ExecuteSudoBodyWithPasswordAsync(
        Renci.SshNet.SshClient ssh,
        string commandText,
        string password,
        CancellationToken ct)
    {
        Renci.SshNet.SshCommand? command = null;
        Task? executeTask = null;
        try
        {
            command = ssh.CreateCommand(commandText);
            command.CommandTimeout = SudoCommandTimeout;
            executeTask = command.ExecuteAsync(ct);
            await WriteSudoPasswordAsync(command, password, ct).ConfigureAwait(false);

            await executeTask.ConfigureAwait(false);

            Renci.SshNet.SshCommand completedCommand = command;
            command = null;
            return completedCommand;
        }
        catch
        {
            command?.Dispose();

            if (executeTask is not null)
            {
                try
                {
                    await executeTask.ConfigureAwait(false);
                }
                catch
                {
                    // Preserve the original exception from the stdin write path.
                }
            }

            throw;
        }
    }

    /// <summary>
    /// Downloads a file via <c>sudo base64</c> over a direct SSH exec channel,
    /// bypassing SFTP permission restrictions.
    /// </summary>
    internal Task DownloadViaSudoAsync(string remotePath, string localPath, CancellationToken ct, bool overwrite = true)
        => _privilegedActs.RunDownloadAsync(
            remotePath,
            localPath,
            () => DownloadViaSudoCoreAsync(remotePath, localPath, ct, overwrite),
            () => new FileInfo(localPath).Length);

    private async Task DownloadViaSudoCoreAsync(string remotePath, string localPath, CancellationToken ct, bool overwrite)
    {
        string privilegedBody = BuildSudoBase64DownloadBody(remotePath);
        string? password = _sshParams?.Password;
        bool authenticateViaStdin = !string.IsNullOrEmpty(password);
        string commandText = BuildSudoInvocation(privilegedBody, authenticateViaStdin);
        using Renci.SshNet.SshClient ssh = await CreateSudoSshClientAsync(ct).ConfigureAwait(false);

        try
        {
            using Renci.SshNet.SshCommand command = ssh.CreateCommand(commandText);
            using CancellationTokenSource commandCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task commandExecution = command.ExecuteAsync(commandCancellation.Token);
            Task? downloadCommit = null;
            try
            {
                downloadCommit = CommitSudoDownloadAsync(
                    command.OutputStream,
                    command.ExtendedOutputStream,
                    commandExecution,
                    () => command.ExitStatus ?? -1,
                    commandCancellation,
                    localPath,
                    ct,
                    overwrite,
                    remotePath);

                if (authenticateViaStdin)
                {
                    await WriteSudoPasswordAsync(command, password!, commandCancellation.Token)
                        .ConfigureAwait(false);
                }

                await downloadCommit.ConfigureAwait(false);
            }
            catch
            {
                commandCancellation.Cancel();
                await ObserveFailedOperationAsync(commandExecution).ConfigureAwait(false);
                if (downloadCommit is not null)
                {
                    await ObserveFailedOperationAsync(downloadCommit).ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            SafeDisconnect(ssh);
        }
    }

    private static async Task WriteSudoPasswordAsync(
        Renci.SshNet.SshCommand command,
        string password,
        CancellationToken ct)
    {
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password + "\n");
        try
        {
            using Stream inputStream = command.CreateInputStream();
            await inputStream.WriteAsync(passwordBytes, 0, passwordBytes.Length, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static async Task ObserveFailedOperationAsync(Task operation)
    {
        try
        {
            await operation.ConfigureAwait(false);
        }
        catch
        {
            // The caller preserves the original streaming, stdin, or cancellation failure.
        }
    }

    internal static async Task CommitSudoDownloadAsync(
        Stream standardOutput,
        Stream standardError,
        Task commandExecution,
        Func<int> exitStatusProvider,
        CancellationTokenSource commandCancellation,
        string localPath,
        CancellationToken ct,
        bool overwrite = true,
        string? remotePath = null)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        ArgumentNullException.ThrowIfNull(standardError);
        ArgumentNullException.ThrowIfNull(commandExecution);
        ArgumentNullException.ThrowIfNull(exitStatusProvider);
        ArgumentNullException.ThrowIfNull(commandCancellation);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        string tempPath = AtomicLocalFile.CreateTempPath(localPath);
        try
        {
            string standardErrorText;
            await using (FileStream destination = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.Read,
                SudoStreamBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                standardErrorText = await StreamSudoBase64OutputAsync(
                        standardOutput,
                        standardError,
                        destination,
                        commandExecution,
                        commandCancellation,
                        ct)
                    .ConfigureAwait(false);
                await destination.FlushAsync(commandCancellation.Token).ConfigureAwait(false);
            }

            EnsureSudoSucceeded(exitStatusProvider(), standardErrorText, "base64", remotePath);
            ct.ThrowIfCancellationRequested();
            AtomicLocalFile.Commit(tempPath, localPath, overwrite);
        }
        catch
        {
            commandCancellation.Cancel();
            AtomicLocalFile.Rollback(tempPath);
            throw;
        }
    }

    internal static async Task<string> StreamSudoBase64OutputAsync(
        Stream standardOutput,
        Stream standardError,
        Stream destination,
        Task commandExecution,
        CancellationTokenSource commandCancellation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);
        ArgumentNullException.ThrowIfNull(standardError);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(commandExecution);
        ArgumentNullException.ThrowIfNull(commandCancellation);

        using CancellationTokenRegistration cancellationRegistration = ct.Register(
            commandCancellation.Cancel);
        CancellationToken commandToken = commandCancellation.Token;
        Task decodeTask = DecodeSudoBase64OutputAsync(standardOutput, destination, commandToken);
        Task<string> standardErrorTask = DrainSudoStandardErrorAsync(standardError, commandToken);
        TaskCompletionSource<Task> firstFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task commandMonitor = CancelCommandOnFailureAsync(
            commandExecution,
            commandCancellation,
            firstFailure);
        Task decodeMonitor = CancelCommandOnFailureAsync(
            decodeTask,
            commandCancellation,
            firstFailure);
        Task standardErrorMonitor = CancelCommandOnFailureAsync(
            standardErrorTask,
            commandCancellation,
            firstFailure);

        try
        {
            await Task.WhenAll(
                    commandExecution,
                    decodeTask,
                    standardErrorTask,
                    commandMonitor,
                    decodeMonitor,
                    standardErrorMonitor)
                .ConfigureAwait(false);
        }
        catch
        {
            commandCancellation.Cancel();
            ct.ThrowIfCancellationRequested();

            if (firstFailure.Task.IsCompletedSuccessfully)
            {
                Task failedOperation = await firstFailure.Task.ConfigureAwait(false);
                await failedOperation.ConfigureAwait(false);
            }

            throw;
        }

        return await standardErrorTask.ConfigureAwait(false);
    }

    private static async Task DecodeSudoBase64OutputAsync(
        Stream standardOutput,
        Stream destination,
        CancellationToken ct)
    {
        try
        {
            using FromBase64Transform decoder = new(FromBase64TransformMode.IgnoreWhiteSpaces);
            using CryptoStream decodedOutput = new(
                standardOutput,
                decoder,
                CryptoStreamMode.Read,
                leaveOpen: true);
            await decodedOutput.CopyToAsync(destination, SudoStreamBufferSize, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new InvalidOperationException("sudo base64 returned invalid base64 output.", ex);
        }
    }

    private static async Task<string> DrainSudoStandardErrorAsync(Stream standardError, CancellationToken ct)
    {
        byte[] buffer = new byte[SudoStreamBufferSize];
        using MemoryStream captured = new(MaximumCapturedSudoStandardErrorBytes);
        while (true)
        {
            int bytesRead = await standardError.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            int remainingCapacity = MaximumCapturedSudoStandardErrorBytes - (int)captured.Length;
            int bytesToCapture = Math.Min(bytesRead, Math.Max(0, remainingCapacity));
            if (bytesToCapture > 0)
            {
                await captured.WriteAsync(buffer.AsMemory(0, bytesToCapture), ct).ConfigureAwait(false);
            }
        }

        return Encoding.UTF8.GetString(captured.GetBuffer(), 0, (int)captured.Length);
    }

    private static async Task CancelCommandOnFailureAsync(
        Task operation,
        CancellationTokenSource commandCancellation,
        TaskCompletionSource<Task> firstFailure)
    {
        try
        {
            await operation.ConfigureAwait(false);
        }
        catch
        {
            firstFailure.TrySetResult(operation);
            commandCancellation.Cancel();
            throw;
        }
    }

    /// <summary>
    /// Streams a file over SSH to a root-owned same-directory temp file, then
    /// atomically replaces the privileged target without following symlinks.
    /// </summary>
    internal async Task UploadViaSudoAsync(
        string localPath,
        string remotePath,
        CancellationToken ct,
        bool overwrite = true,
        SftpRootActKind kind = SftpRootActKind.Upload)
    {
        if (_browser is null)
        {
            throw new InvalidOperationException("Browser not available for sudo upload.");
        }

        using Renci.SshNet.SshClient ssh = await CreateSudoSshClientAsync(ct).ConfigureAwait(false);
        try
        {
            // Log the privileged write against the user's true target path.
            await _privilegedActs.RunUploadAsync(
                kind,
                localPath,
                remotePath,
                async () =>
                {
                    await using var content = new FileStream(
                        localPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 81920,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    PrivilegedCommandResult result = await PrivilegedFileTransfer.ExecuteAtomicWriteAsync(
                            ssh,
                            remotePath,
                            overwrite,
                            content,
                            _sshParams?.Password,
                            ct)
                        .ConfigureAwait(false);

                    ThrowIfWriteStageFailed(result);
                    if (!overwrite && result.ExitStatus == PrivilegedFileCommands.DestinationExistsExitStatus)
                    {
                        throw new RemoteDestinationExistsException(remotePath);
                    }
                    EnsureSudoSucceeded(
                        result.ExitStatus,
                        PrivilegedFileTransfer.CleanWriteError(result.Error),
                        "atomic write",
                        remotePath);
                },
                () => new FileInfo(localPath).Length).ConfigureAwait(false);
        }
        finally
        {
            SafeDisconnect(ssh);
        }
    }

    /// <summary>
    /// Raises the error for a privileged write that failed before the installer ran: a refused or
    /// unavailable password keeps the authentication error, the other stages keep their own kind.
    /// </summary>
    internal static void ThrowIfWriteStageFailed(PrivilegedCommandResult result)
    {
        try
        {
            PrivilegedFileTransfer.EnsureStageSucceeded(result);
        }
        catch (PrivilegedWriteFailedException ex) when (ex.Kind == PrivilegedWriteFailureKind.PasswordRejected)
        {
            throw new SudoAuthenticationException(SudoFailureKind.PasswordRejected, ex.RemoteError, ex);
        }
        catch (PrivilegedWriteFailedException ex) when (ex.Kind == PrivilegedWriteFailureKind.PasswordUnavailable)
        {
            throw new SudoAuthenticationException(SudoFailureKind.PasswordUnavailable, ex.RemoteError, ex);
        }
    }

    private static void EnsureSudoSucceeded(Renci.SshNet.SshCommand cmd, string operationLabel)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        EnsureSudoSucceeded(cmd.ExitStatus ?? -1, cmd.Error, operationLabel);
    }

    internal static void EnsureSudoSucceeded(
        int exitStatus,
        string? stderr,
        string operationLabel,
        string? remotePath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationLabel);

        if (exitStatus == 0)
        {
            return;
        }

        string error = stderr ?? string.Empty;
        // First: the marker proves sudo already let the script run, so a file name echoed in the
        // script's own stderr ("sorry, try again", "not in the sudoers") cannot be read as a sudo
        // refusal. The status alone is shared with other refusals, so the marker must be there too,
        // at the start of a line.
        if (exitStatus == PrivilegedFileCommands.NonRegularTargetExitStatus
            && PrivilegedFileCommands.HasEntryRefusalMarker(error))
        {
            // The remote text and the path are never written: the reason the code read from it, the
            // exit status and the length say what happened.
            EntryRefusalReason entryReason = PrivilegedFileCommands.ParseEntryRefusalReason(error);
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP sudo {operationLabel} refused the entry: reason={entryReason} exit={exitStatus} stderrLength={error.Length}");
            throw new SudoEntryRefusedException(entryReason, error, remotePath);
        }

        // Before the sudo wording is read: a path or a hard link refusal belongs to the entry, and a
        // folder name in its message can look like a sudo message.
        EntryRefusalReason? transferRefusal = PrivilegedFileCommands.ParseTransferRefusal(error, exitStatus);
        if (transferRefusal is not null)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP sudo {operationLabel} refused the path: reason={transferRefusal.Value} exit={exitStatus} stderrLength={error.Length}");
            throw new PrivilegedTransferRefusedException(transferRefusal.Value, remotePath ?? string.Empty);
        }

        SudoFailureKind failureKind = ClassifySudoStderr(error);
        if (failureKind is SudoFailureKind.PasswordUnavailable or SudoFailureKind.PasswordRejected)
        {
            throw new SudoAuthenticationException(failureKind, error);
        }

        // Settled by the account or the server, not by the entry: the same answer for every entry
        // of a batch, so these carry their own kinds and a batch can stop on them.
        if (PrivilegedFileTransfer.IsSudoNotPermittedMessage(error))
        {
            throw new SudoAuthenticationException(SudoFailureKind.NotPermitted, error);
        }

        if (PrivilegedFileTransfer.IsSudoMissing(exitStatus, error))
        {
            throw new SudoAuthenticationException(SudoFailureKind.SudoMissing, error);
        }

        // The script refused before staging anything because a tool it needs is missing, or the
        // coreutils are not GNU. Its own message, not "transfer failed".
        if (exitStatus == PrivilegedFileCommands.ToolingUnavailableExitStatus)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP sudo {operationLabel} refused by the tooling probe: exit={exitStatus} stderrLength={error.Length}");
            throw new SudoToolingUnavailableException(error);
        }

        // The script could not carry the replaced file's owner and attributes over, so it refused
        // before publishing anything. Its stderr is a fixed sentence and is not shown.
        if (exitStatus == PrivilegedFileCommands.MetadataPreservationFailedExitStatus)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSFTP sudo {operationLabel} refused: the owner and attributes could not be kept");
            throw new SudoMetadataNotPreservedException();
        }

        // The script found an entry at the name it was to create.
        if (exitStatus == PrivilegedFileCommands.DestinationExistsExitStatus)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSFTP sudo {operationLabel} refused: an entry already holds the name");
            throw new SudoDestinationExistsException();
        }

        throw new InvalidOperationException(
            $"sudo {operationLabel} failed (exit {exitStatus}): {error}");
    }

    private static void SafeDisconnect(Renci.SshNet.SshClient ssh)
    {
        try
        {
            ssh.Disconnect();
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"EmbeddedSftpViewModel: sudo SSH disconnect failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Prompts for a folder name and creates it in the current remote directory.
    /// </summary>
    [RelayCommand]
    public async Task CreateFolderAsync()
    {
        if (_disposed || _browser is null || _dialogService is null)
        {
            return;
        }

        string? folderName = await _dialogService.ShowInputAsync(
            L10n("SftpNewFolderTitle"),
            L10n("SftpNewFolderName"));

        if (string.IsNullOrWhiteSpace(folderName))
        {
            return;
        }

        folderName = folderName.Trim();
        if (!SftpPathGuard.IsValidChildName(folderName))
        {
            await RunOnUiAsync(() => SetErrorStatus(L10n("ErrorInvalidFileName"))).ConfigureAwait(false);
            return;
        }

        string remotePath = CombineRemotePath(CurrentPath, folderName);
        try
        {
            await CreateDirectoryWithSudoFallbackAsync(
                _browser,
                remotePath,
                new SftpSudoConsentScope(SftpRootActKind.NewFolder),
                knownToExist: false,
                LifecycleTokenOrNone());

            RequestSelectAfterRefresh(remotePath);
            await ReportSuccessAfterRefreshAsync("SftpSuccessMkdir").ConfigureAwait(false);
        }
        catch (SudoDestinationExistsException)
        {
            Core.Logging.FileLogger.Warn("EmbeddedSFTP mkdir refused: an entry already holds the name");
            await RunOnUiAsync(() =>
                SetErrorStatus(LF("SftpErrorMkdirExists", ExecutionTrustDescriber.Visible(remotePath))));
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
                SetTransferError(ex));
        }
    }

    /// <summary>
    /// Creates a remote folder, as root when the account is refused and root is allowed. A folder
    /// known to exist is never retried as root: the refusal goes back to the caller.
    /// </summary>
    private async Task CreateDirectoryWithSudoFallbackAsync(
        IRemoteBrowser browser,
        string remotePath,
        SftpSudoConsentScope scope,
        bool knownToExist,
        CancellationToken ct)
    {
        try
        {
            await browser.CreateDirectoryAsync(remotePath, ct);
        }
        catch (Exception ex) when (!knownToExist && _sshParams is not null && IsPermissionDenied(ex))
        {
            await RequireSudoAsync(scope.QuestionAct, remotePath, scope, ex, ct);
            Core.Logging.FileLogger.Info("EmbeddedSFTP mkdir permission denied, falling back to sudo");
            try
            {
                await _privilegedActs.RunMkdirAsync(
                    remotePath,
                    async () =>
                    {
                        string mkdirBody = PrivilegedFileCommands.BuildHeldMkdirBody(remotePath);
                        try
                        {
                            await (_sudoMkdirCommandExecutor is null
                                ? RunSudoCommandAsync(mkdirBody, ct)
                                : _sudoMkdirCommandExecutor(mkdirBody, ct)).ConfigureAwait(false);
                        }
                        catch (SudoEntryRefusedException refusal) when (refusal.RemotePath.Length == 0)
                        {
                            // The generic runner does not know the path; the message names it.
                            throw new SudoEntryRefusedException(refusal.Reason, refusal.RemoteDiagnostic, remotePath);
                        }
                        catch (SudoDestinationExistsException)
                        {
                            throw new SudoDestinationExistsException(remotePath);
                        }
                    });
            }
            catch (Exception sudoException) when (sudoException is not OperationCanceledException)
            {
                scope.Guard.Record(sudoException);
                throw;
            }
        }
    }

    /// <summary>
    /// Prompts for a new name and renames the selected remote entry.
    /// </summary>
    public async Task RenameEntryAsync(SftpFileInfo file)
    {
        if (_disposed || _browser is null || _dialogService is null)
        {
            return;
        }

        if (RenameFollowsSymlinkTarget && file.Kind == RemoteEntryKind.SymbolicLink)
        {
            await RunOnUiAsync(() =>
                UpdateStatus(L10n("SftpStatusRenameUnsupportedEntry"))).ConfigureAwait(false);
            return;
        }

        string? newName = await _dialogService.ShowInputAsync(
            L10n("SftpBtnRename"),
            L10n("SftpRenameNewName"),
            file.Name);

        if (string.IsNullOrWhiteSpace(newName)
            || string.Equals(newName, file.Name, StringComparison.Ordinal))
        {
            return;
        }

        newName = newName.Trim();
        if (string.Equals(newName, file.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (!SftpPathGuard.IsValidChildName(newName))
        {
            await RunOnUiAsync(() => SetErrorStatus(L10n("ErrorInvalidFileName"))).ConfigureAwait(false);
            return;
        }

        try
        {
            string newPath = CombineRemotePath(GetParentPath(file.FullPath), newName);
            try
            {
                await _browser.RenameAsync(file.FullPath, newPath, LifecycleTokenOrNone());
            }
            catch (Exception ex) when (_sshParams is not null && IsPermissionDenied(ex))
            {
                // Before the probes: they are sudo calls too.
                await RequireSudoAsync(
                    SftpRootActKind.Rename,
                    file.FullPath,
                    new SftpSudoConsentScope(SftpRootActKind.Rename),
                    ex,
                    LifecycleTokenOrNone());
                Core.Logging.FileLogger.Info("EmbeddedSFTP rename permission denied, falling back to sudo");
                bool renamed = await RenameEntryViaSudoAsync(file, newPath);
                if (!renamed)
                {
                    return;
                }
            }

            RequestSelectAfterRefresh(newPath);
            await RunOnUiAsync(() => UpdateStatus(L10n("SftpSuccessRename")));
            await RefreshAfterOperationAsync().ConfigureAwait(false);
        }
        catch (SudoRenameCollisionException)
        {
            await RunOnUiAsync(() =>
                SetErrorStatus(L10n("SftpErrorSudoRenameCollision")));
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
                SetTransferError(ex));
        }
    }

    private async Task<bool> RenameEntryViaSudoAsync(SftpFileInfo file, string requestedTargetPath)
    {
        FileConflictItemKind? existingKind = await ProbeSudoTargetKindAsync(requestedTargetPath);
        FileConflictPlanItem[] plannedItems =
        [
            new FileConflictPlanItem(
                file.FullPath,
                requestedTargetPath,
                file.IsDirectory ? FileConflictItemKind.Directory : FileConflictItemKind.File),
        ];
        IReadOnlyList<FileConflictAnalysisItem> analysis = FileConflictPlanner.Analyze(
            plannedItems,
            _ => existingKind,
            StringComparer.Ordinal,
            FileConflictPolicy.Rename);
        IReadOnlyList<FileConflictAnalysisItem> conflicts = analysis
            .Where(item => item.HasConflict)
            .ToList();
        IReadOnlyList<FileConflictDecision> decisions = [];

        if (conflicts.Count > 0)
        {
            FileConflictDialogViewModel dialogViewModel = new(conflicts, _localizer);
            FileConflictDialogResult? dialogResult = await _fileConflictDialogPresenter
                .ShowAsync(dialogViewModel);
            if (dialogResult is null)
            {
                UpdateStatus(L10n("SftpStatusTransferCancelled"));
                return false;
            }

            decisions = dialogResult.Decisions;
        }

        HashSet<string> occupiedTargets = new(StringComparer.Ordinal);
        if (existingKind is not null)
        {
            occupiedTargets.Add(requestedTargetPath);
        }

        FileConflictDecision? decision = decisions.FirstOrDefault(item => item.ItemIndex == 0);
        if (decision?.Choice == FileConflictResolutionChoice.AutoRename)
        {
            foreach (string candidate in FileConflictPlanner.EnumerateAutoRenameTargets(requestedTargetPath))
            {
                FileConflictItemKind? candidateKind = await ProbeSudoTargetKindAsync(candidate)
                    .ConfigureAwait(false);
                if (candidateKind is null)
                {
                    break;
                }

                occupiedTargets.Add(candidate);
            }
        }

        IReadOnlyList<FileConflictResolvedItem> resolvedItems = FileConflictPlanner.Resolve(
            analysis,
            decisions,
            occupiedTargets.Contains,
            StringComparer.Ordinal);
        FileConflictResolvedItem resolved = resolvedItems.Single();
        if (resolved.Action == FileConflictEffectiveAction.Skip)
        {
            return false;
        }

        bool replace = decision?.Choice == FileConflictResolutionChoice.Replace;
        await _privilegedActs.RunRenameAsync(
            file.FullPath,
            resolved.EffectiveTargetPath,
            () => ExecuteSudoRenameMoveAsync(
                file.FullPath,
                resolved.EffectiveTargetPath,
                replace)).ConfigureAwait(false);
        return true;
    }

    private async Task<FileConflictItemKind?> ProbeSudoTargetKindAsync(string targetPath)
    {
        SudoRenameCommandResult existenceResult = await ExecuteSudoRenameCommandAsync(
                SudoRenameCommands.BuildExistenceProbe(targetPath),
                CancellationToken.None)
            .ConfigureAwait(false);
        EnsureSudoProbeCompleted(existenceResult, "rename existence probe");
        if (existenceResult.ExitStatus == 1)
        {
            return null;
        }

        SudoRenameCommandResult directoryResult = await ExecuteSudoRenameCommandAsync(
                SudoRenameCommands.BuildDirectoryProbe(targetPath),
                CancellationToken.None)
            .ConfigureAwait(false);
        EnsureSudoProbeCompleted(directoryResult, "rename kind probe");
        return directoryResult.ExitStatus == 0
            ? FileConflictItemKind.Directory
            : FileConflictItemKind.File;
    }

    private async Task ExecuteSudoRenameMoveAsync(
        string sourcePath,
        string targetPath,
        bool replace)
    {
        string newName = ExtractRenameTargetName(sourcePath, targetPath);
        SudoRenameCommandResult moveResult = await ExecuteSudoRenameCommandAsync(
                PrivilegedFileCommands.BuildHeldRenameBody(sourcePath, newName, replace),
                CancellationToken.None)
            .ConfigureAwait(false);

        // Before the generic check: the script's own status, both names still in place.
        if (moveResult.ExitStatus == PrivilegedFileCommands.DestinationExistsExitStatus)
        {
            throw new SudoRenameCollisionException();
        }

        EnsureSudoSucceeded(moveResult.ExitStatus, moveResult.StandardError, "rename", sourcePath);
    }

    /// <summary>
    /// The new name of a rename: the last component of the target, which must sit in the folder of
    /// the source. A rename never moves an entry to another folder.
    /// </summary>
    private static string ExtractRenameTargetName(string sourcePath, string targetPath)
    {
        string parent = GetParentPath(sourcePath);
        if (!string.Equals(GetParentPath(targetPath), parent, StringComparison.Ordinal))
        {
            throw new ArgumentException("A rename stays in the folder of the entry.", nameof(targetPath));
        }

        return targetPath[(targetPath.LastIndexOf('/') + 1)..];
    }

    private async Task<SudoRenameCommandResult> ExecuteSudoRenameCommandAsync(
        string privilegedBody,
        CancellationToken ct)
    {
        if (_sudoRenameCommandExecutor is not null)
        {
            return await _sudoRenameCommandExecutor(privilegedBody, ct).ConfigureAwait(false);
        }

        using Renci.SshNet.SshClient ssh = await CreateSudoSshClientAsync(ct).ConfigureAwait(false);
        try
        {
            using Renci.SshNet.SshCommand command = await ExecuteSudoBodyAsync(ssh, privilegedBody, ct)
                .ConfigureAwait(false);
            return new SudoRenameCommandResult(
                command.ExitStatus ?? -1,
                command.Result ?? string.Empty,
                command.Error ?? string.Empty);
        }
        finally
        {
            SafeDisconnect(ssh);
        }
    }

    private static void EnsureSudoProbeCompleted(
        SudoRenameCommandResult result,
        string operationLabel)
    {
        SudoFailureKind failureKind = ClassifySudoStderr(result.StandardError);
        if (failureKind is SudoFailureKind.PasswordUnavailable or SudoFailureKind.PasswordRejected)
        {
            throw new SudoAuthenticationException(failureKind, result.StandardError);
        }

        if (result.ExitStatus is 0 or 1)
        {
            return;
        }

        EnsureSudoSucceeded(result.ExitStatus, result.StandardError, operationLabel);
    }

    /// <summary>
    /// Confirms and deletes the selected remote entries.
    /// </summary>
    public async Task DeleteEntriesAsync(IReadOnlyList<SftpFileInfo> entries)
    {
        if (entries.Count == 0 || _disposed || _browser is null || _dialogService is null)
        {
            return;
        }

        if (IsTransferInProgress)
        {
            // Refused before the question, not after it: the running transfer owns the slot the
            // deletion needs to be visible, cancellable and covered by the close guard, and a
            // confirmation that ends in a refusal wastes the user's attention.
            UpdateStatus(L10n("SftpTransferInProgress"));
            return;
        }

        // A count is not a name: it does not go between the quotes reserved for one.
        string message = entries.Count == 1
            ? LF("SftpConfirmDelete", ExecutionTrustDescriber.Visible(entries[0].Name))
            : LF("SftpConfirmDeleteMultiple", entries.Count.ToString(CultureInfo.InvariantCulture));

        // Labeled so that Enter cancels: Delete then Enter used to erase the whole selection.
        bool confirmed = await _dialogService.ShowConfirmAsync(
            L10n("SftpConfirmDeleteTitle"),
            message,
            "warning",
            L10n("BtnDelete"),
            L10n("BtnCancel"));

        if (!confirmed)
        {
            return;
        }

        // The deletion takes the transfer slot: it shows its progress, can be cancelled, and keeps
        // the pane from closing under it without a question. It used to run invisibly.
        TransferStartState startState = TryBeginTransfer(out CancellationTokenSource? deleteCts);
        if (startState == TransferStartState.Busy)
        {
            UpdateStatus(L10n("SftpTransferInProgress"));
            return;
        }

        if (startState != TransferStartState.Started || deleteCts is null)
        {
            return;
        }

        using CancellationTokenSource deleteLinked = CancellationTokenSource.CreateLinkedTokenSource(
            LifecycleTokenOrNone(),
            deleteCts.Token);
        CancellationToken deleteToken = deleteLinked.Token;
        IRemoteBrowser browser = _browser;
        List<DeleteEntryFailure> failures = [];
        // One scope for the whole deletion: the first answer settles it, and the question says so.
        SftpSudoConsentScope consent = new(SftpRootActKind.Delete);
        SudoBatchGuard sudoGuard = consent.Guard;
        int deletedCount = 0;
        int attemptedCount = 0;
        bool folderFailed = false;

        try
        {
            IsTransferIndeterminate = true;
            IRemoteDeleteScope? scope = (browser as IRemoteDeleteScopeCapability)?.OpenDeleteScope();
            foreach (SftpFileInfo file in entries)
            {
                deleteToken.ThrowIfCancellationRequested();
                attemptedCount++;
                TransferStatusText = LF("SftpStatusDeleting", ExecutionTrustDescriber.Visible(file.Name), attemptedCount, entries.Count);
                DeleteEntryFailure? failure = await TryDeleteEntryAsync(browser, scope, file, consent, sudoGuard, deleteToken)
                    .ConfigureAwait(false);
                if (failure is null)
                {
                    deletedCount++;
                }
                else
                {
                    failures.Add(failure);
                    folderFailed |= file.IsDirectory && failure.MayBePartial;
                }
            }

            if (failures.Count == 0)
            {
                await ReportSuccessAfterRefreshAsync("SftpSuccessDelete").ConfigureAwait(false);
                return;
            }

            string summary = GetDeleteFailureSummary(failures, entries.Count, sudoGuard);
            if (deletedCount == 0)
            {
                // A folder that failed part way may be partly emptied, so the pane shows what is left.
                if (folderFailed && !ShouldSkipRefreshAfterStoppedBatch(sudoGuard))
                {
                    await RefreshAfterOperationAsync().ConfigureAwait(false);
                }

                await RunOnUiAsync(() => SetErrorStatus(summary)).ConfigureAwait(false);
                return;
            }

            if (!ShouldSkipRefreshAfterStoppedBatch(sudoGuard))
            {
                await RefreshAfterOperationAsync().ConfigureAwait(false);
            }

            await RunOnUiAsync(() => ShowOperationWarning(summary)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The user's own act: what was already deleted stays deleted, so the listing is
            // refreshed and the status says how far the deletion got.
            await RefreshAfterOperationAsync().ConfigureAwait(false);
            int doneBeforeCancel = deletedCount;
            await RunOnUiAsync(() => UpdateStatus(
                LF("SftpStatusDeleteCancelled", doneBeforeCancel, entries.Count))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
                SetTransferError(ex));
        }
        finally
        {
            CompleteTransfer(deleteCts);
        }
    }

    private async Task<DeleteEntryFailure?> TryDeleteEntryAsync(
        IRemoteBrowser browser,
        IRemoteDeleteScope? scope,
        SftpFileInfo file,
        SftpSudoConsentScope consent,
        SudoBatchGuard sudoGuard,
        CancellationToken ct)
    {
        if (SftpPathGuard.IsProtectedRoot(file.FullPath))
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP refused deletion of protected root '{file.FullPath}'.");
            return new DeleteEntryFailure(file.Name, null, IsProtectedRoot: true);
        }

        try
        {
            await (scope?.DeleteAsync(file.FullPath, ct) ?? browser.DeleteAsync(file.FullPath, ct))
                .ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (_sshParams is not null && IsPermissionDenied(ex))
        {
            // Escalating is a different act from the delete that was asked for: a
            // recursive removal running as root, which nothing undoes. It asks in Ask and in
            // Automatic alike, and is refused in Never.
            SftpSudoDecision decision = await DecideSudoAsync(
                SftpRootActKind.Delete,
                file.Name,
                consent,
                ct).ConfigureAwait(false);
            if (decision is not (SftpSudoDecision.Allowed or SftpSudoDecision.AllowedAfterQuestion
                or SftpSudoDecision.BatchStopped))
            {
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSFTP sudo deletion not run for '{file.Name}': {decision}.");
                return new DeleteEntryFailure(
                    file.Name,
                    RemoteRecursiveDeleteFailureReason.PermissionDenied);
            }

            // An earlier entry showed that sudo cannot succeed in this batch: asking again would
            // repeat the same refusal, and with a password it would repeat the wrong attempt.
            if (decision == SftpSudoDecision.BatchStopped || sudoGuard.IsStopped)
            {
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSFTP sudo deletion not tried for '{file.Name}': sudo already failed in this batch.");
                return new DeleteEntryFailure(file.Name, null, SudoNotAttempted: true);
            }

            try
            {
                SftpPathGuard.ThrowIfProtectedRoot(file.FullPath, "sudo delete");
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSFTP delete permission denied, falling back to sudo for {file.Name}");
                await _privilegedActs.RunDeleteAsync(
                    file.FullPath,
                    () => RunSudoDeleteCommandAsync(
                        PrivilegedFileCommands.BuildHeldDeleteBody(file.FullPath, file.IsDirectory),
                        CancellationToken.None)).ConfigureAwait(false);
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception sudoException)
            {
                Core.Logging.FileLogger.Warn(
                    $"EmbeddedSFTP sudo deletion failed for '{file.FullPath}' "
                    + $"[{sudoException.GetType().Name}] 0x{sudoException.HResult:X8}");
                sudoGuard.Record(sudoException);
                EntryRefusalReason? refusal = sudoException switch
                {
                    SudoEntryRefusedException entryRefused => entryRefused.Reason,
                    PrivilegedTransferRefusedException transferRefused => transferRefused.Reason,
                    _ => null,
                };
                bool mountRefused = sudoException is SudoEntryRefusedException mountRefusal
                    && PrivilegedFileCommands.HasMountRefusal(mountRefusal.RemoteDiagnostic);
                return new DeleteEntryFailure(file.Name, null, Refusal: refusal, MountRefused: mountRefused);
            }
        }
        catch (RemoteRecursiveDeleteException ex)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP recursive deletion refused for '{file.FullPath}' ({ex.Reason}).");
            // A delete stopped by the time limit may have removed part of the folder.
            return new DeleteEntryFailure(
                file.Name,
                ex.Reason,
                MayBePartial: ex.Reason == RemoteRecursiveDeleteFailureReason.TimedOut);
        }
        catch (RemoteNameRefusedException ex)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSFTP deletion refused on account of a name ({ex.Reason}).");
            return new DeleteEntryFailure(file.Name, null, NameRefusal: ex, MayBePartial: true);
        }
        catch (RemoteLoginShellUnsupportedException)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP deletion refused for '{file.FullPath}': the login shell is not supported.");
            return new DeleteEntryFailure(file.Name, null, LoginShellUnsupported: true);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"EmbeddedSFTP deletion failed for '{file.FullPath}' "
                + $"[{ex.GetType().Name}] 0x{ex.HResult:X8}");
            return new DeleteEntryFailure(file.Name, null, MayBePartial: true);
        }
    }

    private Task RunSudoDeleteCommandAsync(string command, CancellationToken ct)
    {
        return _sudoDeleteCommandExecutor is null
            ? RunSudoCommandAsync(command, ct)
            : _sudoDeleteCommandExecutor(command, ct);
    }

    /// <summary>
    /// The sentence for an entry root refused: a link, a special file or a changed entry is named
    /// as such; anything the server could not verify says the safe method is not available there.
    /// </summary>
    private string DescribeEntryRefusal(SudoEntryRefusedException refusal, string entryName)
    {
        if (refusal.Reason is EntryRefusalReason.PathLink or EntryRefusalReason.HardLink)
        {
            return DescribeTransferRefusal(refusal.Reason, entryName);
        }

        string key = refusal.Reason is EntryRefusalReason.Link
            or EntryRefusalReason.Special
            or EntryRefusalReason.Changed
            ? "SftpChmodRootRefusedEntry"
            : "SftpChmodRootRefusedUnverifiable";
        return LF(key, ExecutionTrustDescriber.Visible(entryName));
    }

    /// <summary>
    /// The sentence for a path or a hard link refusal, naming the entry as it can be shown.
    /// </summary>
    internal string DescribeTransferRefusal(EntryRefusalReason reason, string path)
    {
        string key = reason == EntryRefusalReason.HardLink
            ? "SftpRootRefusedHardLink"
            : "SftpRootRefusedPathLink";
        return LF(key, ExecutionTrustDescriber.Visible(path));
    }

    /// <summary>
    /// The sentence for a batch that stopped calling sudo: why, and how many entries that needed it
    /// were not tried again.
    /// </summary>
    private string DescribeSudoBatchStopped(SudoBatchGuard sudoGuard, int notAttemptedCount)
    {
        string reason = DescribeTransferError(sudoGuard.StoppingFailure!);
        return LFC(
            notAttemptedCount,
            "SftpSudoBatchStoppedOne",
            "SftpSudoBatchStopped",
            reason,
            notAttemptedCount);
    }

    /// <summary>
    /// In sudo browsing mode the listing itself goes through sudo with the same password, so
    /// refreshing after a batch that proved sudo cannot succeed would only repeat the failure.
    /// </summary>
    internal bool ShouldSkipRefreshAfterStoppedBatch(SudoBatchGuard sudoGuard)
        => IsListingAsRoot && sudoGuard.StoppedOnAuthentication;

    private string GetDeleteFailureSummary(
        IReadOnlyList<DeleteEntryFailure> failures,
        int totalCount,
        SudoBatchGuard sudoGuard)
    {
        // Said whatever else failed: the server may still be deleting.
        DeleteEntryFailure? timedOut = failures.FirstOrDefault(
            failure => failure.Reason == RemoteRecursiveDeleteFailureReason.TimedOut);
        if (timedOut is not null)
        {
            string stillRunning = LF("SftpDeleteTimedOut", ExecutionTrustDescriber.Visible(timedOut.Name));
            if (failures.Count == 1)
            {
                return stillRunning;
            }

            int notTried = failures.Count(failure => failure.SudoNotAttempted);
            string others = sudoGuard.IsStopped && notTried > 0
                ? DescribeSudoBatchStopped(sudoGuard, notTried)
                : LFC(
                    failures.Count,
                    "SftpDeletePartialSummaryOne",
                    "SftpDeletePartialSummary",
                    failures.Count,
                    totalCount);
            return others + " " + stillRunning;
        }

        if (sudoGuard.IsStopped)
        {
            int notAttemptedCount = failures.Count(failure => failure.SudoNotAttempted);
            if (notAttemptedCount > 0)
            {
                return DescribeSudoBatchStopped(sudoGuard, notAttemptedCount);
            }

            if (failures.Count == 1)
            {
                return DescribeTransferError(sudoGuard.StoppingFailure!);
            }
        }

        if (failures.Any(failure => failure.LoginShellUnsupported))
        {
            return L10n("SftpErrorLoginShellUnsupported");
        }

        DeleteEntryFailure firstFailure = failures[0];
        RemoteNameRefusedException? nameRefusal = failures
            .Select(failure => failure.NameRefusal)
            .FirstOrDefault(refusal => refusal is not null);
        if (nameRefusal is not null)
        {
            string why = DescribeNameRefusal(nameRefusal.Reason, nameRefusal.EntryName);
            return failures.Count == 1
                ? why
                : LFC(
                    failures.Count,
                    "SftpDeletePartialSummaryOne",
                    "SftpDeletePartialSummary",
                    failures.Count,
                    totalCount) + " " + why;
        }

        if (failures.Count == 1)
        {
            if (totalCount == 1 && firstFailure.IsProtectedRoot)
            {
                return L10n("SftpErrorProtectedRoot");
            }

            if (firstFailure.Refusal is EntryRefusalReason refusal)
            {
                if (refusal is EntryRefusalReason.PathLink or EntryRefusalReason.HardLink)
                {
                    return DescribeTransferRefusal(refusal, firstFailure.Name);
                }

                return LF(
                    firstFailure.MountRefused ? "SftpDeleteRootRefusedMount" : "SftpDeleteRootRefusedEntry",
                    ExecutionTrustDescriber.Visible(firstFailure.Name));
            }

            return firstFailure.Reason switch
            {
                RemoteRecursiveDeleteFailureReason.ExecUnavailable =>
                    L10n("SftpDeleteRefusedExecUnavailable"),
                RemoteRecursiveDeleteFailureReason.ShellOrRmUnavailable =>
                    L10n("SftpDeleteRefusedShellUnavailable"),
                RemoteRecursiveDeleteFailureReason.PermissionDenied =>
                    LF("SftpDeleteRefusedPermissionDenied", ExecutionTrustDescriber.Visible(firstFailure.Name)),
                _ => LF("SftpDeleteFailedEntry", ExecutionTrustDescriber.Visible(firstFailure.Name)),
            };
        }

        return LFC(
            failures.Count,
            "SftpDeletePartialSummaryOne",
            "SftpDeletePartialSummary",
            failures.Count,
            totalCount);
    }

    /// <summary>
    /// Prompts once for new octal permissions and applies chmod to every selected entry. The default
    /// shown is the primary entry's current mode; the entered mode is applied to all entries.
    /// </summary>
    public async Task ChmodEntriesAsync(IReadOnlyList<SftpFileInfo> entries)
    {
        if (entries.Count == 0 || _disposed || _browser is null || _dialogService is null)
        {
            return;
        }

        SftpFileInfo primary = SelectedFile ?? entries[0];
        string currentOctal = PermissionsToOctal(primary.Permissions);

        string title = entries.Count == 1
            ? LF("SftpChmodTitle", primary.Name)
            : LF("SftpChmodTitleMultiple", entries.Count.ToString());

        string? newPerms = await _dialogService.ShowInputAsync(
            title,
            L10n("SftpChmodLabel"),
            currentOctal);

        if (string.IsNullOrWhiteSpace(newPerms))
        {
            return;
        }

        // Up to four octal digits: the special bits are part of the mode. The value used to be
        // parsed as a decimal and refused above 777, so setuid, setgid and sticky could not be
        // set or cleared from here.
        if (!SftpPermissionMode.TryParseOctal(newPerms, out short mode))
        {
            SetErrorStatus(L10n("ErrorInvalidOctalPermission"));
            return;
        }

        // Per entry, like delete: a failure part way used to abandon the batch without a
        // refresh, so the entries already changed were shown with their old mode.
        List<string> failedNames = [];
        Exception? firstFailure = null;
        SftpSudoConsentScope chmodScope = new(SftpRootActKind.PermissionChange);
        SudoBatchGuard sudoGuard = chmodScope.Guard;
        int notAttemptedCount = 0;

        try
        {
            foreach (SftpFileInfo entry in entries)
            {
                try
                {
                    await ChmodEntryAsync(entry, mode, newPerms, chmodScope).ConfigureAwait(false);
                }
                catch (SudoBatchStoppedException)
                {
                    // Not a failure of this entry: root was not tried because an earlier entry
                    // showed it cannot succeed here.
                    failedNames.Add(entry.Name);
                    notAttemptedCount++;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or NotSupportedException))
                {
                    Core.Logging.FileLogger.Warn(
                        $"EmbeddedSFTP chmod failed for '{entry.FullPath}' [{ex.GetType().Name}] 0x{ex.HResult:X8}");
                    failedNames.Add(entry.Name);
                    firstFailure ??= ex;
                }
            }

            if (failedNames.Count == 0)
            {
                await ReportSuccessAfterRefreshAsync("SftpChmodSuccess").ConfigureAwait(false);
                return;
            }

            if (failedNames.Count == entries.Count)
            {
                if (sudoGuard.IsStopped && notAttemptedCount > 0)
                {
                    string stoppedSummary = DescribeSudoBatchStopped(sudoGuard, notAttemptedCount);
                    await RunOnUiAsync(() => SetErrorStatus(stoppedSummary));
                }
                else if (firstFailure is SudoEntryRefusedException refusal)
                {
                    string refusedSummary = DescribeEntryRefusal(refusal, failedNames[0]);
                    await RunOnUiAsync(() => SetErrorStatus(refusedSummary));
                }
                else
                {
                    await RunOnUiAsync(() => SetTransferError(firstFailure!));
                }

                return;
            }

            string summary = sudoGuard.IsStopped && notAttemptedCount > 0
                ? DescribeSudoBatchStopped(sudoGuard, notAttemptedCount)
                : LFC(
                    failedNames.Count,
                    "SftpChmodPartialSummaryOne",
                    "SftpChmodPartialSummary",
                    failedNames.Count,
                    entries.Count);
            if (!ShouldSkipRefreshAfterStoppedBatch(sudoGuard))
            {
                await RefreshAfterOperationAsync().ConfigureAwait(false);
            }

            await RunOnUiAsync(() => ShowOperationWarning(summary)).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            await RunOnUiAsync(() =>
                SetErrorStatus(L10n("SftpChmodNotSupported")));
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
                SetTransferError(ex));
        }
    }

    private async Task ChmodEntryAsync(
        SftpFileInfo entry,
        short mode,
        string octalText,
        SftpSudoConsentScope scope)
    {
        SudoBatchGuard sudoGuard = scope.Guard;
        try
        {
            await _browser!.ChmodAsync(entry.FullPath, mode, LifecycleTokenOrNone()).ConfigureAwait(false);
        }
        catch (Exception ex) when (_sshParams is not null && IsPermissionDenied(ex))
        {
            // Root must never follow a link: the account was refused, and a link (or a special
            // file) is exactly what a plain root chmod would follow to somewhere else. The kind
            // comes from the listing, so a bare "not a file or directory" is refused here and the
            // script checks it again on the server.
            if (entry.Kind is not (RemoteEntryKind.File or RemoteEntryKind.Directory))
            {
                Core.Logging.FileLogger.Warn(
                    $"EmbeddedSFTP chmod as root refused for '{entry.FullPath}': {entry.Kind}.");
                await RefuseChmodWithoutSudoAsync(
                    entry.FullPath,
                    new SudoEntryRefusedException(
                        entry.Kind == RemoteEntryKind.SymbolicLink ? EntryRefusalReason.Link : EntryRefusalReason.Special,
                        entry.Kind.ToString())).ConfigureAwait(false);
            }

            if (sudoGuard.IsStopped)
            {
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSFTP chmod as root not tried for '{entry.FullPath}': sudo already failed in this batch.");
                await RefuseChmodWithoutSudoAsync(
                    entry.FullPath,
                    new SudoBatchStoppedException(sudoGuard.StoppingFailure!)).ConfigureAwait(false);
            }

            SftpSudoDecision decision = await DecideSudoAsync(
                SftpRootActKind.PermissionChange,
                entry.FullPath,
                scope,
                LifecycleTokenOrNone()).ConfigureAwait(false);
            if (!decision.IsAllowed())
            {
                Core.Logging.FileLogger.Info(
                    $"EmbeddedSFTP chmod as root not run for '{entry.FullPath}': {decision}.");
                await RefuseChmodWithoutSudoAsync(
                    entry.FullPath,
                    new SftpSudoNotRunException(decision, ex)).ConfigureAwait(false);
            }

            Core.Logging.FileLogger.Info("EmbeddedSFTP chmod permission denied, falling back to sudo");
            try
            {
                await _privilegedActs.RunChmodAsync(
                    entry.FullPath,
                    () => RunSudoChmodCommandAsync(
                        PrivilegedFileCommands.BuildNoFollowChmodBody(entry.FullPath, octalText),
                        LifecycleTokenOrNone())).ConfigureAwait(false);
            }
            catch (Exception sudoException)
            {
                sudoGuard.Record(sudoException);
                throw;
            }
        }
    }

    /// <summary>
    /// Records the chmod the user asked for as failed, without any sudo call, and rethrows
    /// <paramref name="refusal"/>.
    /// </summary>
    private async Task RefuseChmodWithoutSudoAsync(string path, Exception refusal)
    {
        await _sudoEmitter.RunChmodAsync(path, () => Task.FromException(refusal), privileged: false)
            .ConfigureAwait(false);

        // Not reached: the operation above always fails. Kept so a refusal can never fall through
        // to the sudo call that follows it.
        throw refusal;
    }

    private Task RunSudoChmodCommandAsync(string command, CancellationToken ct)
    {
        return _sudoChmodCommandExecutor is null
            ? RunSudoCommandAsync(command, ct)
            : _sudoChmodCommandExecutor(command, ct);
    }

    /// <summary>
    /// Displays a properties dialog for the selected remote entry.
    /// </summary>
    public void ShowProperties(SftpFileInfo file)
    {
        if (_dialogService is null)
        {
            return;
        }

        string type = L10n(GetRemoteEntryKindDisplayKey(file.Kind));

        string sizeText = file.IsDirectory ? "-" : FormatSize(file.Size);
        string octal = PermissionsToOctal(file.Permissions);

        string body = $"{L10n("SftpPropertiesName")} {file.Name}\n" +
                      $"{L10n("SftpPropertiesType")} {type}\n" +
                      $"{L10n("SftpPropertiesSize")} {sizeText}\n" +
                      $"{L10n("SftpPropertiesModified")} {file.LastModified:yyyy-MM-dd HH:mm:ss}\n" +
                      $"{L10n("SftpPropertiesPermissions")} {file.Permissions} ({octal})\n" +
                      $"{L10n("SftpPropertiesOwner")} {file.Owner}  {L10n("SftpPropertiesGroup")} {file.Group}\n" +
                      $"{L10n("SftpPropertiesPath")} {file.FullPath}";

        _dialogService.ShowInfo(LF("SftpPropertiesTitle", file.Name), body);
    }

    internal static string GetRemoteEntryKindDisplayKey(RemoteEntryKind kind)
    {
        switch (kind)
        {
            case RemoteEntryKind.File:
                return "SftpPropertiesTypeFile";
            case RemoteEntryKind.Directory:
                return "SftpPropertiesTypeDirectory";
            case RemoteEntryKind.SymbolicLink:
                return "SftpPropertiesTypeSymlink";
            case RemoteEntryKind.Fifo:
                return "SftpPropertiesTypeFifo";
            case RemoteEntryKind.Socket:
                return "SftpPropertiesTypeSocket";
            case RemoteEntryKind.Device:
                return "SftpPropertiesTypeDevice";
            case RemoteEntryKind.Unknown:
                return "SftpPropertiesTypeUnknown";
        }

        throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown remote entry kind.");
    }

    /// <summary>
    /// Returns the parent path for a remote directory path.
    /// </summary>
    public static string GetParentPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "/")
        {
            return "/";
        }

        string trimmed = path.TrimEnd('/');
        int lastSlash = trimmed.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : trimmed[..lastSlash];
    }

    /// <summary>
    /// Combines a remote directory path and child name.
    /// </summary>
    public static string CombineRemotePath(string directory, string name)
    {
        return $"{directory.TrimEnd('/')}/{name}";
    }

    /// <summary>
    /// Converts a rwxrwxrwx permission string to its octal form.
    /// </summary>
    public static string PermissionsToOctal(string perms)
        => SftpPermissionMode.TryParseSymbolic(perms, out int mode)
            ? SftpPermissionMode.ToOctalString(mode)
            : "000";

    internal static string BuildSudoInvocation(string privilegedBody, bool authenticateViaStdin)
    {
        return authenticateViaStdin
            ? $"{PrivilegedFileCommands.SudoProgram} -S -p '' {privilegedBody}"
            : $"{PrivilegedFileCommands.SudoProgram} {privilegedBody}";
    }

    internal static SudoFailureKind ClassifySudoStderr(string? stderr)
    {
        if (string.IsNullOrEmpty(stderr))
        {
            return SudoFailureKind.None;
        }

        // The needle lists live in PrivilegedFileTransfer so the two classifiers cannot drift.
        if (PrivilegedFileTransfer.IsPasswordUnavailableMessage(stderr))
        {
            return SudoFailureKind.PasswordUnavailable;
        }

        if (PrivilegedFileTransfer.IsPasswordRejectedMessage(stderr))
        {
            return SudoFailureKind.PasswordRejected;
        }

        return SudoFailureKind.None;
    }

    internal static string BuildSudoBase64DownloadBody(string remotePath)
    {
        return PrivilegedFileCommands.BuildNoFollowBase64ReadBody(remotePath);
    }

    /// <summary>
    /// Formats a byte count using the shared file-size formatter.
    /// </summary>
    public static string FormatSize(long bytes) => FileSize.Format(bytes);

    /// <summary>
    /// Determines whether the provided exception represents a permission error.
    /// </summary>
    /// <summary>
    /// What occupies a local download target. A probe by File.Exists alone read a directory as
    /// free, the batch proceeded, and the download failed at the open.
    /// </summary>
    internal static FileConflictItemKind? LocalTargetKind(string path)
    {
        if (File.Exists(path))
        {
            return FileConflictItemKind.File;
        }

        return Directory.Exists(path) ? FileConflictItemKind.Directory : null;
    }

    internal static bool LocalTargetExists(string path) => LocalTargetKind(path) is not null;

    public static bool IsPermissionDenied(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        // Not UnauthorizedAccessException: that is the local file system refusing (a read-only
        // folder, an ACL), and escalating to a privileged remote transfer for it fails on the
        // same local path with a message that blames the server.
        return ex is SftpPermissionDeniedException
            or RemoteRecursiveDeleteException
        {
            Reason: RemoteRecursiveDeleteFailureReason.PermissionDenied,
        };
    }

    /// <summary>
    /// Whether a replacement was refused for a reason only root removes: the file belongs to another
    /// account, and replacing it without root would make it the connecting user's. Only the two
    /// catches that replace a file use it; every other act keeps <see cref="IsPermissionDenied"/>.
    /// </summary>
    internal static bool IsReplacementOnlyRootCanMake(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        return ex is SftpMetadataPreservationException refusal
            && SftpMetadataPreflight.IsLiftedByPrivilegedWrite(refusal.Verdict);
    }

    /// <summary>
    /// Resolves the remote directory a drop should land in: the hovered entry's path when it is a
    /// directory row, otherwise the current directory. Pure so it can be unit-tested without a view.
    /// </summary>
    public static string ResolveDropTargetDirectory(SftpFileInfo? hoveredEntry, string currentDirectory)
        => hoveredEntry is { IsDirectory: true } ? hoveredEntry.FullPath : currentDirectory;

    /// <summary>What became of a request to list a directory.</summary>
    private enum LoadDirectoryOutcome
    {
        /// <summary>The directory was listed and applied.</summary>
        Listed,

        /// <summary>No load could start: no live session, or the pane is closing.</summary>
        NotStarted,

        /// <summary>Another load held the gate, so this one never asked the server.</summary>
        Busy,

        /// <summary>The load was cancelled.</summary>
        Cancelled,

        /// <summary>The server was asked and the listing failed.</summary>
        Failed,
    }

    /// <returns>What happened; only <see cref="LoadDirectoryOutcome.Listed"/> changed anything.</returns>
    private async Task<LoadDirectoryOutcome> LoadDirectoryCoreAsync(
        string path,
        bool pushToHistory,
        bool suppressErrorStatus = false,
        bool redactPathInLogs = false,
        SftpSudoInitiator initiator = SftpSudoInitiator.User)
    {
        if (!TryCaptureLifecycleToken(out CancellationToken ct)
            || _browser is null
            || !_browser.IsConnected)
        {
            return LoadDirectoryOutcome.NotStarted;
        }

        // One atomic gate. IsLoading was read here and set through a second dispatch, and two
        // loads started in that gap both listed and both applied.
        if (Interlocked.CompareExchange(ref _loadGate, 1, 0) != 0)
        {
            return LoadDirectoryOutcome.Busy;
        }

        LoadDirectoryOutcome outcome = LoadDirectoryOutcome.Failed;
        await RunOnUiAsync(() =>
        {
            _viewChangedWhileLoading = false;
            IsLoading = true;
        });

        using CancellationTokenSource loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_loadCtsGate)
        {
            _loadCts = loadCts;
        }

        ct = loadCts.Token;

        try
        {
            await RunOnUiAsync(() => UpdateBackgroundStatus(L10n("SftpStatusLoading")));

            IReadOnlyList<SftpFileInfo> entries;

            // Entries the listing refused for their names, from either kind of listing.
            int refusedCount = 0;

            // One scope per listing: whatever this load asks, it asks once.
            SftpSudoConsentScope listingScope = new(SftpRootActKind.Listing);
            if (SudoMode
                && _sshParams is not null
                && (await DecideSudoAsync(
                    SftpRootActKind.Listing,
                    path,
                    listingScope,
                    ct,
                    initiator,
                    paneArmed: true).ConfigureAwait(false)).IsAllowed())
            {
                RemoteListing rootListing = await ListDirectoryViaSudoAsync(path, ct).ConfigureAwait(false);
                entries = rootListing.Entries;
                refusedCount = rootListing.RefusedNameCount;
            }
            else
            {
                try
                {
                    if (_browser is IRemoteListingWithRefusals counting)
                    {
                        RemoteListing listing = await counting.ListDirectoryWithRefusalsAsync(path, ct)
                            .ConfigureAwait(false);
                        entries = listing.Entries;
                        refusedCount = listing.RefusedNameCount;
                    }
                    else
                    {
                        entries = await _browser.ListDirectoryAsync(path, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (_sshParams is not null && IsPermissionDenied(ex))
                {
                    SftpSudoDecision decision = await DecideSudoAsync(
                        SftpRootActKind.Listing,
                        path,
                        listingScope,
                        ct,
                        initiator).ConfigureAwait(false);
                    if (!decision.IsAllowed())
                    {
                        throw new SftpSudoNotRunException(decision, ex);
                    }

                    Core.Logging.FileLogger.Info(redactPathInLogs
                        ? "EmbeddedSFTP listdir permission denied, falling back to sudo."
                        : $"EmbeddedSFTP listdir permission denied, falling back to sudo for {path}");
                    if (decision == SftpSudoDecision.AllowedAfterQuestion)
                    {
                        // A yes to the listing question is the same consent as the sudo button:
                        // the pane shows it, and the folders after this one list as root unasked.
                        await RunOnUiAsync(() => SudoMode = true).ConfigureAwait(false);
                    }

                    RemoteListing rootListing = await ListDirectoryViaSudoAsync(path, ct).ConfigureAwait(false);
                    entries = rootListing.Entries;
                    refusedCount = rootListing.RefusedNameCount;
                }
            }

            await RunOnUiAsync(() =>
            {
                if (pushToHistory && !string.Equals(path, CurrentPath, StringComparison.Ordinal))
                {
                    _navigationHistory.Push(CurrentPath);
                }

                bool navigated = !string.Equals(path, CurrentPath, StringComparison.Ordinal);
                CurrentPath = path;
                if (navigated && FilterText.Length > 0)
                {
                    // A filter typed for one folder hid the content of the next one, which then
                    // read as empty. A refresh keeps it; arriving somewhere else drops it.
                    FilterText = string.Empty;
                }

                UnfilteredEntries = [.. entries];
                _listingRefusedCount = refusedCount;
                ApplyFilterAndSort();
                CanGoBack = _navigationHistory.Count > 0;
                UpdateBackgroundStatus(L10n("SftpStatusReady"));
            });
            outcome = LoadDirectoryOutcome.Listed;
        }
        catch (OperationCanceledException)
        {
            outcome = LoadDirectoryOutcome.Cancelled;
            Core.Logging.FileLogger.Debug("SFTP listing cancelled");
            await RunOnUiAsync(() =>
            {
                // The path bar keeps what the user typed; the list is still the previous folder.
                PathBarText = CurrentPath;
                UpdateBackgroundStatus(L10n("SftpStatusReady"));
            });
        }
        catch (Exception ex)
        {
            if (suppressErrorStatus)
            {
                Core.Logging.FileLogger.Info($"EmbeddedSFTP LoadDirectory failed silently: {ex.GetType().Name} 0x{ex.HResult:X8}");
                await RunOnUiAsync(() => PathBarText = CurrentPath);
            }
            else
            {
                Core.Logging.FileLogger.Warn(redactPathInLogs
                    ? $"EmbeddedSFTP LoadDirectory failed ({ex.GetType().Name})."
                    : $"EmbeddedSFTP LoadDirectory failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                await RunOnUiAsync(() =>
                {
                    // The list still shows the previous folder: the path bar must not claim otherwise.
                    PathBarText = CurrentPath;
                    SetErrorStatus(DescribeListingFailure(path, ex));
                });
            }
        }
        finally
        {
            lock (_loadCtsGate)
            {
                _loadCts = null;
            }

            Interlocked.Exchange(ref _loadGate, 0);
            await RunOnUiAsync(() =>
            {
                IsLoading = false;

                // A listing applies the filter itself. One that did not leaves the previous list
                // on screen, which still has to follow what was typed meanwhile.
                if (_viewChangedWhileLoading && outcome != LoadDirectoryOutcome.Listed)
                {
                    ApplyFilterAndSort();
                }
            });
        }

        return outcome;
    }

    /// <summary>
    /// The message for a directory that could not be listed: it names the path and the cause, and
    /// never calls a navigation a failed transfer.
    /// </summary>
    internal string DescribeListingFailure(string path, Exception ex)
    {
        if (ex is SftpSudoNotRunException notRun)
        {
            return DescribeSudoNotRun(notRun, DescribeListingFailure(path, notRun.Refusal));
        }

        if (ex is RemoteNameRefusedException nameRefusal)
        {
            return DescribeNameRefusal(nameRefusal.Reason, nameRefusal.EntryName);
        }

        SftpListingFailure failure = SftpListingErrorClassifier.Classify(ex, _browser?.IsConnected == true);
        return LF(SftpListingErrorClassifier.LocaleKey(failure), path);
    }

    // Every privileged listing goes through here: the toggle, the automatic fallback and the
    // download walk. The indicator counts it apart from the operations.
    private Task<RemoteListing> ListDirectoryViaSudoAsync(
        string path,
        CancellationToken ct)
        => _privilegedActs.RunListingAsync(path, () => ListDirectoryViaSudoCoreAsync(path, ct));

    private async Task<RemoteListing> ListDirectoryViaSudoCoreAsync(
        string path,
        CancellationToken ct)
    {
        string privilegedBody = SudoDirectoryListing.Build(path);
        using Renci.SshNet.SshClient ssh = await CreateSudoSshClientAsync(ct).ConfigureAwait(false);

        try
        {
            using Renci.SshNet.SshCommand cmd = await ExecuteSudoBodyAsync(ssh, privilegedBody, ct)
                .ConfigureAwait(false);

            EnsureSudoSucceeded(cmd, "find");

            return SudoDirectoryListing.ParseWithRefusals(cmd.Result ?? string.Empty, path);
        }
        finally
        {
            SafeDisconnect(ssh);
        }
    }

    partial void OnFilterTextChanged(string value) => ApplyViewChange();

    partial void OnShowHiddenChanged(bool value) => ApplyViewChange();

    private void ApplyViewChange()
    {
        if (IsLoading)
        {
            _viewChangedWhileLoading = true;
            return;
        }

        ApplyFilterAndSort();
    }

    private Task RunOnUiAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return _uiDispatcher.InvokeAsync(action);
    }

    private void SetEndpointKey(string endpointKey)
    {
        if (SetProperty(ref _endpointKey, endpointKey, nameof(EndpointKey)))
        {
            RefreshRemoteClipboardState();
        }
    }

    /// <summary>
    /// Whether the clipboard came from this very endpoint, so a paste may use same-server operations.
    /// </summary>
    /// <remarks>
    /// An unknown identity is never treated as a match. Two blank keys are not evidence of one server;
    /// they are evidence of two servers nobody could name, and answering <c>true</c> there routes a paste
    /// between different hosts through the same-endpoint path, which never consults the no-clobber gate
    /// and commits with a replacing rename or copy.
    /// <para>
    /// An unknown identity therefore falls through to the cross-endpoint path, which either publishes
    /// exclusively or refuses. This is defence in depth: it holds even if a transport later stops
    /// reporting its endpoint metadata, so losing an identity can degrade the experience but can never
    /// silently reopen an overwrite.
    /// </para>
    /// </remarks>
    private bool IsClipboardForCurrentEndpoint(SftpClipboardContent clipboard)
    {
        if (string.IsNullOrWhiteSpace(EndpointKey)
            || string.IsNullOrWhiteSpace(clipboard.SourceEndpointKey))
        {
            return false;
        }

        return string.Equals(clipboard.SourceEndpointKey, EndpointKey, StringComparison.Ordinal);
    }

    private void OnRemoteClipboardChanged()
    {
        if (_disposed)
        {
            return;
        }

        if (_uiDispatcher.CheckAccess())
        {
            RefreshRemoteClipboardState();
            return;
        }

        _ = _uiDispatcher.InvokeAsync(RefreshRemoteClipboardState);
    }

    private void RefreshRemoteClipboardState()
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(Clipboard));
        OnPropertyChanged(nameof(HasClipboard));
        PasteCommand.NotifyCanExecuteChanged();
    }

    private sealed record DeleteEntryFailure(
        string Name,
        RemoteRecursiveDeleteFailureReason? Reason,
        bool IsProtectedRoot = false,
        bool SudoNotAttempted = false,
        EntryRefusalReason? Refusal = null,
        bool LoginShellUnsupported = false,
        bool MountRefused = false,
        RemoteNameRefusedException? NameRefusal = null,
        bool MayBePartial = false);

    private string L10n(string key) => _localizer?.GetString(key) ?? key;

    /// <summary>Formats a catalogue entry, degrading to the key itself when no localizer is set.</summary>
    private string LF(string key, params object[] args) => _localizer?.Format(key, args) ?? key;

    /// <summary>Formats a counted catalogue entry, degrading to the plural key when no localizer is set.</summary>
    private string LFC(long count, string oneKey, string otherKey, params object[] args)
        => _localizer?.FormatCount(count, oneKey, otherKey, args) ?? otherKey;

    private string GetSudoAuthenticationErrorMessage(SudoFailureKind kind)
    {
        return kind switch
        {
            SudoFailureKind.PasswordUnavailable => L10n("ErrorSudoPasswordUnavailable"),
            SudoFailureKind.PasswordRejected => L10n("ErrorSudoPasswordRejected"),
            SudoFailureKind.NotPermitted => L10n("ErrorSudoNotPermitted"),
            SudoFailureKind.SudoMissing => L10n("ErrorSudoMissing"),
            _ => L10n("ErrorSudoAuthenticationFailed"),
        };
    }
}

/// <summary>One folder of the path shown as a breadcrumb: its name, and the path a click goes to.</summary>
/// <param name="Name">The folder name, or "/" for the root.</param>
/// <param name="FullPath">The absolute remote path of the folder.</param>
public sealed record SftpPathSegment(string Name, string FullPath);

internal enum SudoFailureKind
{
    None,
    PasswordUnavailable,
    PasswordRejected,
    NotPermitted,
    SudoMissing,
}

/// <summary>Completed result from the privileged channel used by sudo rename.</summary>
/// <param name="ExitStatus">Remote process exit status.</param>
/// <param name="StandardOutput">Remote standard output.</param>
/// <param name="StandardError">Remote standard error.</param>
internal sealed record SudoRenameCommandResult(
    int ExitStatus,
    string StandardOutput,
    string StandardError);

/// <summary>Raised when a no-clobber rename finds both the source and the destination in place.</summary>
internal sealed class SudoRenameCollisionException : InvalidOperationException;

/// <summary>Raised when a privileged script stopped because an entry already holds the name it was to create.</summary>
internal sealed class SudoDestinationExistsException(string? remotePath = null) : InvalidOperationException
{
    /// <summary>The path already taken, where the script that stopped knows it.</summary>
    public string? RemotePath { get; } = remotePath;
}

internal static class SudoRenameCommands
{
    /// <summary>Builds the privileged exact-target existence probe.</summary>
    internal static string BuildExistenceProbe(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        string escapedPath = PathEscaper.EscapeForLoginShell(targetPath);
        return $"test -e {escapedPath} -o -L {escapedPath}";
    }

    /// <summary>Builds the privileged directory-kind probe.</summary>
    internal static string BuildDirectoryProbe(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        string escapedPath = PathEscaper.EscapeForLoginShell(targetPath);
        return $"test -d {escapedPath}";
    }
}

internal static class SudoUploadCommands
{
    /// <summary>
    /// Builds the privileged streamed atomic-write body.
    /// </summary>
    /// <param name="targetRemotePath">Privileged target path to replace atomically.</param>
    /// <returns>The privileged shell body.</returns>
    internal static string Build(string targetRemotePath, bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRemotePath);
        return PrivilegedFileCommands.BuildAtomicWriteBody(targetRemotePath, overwrite);
    }
}
