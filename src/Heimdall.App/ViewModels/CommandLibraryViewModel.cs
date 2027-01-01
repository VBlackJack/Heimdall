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
using System.Net;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.CommandLibrary;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Services;
using ActionModel = TwinShell.Core.Models.Action;
using CommandTemplate = TwinShell.Core.Models.CommandTemplate;
// File-local aliases resolve two name clashes between Heimdall.App.Services
// and TwinShell.Core.Interfaces (IDialogService) and between System and
// TwinShell.Core.Models (Action). All other partials use the field/parameter
// types declared here so they don't need their own aliases.
using IDialogService = Heimdall.App.Services.IDialogService;
using TemplateParameter = TwinShell.Core.Models.TemplateParameter;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel orchestrating the embedded TwinShell command library tool:
/// loading actions, search/filter, parameterized command generation, CRUD,
/// favorites, history, and Git sync.
/// </summary>
/// <remarks>
/// <para>
/// <b>Scoped service handling:</b> All TwinShell core services
/// (<see cref="IActionService"/>, <see cref="ISearchService"/>,
/// <see cref="ICommandGeneratorService"/>, <see cref="ICommandHistoryService"/>,
/// <see cref="IFavoritesService"/>) are registered as <c>Scoped</c> in
/// <see cref="TwinShellBootstrapper"/> because they share a per-request
/// <c>DbContext</c>. Injecting them directly into this transient VM would
/// pin them to the root scope (captive dependency) and leak DbContext
/// change-tracker state across operations. Instead the VM stores an
/// <see cref="IServiceProvider"/> and creates per-operation scopes.
/// </para>
/// <para>
/// A long-lived "session scope" is kept while the tool is open for
/// <see cref="ISearchService"/> and <see cref="ICommandGeneratorService"/>
/// (queried frequently as the user types). It is rebuilt on every reload
/// and disposed in <see cref="Dispose"/>.
/// </para>
/// </remarks>
public sealed partial class CommandLibraryViewModel : ObservableObject, IDisposable
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfigManager _configManager;
    private readonly LocalizationManager _localizer;
    private readonly IDialogService _dialogService;
    private readonly IGitSyncService _gitSyncService;
    private readonly ICommandLibraryTransferService _transferService;

    private IServiceScope? _sessionScope;
    private ISearchService? _searchService;
    private ICommandGeneratorService? _commandGenerator;

    private readonly ObservableCollection<CommandLibraryActionEntry> _allEntries = new();
    private readonly ObservableCollection<CommandLibraryParameterEntry> _parameters = new();
    private HashSet<string> _favoriteIds = new(StringComparer.Ordinal);
    private List<string> _categoryList = new();
    private List<string> _tagList = new();

    /// <summary>
    /// Relevance rank per action id for the active search, or null when no search is
    /// active. One dictionary rather than a ranked list plus a match set: the two were
    /// always built from the same query and had to be nulled together, and the list cost
    /// a linear scan on every rank lookup while the view sorts on that rank.
    /// </summary>
    private Dictionary<string, int>? _searchRanks;
    private string _lastSearchTerm = string.Empty;
    private CancellationTokenSource? _searchCts;

    private ActionModel? _selectedAction;
    private CommandTemplate? _activeTemplate;
    private string? _targetHost;
    private string? _username;
    private bool _disposed;
    private bool _loadingSelection;

    /// <summary>
    /// True when <see cref="GeneratedCommand"/> currently holds a literal example
    /// applied via <see cref="ApplyExampleText"/> rather than output produced by the
    /// generator. Example text bypasses parameter validation and escaping, so Send
    /// must always confirm before running it regardless of the action's level.
    /// </summary>
    private bool _generatedFromExample;

    /// <summary>
    /// True once the operator has changed a parameter of the template on screen. Until then a
    /// required field left empty keeps the command invalid without printing an error for a field
    /// nobody has touched yet; any other error still shows at once.
    /// </summary>
    private bool _parametersTouched;

    private ListCollectionView? _actionsView;
    private DispatcherTimer? _historyCopyTimer;

    /// <summary>
    /// Raised after every reload so the view can re-run any visual-only
    /// setup (e.g., re-focus the search box). The old category-combo rebuild
    /// path has moved into <see cref="CategoryFilterItems"/>.
    /// </summary>
    public event Action? LibraryReloaded;

    /// <summary>
    /// Creates a new VM with the dependencies it needs to talk to TwinShell
    /// and Heimdall's dialog/config infrastructure.
    /// </summary>
    public CommandLibraryViewModel(
        IServiceProvider serviceProvider,
        IConfigManager configManager,
        LocalizationManager localizer,
        IDialogService dialogService,
        IGitSyncService gitSyncService,
        ICommandLibraryTransferService transferService,
        IUiDispatcher? uiDispatcher = null)
    {
        _serviceProvider = serviceProvider;
        _configManager = configManager;
        _localizer = localizer;
        _dialogService = dialogService;
        _gitSyncService = gitSyncService;
        _transferService = transferService;
        _uiDispatcher = uiDispatcher;

        // Several tests build the library with no localizer at all.
        if (localizer is not null)
        {
            localizer.LocaleChanged += OnLocaleChanged;
        }
    }

    private readonly IUiDispatcher? _uiDispatcher;

    /// <summary>
    /// Rewords the library after an interface language switch.
    /// </summary>
    /// <remarks>
    /// The switch can complete off the UI thread, and the refresh rebuilds bound collections and
    /// refreshes a collection view, both of which belong to the UI thread; it is sent there. With
    /// no dispatcher it runs where it is raised.
    /// </remarks>
    private void OnLocaleChanged(string locale)
    {
        if (_uiDispatcher is null || _uiDispatcher.CheckAccess())
        {
            _ = ApplyLocaleChangeAsync();
            return;
        }

        _ = _uiDispatcher.InvokeAsync(ApplyLocaleChangeAsync);
    }

    /// <summary>
    /// Rewords the library's own text, then reloads its actions so each one shows in the new
    /// language, keeping the filters and the selected action.
    /// </summary>
    /// <remarks>
    /// The actions are reloaded rather than reworded in place because the text of a shipped
    /// action is data, not a locale key: each row holds a copy made for one culture when the
    /// library loaded. The reload keeps the filters the way <see cref="ReloadAsync"/> does after
    /// an edit, and the selection by action id; a parameter value typed into the panel is not
    /// kept, as after any reload.
    /// </remarks>
    internal async Task ApplyLocaleChangeAsync()
    {
        RefreshLocalizedText();

        if (_disposed || !IsReady)
        {
            return;
        }

        try
        {
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "[CommandLibrary] Reload after a language switch failed", ex);
        }
    }

    /// <summary>
    /// Re-reads every worded line of the library from the localizer: the filter combos (keeping
    /// their selection), the help and empty-state text, the counters and tooltips, and the rows.
    /// </summary>
    internal void RefreshLocalizedText()
    {
        if (_disposed)
        {
            return;
        }

        PopulateStaticFilterItems();
        PopulateCategoryFilterItems();
        PopulateTagFilterItems();

        if (!string.IsNullOrEmpty(HelpContentText))
        {
            HelpContentText = LocalizeKey("ToolHelpCMDLIB").Replace("\\n", "\n");
        }

        if (IsLibraryUnavailable)
        {
            EmptyStateMessage = LocalizeKey(CommandLibraryState.UnavailableMessageKey);
        }
        else if (IsReady)
        {
            EmptyStateMessage = _allEntries.Count == 0
                ? LocalizeKey("ToolCmdLibEmptyLibrary")
                : string.Empty;
        }

        OnPropertyChanged(nameof(ResultCountText));
        OnPropertyChanged(nameof(SendTooltip));
        OnPropertyChanged(nameof(CopyTooltip));
        OnPropertyChanged(nameof(BroadcastButtonText));

        // The rows read their labels through LocalizeKey when bound; a reset re-binds them.
        _actionsView?.Refresh();
    }

    // ── Observable UI state ───────────────────────────────────────

    /// <summary>True while a CRUD or import/export operation is in flight.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>True while a Git sync operation is in flight.</summary>
    [ObservableProperty]
    private bool _isSyncing;

    /// <summary>True once the initial load has succeeded and the view can be interacted with.</summary>
    [ObservableProperty]
    private bool _isReady;

    /// <summary>Current search term (raw TextBox text - debouncing is internal).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    private string _searchText = string.Empty;

    /// <summary>0 = All, 1+ = index into <see cref="Categories"/>.</summary>
    [ObservableProperty]
    private int _categoryFilterIndex;

    /// <summary>0 = All, 1+ = index into the loaded tag list.</summary>
    [ObservableProperty]
    private int _tagFilterIndex;

    /// <summary>0 = All, 1 = Windows, 2 = Linux.</summary>
    [ObservableProperty]
    private int _platformFilterIndex;

    /// <summary>0 = All, 1 = Info, 2 = Run, 3 = Dangerous.</summary>
    [ObservableProperty]
    private int _riskFilterIndex;

    /// <summary>Whether the favorites-only filter toggle is active.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoritesFilterBrushKey))]
    private bool _favoritesFilterActive;

    /// <summary>Whether the help panel is currently visible.</summary>
    [ObservableProperty]
    private bool _isHelpVisible;

    /// <summary>Whether the history panel is currently visible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBottomPanelVisible))]
    private bool _isHistoryVisible;

    /// <summary>Whether the generator panel is currently visible (an action is selected).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBottomPanelVisible))]
    private bool _isGeneratorVisible;

    /// <summary>
    /// Whether one of the three panels sharing the bottom of the tool (generator, history,
    /// runbooks) is open, which is when the grip that resizes them is offered.
    /// </summary>
    public bool IsBottomPanelVisible => IsGeneratorVisible || IsHistoryVisible || IsRunbooksVisible;

    /// <summary>Whether the active selection has both Windows and Linux templates.</summary>
    [ObservableProperty]
    private bool _hasMultipleTemplates;

    /// <summary>True if Windows template is the active one, false for Linux.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseLinuxTemplate))]
    private bool _useWindowsTemplate;

    /// <summary>Inverse of <see cref="UseWindowsTemplate"/> used by the Linux radio.</summary>
    public bool UseLinuxTemplate
    {
        get => !UseWindowsTemplate;
        set
        {
            if (value != UseLinuxTemplate)
            {
                UseWindowsTemplate = !value;
            }
        }
    }

    /// <summary>Whether Edit/Delete buttons should be enabled (user-created actions only).</summary>
    [ObservableProperty]
    private bool _isSelectedActionEditable;

    /// <summary>Display name of the active template.</summary>
    [ObservableProperty]
    private string _activeTemplateName = string.Empty;

    /// <summary>The currently generated command text (or the raw pattern if invalid).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BroadcastCommand))]
    private string _generatedCommand = string.Empty;

    /// <summary>True when the current parameter set produces a valid command.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSendEnabled))]
    [NotifyPropertyChangedFor(nameof(SendTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowCopyHint))]
    [NotifyPropertyChangedFor(nameof(CopyTooltip))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyCanExecuteChangedFor(nameof(BroadcastCommand))]
    private bool _isCommandValid;

    /// <summary>Multi-line validation error text (one bullet per error).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string _validationError = string.Empty;

    /// <summary>Status text shown next to the title during sync operations.</summary>
    [ObservableProperty]
    private string _syncStatusMessage = string.Empty;

    /// <summary>
    /// After a Git sync, the sentence saying how many actions it kept local because the
    /// local copy was newer; empty when it kept none. Shown next to the title until the
    /// next sync.
    /// </summary>
    [ObservableProperty]
    private string _syncKeptLocalSummary = string.Empty;

    /// <summary>The titles behind <see cref="SyncKeptLocalSummary"/>, one per line.</summary>
    [ObservableProperty]
    private string _syncKeptLocalTitles = string.Empty;

    /// <summary>Status text shown in the empty state placeholder.</summary>
    [ObservableProperty]
    private string _emptyStateMessage = string.Empty;

    /// <summary>Localized help-panel body text.</summary>
    [ObservableProperty]
    private string _helpContentText = string.Empty;

    /// <summary>
    /// True when a <see cref="SendCommandHandler"/> is wired up - controls
    /// the visibility of the Send button in the generator panel.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSendEnabled))]
    [NotifyPropertyChangedFor(nameof(SendTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowCopyHint))]
    private bool _isSendVisible;

    /// <summary>Currently selected entry in the action list (bound from the view).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditSelected))]
    [NotifyPropertyChangedFor(nameof(CanDuplicateSelected))]
    private CommandLibraryActionEntry? _selectedEntry;

    /// <summary>
    /// The selected action's tags, rendered as one line of hash-prefixed words, or empty
    /// when it has none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTags))]
    [NotifyPropertyChangedFor(nameof(HasDetailContent))]
    private string _selectedActionTags = string.Empty;

    /// <summary>Notes text for the currently selected action (empty when none).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedNotes))]
    [NotifyPropertyChangedFor(nameof(HasDetailContent))]
    private string _selectedActionNotes = string.Empty;

    /// <summary>Transient "Copied to clipboard" banner shown in the history panel.</summary>
    [ObservableProperty]
    private bool _isHistoryCopyFeedbackVisible;

    // ── Public read-only state ────────────────────────────────────

    /// <summary>All loaded action entries (unfiltered).</summary>
    public ObservableCollection<CommandLibraryActionEntry> AllEntries => _allEntries;

    /// <summary>Localized category names (excluding the "All" sentinel).</summary>
    public IReadOnlyList<string> Categories => _categoryList;

    /// <summary>Parameter list bound to the generator panel.</summary>
    public ObservableCollection<CommandLibraryParameterEntry> Parameters => _parameters;

    /// <summary>History entries bound to the history panel.</summary>
    public ObservableCollection<CommandLibraryHistoryEntry> HistoryEntries { get; } = new();

    /// <summary>Links exposed for the currently selected action (may be empty).</summary>
    public ObservableCollection<TwinShell.Core.Models.ExternalLink> SelectedActionLinks { get; } = new();

    /// <summary>Examples exposed for the active template (may be empty).</summary>
    public ObservableCollection<TwinShell.Core.Models.CommandExample> SelectedActionExamples { get; } = new();

    /// <summary>Localized items for the Category filter combo.</summary>
    public ObservableCollection<string> CategoryFilterItems { get; } = new();

    /// <summary>
    /// Items for the Tag filter combo: the "All" sentinel followed by every tag any loaded
    /// action carries.
    /// </summary>
    /// <remarks>
    /// Tags were already searchable - the relevance search ranks them just after the title -
    /// but there was no way to ask for one without typing it and getting everything else
    /// that mentions the word too.
    /// </remarks>
    public ObservableCollection<string> TagFilterItems { get; } = new();

    /// <summary>Localized items for the Platform filter combo.</summary>
    public ObservableCollection<string> PlatformFilterItems { get; } = new();

    /// <summary>Localized items for the Risk filter combo.</summary>
    public ObservableCollection<string> RiskFilterItems { get; } = new();

    /// <summary>
    /// Filtered / sorted / grouped view over <see cref="AllEntries"/>. Bound
    /// to the action <c>ListView</c> by <see cref="ActionsView"/> getter.
    /// </summary>
    public ICollectionView? ActionsView => _actionsView;

    /// <summary>True when the search box contains any text (drives clear-button visibility).</summary>
    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);

    /// <summary>True when <see cref="ValidationError"/> is non-empty.</summary>
    public bool HasValidationError => !string.IsNullOrEmpty(ValidationError);

    /// <summary>
    /// True when the Send button should be interactive: the generated command
    /// is valid AND the owning session tab currently contains an injectable
    /// terminal (probed via <see cref="CanSendToTerminalProbe"/>). Visibility is
    /// a separate, coarser gate (see <see cref="IsSendVisible"/>): a visible but
    /// disabled button can still explain itself through <see cref="SendTooltip"/>.
    /// </summary>
    public bool IsSendEnabled => IsCommandValid && HasTerminalSink;

    /// <summary>
    /// True when the tab holds a terminal that Send and Insert can reach. Decides which of Copy
    /// and Send carries the primary style: without a terminal, Copy is the only button that can
    /// work, and a filled Send that cannot run drew the eye away from it.
    /// </summary>
    public bool HasTerminalSink => CanSendToTerminalProbe?.Invoke() ?? false;

    /// <summary>
    /// Tooltip for the Send button. When the button is enabled it returns the
    /// normal "Send to terminal" hint; when disabled it explains why - either
    /// the command is not ready, or there is no injectable terminal in this tab.
    /// </summary>
    public string SendTooltip
    {
        get
        {
            if (!IsCommandValid)
            {
                return LocalizeKey("ToolCmdLibSendTooltipInvalid");
            }
            if (!(CanSendToTerminalProbe?.Invoke() ?? false))
            {
                return LocalizeKey("ToolCmdLibSendTooltipNoTerminal");
            }
            return LocalizeKey("ToolCmdLibSendTooltipReady");
        }
    }

    /// <summary>
    /// True when an inline "copy and paste manually" hint should be shown: the
    /// tool is attached to a session and the command is ready to send, but the
    /// tab has no injectable terminal sink (probed via
    /// <see cref="CanSendToTerminalProbe"/>). This is the RDP/VNC/Citrix/SFTP/FTP
    /// case where Send is disabled and Copy is the user's path forward. Hidden
    /// for standalone tabs, invalid commands, or when a terminal sink is present.
    /// </summary>
    public bool ShowCopyHint
        => IsSendVisible && IsCommandValid && !(CanSendToTerminalProbe?.Invoke() ?? false);

    /// <summary>True when the selected action can be edited or deleted.</summary>
    public bool CanEditSelected => IsSelectedActionEditable;

    /// <summary>True when the current selection carries at least one tag.</summary>
    public bool HasSelectedTags => !string.IsNullOrEmpty(SelectedActionTags);

    /// <summary>True when the current selection exposes notes text.</summary>
    public bool HasSelectedNotes => !string.IsNullOrEmpty(SelectedActionNotes);

    /// <summary>
    /// True when at least one of notes / examples / links has content,
    /// driving the detail panel's collapsed state.
    /// </summary>
    public bool HasDetailContent
        => HasSelectedNotes
        || HasSelectedTags
        || SelectedActionExamples.Count > 0
        || SelectedActionLinks.Count > 0;

    /// <summary>Resource key of the brush used for the favorite filter toggle.</summary>
    public string FavoritesFilterBrushKey
        => FavoritesFilterActive ? "WarningTextBrush" : "TextSecondaryBrush";

    /// <summary>Localized "X of Y results" counter shown under the filter bar.</summary>
    public string ResultCountText
    {
        get
        {
            return FormatResultCount(VisibleCount);
        }
    }

    /// <summary>True when the "no results for current filters" placeholder should show.</summary>
    public bool IsNoResultsVisible
    {
        get
        {
            return VisibleCount == 0 && HasActiveFilters;
        }
    }

    /// <summary>
    /// Number of entries the filtered view currently renders.
    /// </summary>
    /// <remarks>
    /// <c>ListCollectionView</c> maintains this itself; enumerating the view to count it
    /// walked every entry, and both callers below run on every filter change.
    /// </remarks>
    private int VisibleCount => _actionsView?.Count ?? _allEntries.Count;

    /// <summary>True when the "empty library" placeholder should show.</summary>
    public bool IsEmptyStateVisible => _allEntries.Count == 0 || !IsReady;

    /// <summary>The currently selected action, or null when none is selected.</summary>
    public ActionModel? SelectedAction => _selectedAction;

    /// <summary>The active template (Windows or Linux), or null when none is selected.</summary>
    public CommandTemplate? ActiveTemplate => _activeTemplate;

    /// <summary>
    /// True when a non-empty search term is currently filtering the action list.
    /// Used by the view to decide whether to apply ranked-relevance sort.
    /// </summary>
    public bool HasActiveSearch => _searchRanks is not null;

    /// <summary>
    /// The handler invoked when the user clicks "Send" - populated by the
    /// view from <see cref="Heimdall.Core.Models.ToolContext.SendCommandAction"/>.
    /// When null, the Send button is hidden.
    /// </summary>
    public Action<string>? SendCommandHandler
    {
        get => _sendCommandHandler;
        set
        {
            _sendCommandHandler = value;
            IsSendVisible = value is not null;
        }
    }
    private Action<string>? _sendCommandHandler;

    /// <summary>
    /// The handler invoked by Insert, populated by the view from
    /// <see cref="Heimdall.Core.Models.ToolContext.InsertTextAction"/>: it types the command at
    /// the session's prompt without submitting it. When null, the Insert button is hidden.
    /// </summary>
    public Action<string>? InsertTextHandler
    {
        get => _insertTextHandler;
        set
        {
            _insertTextHandler = value;
            OnPropertyChanged(nameof(IsInsertVisible));
        }
    }
    private Action<string>? _insertTextHandler;

    /// <summary>True when an <see cref="InsertTextHandler"/> is wired, which shows the Insert button.</summary>
    public bool IsInsertVisible => _insertTextHandler is not null;

    /// <summary>
    /// Probe installed by the view from
    /// <see cref="Heimdall.Core.Models.ToolContext.CanSendToTerminal"/>. Answers
    /// "does this session tab currently contain an injectable terminal sink?".
    /// The probe result is not observable, so the consumers (<see cref="IsSendEnabled"/>,
    /// <see cref="SendTooltip"/>) are re-evaluated via <see cref="RefreshSendState"/>
    /// whenever the probe is wired or the view becomes visible again.
    /// </summary>
    public Func<bool>? CanSendToTerminalProbe
    {
        get => _canSendToTerminalProbe;
        set
        {
            _canSendToTerminalProbe = value;
            RefreshSendState();
        }
    }
    private Func<bool>? _canSendToTerminalProbe;

    /// <summary>
    /// Re-evaluates the probe-dependent Send properties (<see cref="IsSendEnabled"/>,
    /// <see cref="SendTooltip"/>, and <see cref="ShowCopyHint"/>). Pure aside from
    /// raising change notifications; safe to call whenever the available terminal
    /// sink may have changed (e.g. split layout or pane focus changes, or the view
    /// re-shows).
    /// </summary>
    public void RefreshSendState()
    {
        OnPropertyChanged(nameof(HasTerminalSink));
        OnPropertyChanged(nameof(IsSendEnabled));
        SendCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SendTooltip));
        OnPropertyChanged(nameof(ShowCopyHint));
        RefreshRunbookRunSendState();
    }

    /// <summary>
    /// Callback installed by the view to write text to the system clipboard.
    /// Returns <c>true</c> when the write succeeded, <c>false</c> when the
    /// clipboard was unavailable. Keeps WPF references out of the VM so it
    /// remains testable.
    /// </summary>
    public Func<string, bool>? SetClipboardText { get; set; }

    /// <summary>Feedback target for the generator's Copy button.</summary>
    public const string CopyTarget = "copy";

    /// <summary>Feedback target for the generator's Send button.</summary>
    public const string SendTarget = "send";

    /// <summary>Feedback target for the generator's Insert button.</summary>
    public const string InsertTarget = "insert";

    /// <summary>Feedback target for copying an example row's command.</summary>
    public const string CopyExampleTarget = "example";

    /// <summary>
    /// Callback installed by the view to flash a transient "copied" animation on a named
    /// button. The target is one of <see cref="CopyTarget"/>, <see cref="SendTarget"/> or
    /// <see cref="CopyExampleTarget"/>. Optional.
    /// </summary>
    /// <remarks>
    /// The names are constants rather than literals because the producer here and the
    /// consumer in the view's code-behind are two copies of one decision: an "example"
    /// emitted here with no matching arm there produced no feedback and no error, which
    /// is exactly how that gesture shipped silent. The history panel does not use this
    /// callback at all - it has its own banner, driven by
    /// <see cref="IsHistoryCopyFeedbackVisible"/>.
    /// </remarks>
    public Action<string>? ShowCopyFeedback { get; set; }

    /// <summary>
    /// Async callback the view installs to display the Add/Edit dialog.
    /// Returns a populated dialog VM when the user saved, null otherwise.
    /// </summary>
    public Func<Dialogs.CommandActionDialogViewModel, Task<bool>>? ShowActionDialogAsync { get; set; }

    /// <summary>
    /// Callback the view installs to show a "Save File" dialog. Returns the
    /// chosen path or null when cancelled.
    /// </summary>
    public Func<string, string, string?>? ShowSaveFileDialog { get; set; }

    /// <summary>
    /// Callback the view installs to show an "Open File" dialog. Returns the
    /// chosen path or null when cancelled.
    /// </summary>
    public Func<string, string?>? ShowOpenFileDialog { get; set; }

    /// <summary>
    /// True when the view can be closed without losing in-flight work.
    /// Wired from <see cref="Heimdall.Core.Models.IToolView.CanClose"/>.
    /// </summary>
    public bool CanClose => !IsBusy && !IsSyncing;

    /// <summary>
    /// True when no library-wide operation is already running, and therefore when a new
    /// one may start.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Add / edit / delete / import / export all share one <see cref="IsBusy"/> flag and
    /// one shared envelope, and Git sync reloads the whole library underneath them. Two
    /// overlapping runs corrupt that shared state in a way no individual operation can
    /// detect: the first to finish clears <see cref="IsBusy"/> for both, so the busy
    /// indicator stops while work is still in flight, and two imports merge into the
    /// same store concurrently.
    /// </para>
    /// <para>
    /// This is the same condition as <see cref="CanClose"/> but a distinct decision -
    /// one answers "may this tab go away", the other "may another operation start" -
    /// so they are named separately even though they read alike today.
    /// </para>
    /// </remarks>
    public bool IsLibraryIdle => !IsBusy && !IsSyncing;

    /// <summary>
    /// The negation of <see cref="IsLibraryIdle"/>, for the surfaces that show something
    /// while work is in flight rather than hiding something.
    /// </summary>
    /// <remarks>
    /// Declared as the negation rather than as its own expression so the progress bar and
    /// the command gate cannot drift apart: one predicate, read from both directions.
    /// </remarks>
    public bool IsOperationRunning => !IsLibraryIdle;

    /// <summary>
    /// Tooltip for the Copy button. It stays visible while disabled, so it has to say why
    /// rather than leaving the user with a dead control and no reason.
    /// </summary>
    public string CopyTooltip => IsCommandValid
        ? LocalizeKey("ToolCmdLibBtnCopy")
        : LocalizeKey("ToolCmdLibSendTooltipInvalid");

    /// <summary>
    /// Re-evaluates every command gated on <see cref="IsLibraryIdle"/>.
    /// </summary>
    private void NotifyLibraryOperationCommands()
    {
        OnPropertyChanged(nameof(IsLibraryIdle));
        OnPropertyChanged(nameof(IsOperationRunning));
        OnPropertyChanged(nameof(CanDuplicateSelected));
        DuplicateSelectedCommand.NotifyCanExecuteChanged();
        AddActionCommand.NotifyCanExecuteChanged();
        EditSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        SyncCommand.NotifyCanExecuteChanged();
        NotifyRunbookCommands();
    }

    // ── Partial property-change hooks ─────────────────────────────

    /// <summary>Regenerates the command output whenever any parameter value changes.</summary>
    private void OnParameterValueChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommandLibraryParameterEntry.Value))
        {
            _parametersTouched = true;
            RegenerateCommand();
        }
    }

    partial void OnCategoryFilterIndexChanged(int value) => RefreshActionsView();
    partial void OnTagFilterIndexChanged(int value) => RefreshActionsView();
    partial void OnPlatformFilterIndexChanged(int value) => RefreshActionsView();
    partial void OnRiskFilterIndexChanged(int value) => RefreshActionsView();
    partial void OnFavoritesFilterActiveChanged(bool value) => RefreshActionsView();

    partial void OnSearchTextChanged(string value)
    {
        if (_reloadsInFlight > 0 && !_reloadWritesSearch)
        {
            _reloadSearchText = value;
        }

        if (_loadingSelection) return;
        _ = ApplySearchAsync(value);
    }

    partial void OnSelectedEntryChanged(CommandLibraryActionEntry? value)
    {
        DuplicateSelectedCommand.NotifyCanExecuteChanged();

        if (_reloadsInFlight > 0 && !_reloadWritesSelection && !_rebuildingEntries)
        {
            _reloadPickMade = true;
            _reloadPickedActionId = value?.Source.Id;
        }

        if (_loadingSelection) return;
        SelectAction(value);
    }

    partial void OnIsSyncingChanged(bool value)
    {
        CancelSyncCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClose));
        NotifyLibraryOperationCommands();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanClose));
        NotifyLibraryOperationCommands();
    }

    partial void OnUseWindowsTemplateChanged(bool value)
    {
        if (_loadingSelection) return;
        SelectTemplatePlatform(value);
    }

    partial void OnIsSelectedActionEditableChanged(bool value)
        => OnPropertyChanged(nameof(CanEditSelected));

    /// <summary>
    /// Refreshes <see cref="ActionsView"/> and pushes derived visibility flags.
    /// Called whenever a filter index or the favorites toggle changes.
    /// </summary>
    public void RefreshActionsView()
    {
        _actionsView?.Refresh();
        OnPropertyChanged(nameof(ResultCountText));
        OnPropertyChanged(nameof(IsNoResultsVisible));
        OnPropertyChanged(nameof(IsEmptyStateVisible));
    }

    // ── Initialization ────────────────────────────────────────────

    /// <summary>
    /// Loads the command library from the database, refreshes the categories,
    /// and prepares the long-lived session scope. Safe to call repeatedly:
    /// the existing scope is disposed first.
    /// </summary>
    /// <param name="targetHost">
    /// Optional host string from the originating server tab; used to prefill
    /// host-typed parameters when a template is selected.
    /// </param>
    /// <param name="initialActionId">
    /// Optional action id to preselect once the library has loaded (used by the
    /// Command Palette "Open in Command Library" bridge). Unknown ids are ignored.
    /// </param>
    /// <param name="username">
    /// Optional user name the originating session authenticates with; used to prefill
    /// user-named parameters when a template is selected.
    /// </param>
    /// <param name="capturedCommand">
    /// Optional command captured from a terminal: once the library has loaded, the editor for a
    /// new action opens prefilled with it (see <see cref="PrefillNewActionAsync"/>).
    /// </param>
    public async Task InitializeAsync(
        string? targetHost,
        string? initialActionId = null,
        string? username = null,
        CapturedCommand? capturedCommand = null)
    {
        _targetHost = string.IsNullOrWhiteSpace(targetHost) ? null : targetHost.Trim();
        _username = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
        OnPropertyChanged(nameof(HasTargetHost));
        EmptyStateMessage = LocalizeKey("ToolCmdLibStatusLoading");
        HelpContentText = LocalizeKey("ToolHelpCMDLIB").Replace("\\n", "\n");

        PopulateStaticFilterItems();

        if (IsLibraryUnavailable)
        {
            EmptyStateMessage = LocalizeKey(CommandLibraryState.UnavailableMessageKey);
            if (capturedCommand is not null)
            {
                await PrefillNewActionAsync(capturedCommand);
            }

            return;
        }

        try
        {
            _sessionScope?.Dispose();
            _sessionScope = _serviceProvider.CreateScope();
            var sp = _sessionScope.ServiceProvider;
            _searchService = sp.GetRequiredService<ISearchService>();
            _commandGenerator = sp.GetRequiredService<ICommandGeneratorService>();

            var actionService = sp.GetRequiredService<IActionService>();
            var favoritesService = sp.GetRequiredService<IFavoritesService>();

            var favorites = await favoritesService.GetAllFavoritesAsync();
            _favoriteIds = new HashSet<string>(
                favorites.Select(f => f.ActionId), StringComparer.Ordinal);

            var actions = (await actionService.GetAllActionsAsync()).ToList();
            var culture = _localizer?.CurrentLocale;

            ResetParameterSubscriptions();
            // A list bound to the entries drops its selection when they are cleared and pushes a
            // null back; that null is the rebuild's, not the operator's.
            _rebuildingEntries = true;
            try
            {
                _allEntries.Clear();
                foreach (var action in actions)
                {
                    // The row shows the operator's language; edits start from the stored pivot.
                    _allEntries.Add(new CommandLibraryActionEntry(
                        ActionLocalizer.Localize(action, culture),
                        this,
                        action));
                }
            }
            finally
            {
                _rebuildingEntries = false;
            }

            _categoryList = actions
                .Select(a => a.Category)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal)
                .ToList();

            _tagList = actions
                .SelectMany(a => a.Tags ?? [])
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                .ToList();

            PopulateCategoryFilterItems();
            PopulateTagFilterItems();

            if (_actionsView is null)
            {
                _actionsView = new ListCollectionView(_allEntries)
                {
                    Filter = obj => obj is CommandLibraryActionEntry e && ShouldShowAction(e)
                };
                ConfigureDefaultGrouping();
                OnPropertyChanged(nameof(ActionsView));
            }
            else
            {
                _actionsView.Refresh();
            }

            EmptyStateMessage = _allEntries.Count == 0
                ? LocalizeKey("ToolCmdLibEmptyLibrary")
                : string.Empty;

            IsReady = true;
            LibraryReloaded?.Invoke();
            OnPropertyChanged(nameof(ResultCountText));
            OnPropertyChanged(nameof(IsNoResultsVisible));
            OnPropertyChanged(nameof(IsEmptyStateVisible));

            SelectActionById(initialActionId);
        }
        catch (Exception ex)
        {
            var fmt = LocalizeKey("ToolCmdLibStatusError");
            EmptyStateMessage = fmt.Contains("{0}", StringComparison.Ordinal)
                ? string.Format(fmt, ex.Message)
                : ex.Message;
            Heimdall.Core.Logging.FileLogger.Warn(
                "[CommandLibrary] Failed to load actions", ex);
            return;
        }

        // Outside the load's try: a failure while saving the capture is reported by the save
        // itself, and must not be mistaken for a library that failed to load.
        if (capturedCommand is not null)
        {
            await PrefillNewActionAsync(capturedCommand);
        }
    }

    /// <summary>
    /// Rebuilds the platform and risk filter combo items from the current locale
    /// strings, restoring the selected index afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This runs on every reload, which means after every add, edit, delete, import and
    /// Git sync. Both collections are bound as <c>ItemsSource</c> with a two-way
    /// <c>SelectedIndex</c>, so clearing them makes the <c>Selector</c> drop its
    /// selection and write -1 back here. Restoring the index is therefore not a
    /// nicety: without it the two combos come back blank and their filters are
    /// silently switched off. Measured, not assumed - see
    /// <c>CommandLibraryFilterPersistenceTests</c>.
    /// </para>
    /// <para>
    /// The item counts are fixed, so the restore is a plain re-assignment; the category
    /// combo in <see cref="PopulateCategoryFilterItems"/> has to clamp instead, because
    /// its length follows the data.
    /// </para>
    /// </remarks>
    private void PopulateStaticFilterItems()
    {
        var previousPlatform = PlatformFilterIndex;
        var previousRisk = RiskFilterIndex;

        PlatformFilterItems.Clear();
        PlatformFilterItems.Add(LocalizeKey("ToolCmdLibFilterPlatformAll"));
        PlatformFilterItems.Add(LocalizeKey("ToolCmdLibPlatformWindows"));
        PlatformFilterItems.Add(LocalizeKey("ToolCmdLibPlatformLinux"));

        RiskFilterItems.Clear();
        RiskFilterItems.Add(LocalizeKey("ToolCmdLibFilterRiskAll"));
        RiskFilterItems.Add(LocalizeKey("ToolCmdLibRiskInfo"));
        RiskFilterItems.Add(LocalizeKey("ToolCmdLibRiskRun"));
        RiskFilterItems.Add(LocalizeKey("ToolCmdLibRiskDangerous"));

        PlatformFilterIndex = ClampFilterIndex(previousPlatform, PlatformFilterItems.Count);
        RiskFilterIndex = ClampFilterIndex(previousRisk, RiskFilterItems.Count);
    }

    /// <summary>
    /// Brings a filter index back into range after its item collection was rebuilt,
    /// mapping the "no selection" value the <c>Selector</c> writes back to "All".
    /// </summary>
    private static int ClampFilterIndex(int index, int itemCount)
        => index < 0 ? 0 : Math.Min(index, itemCount - 1);

    /// <summary>
    /// Rebuilds the category combo items after a library reload, preserving
    /// the caller-chosen index when possible.
    /// </summary>
    private void PopulateCategoryFilterItems()
    {
        var previous = CategoryFilterIndex;
        CategoryFilterItems.Clear();
        CategoryFilterItems.Add(LocalizeKey("ToolCmdLibFilterCategoryAll"));

        // Shown by label, filtered by key: the index maps back into _categoryList.
        foreach (var cat in _categoryList)
        {
            CategoryFilterItems.Add(CommandPresentationResolver.ResolveCategoryLabel(cat, LocalizeKey));
        }
        CategoryFilterIndex = ClampFilterIndex(previous, CategoryFilterItems.Count);
    }

    /// <summary>
    /// Rebuilds the tag combo after a load, restoring the selected index.
    /// </summary>
    /// <remarks>
    /// Clamped like the others: the list length follows the data, so a tag that was
    /// selected and then disappeared from every action falls back to "All" rather than
    /// leaving the combo pointing past its end.
    /// </remarks>
    private void PopulateTagFilterItems()
    {
        var previous = TagFilterIndex;
        TagFilterItems.Clear();
        TagFilterItems.Add(LocalizeKey("ToolCmdLibFilterTagAll"));
        foreach (var tag in _tagList)
        {
            TagFilterItems.Add(tag);
        }

        TagFilterIndex = ClampFilterIndex(previous, TagFilterItems.Count);
    }

    /// <summary>
    /// Applies the default category grouping to <see cref="ActionsView"/>
    /// and clears any search-rank sort descriptions.
    /// </summary>
    private void ConfigureDefaultGrouping()
    {
        if (_actionsView is null) return;
        _actionsView.SortDescriptions.Clear();
        _actionsView.GroupDescriptions.Clear();
        _actionsView.GroupDescriptions.Add(
            new PropertyGroupDescription(nameof(CommandLibraryActionEntry.CategoryLabel)));
    }

    /// <summary>
    /// Pre-seeds the platform filter from the originating session: the operating system its
    /// profile declares, or, when it declares none, the guess from the connection type
    /// (see <see cref="RemoteOsResolver"/>). Undetermined leaves the filter on All.
    /// The view calls this once after <see cref="InitializeAsync"/>.
    /// </summary>
    public void AutoSelectPlatform(string? connectionType, RemoteOs remoteOs = RemoteOs.Auto)
    {
        // Kept for the runbooks, whose action steps open on the session's platform whatever
        // the filter is later set to.
        _sessionPlatform = RemoteOsResolver.Resolve(remoteOs, connectionType);
        PlatformFilterIndex = _sessionPlatform switch
        {
            RemoteOs.Linux => PlatformFilterLinux,
            RemoteOs.Windows => PlatformFilterWindows,
            _ => PlatformFilterAll
        };
    }

    /// <summary>Index of "All" in <see cref="PlatformFilterItems"/>.</summary>
    internal const int PlatformFilterAll = 0;

    /// <summary>Index of "Windows" in <see cref="PlatformFilterItems"/>.</summary>
    internal const int PlatformFilterWindows = 1;

    /// <summary>Index of "Linux" in <see cref="PlatformFilterItems"/>.</summary>
    internal const int PlatformFilterLinux = 2;

    /// <summary>
    /// Reloads the entire library (used after CRUD and Git sync). Preserves
    /// the current filter state by re-applying the search after the reload.
    /// </summary>
    public Task ReloadAsync() => ReloadAsync(SelectedEntry?.Source.Id);

    /// <summary>
    /// Reloads the library and selects <paramref name="selectActionId"/> among the fresh
    /// entries, or nothing when it is null or no longer loaded.
    /// </summary>
    /// <remarks>
    /// The one path every reload goes through, so <see cref="SelectedEntry"/> never points at
    /// an entry from before the reload: the old row is dropped first and the selection is
    /// resolved again by action id, the way the capture path opens on a new action.
    /// <para>
    /// A reload empties the selection and the search text while it runs, so a second reload that
    /// starts meanwhile would read an empty state. The action id and the search text to restore
    /// are therefore kept in fields while any reload is in flight: a reload that starts during
    /// another one reuses them (an explicit id replaces the kept one), and only the reload that
    /// ends last restores the selection and clears the fields. Edits the reloads did not make
    /// themselves are recorded as they happen: a search typed or cleared meanwhile replaces the
    /// kept text, and an action the operator picks or deselects meanwhile replaces the kept id.
    /// A null that the entries' rebuild pushes through a bound list is not a deselection by the
    /// operator and is ignored.
    /// </para>
    /// </remarks>
    public async Task ReloadAsync(string? selectActionId)
    {
        BeginReload(selectActionId);
        string? restoreActionId = null;
        var restores = false;

        try
        {
            _reloadWritesSelection = true;
            try
            {
                SelectedEntry = null;
            }
            finally
            {
                _reloadWritesSelection = false;
            }

            ResetSelection();

            _reloadWritesSearch = true;
            try
            {
                ResetSearchState();
            }
            finally
            {
                _reloadWritesSearch = false;
            }

            await InitializeAsync(_targetHost, initialActionId: null, _username);

            // The search is applied in place: it writes SearchText itself, before its first wait.
            Task applySearch;
            _reloadWritesSearch = true;
            try
            {
                applySearch = ApplySearchAsync(_reloadSearchText);
            }
            finally
            {
                _reloadWritesSearch = false;
            }

            await applySearch;
        }
        finally
        {
            _reloadsInFlight--;
            if (_reloadsInFlight == 0)
            {
                restores = true;
                restoreActionId = _reloadPickMade ? _reloadPickedActionId : _reloadSelectActionId;
                _reloadSelectActionId = null;
                _reloadSearchText = string.Empty;
                _reloadPickMade = false;
                _reloadPickedActionId = null;
            }
        }

        if (!restores)
        {
            return;
        }

        // A deleted action is simply gone: no selection, and no "not found" warning in the log.
        var fresh = _allEntries.FirstOrDefault(
            entry => string.Equals(entry.Source.Id, restoreActionId, StringComparison.Ordinal));
        if (fresh is null)
        {
            SelectedEntry = null;
        }
        else if (!ReferenceEquals(SelectedEntry, fresh))
        {
            SelectedEntry = fresh;
        }
    }

    /// <summary>
    /// Records what a reload has to restore, unless another reload already holds it.
    /// </summary>
    private void BeginReload(string? selectActionId)
    {
        if (_reloadsInFlight == 0)
        {
            _reloadSelectActionId = selectActionId;
            _reloadSearchText = SearchText;
            _reloadPickMade = false;
            _reloadPickedActionId = null;
        }
        else if (!string.IsNullOrEmpty(selectActionId))
        {
            // An id a caller names outranks an earlier pick by hand.
            _reloadSelectActionId = selectActionId;
            _reloadPickMade = false;
            _reloadPickedActionId = null;
        }

        _reloadsInFlight++;
    }

    private int _reloadsInFlight;
    private string? _reloadSelectActionId;
    private string _reloadSearchText = string.Empty;

    // The operator's own pick (or deselection) made while a reload runs, and whether one was made.
    private bool _reloadPickMade;
    private string? _reloadPickedActionId;

    // True while a reload writes SelectedEntry or SearchText itself, and while the entries are
    // rebuilt (a bound list then pushes a null): those writes are not the operator's edits.
    private bool _reloadWritesSelection;
    private bool _reloadWritesSearch;
    private bool _rebuildingEntries;

    // ── Selection ─────────────────────────────────────────────────

    /// <summary>
    /// Updates VM state for a new action selection. Pass null to clear the
    /// selection and hide the generator panel.
    /// </summary>
    /// <returns>
    /// True if a generator was successfully prepared, false if the selection
    /// was cleared or no template was available.
    /// </returns>
    public bool SelectAction(CommandLibraryActionEntry? entry)
    {
        if (entry is null)
        {
            ResetSelection();
            return false;
        }

        _loadingSelection = true;
        try
        {
            _selectedAction = entry.Source;
            IsSelectedActionEditable = entry.Source.IsUserCreated;

            var hasWin = _selectedAction.WindowsCommandTemplate is not null;
            var hasLinux = _selectedAction.LinuxCommandTemplate is not null;
            HasMultipleTemplates = hasWin && hasLinux;

            _activeTemplate = PreferredTemplate(_selectedAction, PlatformFilterIndex);
            UseWindowsTemplate = hasWin
                && ReferenceEquals(_activeTemplate, _selectedAction.WindowsCommandTemplate);

            if (_activeTemplate is null)
            {
                ResetSelection();
                return false;
            }

            ApplyActiveTemplate();
            IsHistoryVisible = false;
            IsRunbooksVisible = false;
            IsGeneratorVisible = true;
        }
        finally
        {
            _loadingSelection = false;
        }
        return true;
    }

    /// <summary>
    /// The template an action opens on under a platform filter: Windows unless the filter is
    /// Linux, and whichever exists when the action carries only one.
    /// </summary>
    /// <remarks>
    /// Shared by <see cref="SelectAction"/> and the row's command preview, so the line a row
    /// shows is the command a click on it puts in the generator.
    /// </remarks>
    internal static CommandTemplate? PreferredTemplate(ActionModel action, int platformFilterIndex)
    {
        ArgumentNullException.ThrowIfNull(action);

        return platformFilterIndex != PlatformFilterLinux
            ? action.WindowsCommandTemplate ?? action.LinuxCommandTemplate
            : action.LinuxCommandTemplate ?? action.WindowsCommandTemplate;
    }

    /// <summary>
    /// One line of the command pattern a row's action would open on under the current platform
    /// filter, shortened the way the palette shortens its snippets.
    /// </summary>
    public string ResolveCommandPreview(ActionModel action)
        => CommandPreviewText.ToPreview(PreferredTemplate(action, PlatformFilterIndex)?.CommandPattern);

    /// <summary>
    /// Preselects the action with the given id (matching <see cref="ActionModel.Id"/>)
    /// by driving <see cref="SelectedEntry"/>, which triggers the normal selection
    /// and command-generation path. No-op when the id is null/empty; logs a Warning
    /// and leaves the current selection unchanged when no matching action is loaded.
    /// Used by the Command Palette "Open in Command Library" bridge, both on fresh
    /// open and when an already-open CMDLIB tab is reused.
    /// </summary>
    public void SelectActionById(string? actionId)
    {
        if (string.IsNullOrEmpty(actionId)) return;

        var entry = _allEntries.FirstOrDefault(
            e => string.Equals(e.Source.Id, actionId, StringComparison.Ordinal));
        if (entry is null)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[CommandLibrary] Preselect action not found: {actionId}");
            return;
        }

        SelectedEntry = entry;
    }

    /// <summary>
    /// Switches between Windows and Linux templates for the current selection.
    /// No-op when only one template is available.
    /// </summary>
    public void SelectTemplatePlatform(bool useWindows)
    {
        if (_selectedAction is null || !HasMultipleTemplates) return;

        _loadingSelection = true;
        try
        {
            UseWindowsTemplate = useWindows;
            _activeTemplate = useWindows
                ? _selectedAction.WindowsCommandTemplate
                : _selectedAction.LinuxCommandTemplate;

            if (_activeTemplate is not null)
            {
                ApplyActiveTemplate();
            }
        }
        finally
        {
            _loadingSelection = false;
        }
    }

    /// <summary>
    /// Recomputes <see cref="GeneratedCommand"/> from the current parameter
    /// values. Invoked automatically whenever a parameter's observable
    /// <see cref="CommandLibraryParameterEntry.Value"/> changes (via
    /// <see cref="OnParameterValueChanged"/>) and after a template is selected.
    /// </summary>
    public void RegenerateCommand()
    {
        if (_activeTemplate is null || _commandGenerator is null) return;

        _generatedFromExample = false;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in _parameters)
        {
            values[p.Name] = p.Value;
        }

        try
        {
            var valid = _commandGenerator.ValidateParameters(_activeTemplate, values, out var errors);
            if (valid && errors.Count == 0)
            {
                GeneratedCommand = _commandGenerator.GenerateCommand(_activeTemplate, values);
                ValidationError = string.Empty;
                IsCommandValid = true;
            }
            else
            {
                GeneratedCommand = _activeTemplate.CommandPattern;
                // The validator reports exactly one error per required field left empty and
                // checks nothing else on an empty value, so equal counts mean every error is a
                // missing value: silent until the first edit.
                int missingRequired = _parameters.Count(
                    static parameter => parameter.Required && string.IsNullOrWhiteSpace(parameter.Value));
                bool onlyUntouchedMissingValues = !_parametersTouched && errors.Count == missingRequired;
                ValidationError = onlyUntouchedMissingValues
                    ? string.Empty
                    : string.Join(
                        Environment.NewLine,
                        errors.Select(static error => $"- {error}"));
                IsCommandValid = false;
            }
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "[CommandLibrary] Generate failed", ex);
            GeneratedCommand = _activeTemplate.CommandPattern;
            ValidationError = string.Format(LocalizeKey("ToolCmdLibGenerateError"), ex.Message);
            IsCommandValid = false;
        }
    }

    /// <summary>
    /// Overwrites the generator output with a literal example command, marks
    /// it valid, and clears any prior validation error. Called by the
    /// <see cref="ApplyExample"/> relay command when the user clicks an
    /// example row in the detail panel.
    /// </summary>
    public void ApplyExampleText(string command)
    {
        GeneratedCommand = command;
        ValidationError = string.Empty;
        IsCommandValid = true;
        _generatedFromExample = true;
    }

    private void ApplyActiveTemplate()
    {
        if (_activeTemplate is null) return;

        ActiveTemplateName = _activeTemplate.Name;
        _parametersTouched = false;

        ResetParameterSubscriptions();
        _parameters.Clear();
        foreach (var p in _activeTemplate.Parameters)
        {
            var entry = new CommandLibraryParameterEntry
            {
                Name = p.Name,
                Label = p.Label,
                Value = GetInitialParameterValue(p),
                Required = p.Required,
                Description = p.Description,
                Type = p.Type ?? "string",
                AllowedValues = p.IsChoice ? [.. p.AllowedValues!] : []
            };
            entry.PropertyChanged += OnParameterValueChanged;
            _parameters.Add(entry);
        }

        RefreshDetailPanels();
        RegenerateCommand();

        // The terminals a broadcast offers depend on the template's platform, so an open panel is
        // re-read when the template changes rather than left describing the previous one.
        if (IsBroadcastPanelOpen)
        {
            RefreshBroadcastTargets();
        }
    }

    /// <summary>
    /// Rebuilds the observable notes / examples / links collections for the
    /// current selection so the detail panel reflects the active template.
    /// </summary>
    private void RefreshDetailPanels()
    {
        var action = _selectedAction;
        var template = _activeTemplate;

        SelectedActionNotes = action is null || string.IsNullOrWhiteSpace(action.Notes)
            ? string.Empty
            : action.Notes!.Trim();

        // Hash-prefixed, the way the notes tool already renders its own tags, so the two
        // surfaces read alike rather than each inventing a style.
        var tags = (action?.Tags ?? [])
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => "#" + tag.Trim())
            .ToList();
        SelectedActionTags = string.Join("   ", tags);

        SelectedActionExamples.Clear();
        if (action is not null)
        {
            var examples = (template?.Platform == TwinShell.Core.Enums.Platform.Windows
                ? action.WindowsExamples
                : action.LinuxExamples) ?? [];
            if (examples.Count == 0)
            {
                examples = action.Examples ?? [];
            }
            foreach (var ex in examples)
            {
                SelectedActionExamples.Add(ex);
            }
        }

        SelectedActionLinks.Clear();
        if (action is not null)
        {
            foreach (var link in action.Links ?? [])
            {
                SelectedActionLinks.Add(link);
            }
        }

        OnPropertyChanged(nameof(HasDetailContent));
    }

    private void ResetParameterSubscriptions()
    {
        foreach (var p in _parameters)
        {
            p.PropertyChanged -= OnParameterValueChanged;
        }
    }

    private void ResetSelection()
    {
        ResetParameterSubscriptions();
        _selectedAction = null;
        _activeTemplate = null;
        _parameters.Clear();
        IsGeneratorVisible = false;
        HasMultipleTemplates = false;
        IsSelectedActionEditable = false;
        ActiveTemplateName = string.Empty;
        GeneratedCommand = string.Empty;
        ValidationError = string.Empty;
        IsCommandValid = false;
        _generatedFromExample = false;

        SelectedActionNotes = string.Empty;
        SelectedActionTags = string.Empty;
        SelectedActionExamples.Clear();
        SelectedActionLinks.Clear();
        OnPropertyChanged(nameof(HasDetailContent));
    }

    private string GetInitialParameterValue(TemplateParameter parameter)
    {
        if (!string.IsNullOrWhiteSpace(_targetHost) && CanPrefillTargetHost(parameter, _targetHost!))
        {
            return _targetHost!;
        }
        if (!string.IsNullOrWhiteSpace(_username) && IsUserParameter(parameter.Name))
        {
            return _username!;
        }
        return parameter.DefaultValue ?? string.Empty;
    }

    /// <summary>
    /// True for a parameter that names the account a command acts as, which the session's own
    /// user name can fill. Matched on the name alone, like <see cref="IsHostParameter"/>: no
    /// parameter type says "user".
    /// </summary>
    internal static bool IsUserParameter(string name)
        => SessionPrefillNames.IsUser(name);

    private static bool CanPrefillTargetHost(TemplateParameter parameter, string targetHost)
    {
        if (string.Equals(parameter.Type, "ipaddress", StringComparison.OrdinalIgnoreCase))
        {
            return IPAddress.TryParse(targetHost, out _);
        }
        return IsHostParameter(parameter.Name, parameter.Type);
    }

    internal static bool IsHostParameter(string name, string? type)
        => SessionPrefillNames.IsHost(name, type);

    // ── Helpers exposed to the entry display models ───────────────

    /// <summary>True when the given action is currently marked as a favorite.</summary>
    public bool IsFavorite(string actionId) => _favoriteIds.Contains(actionId);

    /// <summary>
    /// Search rank for the given action ID (lower = more relevant), or
    /// <see cref="int.MaxValue"/> when no search is active.
    /// </summary>
    public int GetSearchRank(string actionId)
    {
        if (_searchRanks is null) return int.MaxValue;
        return _searchRanks.TryGetValue(actionId, out var rank) ? rank : int.MaxValue;
    }

    /// <summary>Resolves a localization key against the injected localizer.</summary>
    public string LocalizeKey(string key) => _localizer[key];

    // ── Disposal ──────────────────────────────────────────────────

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_localizer is not null)
        {
            _localizer.LocaleChanged -= OnLocaleChanged;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;

        ResetParameterSubscriptions();

        if (_historyCopyTimer is not null)
        {
            _historyCopyTimer.Stop();
            _historyCopyTimer = null;
        }

        EndActiveRun();
        ReleaseViewHandlers();

        _sessionScope?.Dispose();
        _sessionScope = null;
        _searchService = null;
        _commandGenerator = null;
    }

    /// <summary>
    /// Ends a runbook run still on screen. A run is stepped by the operator, so there is no task
    /// to cancel: what must stop is its link back to this library (the Stop subscription) and the
    /// library's hold on it, so a step cannot reach a terminal handler of a closed tab.
    /// </summary>
    private void EndActiveRun()
    {
        if (ActiveRun is null)
        {
            return;
        }

        ActiveRun.StopRequested -= OnRunbookStopRequested;
        ActiveRun = null;
    }

    /// <summary>
    /// Drops every callback the view installed. They close over the view, and through it over the
    /// tab's session; a disposed library that kept them would keep all of that reachable for as
    /// long as anything held the library. The backing fields are cleared directly: the setters
    /// raise change notifications, which a disposed library has no business doing.
    /// </summary>
    private void ReleaseViewHandlers()
    {
        _sendCommandHandler = null;
        _insertTextHandler = null;
        _canSendToTerminalProbe = null;
        CommandBroadcaster = null;
        ShowActionDialogAsync = null;
        ShowRunbookDialogAsync = null;
        ShowSaveFileDialog = null;
        ShowOpenFileDialog = null;
        SetClipboardText = null;
        ShowCopyFeedback = null;
        LibraryReloaded = null;
    }
}
