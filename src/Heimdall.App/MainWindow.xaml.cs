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

using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Theming;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Onboarding;
using Heimdall.App.ViewModels.Shell;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.Rdp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;

namespace Heimdall.App;

/// <summary>
/// Main application window. All logic lives in <see cref="MainViewModel"/>.
/// Code-behind is limited to keyboard shortcut routing, TreeView interaction, and window lifecycle.
/// </summary>
public partial class MainWindow : Window, IContextMenuCallbacks, ISessionTabContextCallbacks
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hWnd);

    /// <summary>
    /// Centralized tool registry - injected from the ViewModel. Replaces the former
    /// static <c>ToolTypeDefinitions</c> and <c>NetworkTools</c> arrays.
    /// </summary>
    private ToolRegistry ToolRegistry => ((MainViewModel)DataContext).ToolRegistry;

    private readonly TreeInteractionState _treeState = new();
    private readonly TabInteractionState _tabState = new();
    private readonly Services.HeimdallThemeService _themeService;
    private readonly ContextMenuFactory _contextMenuFactory;
    private readonly SessionTabContextMenuFactory _sessionTabContextMenuFactory;
    private readonly ISessionWindowService _sessionWindowService;

    /// <summary>Cancels the startup update work when the window closes.</summary>
    private readonly CancellationTokenSource _startupUpdateCts = new();
    private readonly FileShareService _fileShareService;
    private readonly KeyboardShortcutService _keyboardShortcutService;
    private readonly IForegroundWatchService _foregroundWatchService;
    private readonly IToolContextProvider _toolContext;
    private readonly CredentialProviderPresetService _credentialProviderPresetService;
    private readonly CommandLibrarySettingsService _commandLibrarySettingsService;
    private readonly ExternalToolSettingsService _externalToolSettingsService;
    private readonly ExternalToolLaunchService _externalToolLaunchService;
    private readonly IDialogService _dialogService;
    private readonly NetworkScannerService _networkScannerService;
    private readonly IAppVersionProvider _appVersionProvider;
    private readonly WindowUIState _uiState = new();
    private object? _lastKeyEventSource;
    private readonly ToolsTabPopulationService _toolsTabPopulation;
    private bool _closeConfirmed;

    /// <summary>Set once the update install has persisted the state before its shutdown.</summary>
    private bool _shutdownStatePersistenceStarted;
    private bool _closeInProgress;
    private bool _suppressSidebarLaunch;

    // Set while a click or Enter selects a leaf again, so that the keyboard test lets it open.
    private bool _sidebarLaunchRequested;
    private DispatcherTimer? _rdpImportDragLeaveTimer;
    private bool _suppressFileShareStartDialog;
    private const string TftpProtocolName = "TFTP";
    private const string FileShareStartFailedStatusKey = "ToolsSharingStartFailedStatus";
    private bool _settingsRuntimeBridgeInitialized;
    private OnboardingFlowViewModel? _onboardingVm;
    private bool _threadPreprocessMessageHooked;

    public FileShareService FileShareService => _fileShareService;

    private void OnTrustedHostKeysSorting(object sender, DataGridSortingEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || string.IsNullOrWhiteSpace(e.Column.SortMemberPath))
        {
            return;
        }

        e.Handled = true;
        viewModel.Settings.TrustedHostKeys.SortByCommand.Execute(e.Column.SortMemberPath);

        if (sender is System.Windows.Controls.DataGrid grid)
        {
            foreach (var column in grid.Columns)
            {
                column.SortDirection = null;
            }
        }

        e.Column.SortDirection = viewModel.Settings.TrustedHostKeys.SortAscending
            ? ListSortDirection.Ascending
            : ListSortDirection.Descending;
    }

    // Stored delegate references so the long-lived service/ViewModel events
    // wired in the constructor can be unsubscribed in OnClosed. Without this,
    // the captured-`this` lambdas would keep the window alive past Close().
    private System.ComponentModel.PropertyChangedEventHandler? _connectionPropertyChangedHandler;
    private System.ComponentModel.PropertyChangedEventHandler? _serverListPropertyChangedHandler;
    private System.ComponentModel.PropertyChangedEventHandler? _settingsPropertyChangedHandler;
    private Action<bool>? _fileShareTftpSavedHandler;
    private Action? _settingsLoadedHandler;
    private Action? _credentialProviderUnlockSecretResetHandler;
    private Action<string>? _invalidFieldFocusHandler;
    private Action<string>? _settingNavigationHandler;
    private System.ComponentModel.PropertyChangedEventHandler? _selectedExternalToolPropertyChangedHandler;
    private Action? _externalToolsChangedHandler;
    private Action? _toolAvailabilityChangedHandler;
    private Action? _recipeToolsChangedHandler;
    private Action<string>? _localeChangedHandler;
    private ExternalToolItemViewModel? _trackedExternalToolForPreview;

    public MainWindow(
        MainViewModel viewModel,
        Services.HeimdallThemeService themeService,
        ContextMenuFactory contextMenuFactory,
        SessionTabContextMenuFactory sessionTabContextMenuFactory,
        ISessionWindowService sessionWindowService,
        ToolsTabPopulationService toolsTabPopulation,
        FileShareService fileShareService,
        KeyboardShortcutService keyboardShortcutService,
        IForegroundWatchService foregroundWatchService,
        IToolContextProvider toolContext,
        CredentialProviderPresetService credentialProviderPresetService,
        CommandLibrarySettingsService commandLibrarySettingsService,
        ExternalToolSettingsService externalToolSettingsService,
        ExternalToolLaunchService externalToolLaunchService,
        NetworkScannerService networkScannerService,
        IDialogService dialogService,
        IAppVersionProvider appVersionProvider)
    {
        _fileShareService = fileShareService;
        _foregroundWatchService = foregroundWatchService;
        _toolContext = toolContext;
        _credentialProviderPresetService = credentialProviderPresetService;
        _commandLibrarySettingsService = commandLibrarySettingsService;
        _externalToolSettingsService = externalToolSettingsService;
        _externalToolLaunchService = externalToolLaunchService;
        _networkScannerService = networkScannerService;
        _dialogService = dialogService;
        _appVersionProvider = appVersionProvider;
        InitializeComponent();
        WindowThemeHelper.ApplyCurrentTheme(this);
        DataContext = viewModel;
        viewModel.CommandPalette.SetClipboardText = SetClipboardSafely;
        _themeService = themeService;
        _contextMenuFactory = contextMenuFactory;
        _sessionTabContextMenuFactory = sessionTabContextMenuFactory;
        _sessionWindowService = sessionWindowService;
        _sessionWindowService.SplitPaletteRequested += OnSplitPaletteRequested;
        _toolsTabPopulation = toolsTabPopulation;
        _keyboardShortcutService = keyboardShortcutService;
        RegisterKeyboardShortcuts();
        _foregroundWatchService.ForegroundChanged += OnForegroundChangedOutsideProcess;
        _fileShareService.SharingStarted += OnFileShareSharingStarted;
        _fileShareService.SharingStopped += OnFileShareSharingStopped;
        _fileShareService.FileServed += OnFileShareFileServed;
        _themeService.ThemeChanged += OnThemeServiceThemeChanged;
        viewModel.ToolsTab.SectionsInvalidated += OnToolsTabSectionsInvalidated;
        ApplyLocalization();
        RefreshVmDrivenLocalization(viewModel);

        TabSessions.Checked += OnSessionsTabChecked;
        TabTunnels.Checked += OnTunnelsTabChecked;
        TabScheduled.Checked += OnScheduledTabChecked;
        TabTools.Checked += OnToolsTabChecked;
        TabSettings.Checked += OnSettingsTabChecked;
        TabAbout.Checked += OnAboutTabChecked;
        _connectionPropertyChangedHandler = (_, e) =>
        {
            if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.HasActiveSessions), StringComparison.Ordinal))
            {
                Heimdall.Core.Logging.FileLogger.Info(
                    $"Navigation session state changed: hasSessions={viewModel.Connection.HasActiveSessions}, selectedTab={viewModel.SelectedTab}");
                UpdateTabVisibility(viewModel);
            }
        };
        viewModel.Connection.PropertyChanged += _connectionPropertyChangedHandler;

        _serverListPropertyChangedHandler = (_, e) =>
        {
            if (string.Equals(e.PropertyName, nameof(ServerListViewModel.SelectedServer), StringComparison.Ordinal))
            {
                Dispatcher.Invoke(() =>
                {
                    _toolContext.SetSelectedServer(viewModel.ServerList.SelectedServer);
                    RefreshExternalToolSettingsUi(viewModel);
                });
            }
        };
        viewModel.ServerList.PropertyChanged += _serverListPropertyChangedHandler;
        WirePropertiesPanel(viewModel);
        WireSessionTreeDensity(viewModel);

        // A selection a search or a collapsed folder had hidden comes back on the view model;
        // WPF's own row selection has to follow, and the row has to scroll into view.
        viewModel.ServerList.HiddenSelectionRestored += RestoreTreeSelectionRow;
        _toolContext.SetSelectedServer(viewModel.ServerList.SelectedServer);

        _selectedExternalToolPropertyChangedHandler = (_, _) =>
        {
            Dispatcher.BeginInvoke(() => RefreshExternalToolSettingsUi(viewModel));
        };

        _settingsPropertyChangedHandler = (_, e) =>
        {
            if (string.Equals(e.PropertyName, nameof(SettingsViewModel.SelectedExternalTool), StringComparison.Ordinal))
            {
                AttachSelectedExternalToolPreviewTracking(viewModel.Settings.SelectedExternalTool);
                Dispatcher.BeginInvoke(() => RefreshExternalToolSettingsUi(viewModel));
            }
            else if (string.Equals(e.PropertyName, nameof(SettingsViewModel.ValidationSummary), StringComparison.Ordinal)
                || (e.PropertyName?.EndsWith(SettingsTabErrorCountSuffix, StringComparison.Ordinal) ?? false))
            {
                // The view model recounts its group totals on every change in error; the rail
                // sections recount with them.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => RefreshSettingsRailErrorCounts(viewModel.Settings)));
            }
        };
        viewModel.Settings.PropertyChanged += _settingsPropertyChangedHandler;

        // The TFTP choice reaches a running share only once it is saved, like every other setting.
        _fileShareTftpSavedHandler = enabled =>
        {
            if (_settingsRuntimeBridgeInitialized)
            {
                _ = RestartFileShareForSavedSettingsAsync(viewModel);
            }
        };
        viewModel.Settings.FileShareTftpSaved += _fileShareTftpSavedHandler;

        _settingsLoadedHandler = () => Dispatcher.BeginInvoke(() =>
        {
            PopulateCredentialProviderUnlockSecret(viewModel);
            SyncCredentialProviderPresetSelection(viewModel);
        });
        viewModel.Settings.SettingsLoaded += _settingsLoadedHandler;

        _credentialProviderUnlockSecretResetHandler = () =>
        {
            if (Dispatcher.CheckAccess())
            {
                PopulateCredentialProviderUnlockSecret(viewModel);
            }
            else
            {
                Dispatcher.BeginInvoke(() => PopulateCredentialProviderUnlockSecret(viewModel));
            }
        };
        viewModel.Settings.CredentialProviderUnlockSecretReset += _credentialProviderUnlockSecretResetHandler;

        // A refused save takes the user to the first field in error rather than leaving them to
        // hunt for it across six tabs from a banner that names it.
        _invalidFieldFocusHandler = property => Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => FocusSettingsField(property)));
        viewModel.Settings.InvalidFieldFocusRequested += _invalidFieldFocusHandler;

        // "Go to setting" on the security posture card: the same reveal, scroll and highlight as a
        // search match, then focus on the control itself.
        _settingNavigationHandler = elementName => Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => NavigateToSettingsElement(elementName)));
        viewModel.Settings.SettingNavigationRequested += _settingNavigationHandler;

        // The sync service lives in the TwinShell container; the panel tests typed values through it.
        viewModel.Settings.GitConnectionTester = (remoteUrl, branch) =>
            (System.Windows.Application.Current as App)?.Services?
                .GetService(typeof(TwinShell.Core.Interfaces.IGitSyncService)) is TwinShell.Core.Interfaces.IGitSyncService gitSync
                ? gitSync.TestConnectionAsync(remoteUrl, branch)
                : Task.FromResult(TwinShell.Core.Interfaces.GitOperationResult.Fail(
                    string.Empty,
                    TwinShell.Core.Interfaces.GitSyncErrorCode.InvalidConfiguration));
        AttachSelectedExternalToolPreviewTracking(viewModel.Settings.SelectedExternalTool);

        // Refresh Tools tab and Settings status when background scan discovers external tools
        _externalToolsChangedHandler = () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                viewModel.ToolsTab.OnExternalToolsChanged();
                viewModel.Sidebar.OnExternalToolsChanged();
                Mw_SettingsExtProvStatus.Text = _externalToolSettingsService.BuildDetectedToolsStatus();
            });
        };
        viewModel.ToolRegistry.ExternalToolsChanged += _externalToolsChangedHandler;

        // A pack turned on or off, or a policy change, alters which tools are listed. The service
        // raises this on a pool thread: marshal, then invalidate the two cached listings the same
        // way a change of detected external tools does. The palette and the picker are rebuilt on
        // each use and need nothing here.
        _toolAvailabilityChangedHandler = () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                viewModel.ToolsTab.OnExternalToolsChanged();
                viewModel.Sidebar.OnExternalToolsChanged();

                // Saved tool entries in the server tree and the tool detail pane re-read their state.
                viewModel.ServerList.RefreshToolAvailability();
            });
        };
        viewModel.ToolAvailability.Changed += _toolAvailabilityChangedHandler;

        // A recipe tool that appears, changes or goes away alters every listing at once: the two
        // cached ones, and the saved tool entries of the server tree, whose state (a removed recipe
        // becomes unavailable, an imported one available again) comes from the registry. The
        // registry raises this on whatever thread registered the recipes.
        _recipeToolsChangedHandler = () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                viewModel.ToolsTab.OnExternalToolsChanged();
                viewModel.Sidebar.OnExternalToolsChanged();
                viewModel.ServerList.RefreshToolAvailability();
            });
        };
        viewModel.ToolRegistry.RecipeToolsChanged += _recipeToolsChangedHandler;
        viewModel.ServerList.ToolStateResolver = viewModel.ToolAvailability.GetState;

        // Wire split button callback from embedded views
        viewModel.EmbeddedSessionManager.SplitRequestedCallback = OnEmbeddedSplitRequested;

        Loaded += async (_, _) =>
        {
            if (viewModel.LoadCommand.CanExecute(null))
            {
                await viewModel.LoadCommand.ExecuteAsync(null);
            }

            RestoreStartupSelection(viewModel);

            if (viewModel.CurrentSettings is { } loadedSettings)
            {
                RestoreWindowBounds(loadedSettings);
            }
            PopulateAboutSection();

            // Restore the active sidebar tab (Servers / Tools) from persisted setting.
            // ShowToolsPanel is reused as a bool flag: true = Tools tab, false = Servers tab.
            // The OneWay binding picks up the VM state change and drives both RadioButtons.
            viewModel.Sidebar.SetActiveTab(viewModel.Settings.ShowToolsPanel);
            viewModel.Sidebar.EnablePersistence();

            // Show onboarding overlay on first launch
            if (viewModel.CurrentSettings is not null && !viewModel.CurrentSettings.OnboardingCompleted)
            {
                ShowOnboardingOverlay(viewModel.CurrentSettings);
            }

            // And on demand afterwards. The settings panel asks rather than shows, because the
            // overlay belongs to the shell. Re-reading the settings at that moment rather than
            // capturing them here matters: the user may have changed the locale, imported a
            // configuration, or completed the tour since startup.
            viewModel.Settings.ReplayOnboardingRequested += () =>
            {
                if (viewModel.CurrentSettings is { } current)
                {
                    ShowOnboardingOverlay(current);
                }
            };

            // Offered before the update work below, which never completes; posted, not awaited.
            _ = StartRecoveredEditsLaunchOfferAsync();

            await FinishStartupUpdatesAsync(viewModel);
        };

        // Re-apply all localized strings when the user switches language at runtime
        _localeChangedHandler = (_) =>
        {
            Dispatcher.Invoke(() =>
            {
                ApplyLocalization();
                if (DataContext is MainViewModel vm)
                {
                    RefreshVmDrivenLocalization(vm);
                    // The update status string is set imperatively and does not re-localize live.
                    vm.Settings.UpdateStatusText = string.Empty;
                }
            });

            // XAML {loc:Translate} texts are worded again at DataBind priority, after the call above:
            // the search runs once they have settled, so it filters the new language's texts.
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(RerunSettingsSearchAfterLocaleChange));
        };
        viewModel.GetLocalizer().LocaleChanged += _localeChangedHandler;

        PreviewKeyDown += OnWindowPreviewKeyDown;
        KeyDown += OnKeyDown;
        PreviewMouseDown += OnWindowPreviewMouseDown;
        CommandPalettePopup.Closed += OnCommandPaletteClosed;
        Mw_FilterBox.TextChanged += OnFilterBoxTextChanged;
        WireSessionFilterKeys();
    }

    /// <summary>
    /// Handles split requests from embedded view header buttons by delegating
    /// to <see cref="ISessionWindowService.HandleEmbeddedSplitRequest"/>.
    /// </summary>
    private void OnEmbeddedSplitRequested(SessionTabViewModel session)
    {
        if (DataContext is not MainViewModel vm) return;
        _sessionWindowService.HandleEmbeddedSplitRequest(session, vm);
    }

    private void OnSplitPaletteRequested(object? sender, EventArgs e)
    {
        BeginFocusCommandPalette();
    }

    private static bool SetClipboardSafely(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    private static void RefreshVmDrivenLocalization(MainViewModel vm)
    {
        vm.ServerList.RefreshLocalizedState();
        vm.ToolsTab.RefreshHeaderText();
        vm.ToolsTab.InvalidateSections();

        // The tools group label is localized text, not user data: it follows the language.
        vm.Connection.RefreshTabGroups();

        // The banner status is set imperatively, like its settings twin, which the locale
        // handler clears; the banner remembers its key and re-formats instead.
        vm.Update.RefreshLocalization();

        // The tools tree is built with its words, so it is rebuilt in the new language.
        vm.Sidebar.RefreshLocalization();
    }

    /// <summary>
    /// Starts the offer of the unsaved edits an earlier session kept. It lists them off the UI
    /// thread and opens its dialog when the dispatcher is idle, so the Loaded handler does not wait
    /// for it. Never throws.
    /// </summary>
    private static async Task StartRecoveredEditsLaunchOfferAsync()
    {
        try
        {
            RecoveredEditsLaunchOffer? offer =
                ((App)Application.Current).Services?.GetService<RecoveredEditsLaunchOffer>();
            if (offer is not null)
            {
                await offer.StartAsync();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Recovered edits launch offer could not start: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// The last steps of the Loaded handler: the runtime settings bridge, then the update
    /// work. Body-level steps, so the exit-path guard can read their order.
    /// </summary>
    /// <remarks>
    /// The bridge flag comes BEFORE the update calls: the startup check is a network
    /// round trip with a 30 s ceiling, and while the flag was false a runtime setting
    /// toggled in that window was silently not applied. Both update calls are cancelled
    /// when the window closes; the continuation used to write the last-check stamp to
    /// settings.json during the shutdown sequence.
    /// </remarks>
    private async Task FinishStartupUpdatesAsync(MainViewModel viewModel)
    {
        _settingsRuntimeBridgeInitialized = true;
        await ReportPreviousUpdateAttemptAsync(viewModel);
        await CheckForUpdatesOnStartupAsync(viewModel);
        await RecheckForUpdatesWhileOpenAsync(viewModel);
    }

    /// <summary>
    /// Repeats the throttled check while the window is open, so the check interval set in
    /// Settings applies to a session left running, not only to the next launch.
    /// </summary>
    private async Task RecheckForUpdatesWhileOpenAsync(MainViewModel viewModel)
    {
        try
        {
            using PeriodicTimer timer = new(Core.Configuration.AppConstants.UpdateRecheckPollInterval);
            while (await timer.WaitForNextTickAsync(_startupUpdateCts.Token))
            {
                try
                {
                    await viewModel.Update.RecheckAsync(_startupUpdateCts.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Core.Logging.FileLogger.Warn("[Updates] periodic check", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed.
        }
    }

    /// <summary>
    /// Reports a previous update attempt that did not apply. A sibling of the startup
    /// check rather than a step inside it: that check returns early when updates are
    /// disabled and again inside its throttle window, which is exactly where a relaunch
    /// minutes after a failed update lands.
    /// </summary>
    private async Task ReportPreviousUpdateAttemptAsync(MainViewModel viewModel)
    {
        try
        {
            await viewModel.Update.ReportPreviousAttemptAsync(_startupUpdateCts.Token);
        }
        catch (OperationCanceledException)
        {
            // The window closed first; there is nothing to report to.
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("[Updates] previous attempt report", ex);
        }
    }

    /// <summary>Throttled background update check (usually a no-op). Never blocks the UI.</summary>
    private async Task CheckForUpdatesOnStartupAsync(MainViewModel viewModel)
    {
        try
        {
            await viewModel.Update.CheckOnStartupAsync(_startupUpdateCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Same.
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("[Updates] startup check", ex);
        }
    }

    /// <summary>
    /// Re-applies transient localized Settings UI content that is not represented by direct XAML bindings.
    /// </summary>
    private void ApplyLocalization()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        ApplySettingsLocalization(vm);
    }

    private void ApplySettingsLocalization(MainViewModel vm)
    {
        PopulateCredentialProviderPresets(vm);
        PopulateCredentialProviderUnlockSecret(vm);
        _ = RefreshCommandLibraryTokenStatusAsync();
        RefreshExternalToolSettingsUi(vm);
    }

    // Pushes the (decrypted) unlock secret from the view-model into the PasswordBox.
    // Suppressed so the resulting PasswordChanged event does not mark settings dirty.
    private void PopulateCredentialProviderUnlockSecret(MainViewModel vm)
    {
        _suppressCredProvUnlockChange = true;
        try
        {
            Mw_SettingsCredProvUnlock.Password = vm.Settings.CredentialProviderUnlockSecret;
        }
        finally
        {
            _suppressCredProvUnlockChange = false;
        }
    }

    private void PopulateCredentialProviderPresets(MainViewModel vm)
    {
        _suppressCredProvPresetChange = true;
        try
        {
            Mw_SettingsCredProvPreset.Items.Clear();

            foreach (var label in _credentialProviderPresetService.GetPresetLabels(LocalizeWindowString))
            {
                Mw_SettingsCredProvPreset.Items.Add(label);
            }
        }
        finally
        {
            _suppressCredProvPresetChange = false;
        }

        SyncCredentialProviderPresetSelection(vm);
    }

    // Shows the preset the saved command is, rather than "Custom" for every one of them, which
    // read as if the setup had been lost. Suppressed: showing a preset is not choosing it.
    private void SyncCredentialProviderPresetSelection(MainViewModel vm)
    {
        _suppressCredProvPresetChange = true;
        try
        {
            Mw_SettingsCredProvPreset.SelectedIndex =
                _credentialProviderPresetService.IndexOfCommand(vm.Settings.CredentialProviderCommand);
        }
        finally
        {
            _suppressCredProvPresetChange = false;
        }
    }

    private async Task RefreshCommandLibraryTokenStatusAsync()
    {
        bool hasToken = await _commandLibrarySettingsService.HasSavedTokenAsync().ConfigureAwait(true);
        ApplyCommandLibraryTokenStatus(hasToken);
    }

    private void ApplyCommandLibraryTokenStatus(bool hasToken)
    {
        CommandLibraryTokenStatus status = _commandLibrarySettingsService.GetTokenStatus(hasToken);
        Mw_SettingsCmdLibSyncTokenStatus.Text = status.StatusText;
        Mw_SettingsCmdLibSyncTokenStatus.SetResourceReference(
            TextBlock.ForegroundProperty,
            "SuccessTextBrush");
        Mw_SettingsCmdLibSyncTokenClear.Visibility = status.ClearButtonVisibility;
    }

    private void ApplyCommandLibraryTokenSaveError()
    {
        Mw_SettingsCmdLibSyncTokenStatus.Text = _commandLibrarySettingsService.GetSaveErrorStatusText();
        Mw_SettingsCmdLibSyncTokenStatus.SetResourceReference(
            TextBlock.ForegroundProperty,
            "ErrorTextBrush");
        Mw_SettingsCmdLibSyncTokenClear.Visibility = Visibility.Collapsed;
    }

    private void RefreshExternalToolSettingsUi(MainViewModel vm)
    {
        Mw_SettingsExtProvStatus.Text = _externalToolSettingsService.BuildDetectedToolsStatus();
        PopulateExternalToolPlaceholderList();
        Mw_ExtToolPreview.Text = _externalToolSettingsService.BuildPreview(
            vm.Settings.SelectedExternalTool,
            vm.ServerList.SelectedServer);
    }

    private void AttachSelectedExternalToolPreviewTracking(ExternalToolItemViewModel? tool)
    {
        if (_trackedExternalToolForPreview is not null
            && _selectedExternalToolPropertyChangedHandler is not null)
        {
            _trackedExternalToolForPreview.PropertyChanged -= _selectedExternalToolPropertyChangedHandler;
        }

        _trackedExternalToolForPreview = tool;

        if (_trackedExternalToolForPreview is not null
            && _selectedExternalToolPropertyChangedHandler is not null)
        {
            _trackedExternalToolForPreview.PropertyChanged += _selectedExternalToolPropertyChangedHandler;
        }
    }

    private void PopulateExternalToolPlaceholderList()
    {
        Mw_ExtToolPlaceholderList.Items.Clear();

        var captionFontSize = (double)FindResource("FontSizeCaption");
        foreach (var item in _externalToolSettingsService.BuildPlaceholderItems(captionFontSize))
        {
            Mw_ExtToolPlaceholderList.Items.Add(item);
        }
    }

    private void PopulateAboutSection()
    {
        AboutVersionText.Text = string.Format(LocalizeWindowString("AboutVersion"), _appVersionProvider.InformationalVersion);
        AboutRuntimeText.Text = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
        AboutPlatformText.Text = $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})";

        // WebView2 version
        try
        {
            AboutWebView2Text.Text = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch
        {
            AboutWebView2Text.Text = LocalizeWindowString("ValueNotAvailable");
        }

        // SSH.NET version
        var sshNetAsm = typeof(Renci.SshNet.SshClient).Assembly;
        var sshNetVersion = sshNetAsm.GetName().Version;
        AboutSshNetText.Text = sshNetVersion is not null ? sshNetVersion.ToString() : LocalizeWindowString("ValueNotAvailable");

        // Build date from informational version (format: YYYY.MMDDxx)
        AboutBuildDateText.Text = _appVersionProvider.BuildDate is { } buildDate
            ? buildDate.ToString("yyyy-MM-dd")
            : _appVersionProvider.InformationalVersion;

        // Data section
        PopulateAboutDataSection();
    }

    private async void PopulateAboutDataSection()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        try
        {
            var servers = await vm.ConfigManager.LoadServersAsync();
            var settings = await vm.ConfigManager.LoadSettingsAsync();
            AboutServersText.Text = servers.Count.ToString();
            AboutGatewaysText.Text = settings.SshGateways.Count.ToString();
        }
        catch
        {
            AboutServersText.Text = "?";
            AboutGatewaysText.Text = "?";
        }

        var configPath = vm.ConfigManager.ConfigPath;
        var logPath = ApplicationDataPathResolver.GetLogsDirectory(
            ApplicationDataPathResolver.Resolve());
        AboutConfigPathText.Text = configPath;
        AboutConfigPathText.ToolTip = configPath;
        AboutLogPathText.Text = logPath;
        AboutLogPathText.ToolTip = logPath;
    }

    private void OnAboutOpenConfigClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            OpenFolderInExplorer(vm.ConfigManager.ConfigPath);
        }
    }

    private void OnAboutOpenLogsClick(object sender, RoutedEventArgs e)
    {
        var logPath = ApplicationDataPathResolver.GetLogsDirectory(
            ApplicationDataPathResolver.Resolve());
        OpenFolderInExplorer(logPath);
    }

    private void OnAboutGitHubClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/VBlackJack/Heimdall",
                UseShellExecute = true
            });
        }
        catch { /* best effort */ }
    }

    private static void OpenFolderInExplorer(string path)
    {
        try
        {
            if (System.IO.Directory.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
        }
        catch { /* best effort */ }
    }

    private string LocalizeWindowString(string key)
    {
        if (DataContext is MainViewModel vm)
        {
            return vm.Localize(key);
        }

        return LocalizationSource.Instance[key];
    }

    private string BuildFileDialogFilter(string primaryLabelKey, string patterns)
    {
        var primaryLabel = LocalizeWindowString(primaryLabelKey);
        var allFilesLabel = LocalizeWindowString("FilterAllFiles");
        return $"{primaryLabel} ({patterns})|{patterns}|{allFilesLabel} (*.*)|*.*";
    }

    private async void OnSessionsTabChecked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await CheckUnsavedSettingsAsync()) { TabSettings.IsChecked = true; return; }
            SwitchToTab(ShellTab.Sessions);
        }
        catch (Exception ex) { Core.Logging.FileLogger.Error("Tab switch failed", ex); }
    }

    private async void OnTunnelsTabChecked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await CheckUnsavedSettingsAsync()) { TabSettings.IsChecked = true; return; }
            SwitchToTab(ShellTab.Tunnels);
        }
        catch (Exception ex) { Core.Logging.FileLogger.Error("Tab switch failed", ex); }
    }

    private async void OnScheduledTabChecked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await CheckUnsavedSettingsAsync()) { TabSettings.IsChecked = true; return; }
            SwitchToTab(ShellTab.Scheduled);
        }
        catch (Exception ex) { Core.Logging.FileLogger.Error("Tab switch failed", ex); }
    }

    private void OnSettingsTabChecked(object sender, RoutedEventArgs e)
    {
        SwitchToTab(ShellTab.Settings);
    }

    private void OnNavigateToGatewaySettings(object sender, RoutedEventArgs e)
    {
        TabSettings.IsChecked = true;
        SwitchToTab(ShellTab.Settings);

        // The rail holds every section, so the gateways are selected directly. Opening the SSH
        // group alone once landed on whichever SSH section was last shown and left the user to
        // find the gateways.
        Mw_SettingsSubTabControl.SelectedItem = Mw_SettingsSshSubTabGateways;
    }

    /// <summary>
    /// Keeps the open section in sight on the rail: a search jump or a "Go to setting" can open a
    /// section scrolled out of a short rail.
    /// </summary>
    /// <remarks>
    /// Bringing the first section of a group into view alone scrolled its group heading out above
    /// it, so the rail showed "Appearance" under no group name. The heading is brought in too.
    /// </remarks>
    private void OnSettingsRailSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A combo box inside a section raises the same routed event through the rail.
        if (!ReferenceEquals(e.OriginalSource, Mw_SettingsSubTabControl)
            || Mw_SettingsSubTabControl.SelectedItem is not TabItem section)
        {
            return;
        }

        TabItem? heading = SettingsRailHeadingAbove(Mw_SettingsSubTabControl, section);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            section.BringIntoView();
            heading?.BringIntoView();
        }));
    }

    /// <summary>
    /// The group heading right above <paramref name="section"/> on the rail, when the section is
    /// the first of its group; null otherwise.
    /// </summary>
    internal static TabItem? SettingsRailHeadingAbove(ItemsControl rail, TabItem section)
    {
        ArgumentNullException.ThrowIfNull(rail);
        int index = rail.Items.IndexOf(section);
        return index > 0 && rail.Items[index - 1] is TabItem { Content: null } heading ? heading : null;
    }

    /// <summary>
    /// Asks what to do about unsaved settings before leaving the Settings tab.
    /// Returns true if navigation should proceed, false if it should be cancelled.
    /// </summary>
    /// <remarks>
    /// This used to ask its own question, and the question was wrong: a yes/no confirm
    /// whose title read "Apply them before leaving?" and whose yes called
    /// <c>DiscardChangesAsync</c>. There was no answer that applied the changes, and the
    /// one that read like apply was the one that destroyed them. The three-way dialog was
    /// already in the product on the view model's own navigation path; the two paths now
    /// share the one decision rather than each owning a copy of it.
    /// </remarks>
    private async Task<bool> CheckUnsavedSettingsAsync()
    {
        if (DataContext is not MainViewModel vm) return true;
        if (vm.SelectedTab != ShellTab.Settings) return true;
        if (!vm.Settings.IsDirty) return true;

        return await vm.ResolveUnsavedSettingsAsync();
    }

    /// <summary>
    /// What a folder creation request resolves to.
    /// </summary>
    internal enum FolderCreationOutcome
    {
        Cancelled,
        Created,
        Duplicate
    }

    /// <summary>
    /// Decides what a folder creation request does, given the folder paths already in use.
    /// </summary>
    /// <param name="requestedName">The name the user typed, or null when the dialog was cancelled.</param>
    /// <param name="existingPaths">Every folder path already in use, whatever holds it.</param>
    /// <returns>The outcome and the trimmed path the request resolves to.</returns>
    /// <remarks>
    /// Existence is decided by <see cref="FolderPath.IsSelfOrDescendant"/>, the predicate the
    /// rename path already uses for its sibling collision, so the two answers cannot drift.
    /// A folder that exists only because sessions carry its path has no entry of its own, so an
    /// equality test against the stored empty-folder list reports an occupied name as free.
    /// </remarks>
    internal static (FolderCreationOutcome Outcome, string Path) ResolveFolderCreation(
        string? requestedName,
        IEnumerable<string?> existingPaths)
    {
        ArgumentNullException.ThrowIfNull(existingPaths);

        string path = requestedName?.Trim() ?? string.Empty;
        if (path.Length == 0)
        {
            return (FolderCreationOutcome.Cancelled, string.Empty);
        }

        foreach (string? candidate in existingPaths)
        {
            if (!string.IsNullOrWhiteSpace(candidate)
                && FolderPath.IsSelfOrDescendant(candidate, path))
            {
                return (FolderCreationOutcome.Duplicate, path);
            }
        }

        return (FolderCreationOutcome.Created, path);
    }

    /// <summary>
    /// Records a new empty folder by writing that one entry, then returns the settings as
    /// persisted. The snapshot the caller loaded to decide on the name is not written back: a
    /// whole-object save of it would put back whatever another writer removed while the name
    /// was being checked, such as a revoked RDP certificate.
    /// </summary>
    internal static async Task<AppSettings> CommitEmptyFolderAsync(IConfigManager configManager, string path)
    {
        ArgumentNullException.ThrowIfNull(configManager);

        await configManager.MergeSettingAsync(settings =>
        {
            if (!settings.EmptyGroups.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                settings.EmptyGroups.Add(path);
            }
        });
        return await configManager.LoadSettingsAsync();
    }

    private async void OnAddFolderFromMenu(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        string? name = await vm.DialogService.ShowInputAsync(
            vm.Localize("NewGroupDialogTitle"),
            vm.Localize("NewGroupFieldName"));

        AppSettings settings = await vm.ConfigManager.LoadSettingsAsync();
        List<ServerProfileDto> servers = await vm.ConfigManager.LoadServersAsync();
        List<string?> existingPaths =
            [.. settings.EmptyGroups, .. servers.Select(server => server.Group)];

        (FolderCreationOutcome outcome, string path) = ResolveFolderCreation(name, existingPaths);
        switch (outcome)
        {
            case FolderCreationOutcome.Created:
                settings = await CommitEmptyFolderAsync(vm.ConfigManager, path);
                vm.ServerList.LoadServers(servers, settings);
                vm.StatusText = string.Format(vm.Localize("StatusGroupCreated"), path);
                break;

            case FolderCreationOutcome.Duplicate:
                // The tree is unchanged and the folder holding the name can be anywhere in
                // it, so saying nothing here is indistinguishable from a button that failed.
                vm.DialogService.ShowWarning(
                    vm.Localize("NewGroupDialogTitle"),
                    vm.Localize("RenameGroupErrorSiblingCollision"));
                break;

            case FolderCreationOutcome.Cancelled:
                break;

            default:
                throw new InvalidOperationException(
                    $"Unexpected folder creation outcome: {outcome}.");
        }
    }

    private async void OnAddToolMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || DataContext is not MainViewModel vm)
        {
            return;
        }

        await ShowAddToolPickerAsync(vm, item.Tag as string);
    }

    private async Task ShowAddToolPickerAsync(MainViewModel vm, string? group = null)
    {
        try
        {
            var dialog = new Views.Dialogs.ToolPickerDialog(
                vm.GetLocalizer(),
                vm.ToolAvailability.ListedTools(ToolRegistry.All),
                group,
                vm.ServerList.SelectedServer?.RemoteServer)
            {
                Owner = this
            };

            if (dialog.ShowDialog() != true || dialog.SelectedTool is null)
            {
                return;
            }

            var host = dialog.SelectedTool.IsNetworkTool
                ? dialog.SelectedHost
                : string.Empty;

            var dto = new Core.Configuration.ServerProfileDto
            {
                Id = Guid.NewGuid().ToString(),
                DisplayName = dialog.SelectedDisplayName,
                ConnectionType = dialog.SelectedTool.ToolType,
                RemoteServer = host,
                Group = string.IsNullOrWhiteSpace(group) ? null : group
            };

            List<Core.Configuration.ServerProfileDto> servers =
                await vm.ConfigManager.MutateServersAsync(inventory =>
                {
                    inventory.Add(dto);
                    return inventory;
                });

            var settings = await vm.ConfigManager.LoadSettingsAsync();
            vm.ServerList.LoadServers(servers, settings);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("Add tool failed", ex);
        }
    }

    private async void OnToolsTabChecked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await CheckUnsavedSettingsAsync()) { TabSettings.IsChecked = true; return; }
            SwitchToTab(ShellTab.Tools);
            if (DataContext is MainViewModel vm)
            {
                vm.ToolsTab.RefreshHeaderText();
                vm.ToolsTab.InvalidateSections();
            }
        }
        catch (Exception ex) { Core.Logging.FileLogger.Error("Tab switch failed", ex); }
    }

    private async void OnAboutTabChecked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await CheckUnsavedSettingsAsync()) { TabSettings.IsChecked = true; return; }
            SwitchToTab(ShellTab.About);
        }
        catch (Exception ex) { Core.Logging.FileLogger.Error("Tab switch failed", ex); }
    }

    private void SwitchToTab(string tabName)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        // Close the Command Palette when switching tabs
        if (vm.CommandPalette.IsOpen)
        {
            vm.CommandPalette.CloseCommand.Execute(null);
        }

        // Save TreeView scroll position when leaving Sessions tab
        if (vm.IsSessionsTabSelected && !string.Equals(tabName, ShellTab.Sessions, StringComparison.Ordinal))
        {
            SaveTreeViewScrollPosition();
        }

        // A tab switched by shortcut leaves the Git token field focused, so no LostFocus commits it.
        _ = CommitPendingCmdLibTokenOnTabSwitchAsync(vm.SelectedTab, tabName);

        Heimdall.Core.Logging.FileLogger.Info(
            $"Navigation request: tab={tabName}, current={vm.SelectedTab}, hasSessions={vm.Connection.HasActiveSessions}");

        vm.SelectedTab = tabName;
        UpdateTabVisibility(vm);

        // Restore TreeView scroll position when returning to Sessions tab
        if (string.Equals(tabName, ShellTab.Sessions, StringComparison.Ordinal))
        {
            RestoreTreeViewScrollPosition();
        }

        Heimdall.Core.Logging.FileLogger.Info(
            $"Navigation applied: tab={vm.SelectedTab}, sessionsVisible={vm.IsSessionsTabSelected}, tunnelsVisible={vm.IsTunnelsTabSelected}, scheduledVisible={vm.IsScheduledTabSelected}, settingsVisible={vm.IsSettingsTabSelected}");
    }

    private void OnAddButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.Placement = PlacementMode.Bottom;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void OnFilterButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }
    }

    private void OnSidebarOverflowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.Placement = PlacementMode.Bottom;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private async void OnImportRdpClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Filter = BuildFileDialogFilter("ExportFormatRdp", "*.rdp"),
            DefaultExt = ".rdp",
            Multiselect = true,
            CheckFileExists = true,
            CheckPathExists = true,
            Title = LocalizeWindowString("DialogImportRdpTitle")
        };

        if (dialog.ShowDialog(this) != true || dialog.FileNames.Length == 0)
        {
            return;
        }

        await vm.ServerList.ImportRdpFilesAsync(dialog.FileNames);
    }

    private async void OnImportOpenSshConfigClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sshDirectory = string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : System.IO.Path.Combine(userProfile, ".ssh");

        var dialog = new OpenFileDialog
        {
            Filter = "All files (*.*)|*.*",
            CheckFileExists = true,
            CheckPathExists = true,
            Multiselect = false,
            Title = LocalizeWindowString("DialogTitleImportOpenSshConfig"),
            FileName = "config"
        };

        if (!string.IsNullOrWhiteSpace(sshDirectory) && Directory.Exists(sshDirectory))
        {
            dialog.InitialDirectory = sshDirectory;
        }

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        await vm.ServerList.ImportOpenSshConfigAsync(dialog.FileName);
    }

    private async void OnImportPuttySessionsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        await vm.ServerList.ImportPuttySessionsAsync();
    }

    private void OnScheduledTaskDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel vm && vm.Scheduled.SelectedTask is not null)
        {
            vm.Scheduled.EditTaskCommand.Execute(null);
        }
    }

    private void OnFilterClearClick(object sender, RoutedEventArgs e)
    {
        Mw_FilterBox.Text = string.Empty;
        Mw_FilterBox.Focus();
    }

    private void OnFilterBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(Mw_FilterBox.Text);
        Mw_FilterClearBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnWindowPreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent("HeimdallServer"))
        {
            return;
        }

        CancelRdpImportDragLeaveTimer();

        var files = TryGetRdpFiles(e.Data);
        if (files.Length == 0)
        {
            SetRdpImportOverlayVisible(false);
            return;
        }

        e.Effects = System.Windows.DragDropEffects.Copy;
        e.Handled = true;
        SetRdpImportOverlayVisible(true);
    }

    private void OnWindowPreviewDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent("HeimdallServer"))
        {
            return;
        }

        // The leave event also fires when the pointer crosses from one child element to the next,
        // so the overlay is only cleared if no drag-over follows within the grace period.
        CancelRdpImportDragLeaveTimer();
        var timer = new DispatcherTimer { Interval = RdpImportDragLeaveGracePeriod };
        timer.Tick += OnRdpImportDragLeaveTimerTick;
        _rdpImportDragLeaveTimer = timer;
        timer.Start();
    }

    /// <summary>Time without a drag-over after which a drag leave really means the drag left.</summary>
    private static readonly TimeSpan RdpImportDragLeaveGracePeriod = TimeSpan.FromMilliseconds(RdpImportDragLeaveGraceMilliseconds);

    private const int RdpImportDragLeaveGraceMilliseconds = 150;

    private void OnRdpImportDragLeaveTimerTick(object? sender, EventArgs e)
    {
        CancelRdpImportDragLeaveTimer();
        SetRdpImportOverlayVisible(false);
    }

    private void CancelRdpImportDragLeaveTimer()
    {
        if (_rdpImportDragLeaveTimer is null)
        {
            return;
        }

        _rdpImportDragLeaveTimer.Stop();
        _rdpImportDragLeaveTimer.Tick -= OnRdpImportDragLeaveTimerTick;
        _rdpImportDragLeaveTimer = null;
    }

    private async void OnWindowPreviewDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent("HeimdallServer"))
        {
            return;
        }

        var files = TryGetRdpFiles(e.Data);
        CancelRdpImportDragLeaveTimer();
        SetRdpImportOverlayVisible(false);

        if (files.Length == 0 || DataContext is not MainViewModel vm)
        {
            return;
        }

        e.Effects = System.Windows.DragDropEffects.Copy;
        e.Handled = true;
        await vm.ServerList.ImportRdpFilesAsync(files);
    }

    private static string[] TryGetRdpFiles(System.Windows.IDataObject data)
    {
        if (!data.GetDataPresent(System.Windows.DataFormats.FileDrop) ||
            data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files)
        {
            return [];
        }

        return files
            .Where(path => string.Equals(System.IO.Path.GetExtension(path), ".rdp", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private void SetRdpImportOverlayVisible(bool isVisible)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsRdpImportDragActive = isVisible;
        }

        RdpImportDropOverlay.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The name ending of the view model's per-tab error counts.</summary>
    private const string SettingsTabErrorCountSuffix = "TabErrorCount";

    /// <summary>
    /// Puts on every section of the settings rail the count of its fields in error, so the badge
    /// leads to the section that holds the red box.
    /// </summary>
    private void RefreshSettingsRailErrorCounts(SettingsViewModel settings)
    {
        foreach (TabItem section in SettingsRailSections(Mw_SettingsSubTabControl))
        {
            Controls.SettingsRail.SetErrorCount(
                section,
                Controls.SettingsRail.CountFieldErrors(
                    (DependencyObject)section.Content,
                    settings.FieldHasError,
                    Converters.SettingsFieldErrorConverter.SettingsPathPrefix));
        }
    }

    /// <summary>
    /// The sections of the settings rail, in rail order: every item that holds content. A group
    /// heading holds none and is left out.
    /// </summary>
    internal static IEnumerable<TabItem> SettingsRailSections(ItemsControl rail)
    {
        ArgumentNullException.ThrowIfNull(rail);
        foreach (object item in rail.Items)
        {
            if (item is TabItem { Content: DependencyObject } section)
            {
                yield return section;
            }
        }
    }

    internal sealed record SettingsSearchEntry(FrameworkElement Target, TabItem Section);

    private List<SettingsSearchEntry>? _settingsSearchIndex;

    private List<SettingsSearchEntry> _settingsSearchMatches = [];

    private int _settingsSearchMatchIndex = -1;

    private FrameworkElement? _settingsSearchHighlightElement;

    private Brush? _settingsSearchHighlightOriginalBackground;

    private DispatcherTimer? _settingsSearchHighlightTimer;

    /// <summary>How long a settings search match stays highlighted after a jump.</summary>
    private static readonly TimeSpan SettingsSearchHighlightDuration = TimeSpan.FromMilliseconds(SettingsSearchHighlightMilliseconds);

    /// <summary>Long enough for a low-vision user to find the match after the jump.</summary>
    private const int SettingsSearchHighlightMilliseconds = 4000;

    /// <summary>The highlight opacity when the theme token cannot be found.</summary>
    private const double SettingsSearchHighlightFallbackOpacity = 0.55;

    private void OnSettingsSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        RunSettingsSearch();
    }

    /// <summary>
    /// Runs the query in the search box again over the settings texts as they read now, resets the
    /// walk, and words the hint. Typing runs it, and so does a language switch: the matches were
    /// filtered with the previous language's texts, so their count and the Enter walk went stale.
    /// </summary>
    private void RunSettingsSearch()
    {
        string query = Mw_SettingsSearchBox.Text?.Trim() ?? string.Empty;
        bool hasText = !string.IsNullOrEmpty(query);
        Mw_SettingsSearchClear.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        _settingsSearchMatchIndex = -1;

        if (!hasText)
        {
            _settingsSearchMatches = [];
            Mw_SettingsSearchHint.Visibility = Visibility.Collapsed;
            return;
        }

        _settingsSearchMatches = FilterSettingsSearchEntries(GetSettingsSearchIndex(), query, IsSettingsSearchEntryReachable);

        if (DataContext is MainViewModel vm)
        {
            Mw_SettingsSearchHintText.Text = BuildSettingsSearchCountHint(vm.Localize, _settingsSearchMatches.Count);
            Mw_SettingsSearchHint.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Re-runs the search after a language switch, once the XAML texts have been worded again; does
    /// nothing while the box is empty.
    /// </summary>
    private void RerunSettingsSearchAfterLocaleChange()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Mw_SettingsSearchBox.Text))
        {
            return;
        }

        RunSettingsSearch();
    }

    /// <summary>The entries whose current text holds the query and whose target can be reached.</summary>
    internal static List<SettingsSearchEntry> FilterSettingsSearchEntries(
        IEnumerable<SettingsSearchEntry> index,
        string query,
        Func<FrameworkElement, bool> isReachable)
        => index
            .Where((SettingsSearchEntry entry) =>
                SettingsSearchMatches(GetSettingsSearchEntryText(entry), query)
                && isReachable(entry.Target))
            .ToList();

    /// <summary>The hint under the search box before the walk starts: how many matches there are.</summary>
    internal static string BuildSettingsSearchCountHint(Func<string, string> localize, int matchCount)
        => matchCount == 0
            ? localize("SettingsSearchNoResults")
            : string.Format(localize("SettingsSearchResultCount"), matchCount);

    /// <summary>The hint under the search box while the walk is on a match.</summary>
    internal static string BuildSettingsSearchPositionHint(Func<string, string> localize, int position, int matchCount)
        => string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            localize("SettingsSearchResultPosition"),
            position,
            matchCount);

    /// <summary>
    /// A keyboard gesture the settings search box answers.
    /// </summary>
    internal enum SettingsSearchGesture
    {
        None,
        StepForward,
        StepBack,
        Clear
    }

    /// <summary>
    /// Resolves a settings-search gesture without reading global keyboard state.
    /// </summary>
    /// <param name="key">The key raised by the search box.</param>
    /// <param name="modifiers">The exact modifier combination for the gesture.</param>
    /// <param name="matchCount">How many settings the current query matches.</param>
    /// <param name="hasQuery">Whether the box holds text.</param>
    internal static SettingsSearchGesture ResolveSettingsSearchGesture(
        Key key,
        ModifierKeys modifiers,
        int matchCount,
        bool hasQuery)
    {
        if (key == Key.Escape)
        {
            // An empty box has nothing to dismiss, so the key is left to the shell rather
            // than consumed here.
            return hasQuery ? SettingsSearchGesture.Clear : SettingsSearchGesture.None;
        }

        if (key != Key.Enter || matchCount == 0)
        {
            return SettingsSearchGesture.None;
        }

        return modifiers.HasFlag(ModifierKeys.Shift)
            ? SettingsSearchGesture.StepBack
            : SettingsSearchGesture.StepForward;
    }

    /// <summary>
    /// Steps the settings-search walk one match in the requested direction, wrapping at both ends.
    /// </summary>
    /// <param name="currentIndex">The match the walk stands on, or -1 before the first step.</param>
    /// <param name="matchCount">How many settings the current query matches.</param>
    /// <param name="stepBack">True to walk towards the previous match.</param>
    internal static int ResolveSettingsSearchMatchIndex(
        int currentIndex,
        int matchCount,
        bool stepBack)
    {
        if (matchCount <= 0)
        {
            return -1;
        }

        if (!stepBack)
        {
            return (currentIndex + 1) % matchCount;
        }

        // Modular arithmetic on the -1 that means "not walking yet" would land two positions
        // before the start. A first backward step belongs on the last match, which is also
        // where a wrap from the first one belongs.
        return currentIndex <= 0 ? matchCount - 1 : currentIndex - 1;
    }

    private void OnSettingsSearchKeyDown(object sender, KeyEventArgs e)
    {
        SettingsSearchGesture gesture = ResolveSettingsSearchGesture(
            e.Key,
            Keyboard.Modifiers,
            _settingsSearchMatches.Count,
            !string.IsNullOrEmpty(Mw_SettingsSearchBox.Text));

        if (gesture == SettingsSearchGesture.None)
        {
            return;
        }

        if (gesture == SettingsSearchGesture.Clear)
        {
            // TextChanged drops the matches, hides the hint and hides the clear button.
            Mw_SettingsSearchBox.Text = string.Empty;
            e.Handled = true;
            return;
        }

        _settingsSearchMatchIndex = ResolveSettingsSearchMatchIndex(
            _settingsSearchMatchIndex,
            _settingsSearchMatches.Count,
            gesture == SettingsSearchGesture.StepBack);
        SettingsSearchEntry entry = _settingsSearchMatches[_settingsSearchMatchIndex];
        FrameworkElement jumpTarget = ResolveSettingsSearchJumpTarget(entry.Target);

        // Selecting the tabs is not enough: a match inside a collapsed expander was jumped to with
        // nothing on screen and nothing highlighted. Every tab and expander on the way is opened.
        Mw_SettingsSubTabControl.SelectedItem = entry.Section;
        RevealSettingsElement(jumpTarget);
        if (DataContext is MainViewModel searchVm)
        {
            Mw_SettingsSearchHintText.Text = BuildSettingsSearchPositionHint(
                searchVm.Localize,
                _settingsSearchMatchIndex + 1,
                _settingsSearchMatches.Count);
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                entry.Section.UpdateLayout();
                jumpTarget.UpdateLayout();
                Rect targetArea = new(
                    0,
                    0,
                    Math.Max(jumpTarget.ActualWidth, 1),
                    Math.Max(jumpTarget.ActualHeight, 1) + 72);
                jumpTarget.BringIntoView(targetArea);
                HighlightSettingsSearchTarget(jumpTarget);
            }));

        e.Handled = true;
    }

    private List<SettingsSearchEntry> GetSettingsSearchIndex()
    {
        if (_settingsSearchIndex is not null)
        {
            return _settingsSearchIndex;
        }

        List<SettingsSearchEntry> entries = [];
        foreach (TabItem section in SettingsRailSections(Mw_SettingsSubTabControl))
        {
            AddSettingsSearchEntries((DependencyObject)section.Content, section, entries);
        }

        _settingsSearchIndex = entries;
        return _settingsSearchIndex;
    }

    internal static void AddSettingsSearchEntries(
        DependencyObject node,
        TabItem section,
        List<SettingsSearchEntry> entries)
    {
        // A tab control inside a section: its pages belong to the same rail section, and the
        // jump opens the inner page on the way, as it opens an expander.
        if (node is System.Windows.Controls.TabControl tabControl)
        {
            foreach (object item in tabControl.Items)
            {
                if (item is TabItem tabItem && tabItem.Content is DependencyObject tabContent)
                {
                    AddSettingsSearchEntries(tabContent, section, entries);
                }
            }

            return;
        }

        if (node is TextBlock or System.Windows.Controls.CheckBox)
        {
            entries.Add(new SettingsSearchEntry((FrameworkElement)node, section));
            return;
        }

        // An expander's header is the only label of what it folds away.
        if (node is Expander { Header: string })
        {
            entries.Add(new SettingsSearchEntry((FrameworkElement)node, section));
        }

        // A hint that exists only as a tooltip - most of the RDP check boxes, the host pool
        // fields - is text the user can read on hover and could not search for.
        if (node is FrameworkElement { ToolTip: string } withTooltip
            && node is not ContentControl { Content: string })
        {
            entries.Add(new SettingsSearchEntry(withTooltip, section));
        }

        // A control whose Content is a plain string puts no TextBlock in the logical tree,
        // so the walk below can never reach its label and the search answers "no matching
        // settings" for words the user is reading. Only string Content is taken here: a
        // button wrapping a TextBlock is still indexed through that TextBlock, and the list
        // of types stays explicit so the index does not swell with template-level controls.
        if (node is ContentControl { Content: string } contentControl
            && contentControl is System.Windows.Controls.Button
                or System.Windows.Controls.RadioButton
                or ComboBoxItem)
        {
            entries.Add(new SettingsSearchEntry(contentControl, section));
            return;
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dependencyObject)
            {
                AddSettingsSearchEntries(dependencyObject, section, entries);
            }
        }
    }

    internal static string GetSettingsSearchEntryText(SettingsSearchEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        string own = entry.Target switch
        {
            TextBlock textBlock => textBlock.Text ?? string.Empty,
            ContentControl { Content: string text } => text,
            Expander { Header: string header } => header,
            _ => string.Empty,
        };

        return entry.Target.ToolTip is string tooltip && tooltip.Length > 0
            ? own.Length == 0 ? tooltip : own + " " + tooltip
            : own;
    }

    /// <summary>
    /// Whether a settings search query matches a text, ignoring case and accents.
    /// </summary>
    /// <remarks>
    /// "delai" has to find "Délai": French labels are full of accents a search box is often typed
    /// without, and an ordinal-ignore-case comparison missed every one of them.
    /// </remarks>
    internal static bool SettingsSearchMatches(string text, string query)
        => !string.IsNullOrEmpty(query)
            && System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                text ?? string.Empty,
                query,
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    /// <summary>
    /// Whether a jump could show the element: nothing on its logical path is hidden.
    /// </summary>
    /// <remarks>
    /// An unselected tab and a collapsed expander hide content without collapsing it, and the
    /// jump opens both. Anything collapsed for another reason - the vault controls with the vault
    /// off, a provider's fields with another provider selected - was counted and then jumped to
    /// with nothing on screen.
    /// </remarks>
    internal static bool IsSettingsSearchEntryReachable(FrameworkElement target)
    {
        for (DependencyObject? node = target; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves the element a match jumps to, which is not always the element that matched.
    /// </summary>
    /// <remarks>
    /// A ComboBoxItem lives in a popup that is closed when the jump happens: it has no
    /// rendered size to bring into view and no visible background to highlight. The owning
    /// ComboBox is the thing on screen, so the jump lands there. The walk is logical because
    /// a closed popup gives the item no visual parent.
    /// </remarks>
    internal static FrameworkElement ResolveSettingsSearchJumpTarget(FrameworkElement target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (target is not ComboBoxItem)
        {
            return target;
        }

        for (DependencyObject? node = LogicalTreeHelper.GetParent(target);
            node is not null;
            node = LogicalTreeHelper.GetParent(node))
        {
            if (node is System.Windows.Controls.ComboBox comboBox)
            {
                return comboBox;
            }
        }

        return target;
    }

    private void HighlightSettingsSearchTarget(FrameworkElement target)
    {
        ClearSettingsSearchHighlight();

        if (TryFindResource("AccentBrush") is not Brush accentBrush)
        {
            return;
        }

        FrameworkElement highlightElement = GetSettingsSearchHighlightElement(target);
        Brush highlightBrush = accentBrush.CloneCurrentValue();
        highlightBrush.Opacity = TryFindResource("OpacitySearchHighlight") is double opacity
            ? opacity
            : SettingsSearchHighlightFallbackOpacity;

        _settingsSearchHighlightElement = highlightElement;
        _settingsSearchHighlightOriginalBackground = GetSettingsSearchBackground(highlightElement);
        SetSettingsSearchBackground(highlightElement, highlightBrush);

        DispatcherTimer timer = new()
        {
            Interval = SettingsSearchHighlightDuration,
        };
        timer.Tick += OnSettingsSearchHighlightTimerTick;
        _settingsSearchHighlightTimer = timer;
        timer.Start();
    }

    private void OnSettingsSearchHighlightTimerTick(object? sender, EventArgs e)
    {
        ClearSettingsSearchHighlight();
    }

    private void ClearSettingsSearchHighlight()
    {
        if (_settingsSearchHighlightTimer is not null)
        {
            _settingsSearchHighlightTimer.Stop();
            _settingsSearchHighlightTimer.Tick -= OnSettingsSearchHighlightTimerTick;
            _settingsSearchHighlightTimer = null;
        }

        if (_settingsSearchHighlightElement is not null)
        {
            SetSettingsSearchBackground(_settingsSearchHighlightElement, _settingsSearchHighlightOriginalBackground);
            _settingsSearchHighlightElement = null;
            _settingsSearchHighlightOriginalBackground = null;
        }
    }

    private static FrameworkElement GetSettingsSearchHighlightElement(FrameworkElement target)
    {
        if (target is System.Windows.Controls.CheckBox)
        {
            System.Windows.Controls.Panel? panel = FindAncestor<System.Windows.Controls.Panel>(target);
            if (panel is not null)
            {
                return panel;
            }

            Border? border = FindAncestor<Border>(target);
            if (border is not null)
            {
                return border;
            }
        }

        return target;
    }

    private static Brush? GetSettingsSearchBackground(FrameworkElement element)
    {
        if (element is TextBlock textBlock)
        {
            return textBlock.Background;
        }

        if (element is System.Windows.Controls.Panel panel)
        {
            return panel.Background;
        }

        if (element is Border border)
        {
            return border.Background;
        }

        if (element is System.Windows.Controls.Control control)
        {
            return control.Background;
        }

        return null;
    }

    private static void SetSettingsSearchBackground(FrameworkElement element, Brush? background)
    {
        if (element is TextBlock textBlock)
        {
            textBlock.Background = background;
            return;
        }

        if (element is System.Windows.Controls.Panel panel)
        {
            panel.Background = background;
            return;
        }

        if (element is Border border)
        {
            border.Background = background;
            return;
        }

        if (element is System.Windows.Controls.Control control)
        {
            control.Background = background;
        }
    }

    /// <summary>Takes keyboard focus to the settings box bound to <paramref name="property"/>.</summary>
    private void FocusSettingsField(string property)
    {
        if (FindSettingsField(Mw_SettingsSubTabControl, property) is not { } box)
        {
            return;
        }

        RevealSettingsElement(box);
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                box.BringIntoView();
                box.Focus();
                Keyboard.Focus(box);
            }));
    }

    /// <summary>
    /// Shows the settings control named <paramref name="elementName"/>: opens every tab and expander
    /// it sits in, scrolls it into view, highlights it like a search match and gives it focus.
    /// </summary>
    /// <remarks>
    /// The posture card names its targets by x:Name, which a guard checks against this markup. A
    /// target that cannot take focus - disabled, or a text line - is still revealed and highlighted.
    /// </remarks>
    private void NavigateToSettingsElement(string elementName)
    {
        if (FindName(elementName) is not FrameworkElement target)
        {
            return;
        }

        RevealSettingsElement(target);
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                target.BringIntoView();
                HighlightSettingsSearchTarget(target);
                if (target.Focusable && target.IsEnabled)
                {
                    target.Focus();
                    Keyboard.Focus(target);
                }
            }));
    }

    /// <summary>
    /// Finds the settings text box whose Text is bound to <c>Settings.</c><paramref name="property"/>.
    /// </summary>
    /// <remarks>
    /// Walks the logical tree, which holds the content of tabs that have never been shown; the
    /// visual tree of an unselected tab does not exist yet.
    /// </remarks>
    internal static System.Windows.Controls.TextBox? FindSettingsField(DependencyObject root, string property)
    {
        string path = Converters.SettingsFieldErrorConverter.SettingsPathPrefix + property;
        if (root is System.Windows.Controls.TextBox box
            && string.Equals(
                System.Windows.Data.BindingOperations
                    .GetBindingExpression(box, System.Windows.Controls.TextBox.TextProperty)?
                    .ParentBinding.Path?.Path,
                path,
                StringComparison.Ordinal))
        {
            return box;
        }

        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject node && FindSettingsField(node, property) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Makes a settings element reachable: selects every tab that holds it and opens every
    /// expander it sits in.
    /// </summary>
    internal static void RevealSettingsElement(DependencyObject element)
    {
        for (DependencyObject? node = LogicalTreeHelper.GetParent(element);
            node is not null;
            node = LogicalTreeHelper.GetParent(node))
        {
            if (node is TabItem tab)
            {
                tab.IsSelected = true;
            }
            else if (node is Expander expander)
            {
                expander.IsExpanded = true;
            }
        }
    }

    private void OnSettingsSearchClearClick(object sender, RoutedEventArgs e)
    {
        Mw_SettingsSearchBox.Text = string.Empty;
        Mw_SettingsSearchBox.Focus();
    }

    /// <summary>
    /// Searches the settings for the "Modified" marker, so the search counts and walks the settings
    /// that differ from their factory default.
    /// </summary>
    /// <remarks>
    /// The search is a walk, not a filter: nothing on the panel hides a non-matching row, and a
    /// second visibility mechanism over every row of six tabs was not worth what it would cost.
    /// The markers are what makes this exact: a marker is collapsed while its value is the default,
    /// and the search skips anything collapsed, so the count is the number of modified settings.
    /// </remarks>
    private void OnSettingsFindModifiedClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        Mw_SettingsSearchBox.Text = vm.Localize("SettingsModifiedBadge");
        Mw_SettingsSearchBox.CaretIndex = Mw_SettingsSearchBox.Text.Length;
        Mw_SettingsSearchBox.Focus();
    }

    /// <summary>
    /// Returns true when the keyboard focus is inside embedded content (terminal
    /// WebView2 or WebView2-based tool view), meaning single-modifier shortcuts
    /// should be forwarded to the content instead of being intercepted by the shell.
    /// Includes a fallback for tool sessions where WebView2 HWND focus tracking
    /// is unreliable (draw.io iframe, etc.).
    /// </summary>
    private bool IsEmbeddedContentFocused()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        // Direct WebView2 focus detection (works when WPF properly tracks HWND focus)
        if (focused is Microsoft.Web.WebView2.Wpf.WebView2
            || FindAncestor<Views.EmbeddedSshView>(focused) is not null
            || FindAncestor<Views.EmbeddedVncView>(focused) is not null
            || FindAncestor<Views.EmbeddedWebView>(focused) is not null)
        {
            return true;
        }

        return false;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        _lastKeyEventSource = e.OriginalSource;
        if (_keyboardShortcutService.TryHandle(e))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Wires every Heimdall keyboard shortcut into the
    /// <see cref="KeyboardShortcutService"/>. Called once from the
    /// constructor after the service is resolved from DI.
    /// </summary>
    private void RegisterKeyboardShortcuts()
    {
        // While the workspace is locked no shortcut acts: the sessions are only masked behind the
        // overlay, and a shortcut reaching them (masked copy, edit, delete, close) would act on
        // what the lock is there to hide.
        _keyboardShortcutService.IsSuspended = IsWorkspaceLockedNow;

        // ── Server list ──────────────────────────────────────────────
        // Ctrl+N: add server (always - never gated by terminal focus, matches legacy)
        _keyboardShortcutService.Register(Key.N, ModifierKeys.Control, () =>
        {
            if (GetMainVm() is { } vm)
                TryExecute(vm.ServerList.AddServerCommand);
        });

        // Delete: delete selected server (single-key, modifier-laxist, terminal-gated)
        _keyboardShortcutService.Register(Key.Delete, ModifierKeys.None, () =>
        {
            if (GetMainVm() is { } vm && vm.ServerList.SelectedServer is { } selected)
                TryExecute(vm.ServerList.DeleteServerCommand, selected);
        }, canExecute: () => !IsTerminalFocusedContext());

        // Ctrl+E: edit selected server (terminal-gated)
        _keyboardShortcutService.Register(Key.E, ModifierKeys.Control, () =>
        {
            if (GetMainVm() is { } vm && vm.ServerList.SelectedServer is { } selected)
                TryExecute(vm.ServerList.EditServerCommand, selected);
        }, canExecute: () => !IsTerminalFocusedContext());

        // ── Sidebar / filter (terminal-gated) / palette ──────────────
        // Ctrl+F: focus filter box
        _keyboardShortcutService.Register(Key.F, ModifierKeys.Control, () =>
        {
            Mw_FilterBox.Focus();
            Mw_FilterBox.SelectAll();
        }, canExecute: () => CanFocusServerFilter(IsTerminalFocusedContext(), Mw_FilterBox.IsVisible));

        // Ctrl+F on the Settings tab: focus the settings search. Registered after the sessions
        // filter, whose own gate needs the filter box on screen, so the two never compete.
        RegisterSettingsSearchShortcut(
            _keyboardShortcutService,
            IsTerminalFocusedContext,
            () => GetMainVm()?.IsSettingsTabSelected == true,
            () =>
            {
                Mw_SettingsSearchBox.Focus();
                Mw_SettingsSearchBox.SelectAll();
            });

        // Ctrl+B: toggle sidebar
        _keyboardShortcutService.Register(Key.B, ModifierKeys.Control,
            ToggleSidebar,
            canExecute: () => !IsTerminalFocusedContext());

        RegisterPropertiesPanelShortcut(
            _keyboardShortcutService,
            () =>
            {
                if (GetMainVm() is not { } vm)
                {
                    return;
                }

                if (SessionPropertiesPanelLayout.ShortcutReveals(vm.Sidebar.IsToolsTabActive, _uiState.IsSidebarHidden))
                {
                    vm.ServerList.ShowPropertiesPanel = true;
                    vm.Sidebar.SetActiveTab(isTools: false);
                    if (_uiState.IsSidebarHidden)
                    {
                        ToggleSidebar();
                    }

                    return;
                }

                vm.ServerList.ShowPropertiesPanel = !vm.ServerList.ShowPropertiesPanel;
            },
            () => !IsTerminalFocusedContext());

        // Ctrl+K: open command palette (never terminal-gated; quick access must work
        // from inside a session too, so the palette intentionally wins over the
        // terminal's own Ctrl+K binding).
        _keyboardShortcutService.Register(
            Key.K,
            ModifierKeys.Control,
            OpenCommandPalette);

        // Ctrl+L (lock workspace) is intentionally NOT registered here: it is handled by
        // the system-wide low-level keyboard hook (OnLowLevelKeyboardHookKeyDown) so it
        // wins even while an out-of-process WebView2 terminal or an ActiveX RDP surface
        // owns focus (the bubbling KeyDown path used by this service is swallowed by those
        // surfaces, and a shell binds Ctrl+L to clear-screen). See MainWindow.WindowUI.cs.

        // Ctrl+Alt+B: toggle broadcast mode. Deliberately not terminal-gated so
        // it works while typing inside a session terminal; Ctrl+B alone already
        // toggles the sidebar, so the Alt modifier avoids that conflict.
        _keyboardShortcutService.Register(Key.B, ModifierKeys.Control | ModifierKeys.Alt, () =>
        {
            if (GetMainVm() is { } vm)
                vm.Session.ToggleBroadcastCommand.Execute(null);
        });

        // ── Settings panel ───────────────────────────────────────────
        // Ctrl+,: open the Settings tab. Checking the nav rail button is what a click does: it
        // runs OnSettingsTabChecked, so the tab switch and its bookkeeping are the click's own.
        // Not terminal-gated, like Ctrl+K: reaching Settings from inside a session is the point.
        RegisterOpenSettingsShortcut(_keyboardShortcutService, () => TabSettings.IsChecked = true);

        // Ctrl+S: save the settings panel (terminal-gated, Settings tab only)
        RegisterSaveSettingsShortcut(
            _keyboardShortcutService,
            IsTerminalFocusedContext,
            () => GetMainVm()?.IsSettingsTabSelected == true,
            SaveSettingsFromShortcut);

        // ── Ctrl+Shift combos (NOT terminal-gated) ───────────────────
        // Ctrl+Shift+S: screenshot active session
        _keyboardShortcutService.Register(Key.S, ModifierKeys.Control | ModifierKeys.Shift, () =>
        {
            if (GetMainVm() is { } vm)
                CaptureActiveSessionScreenshot(vm);
        });

        // Ctrl+Shift+N: launch network scanner
        _keyboardShortcutService.Register(Key.N, ModifierKeys.Control | ModifierKeys.Shift, () =>
        {
            if (GetMainVm() is { } vm)
                _ = LaunchNetworkScannerAsync(vm);
        });

        // Ctrl+Shift+T: toggle sidebar tab (Sessions ↔ Tools)
        _keyboardShortcutService.Register(Key.T, ModifierKeys.Control | ModifierKeys.Shift, () =>
        {
            if (GetMainVm() is { } vm)
                vm.Sidebar.ToggleTabCommand.Execute(null);
        });

        // Ctrl+Shift+O: toggle split orientation on the active split session
        _keyboardShortcutService.Register(Key.O, ModifierKeys.Control | ModifierKeys.Shift, () =>
        {
            if (GetMainVm() is { Connection.ActiveSession: { IsSplit: true } splitSession } vm)
                vm.ToggleSplitOrientation(splitSession);
        });

        // Ctrl+Shift+M: copy the active terminal's output with its secrets masked. Gated on the
        // tab having a readable terminal pane, so on an RDP or VNC tab the key is not swallowed
        // (remote desktops use the chord). Deliberately absent from the low-level global router.
        RegisterMaskedCopyShortcut(
            _keyboardShortcutService,
            () => GetMainVm() is { } vm && vm.MaskedCopy.CanRun(vm.Connection.ActiveSession),
            () => GetMainVm()?.MaskedCopy.Start(GetMainVm()?.Connection.ActiveSession));

        // ── Session lifecycle ────────────────────────────────────────
        RegisterCloseTabShortcuts(
            _keyboardShortcutService,
            IsTerminalFocusedContext,
            () =>
            {
                if (GetMainVm() is { Connection.ActiveSession: { } active } vm)
                    TryExecute(vm.Connection.CloseSessionCommand, active);
            });

        // Ctrl+Tab: cycle to next session, skipping tabs folded away in a collapsed folder
        _keyboardShortcutService.Register(Key.Tab, ModifierKeys.Control, () =>
            GetMainVm()?.Connection.SelectAdjacentTab(1));

        // Ctrl+Shift+Tab: cycle to previous session, same skipping
        _keyboardShortcutService.Register(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, () =>
            GetMainVm()?.Connection.SelectAdjacentTab(-1));

        RegisterTabNavigationShortcuts(
            _keyboardShortcutService,
            IsTerminalFocusedContext,
            step => GetMainVm()?.Connection.SelectAdjacentTab(step),
            step => GetMainVm()?.Connection.MoveActiveTab(step),
            ordinal => GetMainVm()?.Connection.SelectTabAtOrdinal(ordinal),
            () => GetMainVm()?.Session.ReopenClosedTab());

        // ── Modifier-laxist function keys (legacy: fire regardless of modifiers) ──
        // F1: show keyboard shortcut help
        _keyboardShortcutService.Register(Key.F1, ModifierKeys.None, ShowKeyboardShortcutHelp);

        // F11: toggle fullscreen. Keep this strict even though the shortcut
        // service treats None as laxist for legacy bindings; modified F11
        // belongs to the focused app/session.
        _keyboardShortcutService.Register(
            Key.F11,
            ModifierKeys.None,
            ToggleFullscreen,
            canExecute: () => Keyboard.Modifiers == ModifierKeys.None && !IsCommandPaletteOpen());

        // Escape: exit fullscreen (only when fullscreen)
        _keyboardShortcutService.Register(Key.Escape, ModifierKeys.None,
            ToggleFullscreen,
            canExecute: () => _uiState.IsFullscreen && Keyboard.Modifiers == ModifierKeys.None && !IsCommandPaletteOpen());

        // ── TreeView context menu ────────────────────────────────────
        // Apps key: open context menu (terminal-gated, modifier-laxist)
        _keyboardShortcutService.Register(Key.Apps, ModifierKeys.None, () =>
        {
            if (GetMainVm() is { } vm)
                OpenTreeViewKeyboardContextMenu(vm);
        }, canExecute: () => !IsTerminalFocusedContext());

        // Shift+F10: open context menu (strict modifier, terminal-gated)
        _keyboardShortcutService.Register(Key.F10, ModifierKeys.Shift, () =>
        {
            if (GetMainVm() is { } vm)
                OpenTreeViewKeyboardContextMenu(vm);
        }, canExecute: () => !IsTerminalFocusedContext());
    }

    /// <summary>
    /// Registers Ctrl+Shift+M, "Copy output, secrets masked".
    /// </summary>
    /// <param name="service">Dispatcher the binding is added to.</param>
    /// <param name="hasTerminalSource">Whether the active tab has a terminal pane that can be read.</param>
    /// <param name="copyMasked">Starts the copy flow for the active tab.</param>
    /// <remarks>
    /// The gate decides who owns the keystroke: the shortcut service marks the event handled for
    /// any binding whose canExecute passes, so without it the chord would be swallowed on a tab
    /// that has no terminal text, an RDP or VNC tab whose remote desktop binds the same chord.
    /// Taken as parameters rather than read from this window so the gate can be exercised without one.
    /// </remarks>
    internal static void RegisterMaskedCopyShortcut(
        KeyboardShortcutService service,
        Func<bool> hasTerminalSource,
        Action copyMasked)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(hasTerminalSource);
        ArgumentNullException.ThrowIfNull(copyMasked);

        service.Register(Key.M, ModifierKeys.Control | ModifierKeys.Shift, copyMasked, canExecute: hasTerminalSource);
    }

    /// <summary>
    /// Registers the two keys that close the active tab.
    /// </summary>
    /// <param name="service">Dispatcher the bindings are added to.</param>
    /// <param name="isTerminalFocused">Whether embedded session content owns focus.</param>
    /// <param name="closeActiveTab">Closes the active tab, asking first when it is connected.</param>
    /// <remarks>
    /// <para>Ctrl+W is left to a focused terminal, where a shell binds it to delete-word.</para>
    /// <para>Ctrl+F4, the Windows document-close key, is not: a shell has no use for it, so it
    /// closes the tab from a terminal too, which left a keyboard user in a terminal with no way
    /// to close it. The low-level hook brings it out of a WebView2 terminal, and leaves it to a
    /// focused RDP view, where it belongs to the remote application.</para>
    /// <para>Taken as parameters rather than read from this window so the gates can be exercised
    /// without one.</para>
    /// </remarks>
    internal static void RegisterCloseTabShortcuts(
        KeyboardShortcutService service,
        Func<bool> isTerminalFocused,
        Action closeActiveTab)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(isTerminalFocused);
        ArgumentNullException.ThrowIfNull(closeActiveTab);

        service.Register(Key.W, ModifierKeys.Control, closeActiveTab, canExecute: () => !isTerminalFocused());
        service.Register(Key.F4, ModifierKeys.Control, closeActiveTab);
    }

    /// <summary>
    /// Registers the browser keys for moving between tabs, moving a tab, and reopening a closed one.
    /// </summary>
    /// <param name="service">Dispatcher the bindings are added to.</param>
    /// <param name="isTerminalFocused">Whether embedded session content owns focus.</param>
    /// <param name="selectAdjacent">Selects the next (1) or previous (-1) tab.</param>
    /// <param name="moveActive">Moves the active tab right (1) or left (-1).</param>
    /// <param name="selectOrdinal">Selects the tab at a 1-based ordinal, 9 meaning the last.</param>
    /// <param name="reopenClosed">Reopens the tabs of the most recent close.</param>
    /// <remarks>
    /// <para>Ctrl+PgUp and Ctrl+PgDn, with Shift to move the tab, are taken from a terminal too,
    /// as Ctrl+Tab is: a shell has no use for them. A focused RDP view keeps them (see
    /// <see cref="LowLevelGlobalShortcutRouter"/>), where they switch the sheet or the tab of the
    /// remote application.</para>
    /// <para>Ctrl+1 to Ctrl+9 and Ctrl+Shift+R are left to a focused terminal: a terminal sends
    /// Ctrl+3 as Escape and Ctrl+2 as NUL, and Ctrl+Shift+T, the browser's reopen key, already
    /// toggles the tools panel here.</para>
    /// </remarks>
    internal static void RegisterTabNavigationShortcuts(
        KeyboardShortcutService service,
        Func<bool> isTerminalFocused,
        Action<int> selectAdjacent,
        Action<int> moveActive,
        Action<int> selectOrdinal,
        Action reopenClosed)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(isTerminalFocused);
        ArgumentNullException.ThrowIfNull(selectAdjacent);
        ArgumentNullException.ThrowIfNull(moveActive);
        ArgumentNullException.ThrowIfNull(selectOrdinal);
        ArgumentNullException.ThrowIfNull(reopenClosed);

        service.Register(Key.PageDown, ModifierKeys.Control, () => selectAdjacent(1));
        service.Register(Key.PageUp, ModifierKeys.Control, () => selectAdjacent(-1));
        service.Register(Key.PageDown, ModifierKeys.Control | ModifierKeys.Shift, () => moveActive(1));
        service.Register(Key.PageUp, ModifierKeys.Control | ModifierKeys.Shift, () => moveActive(-1));

        for (int ordinal = 1; ordinal <= ConnectionViewModel.LastTabOrdinal; ordinal++)
        {
            int captured = ordinal;
            service.Register(
                Key.D1 + (ordinal - 1),
                ModifierKeys.Control,
                () => selectOrdinal(captured),
                canExecute: () => !isTerminalFocused());
        }

        service.Register(
            Key.R,
            ModifierKeys.Control | ModifierKeys.Shift,
            reopenClosed,
            canExecute: () => !isTerminalFocused());
    }

    /// <summary>
    /// Registers Ctrl+S on the settings panel's Save.
    /// </summary>
    /// <param name="service">Dispatcher the binding is added to.</param>
    /// <param name="isTerminalFocused">Whether embedded session content owns focus.</param>
    /// <param name="isSettingsTabSelected">Whether the settings panel is the visible tab.</param>
    /// <param name="save">Runs the settings panel's Save.</param>
    /// <remarks>
    /// <para>
    /// Both gates decide who owns the keystroke, not merely when saving would be useful. A
    /// shell binds Ctrl+S itself, so a user typing inside a session keeps it; and the shortcut
    /// service marks the event handled for any binding whose canExecute passes, so away from
    /// the settings panel this binding would swallow a key it has nothing to do with.
    /// </para>
    /// <para>
    /// The exact Control mask is what keeps the binding clear of Ctrl+Shift+S (session
    /// screenshot), which the service matches by modifier equality. A
    /// <see cref="ModifierKeys.None"/> registration would be laxist there and would also
    /// claim every bare "s" typed into a settings field.
    /// </para>
    /// <para>
    /// Taken as parameters rather than read from this window so the gates can be exercised
    /// without one.
    /// </para>
    /// </remarks>
    internal static void RegisterSaveSettingsShortcut(
        KeyboardShortcutService service,
        Func<bool> isTerminalFocused,
        Func<bool> isSettingsTabSelected,
        Action save)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(isTerminalFocused);
        ArgumentNullException.ThrowIfNull(isSettingsTabSelected);
        ArgumentNullException.ThrowIfNull(save);

        service.Register(
            Key.S,
            ModifierKeys.Control,
            save,
            canExecute: () => !isTerminalFocused() && isSettingsTabSelected());
    }

    /// <summary>
    /// Registers Ctrl+, on opening the Settings tab.
    /// </summary>
    /// <param name="service">Dispatcher the binding is added to.</param>
    /// <param name="openSettingsTab">Opens the Settings tab the way its nav rail button does.</param>
    /// <remarks>
    /// The exact Control mask keeps a bare comma typed into a field, and Ctrl+Shift+comma, with
    /// whatever has focus. Parameters, not window state, so the gesture can be exercised without one.
    /// </remarks>
    /// <summary>
    /// Registers Ctrl+Shift+B, which shows or hides the properties panel under the tree.
    /// </summary>
    /// <remarks>
    /// Gated like Ctrl+B, its neighbour that shows or hides the sidebar, so a focused terminal
    /// keeps the chord. Parameters, not window state, so the gesture can be exercised without one.
    /// </remarks>
    internal static void RegisterPropertiesPanelShortcut(
        KeyboardShortcutService service,
        Action togglePropertiesPanel,
        Func<bool> canExecute)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(togglePropertiesPanel);
        ArgumentNullException.ThrowIfNull(canExecute);

        service.Register(Key.B, ModifierKeys.Control | ModifierKeys.Shift, togglePropertiesPanel, canExecute);
    }

    internal static void RegisterOpenSettingsShortcut(
        KeyboardShortcutService service,
        Action openSettingsTab)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(openSettingsTab);

        service.Register(Key.OemComma, ModifierKeys.Control, openSettingsTab);
    }

    /// <summary>
    /// Registers Ctrl+F on the settings search box while the Settings tab is shown.
    /// </summary>
    /// <remarks>
    /// The sessions filter owns Ctrl+F elsewhere, and its gate already refuses the key when its box
    /// is off screen, which it is on the Settings tab; this binding sits behind it and takes the
    /// key only there. Parameters, not window state, so the gates can be exercised without one.
    /// </remarks>
    internal static void RegisterSettingsSearchShortcut(
        KeyboardShortcutService service,
        Func<bool> isTerminalFocused,
        Func<bool> isSettingsTabSelected,
        Action focusSearch)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(isTerminalFocused);
        ArgumentNullException.ThrowIfNull(isSettingsTabSelected);
        ArgumentNullException.ThrowIfNull(focusSearch);

        service.Register(
            Key.F,
            ModifierKeys.Control,
            focusSearch,
            canExecute: () => !isTerminalFocused() && isSettingsTabSelected());
    }

    /// <summary>
    /// What Ctrl+S does on the Settings tab: commits the field being typed into, then saves.
    /// </summary>
    /// <remarks>
    /// The Git token is not a buffered setting and Save does not write it, but the keystroke leaves
    /// its field focused all the same, so its pending edit is committed here as LostFocus would.
    /// </remarks>
    private void SaveSettingsFromShortcut()
    {
        CommitPendingEdit(Keyboard.FocusedElement);
        _ = CommitPendingCmdLibTokenAsync();
        if (GetMainVm() is { } vm)
            TryExecute(vm.Settings.SaveCommand);
    }

    /// <summary>
    /// Pushes the focused text box's pending edit into its binding source.
    /// </summary>
    /// <remarks>
    /// Clicking Save works without this because the button takes keyboard focus, so the box
    /// fires LostFocus and commits before the command runs. A keystroke moves no focus, so
    /// ten settings boxes bound with the default LostFocus trigger would have been saved at
    /// their pre-edit value - and the dirty flag cleared anyway, so every unsaved-changes
    /// signal in the shell would then say there was nothing pending. A save gesture that
    /// drops the field being typed into is worse than no shortcut at all.
    /// <para>Takes the focused element as a parameter so the rule can be exercised without
    /// a window.</para>
    /// </remarks>
    internal static void CommitPendingEdit(IInputElement? focused)
    {
        if (focused is System.Windows.Controls.TextBox box)
        {
            System.Windows.Data.BindingOperations
                .GetBindingExpression(box, System.Windows.Controls.TextBox.TextProperty)
                ?.UpdateSource();
        }
    }

    /// <summary>
    /// Decides whether Ctrl+F can hand keyboard focus to the sessions filter box.
    /// </summary>
    /// <param name="terminalFocused">Whether embedded session content owns focus.</param>
    /// <param name="filterVisible">Whether the filter box is on screen.</param>
    /// <remarks>
    /// The filter box lives inside the sessions-tab subtree, so it is collapsed on every other
    /// tab, and a collapsed TextBox cannot take keyboard focus. The shortcut service consumes
    /// the key for any binding whose canExecute passes, so without the visibility term the
    /// shortcut claims a keystroke it cannot act on.
    /// </remarks>
    internal static bool CanFocusServerFilter(bool terminalFocused, bool filterVisible)
        => !terminalFocused && filterVisible;

    private MainViewModel? GetMainVm() => DataContext as MainViewModel;

    // ── Workspace lock overlay ───────────────────────────────────────────────

    private void OnLockOverlayUnlockClick(object sender, RoutedEventArgs e) => SubmitLockOverlay();

    private void OnLockOverlayPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitLockOverlay();
            e.Handled = true;
        }
    }

    private void OnLockOverlayVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is System.Windows.Controls.PasswordBox box)
        {
            box.Focus();
        }
    }

    private void SubmitLockOverlay()
    {
        if (GetMainVm()?.LockOverlayViewModel is not { } vm)
        {
            return;
        }

        // Read via SecurePassword and marshal to a pinned char[]; the VM zeroes it.
        using var secure = Mw_LockOverlayPasswordBox.SecurePassword;
        var password = Services.SecurePasswordHelper.ToChars(secure);
        Mw_LockOverlayPasswordBox.Clear();
        vm.UnlockCommand.Execute(password);
    }

    private void OpenCommandPalette()
    {
        if (GetMainVm() is not { } vm)
        {
            return;
        }

        vm.CommandPalette.OpenCommand.Execute(null);
        BeginFocusCommandPalette();
    }

    private bool IsWorkspaceLockedNow() => GetMainVm()?.IsWorkspaceLocked == true;

    private bool IsTerminalFocusedContext()
        => KeyboardShortcutService.IsTerminalFocused(_lastKeyEventSource ?? new object(), IsEmbeddedContentFocused);

    private static void TryExecute(System.Windows.Input.ICommand? command, object? parameter = null)
    {
        if (command is not null && command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
    }

    private bool _shortcutHelpDialogOpen;
    private bool _networkScannerRunning;

    private void ShowKeyboardShortcutHelp()
    {
        if (DataContext is not MainViewModel vm) return;

        // Reentrancy guard: ShowInfo is modal and runs a nested message loop.
        // F1 KeyDown messages already queued (fast taps, auto-repeat) are still
        // dispatched to this window by that loop, re-entering this handler and
        // stacking identical help dialogs.
        if (_shortcutHelpDialogOpen) return;

        _shortcutHelpDialogOpen = true;
        try
        {
            _dialogService.ShowInfo(
                vm.Localize("HelpShortcutsTitle"),
                vm.HelpShortcutsText);
        }
        finally
        {
            _shortcutHelpDialogOpen = false;
        }
    }

    /// <summary>
    /// Captures the active session tab content as an image and copies it to the clipboard.
    /// </summary>
    private void CaptureActiveSessionScreenshot(MainViewModel vm)
    {
        try
        {
            var session = vm.Connection.ActiveSession;
            if (session?.HostControl is not UIElement element)
            {
                return;
            }

            var bounds = new System.Windows.Size(element.RenderSize.Width, element.RenderSize.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(element);
            var bitmap = new RenderTargetBitmap(
                (int)(bounds.Width * dpi.DpiScaleX),
                (int)(bounds.Height * dpi.DpiScaleY),
                dpi.PixelsPerInchX,
                dpi.PixelsPerInchY,
                PixelFormats.Pbgra32);

            bitmap.Render(element);
            Clipboard.SetImage(bitmap);
            vm.StatusText = vm.Localize("ScreenshotCaptured");
        }
        catch
        {
            vm.StatusText = vm.Localize("ScreenshotFailed");
        }
    }

    private async Task LaunchNetworkScannerAsync(MainViewModel vm)
    {
        if (_networkScannerRunning) return;

        _networkScannerRunning = true;
        try
        {
            var progress = new Progress<(int Done, int Total, string Cidr)>(p =>
                vm.StatusText = string.Format(
                    vm.Localize("NetworkScannerScanning"),
                    p.Cidr,
                    p.Done,
                    p.Total));

            var result = await _networkScannerService.ScanAndPromptAsync(vm.Localize, vm.GetLocalizer(), progress);
            await ApplyNetworkScanResultAsync(vm, result);
        }
        finally
        {
            _networkScannerRunning = false;
        }
    }

    private static async Task ApplyNetworkScanResultAsync(MainViewModel vm, NetworkScanResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.StatusMessage))
        {
            vm.StatusText = result.StatusMessage;
        }

        if (!result.AddedToInventory)
        {
            return;
        }

        // The scan adds sessions and nothing else; a full configuration reload would also
        // reseed the Settings panel from disk and discard its unsaved edits.
        await vm.ReloadServerInventoryAsync();
    }

    // ── Sidebar Tab Selector (Servers / Tools) ──────────────────────────

    /// <summary>
    /// Opens the Tools tab. Wired from the empty-state "Explore tools" button.
    /// </summary>
    /// <remarks>
    /// This used to flip the sidebar only. The panel the user had just clicked was unchanged -
    /// same heading, same subtitle, same three buttons - and the one thing that moved was a
    /// 260px strip on the far left. Clicking again did nothing at all, since the sidebar was
    /// already on Tools, so the natural second try confirmed the button was dead. Checking
    /// TabTools runs OnToolsTabChecked, which is what the nav rail does: it switches the main
    /// area and populates the card browser.
    /// </remarks>
    private void OnEmptyExploreToolsClick(object sender, RoutedEventArgs e)
    {
        TabTools.IsChecked = true;
    }

    // ── Sidebar Tools tab - view-layer glue (state lives in SidebarViewModel) ──

    private void OnSidebarTabToolsChecked(object sender, RoutedEventArgs e)
    {
        (DataContext as MainViewModel)?.Sidebar.SetActiveTab(isTools: true);
    }

    private void OnSidebarTabSessionsChecked(object sender, RoutedEventArgs e)
    {
        (DataContext as MainViewModel)?.Sidebar.SetActiveTab(isTools: false);
    }

    private void OnSidebarToolsRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var treeViewItem = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (treeViewItem?.DataContext is not ViewModels.SidebarToolItemViewModel toolItem
            || DataContext is not MainViewModel vm)
        {
            _suppressSidebarLaunch = false;
            return;
        }

        _suppressSidebarLaunch = true;
        treeViewItem.IsSelected = true;
        treeViewItem.Focus();
        e.Handled = true;

        var menuItem = new MenuItem
        {
            Tag = toolItem.Id,
            Header = vm.Localize(
                vm.FavoriteToolIds.Contains(toolItem.Id, StringComparer.OrdinalIgnoreCase)
                    ? "TreeCtxRemoveFavorite"
                    : "TreeCtxAddFavorite")
        };
        AutomationProperties.SetName(
            menuItem,
            vm.Localize(
                vm.FavoriteToolIds.Contains(toolItem.Id, StringComparer.OrdinalIgnoreCase)
                    ? "A11yUnpinTool"
                    : "A11yPinTool"));
        menuItem.Click += OnSidebarToolContextMenuClick;

        var contextMenu = new ContextMenu
        {
            PlacementTarget = treeViewItem,
            Placement = PlacementMode.MousePoint
        };
        contextMenu.Closed += (_, _) => _suppressSidebarLaunch = false;
        contextMenu.Items.Add(menuItem);
        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => contextMenu.IsOpen = true));
    }

    private async void OnSidebarToolsSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        try
        {
            if (_suppressSidebarLaunch)
            {
                _suppressSidebarLaunch = false;
                return;
            }

            if (e.NewValue is not ViewModels.SidebarToolItemViewModel item) return;
            if (DataContext is not MainViewModel vm) return;
            if (IsSidebarSelectionByKeyboardBrowsing()) return;

            if (!await CheckUnsavedSettingsAsync()) { ClearSidebarToolSelection(item); return; }

            // Match the full-page Tools tab: make sure the session panel is visible
            // before opening the tool tab. Tab-strip navigation stays in the view.
            TabSessions.IsChecked = true;
            SwitchToTab(ShellTab.Sessions);

            await vm.Sidebar.LaunchToolAsync(item);

            // A selection change is what opens a tool: without this, a second click on it did nothing.
            ClearSidebarToolSelection(item);
        }
        catch (Exception ex) { Core.Logging.FileLogger.Error("Sidebar tool launch failed", ex); }
    }

    // Arrow keys move the selection through the list: they browse it and open nothing.
    private bool IsSidebarSelectionByKeyboardBrowsing() =>
        !_sidebarLaunchRequested && InputManager.Current.MostRecentInputDevice is KeyboardDevice;

    private void OnSidebarToolsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter
            || e.OriginalSource is not TreeViewItem { DataContext: ViewModels.SidebarToolItemViewModel item } container)
        {
            return;
        }

        e.Handled = true;
        SelectSidebarToolAgain(container, item);
    }

    // A click on a leaf that already has the selection raises no selection change; WPF raises one
    // for any other leaf, focused or not. A handled press keeps WPF from selecting a leaf again
    // after its launch dropped the selection, which opened the tool a second time.
    private void OnSidebarToolsLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var container = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is not ViewModels.SidebarToolItemViewModel item)
        {
            return;
        }

        // The second press of a double-click: the first one already opened the tool.
        if (e.ClickCount > 1)
        {
            e.Handled = true;
            return;
        }

        if (container.IsSelected)
        {
            container.Focus();
            e.Handled = true;
            SelectSidebarToolAgain(container, item);
        }
    }

    private void SelectSidebarToolAgain(TreeViewItem container, ViewModels.SidebarToolItemViewModel item)
    {
        ClearSidebarToolSelection(item);
        _sidebarLaunchRequested = true;
        try
        {
            container.IsSelected = true;
        }
        finally
        {
            _sidebarLaunchRequested = false;
        }
    }

    /// <summary>
    /// Drops the selection of a sidebar tool, after its launch or when the unsaved-settings guard
    /// cancelled it, so clicking the same tool again raises a new selection change.
    /// </summary>
    private void ClearSidebarToolSelection(ViewModels.SidebarToolItemViewModel item)
    {
        var container = FindTreeViewItemContainer(SidebarToolsTreeView, item);
        if (container is null)
        {
            return;
        }

        // The deselection raises SelectedItemChanged with a null item: the suppress flag makes the
        // handler return before it reaches the guard again.
        _suppressSidebarLaunch = true;
        try
        {
            container.IsSelected = false;
        }
        finally
        {
            _suppressSidebarLaunch = false;
        }
    }

    private static TreeViewItem? FindTreeViewItemContainer(ItemsControl parent, object item)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem direct)
        {
            return direct;
        }

        foreach (var child in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(child) is TreeViewItem childContainer
                && FindTreeViewItemContainer(childContainer, item) is { } found)
            {
                return found;
            }
        }

        return null;
    }
    private async void OnSidebarToolContextMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem
            || menuItem.Tag is not string toolId
            || DataContext is not MainViewModel vm)
        {
            return;
        }

        e.Handled = true;
        _suppressSidebarLaunch = false;
        await vm.ToggleFavoriteToolAsync(toolId);
    }

    // ── Tools Tab (dedicated full-page browser) ──────────────────────
    // State, search, filter and context labels live in ToolsTabViewModel.
    // The view keeps only: (a) the SectionsInvalidated handler that re-runs
    // the imperative ToolsTabPopulationService card rendering, (b) the two
    // card callbacks that are passed into that service, and (c) tab-strip
    // navigation on card click (which stays in the view layer).

    private void OnToolsTabSectionsInvalidated(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var visibleCount = _toolsTabPopulation.RefreshToolsTabSections(
            ToolsTabContent,
            vm,
            vm.ToolsTab.SearchText,
            OnToolsTabCardClickInternal,
            OnToolPinClickInternal);
        vm.ToolsTab.UpdateVisibleCount(visibleCount);
    }

    private void OnToolPinClickInternal(string toolId)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.ToolsTab.ToggleFavoriteCommand.Execute(toolId);
        }
    }

    private void OnToolsTabCardClickInternal(Core.Models.ToolDescriptor descriptor)
    {
        if (DataContext is not MainViewModel vm) return;
        TabSessions.IsChecked = true;
        SwitchToTab(ShellTab.Sessions);
        vm.ToolsTab.LaunchToolCommand.Execute(descriptor);
    }

    // ── Onboarding overlay ───────────────────────────────────────────

    private void ShowOnboardingOverlay(Heimdall.Core.Configuration.AppSettings settings)
    {
        var services = ((App)Application.Current).Services
            ?? throw new InvalidOperationException("Application service provider is not initialized.");

        _onboardingVm = services.GetRequiredService<OnboardingFlowViewModel>();
        _onboardingVm.Attach(settings);
        _onboardingVm.StepCompleted += OnOnboardingStepCompleted;
        _onboardingVm.Completed += OnOnboardingCompleted;
        _onboardingVm.PropertyChanged += OnOnboardingPropertyChanged;
        OnboardingOverlay.DataContext = _onboardingVm;
        _onboardingVm.Start();
        ApplyOnboardingStep();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
            () => OnboardingNextBtn.Focus());
    }

    private void OnOnboardingStepCompleted(object? sender, int stepIndex)
    {
        // Navigation now happens BEFORE a step is shown, in ApplyOnboardingStep, because a
        // spotlight has to point at something the user can see. This handler stays because the
        // view-model's contract still raises it, and because the final step's landing is decided
        // in OnOnboardingCompleted once persistence has succeeded.
    }

    private void OnOnboardingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OnboardingFlowViewModel.CurrentStep))
        {
            ApplyOnboardingStep();
        }
        else if (e.PropertyName == nameof(OnboardingFlowViewModel.IsVisible)
            && sender is OnboardingFlowViewModel { } onboarding
            && DataContext is MainViewModel vm)
        {
            vm.IsOnboardingActive = onboarding.IsVisible;
        }
    }

    private void OnOnboardingOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        // A spotlight that drifts is worse than none, so the geometry is recomputed rather than
        // cached. Resizing, maximising and a DPI change all land here.
        ApplyOnboardingStep();
    }

    /// <summary>
    /// Opens whatever tab the current step needs, then cuts the scrim around its target.
    /// </summary>
    /// <remarks>
    /// Order matters and it is the whole point: navigate first, measure second. The previous flow
    /// navigated after a step was completed, so its text described a tab the reader was not
    /// looking at - which is exactly the complaint that produced this change.
    ///
    /// A step whose target cannot be resolved degrades to a plain centred card. That is the
    /// honest failure: a ring around empty space would tell the user to look at nothing.
    /// </remarks>
    private void ApplyOnboardingStep()
    {
        if (_onboardingVm is not { IsVisible: true } vm)
        {
            return;
        }

        OnboardingFlowViewModel.Step? step = vm.CurrentStepDefinition;

        if (step?.ShellTab is { } tab)
        {
            if (string.Equals(tab, ShellTab.Sessions, StringComparison.Ordinal))
            {
                TabSessions.IsChecked = true;
                SwitchToTab(ShellTab.Sessions);
            }
            else if (string.Equals(tab, ShellTab.Tools, StringComparison.Ordinal))
            {
                TabTools.IsChecked = true;
                SwitchToTab(ShellTab.Tools);
            }
        }

        RevealOnboardingSessionSidebar(
            step,
            _uiState.IsSidebarHidden,
            () => (DataContext as MainViewModel)?.Sidebar.SetActiveTab(isTools: false),
            ToggleSidebar);

        // Let the layout settle after a tab switch, otherwise the target is measured at the
        // position it had before the switch, or at zero size because it has not been arranged yet.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => SpotlightOnboardingTarget(step)));
    }

    /// <summary>
    /// Shows the session list when the step points into it.
    /// </summary>
    /// <remarks>
    /// The sidebar has its own Sessions / Tools switch and can be hidden with Ctrl+B, and the
    /// shipped settings open it on Tools. Opening the Sessions tab of the shell therefore left the
    /// first three steps measuring a collapsed control, so they fell back to the centred card on
    /// every fresh profile. Showing is a toggle underneath, so a visible sidebar is left alone.
    /// </remarks>
    internal static void RevealOnboardingSessionSidebar(
        OnboardingFlowViewModel.Step? step,
        bool sidebarHidden,
        Action openSessionsSidebarTab,
        Action showSidebar)
    {
        if (step is not { InSessionSidebar: true })
        {
            return;
        }

        openSessionsSidebarTab();

        if (sidebarHidden)
        {
            showSidebar();
        }
    }

    private void SpotlightOnboardingTarget(OnboardingFlowViewModel.Step? step)
    {
        Rect surface = new(0, 0, OnboardingOverlay.ActualWidth, OnboardingOverlay.ActualHeight);
        if (surface.Width <= 0 || surface.Height <= 0)
        {
            return;
        }

        Rect? target = ResolveOnboardingTargetRect(step?.TargetElementName, surface);

        if (target is not { } hole)
        {
            OnboardingScrim.Data = new RectangleGeometry(surface);
            OnboardingSpotlightRing.Visibility = Visibility.Collapsed;
            OnboardingCard.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            OnboardingCard.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            OnboardingCard.Margin = new Thickness(0);
            return;
        }

        const double Pad = 6;
        Rect padded = new(
            hole.X - Pad,
            hole.Y - Pad,
            hole.Width + (Pad * 2),
            hole.Height + (Pad * 2));

        GeometryGroup scrim = new() { FillRule = FillRule.EvenOdd };
        scrim.Children.Add(new RectangleGeometry(surface));
        scrim.Children.Add(new RectangleGeometry(padded, 4, 4));
        OnboardingScrim.Data = scrim;

        OnboardingSpotlightRing.Visibility = Visibility.Visible;
        OnboardingSpotlightRing.Width = padded.Width;
        OnboardingSpotlightRing.Height = padded.Height;
        OnboardingSpotlightRing.Margin = new Thickness(padded.X, padded.Y, 0, 0);

        PlaceOnboardingCard(padded, surface);
    }

    /// <summary>
    /// Resolves a named control's rectangle in overlay coordinates.
    /// </summary>
    /// <remarks>
    /// Returns null rather than a guess whenever the control is missing, collapsed, not yet
    /// arranged, or lies outside the visible surface. Each of those would otherwise put a ring
    /// somewhere the user cannot act, which is worse than no ring at all.
    /// </remarks>
    private Rect? ResolveOnboardingTargetRect(string? elementName, Rect surface)
    {
        if (string.IsNullOrWhiteSpace(elementName))
        {
            return null;
        }

        if (FindName(elementName) is not FrameworkElement element
            || !element.IsVisible
            || element.ActualWidth <= 0
            || element.ActualHeight <= 0)
        {
            return null;
        }

        try
        {
            GeneralTransform transform = element.TransformToVisual(OnboardingOverlay);
            Rect bounds = transform.TransformBounds(
                new Rect(0, 0, element.ActualWidth, element.ActualHeight));

            return surface.IntersectsWith(bounds) ? bounds : null;
        }
        catch (InvalidOperationException)
        {
            // Not connected to the same visual tree yet. No ring rather than a wrong one.
            return null;
        }
    }

    /// <summary>
    /// Keeps the card clear of what it is pointing at.
    /// </summary>
    private void PlaceOnboardingCard(Rect target, Rect surface)
    {
        System.Windows.Size card = new(
            OnboardingCard.ActualWidth > 0 ? OnboardingCard.ActualWidth : OnboardingCard.MinWidth,
            OnboardingCard.ActualHeight > 0 ? OnboardingCard.ActualHeight : OnboardingCardFallbackHeight);

        System.Windows.Point origin = OnboardingCardOrigin(target, surface, card);

        OnboardingCard.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        OnboardingCard.VerticalAlignment = System.Windows.VerticalAlignment.Top;
        OnboardingCard.Margin = new Thickness(origin.X, origin.Y, 0, 0);
    }

    /// <summary>The height assumed for the card before it has been measured once.</summary>
    private const double OnboardingCardFallbackHeight = 220;

    /// <summary>The space kept between the card and the control it points at.</summary>
    internal const double OnboardingCardGap = 24;

    /// <summary>
    /// Where the tour card goes so it never covers the control its step points at.
    /// </summary>
    /// <remarks>
    /// <para>Beside the target first, centred in the free band on that side and vertically
    /// centred: the first three steps point into the session sidebar, and a card centred on the
    /// whole window lay half over the sidebar at narrow widths and, at wide ones, a slice off the
    /// empty-state card of the content area, which is centred on that same free band. Below or
    /// above when the target is too wide to stand beside, and centred on the window only when
    /// nothing else fits.</para>
    /// <para>A card that covers its own target explains nothing.</para>
    /// </remarks>
    /// <param name="target">The spotlighted rectangle, padding included, in overlay coordinates.</param>
    /// <param name="surface">The overlay surface.</param>
    /// <param name="card">The size of the card.</param>
    /// <returns>The top-left corner of the card in overlay coordinates.</returns>
    internal static System.Windows.Point OnboardingCardOrigin(Rect target, Rect surface, System.Windows.Size card)
    {
        double centredTop = Math.Max(0, (surface.Height - card.Height) / 2);
        double centredLeft = Math.Max(0, (surface.Width - card.Width) / 2);

        double rightBand = surface.Right - target.Right;
        if (rightBand >= card.Width + OnboardingCardGap)
        {
            return new System.Windows.Point(target.Right + Math.Max(OnboardingCardGap, (rightBand - card.Width) / 2), centredTop);
        }

        double leftBand = target.Left - surface.Left;
        if (leftBand >= card.Width + OnboardingCardGap)
        {
            return new System.Windows.Point(surface.Left + Math.Min((leftBand - card.Width) / 2, leftBand - OnboardingCardGap - card.Width), centredTop);
        }

        double below = target.Bottom + OnboardingCardGap;
        if (below + card.Height <= surface.Bottom)
        {
            return new System.Windows.Point(centredLeft, below);
        }

        double above = target.Top - OnboardingCardGap - card.Height;
        if (above >= surface.Top)
        {
            return new System.Windows.Point(centredLeft, above);
        }

        return new System.Windows.Point(centredLeft, centredTop);
    }

    private void OnOnboardingCompleted(object? sender, EventArgs e)
    {
        // End where a new user has something to do. Each step navigates as it is
        // read, so without this the tour finishes on whichever tab the last step
        // left behind and the empty-state panel that invites the first session is
        // never seen at all.
        if (DataContext is MainViewModel mainVm)
        {
            mainVm.IsOnboardingActive = false;
        }

        TabSessions.IsChecked = true;
        SwitchToTab(ShellTab.Sessions);

        // The sidebar has to follow the same intent. It used to be switched to Tools here,
        // which left the tour ending on the right centre panel and the wrong side panel: the
        // user read "Add a session, import your existing connections..." while the list their
        // session would land in had been replaced by the tools tree. SetActiveTab persists the
        // choice, so the next launch opened the same way and the session they had just created
        // was still nowhere they could see it. Fires on all three exits - Next, Skip, Escape.
        if (DataContext is MainViewModel vm)
            vm.Sidebar.SetActiveTab(isTools: false);

        if (_onboardingVm is not null)
        {
            _onboardingVm.StepCompleted -= OnOnboardingStepCompleted;
            _onboardingVm.Completed -= OnOnboardingCompleted;
            _onboardingVm.PropertyChanged -= OnOnboardingPropertyChanged;
            _onboardingVm = null;
        }
    }

    private async void OnToolsPanelItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not Core.Models.ToolDescriptor descriptor
            || DataContext is not MainViewModel vm)
            return;

        try
        {
            var context = ToolsTabPopulationService.CreateInheritedToolContext(descriptor, vm);

            await vm.OpenToolTabAsync(
                descriptor.Id,
                ToolsTabPopulationService.ResolveToolTabTitle(descriptor, context, vm),
                context,
                titleWording: () => ToolsTabPopulationService.ResolveToolTabTitle(descriptor, context, vm));
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error($"Tool panel launch failed: {descriptor.Id}", ex);
            vm.StatusText = string.Format(vm.Localize("ErrorToolLaunchFailed"), descriptor.Id, ex.Message);
        }
    }

    private void OnExtToolBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = BuildFileDialogFilter("FilterExecutables", "*.exe;*.bat;*.cmd;*.ps1")
        };

        if (dialog.ShowDialog(this) == true && DataContext is MainViewModel vm
            && vm.Settings.SelectedExternalTool is not null)
        {
            vm.Settings.SelectedExternalTool.ExecutablePath = dialog.FileName;
            vm.Settings.IsDirty = true;
        }
    }

    /// <summary>The file pattern of a MobaXterm session file, offered by the shared source browse.</summary>
    private const string MobaXtermSessionFilePattern = "*.mxtsessions";

    /// <summary>
    /// Picks the file of one shared source row; the row is the button's own data context. The
    /// picked path is written as it is: the user may still replace the start of it with an
    /// environment variable such as %OneDriveCommercial%.
    /// </summary>
    private void OnSharedSessionSourceBrowseClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ViewModels.Settings.SharedSessionSourceItemViewModel row)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = BuildFileDialogFilter("FilterMobaXtermSessions", MobaXtermSessionFilePattern)
        };

        string? directory = string.IsNullOrWhiteSpace(row.Path)
            ? null
            : System.IO.Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(row.Path.Trim()));
        if (!string.IsNullOrEmpty(directory) && System.IO.Directory.Exists(directory))
        {
            dialog.InitialDirectory = directory;
        }

        if (dialog.ShowDialog(this) == true)
        {
            row.Path = dialog.FileName;
        }
    }

    private void OnExtToolWorkDirBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog();

        if (dialog.ShowDialog(this) == true && DataContext is MainViewModel vm
            && vm.Settings.SelectedExternalTool is not null)
        {
            vm.Settings.SelectedExternalTool.WorkingDirectory = dialog.FolderName;
            vm.Settings.IsDirty = true;
        }
    }

    private void OnExtToolTestClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.Settings.SelectedExternalTool is null) return;

        var tool = vm.Settings.SelectedExternalTool;
        if (string.IsNullOrWhiteSpace(tool.ExecutablePath)) return;

        _externalToolLaunchService.LaunchConfigured(
            new Core.Configuration.ExternalToolDefinition
            {
                Name = tool.Name,
                ExecutablePath = tool.ExecutablePath,
                Arguments = tool.Arguments,
                WorkingDirectory = tool.WorkingDirectory,
                RunAsAdministrator = tool.RunAsAdministrator,
                RunHidden = tool.RunHidden
            },
            null,
            vm.Localize);
    }

    private void OnCredProvDbBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = BuildFileDialogFilter("FilterDatabaseFiles", "*.kdbx;*.db;*.gpg")
        };

        if (dialog.ShowDialog(this) == true && DataContext is MainViewModel vm)
        {
            vm.Settings.CredentialProviderDatabase = dialog.FileName;
            vm.Settings.IsDirty = true;
        }
    }

    private void OnCredProvKeyFileBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = BuildFileDialogFilter("FilterKeyFiles", "*.keyx;*.key")
        };

        if (dialog.ShowDialog(this) == true && DataContext is MainViewModel vm)
        {
            vm.Settings.CredentialProviderKeyFile = dialog.FileName;
            vm.Settings.IsDirty = true;
        }
    }

    // Guards the preset selector so showing the saved command's preset does not apply it.
    private bool _suppressCredProvPresetChange;

    private async void OnCredProvPresetChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressCredProvPresetChange || DataContext is not MainViewModel vm)
        {
            return;
        }

        if (!_credentialProviderPresetService.TryGetPreset(
                Mw_SettingsCredProvPreset.SelectedIndex,
                out var command,
                out var firstLineOnly))
        {
            return;
        }

        try
        {
            // A command the user wrote is not one of the presets; picking a preset replaced it
            // with no way back but Undo changes, which also undoes everything else on the panel.
            string current = vm.Settings.CredentialProviderCommand;
            bool customCommand = !string.IsNullOrWhiteSpace(current)
                && _credentialProviderPresetService.IndexOfCommand(current) == 0;
            if (customCommand
                && !await _dialogService.ShowConfirmAsync(
                    vm.Localize("CredProvPresetReplaceTitle"),
                    vm.Localize("CredProvPresetReplaceMessage"),
                    "warning").ConfigureAwait(true))
            {
                SyncCredentialProviderPresetSelection(vm);
                return;
            }

            vm.Settings.CredentialProviderCommand = command;
            vm.Settings.CredentialProviderFirstLineOnly = firstLineOnly;
            vm.Settings.IsDirty = true;
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn("Credential provider preset not applied", ex);
        }
    }

    // Guards the unlock PasswordBox so programmatic population on load does not mark dirty.
    private bool _suppressCredProvUnlockChange;

    private void OnCredProvUnlockChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressCredProvUnlockChange || DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.Settings.CredentialProviderUnlockSecret = Mw_SettingsCredProvUnlock.Password;
        vm.Settings.IsDirty = true;
    }

    // The Git token is a secret stored in the credential vault, not a buffered setting: it is
    // committed once, when the field is left, never on each keystroke. Writes are serialised
    // so a slow earlier write can never land after a later one.
    private bool _cmdLibTokenEdited;
    private readonly SemaphoreSlim _cmdLibTokenWriteGate = new(1, 1);

    /// <summary>Commits the pending Git token when a tab switch leaves the Settings tab.</summary>
    private Task CommitPendingCmdLibTokenOnTabSwitchAsync(string currentTab, string targetTab)
        => LeavesSettingsTab(currentTab, targetTab) ? CommitPendingCmdLibTokenAsync() : Task.CompletedTask;

    /// <summary>Whether switching from <paramref name="currentTab"/> to <paramref name="targetTab"/> leaves the Settings tab.</summary>
    internal static bool LeavesSettingsTab(string? currentTab, string? targetTab)
        => string.Equals(currentTab, ShellTab.Settings, StringComparison.Ordinal)
            && !string.Equals(targetTab, ShellTab.Settings, StringComparison.Ordinal);

    private void OnCmdLibSyncTokenChanged(object sender, RoutedEventArgs e)
    {
        _cmdLibTokenEdited = true;
    }

    private async void OnCmdLibSyncTokenLostFocus(object sender, RoutedEventArgs e)
    {
        await CommitPendingCmdLibTokenAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Writes the token typed into the field to the vault, when it was edited since the last write.
    /// </summary>
    /// <remarks>
    /// LostFocus is only one way out of the field. Ctrl+S is a keystroke and moves no focus,
    /// leaving the Settings tab by shortcut keeps the field focused, and WPF raises no LostFocus
    /// when the window itself is closed: each of those calls this too, or the field would show a
    /// token the vault never received.
    /// <para>Never throws: the window close awaits it before its own error handling, and a throw
    /// there would leave the close flagged as in progress for good.</para>
    /// </remarks>
    private async Task CommitPendingCmdLibTokenAsync()
    {
        if (!_cmdLibTokenEdited)
        {
            return;
        }

        _cmdLibTokenEdited = false;
        string password = Mw_SettingsCmdLibSyncToken.Password;
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        await _cmdLibTokenWriteGate.WaitAsync().ConfigureAwait(true);
        try
        {
            bool saved = await _commandLibrarySettingsService.TrySaveTokenAsync(password).ConfigureAwait(true);
            if (saved)
            {
                ApplyCommandLibraryTokenStatus(true);
            }
            else
            {
                ApplyCommandLibraryTokenSaveError();
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("Command library token commit failed", ex);
            ApplyCommandLibraryTokenSaveError();
        }
        finally
        {
            _cmdLibTokenWriteGate.Release();
        }
    }

    private async void OnCmdLibSyncTokenClear(object sender, RoutedEventArgs e)
    {
        await _cmdLibTokenWriteGate.WaitAsync().ConfigureAwait(true);
        bool cleared;
        try
        {
            cleared = await _commandLibrarySettingsService.TryClearTokenAsync().ConfigureAwait(true);
        }
        finally
        {
            _cmdLibTokenWriteGate.Release();
        }

        _cmdLibTokenEdited = false;
        Mw_SettingsCmdLibSyncToken.Password = "";
        if (cleared)
        {
            ApplyCommandLibraryTokenStatus(false);
        }
        else
        {
            ApplyCommandLibraryTokenSaveError();
        }
    }

    private async void OnRescanExternalToolsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var app = System.Windows.Application.Current as App;
        var providerService = app?.Services?
            .GetService(typeof(Services.ExternalToolProviderService)) as Services.ExternalToolProviderService;
        var toolRegistry = app?.Services?
            .GetService(typeof(Services.ToolRegistry)) as Services.ToolRegistry;
        var configManager = app?.Services?.GetService<Core.Configuration.IConfigManager>();

        if (providerService is null || toolRegistry is null || configManager is null) return;

        Mw_SettingsExtProvStatus.Text = vm.Localize("ExtToolStatusScanning");
        Mw_SettingsBtnRescan.IsEnabled = false;

        // Use the ViewModel's current (unsaved) path values for scanning.
        // Paths are only persisted when the user clicks Save, not on Rescan.
        var scanSettings = await configManager.LoadSettingsAsync();
        scanSettings.SysinternalsPath = string.IsNullOrWhiteSpace(vm.Settings.SysinternalsPath) ? null : vm.Settings.SysinternalsPath;
        scanSettings.NirSoftPath = string.IsNullOrWhiteSpace(vm.Settings.NirSoftPath) ? null : vm.Settings.NirSoftPath;
        scanSettings.NanaRunPath = string.IsNullOrWhiteSpace(vm.Settings.NanaRunPath) ? null : vm.Settings.NanaRunPath;

        await Task.Run(() =>
        {
            providerService.ScanAll(scanSettings);
            toolRegistry.RegisterExternalTools(providerService.DetectedTools);
        });

        Mw_SettingsBtnRescan.IsEnabled = true;
        Mw_SettingsExtProvStatus.Text = _externalToolSettingsService.BuildDetectedToolsStatus();

        // Set by hand, so no binding raises the live region: the scan result is announced here.
        Views.EmbeddedRdp.RdpLiveRegion.Announce(Mw_SettingsExtProvStatus);

        // Refresh tools tab to show newly detected tools
        vm.ToolsTab.OnExternalToolsChanged();
    }

    private void OnSysinternalsPathBrowseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = vm.Localize("BrowseSysinternalsPathTitle"),
            ShowNewFolderButton = false
        };
        if (!string.IsNullOrEmpty(vm.Settings.SysinternalsPath)
            && System.IO.Directory.Exists(vm.Settings.SysinternalsPath))
            dlg.SelectedPath = vm.Settings.SysinternalsPath;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            vm.Settings.SysinternalsPath = dlg.SelectedPath;
            vm.Settings.IsDirty = true;
        }
    }

    private void OnNirSoftPathBrowseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = vm.Localize("BrowseNirSoftPathTitle"),
            ShowNewFolderButton = false
        };
        if (!string.IsNullOrEmpty(vm.Settings.NirSoftPath)
            && System.IO.Directory.Exists(vm.Settings.NirSoftPath))
            dlg.SelectedPath = vm.Settings.NirSoftPath;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            vm.Settings.NirSoftPath = dlg.SelectedPath;
            vm.Settings.IsDirty = true;
        }
    }

    private void OnNanaRunPathBrowseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = vm.Localize("BrowseNanaRunPathTitle"),
            ShowNewFolderButton = false
        };
        if (!string.IsNullOrEmpty(vm.Settings.NanaRunPath)
            && System.IO.Directory.Exists(vm.Settings.NanaRunPath))
            dlg.SelectedPath = vm.Settings.NanaRunPath;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            vm.Settings.NanaRunPath = dlg.SelectedPath;
            vm.Settings.IsDirty = true;
        }
    }

    private void OnCitrixSelfServicePathBrowseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = vm.Localize("BrowseCitrixSelfServicePathTitle"),
            Filter = vm.Localize("BrowseCitrixSelfServicePathFilter")
        };
        if (!string.IsNullOrEmpty(vm.Settings.CitrixSelfServicePath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.Settings.CitrixSelfServicePath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) == true)
            vm.Settings.CitrixSelfServicePath = dlg.FileName;
    }

    private void OnCitrixCacheDirectoryBrowseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = vm.Localize("BrowseCitrixCacheDirectoryTitle"),
            ShowNewFolderButton = false
        };
        if (!string.IsNullOrEmpty(vm.Settings.CitrixCacheDirectory)
            && System.IO.Directory.Exists(vm.Settings.CitrixCacheDirectory))
            dlg.SelectedPath = vm.Settings.CitrixCacheDirectory;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            vm.Settings.CitrixCacheDirectory = dlg.SelectedPath;
            vm.Settings.IsDirty = true;
        }
    }

    private void OnBrowseEditorPathClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = vm.Localize("BrowseEditorPathTitle"),
            Filter = vm.Localize("BrowseEditorPathFilter")
        };
        if (!string.IsNullOrEmpty(vm.Settings.ExternalEditorPath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.Settings.ExternalEditorPath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) == true)
            vm.Settings.ExternalEditorPath = dlg.FileName;
    }

    private void OnBrowsePlinkPathClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = vm.Localize("BrowsePlinkTitle"),
            Filter = vm.Localize("BrowsePlinkFilter")
        };
        if (!string.IsNullOrEmpty(vm.Settings.PlinkPath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.Settings.PlinkPath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) == true)
            vm.Settings.PlinkPath = dlg.FileName;
    }

    private void OnBrowsePuttyPathClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = vm.Localize("BrowsePuttyTitle"),
            Filter = vm.Localize("BrowsePuttyFilter")
        };
        if (!string.IsNullOrEmpty(vm.Settings.PuttyPath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.Settings.PuttyPath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) == true)
            vm.Settings.PuttyPath = dlg.FileName;
    }

    private void OnBrowseOpenSshPathClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = vm.Localize("BrowseOpenSshTitle"),
            Filter = vm.Localize("BrowseOpenSshFilter")
        };
        if (!string.IsNullOrEmpty(vm.Settings.OpenSshPath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.Settings.OpenSshPath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) == true)
            vm.Settings.OpenSshPath = dlg.FileName;
    }

    private void OnBrowseX11PathClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = vm.Localize("BrowseX11PathTitle"),
            Filter = vm.Localize("BrowseX11PathFilter")
        };
        if (!string.IsNullOrEmpty(vm.Settings.X11ServerPath))
        {
            var dir = System.IO.Path.GetDirectoryName(vm.Settings.X11ServerPath);
            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) == true)
            vm.Settings.X11ServerPath = dlg.FileName;
    }

    private void OnBrowseSessionLogDirClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = vm.Localize("BrowseSessionLogDirTitle"),
            ShowNewFolderButton = true
        };
        if (!string.IsNullOrEmpty(vm.Settings.SessionLogDirectory)
            && System.IO.Directory.Exists(vm.Settings.SessionLogDirectory))
        {
            dlg.SelectedPath = vm.Settings.SessionLogDirectory;
        }
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            vm.Settings.SessionLogDirectory = dlg.SelectedPath;
    }

    private static void HideTabStripPanel(System.Windows.Controls.TabControl tabControl, bool hide)
    {
        // Find the TabPanel in the TabControl's visual tree and collapse it
        tabControl.ApplyTemplate();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(tabControl); i++)
        {
            var child = VisualTreeHelper.GetChild(tabControl, i);
            HideTabStripPanelRecursive(child, hide);
        }
    }

    private static void HideTabStripPanelRecursive(DependencyObject parent, bool hide)
    {
        if (parent is System.Windows.Controls.Primitives.TabPanel tabPanel)
        {
            tabPanel.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            HideTabStripPanelRecursive(VisualTreeHelper.GetChild(parent, i), hide);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T typed)
            {
                return typed;
            }

            current = GetParentObject(current);
        }

        return null;
    }

    private static bool IsSelfOrDescendantOf(DependencyObject? current, DependencyObject ancestor)
    {
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = GetParentObject(current);
        }

        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject current)
    {
        if (current is FrameworkContentElement frameworkContentElement)
        {
            return frameworkContentElement.Parent;
        }

        if (current is ContentElement contentElement)
        {
            return ContentOperations.GetParent(contentElement);
        }

        if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
        {
            return VisualTreeHelper.GetParent(current);
        }

        return LogicalTreeHelper.GetParent(current);
    }

    // ── Tab detachment ─────────────────────────────────────────────────

    // ── Session tab context menu handlers ──────────────────────────────

    private void OnSessionTabRightClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        // Resolve the tab that was actually right-clicked by walking the visual tree
        var clickSource = e.OriginalSource as DependencyObject;
        var clickedTabItem = FindAncestor<TabItem>(clickSource);
        var session = clickedTabItem?.DataContext as SessionTabViewModel
                      ?? vm.Connection.ActiveSession;
        if (session is null) return;

        // Select the right-clicked tab so it becomes active
        if (clickedTabItem is not null)
        {
            vm.Connection.ActiveSession = session;
        }

        // Views with their own context menus: SFTP, local file browser, and tool DataGrids.
        // Check the visual tree source to avoid overriding them.
        if (clickSource is not null)
        {
            // Notes owns a TreeView-specific context menu in its sidebar.
            // Skip the session menu so the tool can open its own commands.
            if (FindAncestor<Views.Tools.NotesToolView>(clickSource) is not null
                && FindAncestor<System.Windows.Controls.TreeView>(clickSource) is not null)
            {
                return;
            }

            // Check for any ancestor that has its own context menu
            if (FindAncestor<Views.EmbeddedSftpView>(clickSource) is not null
                || FindAncestor<Views.LocalFileBrowserView>(clickSource) is not null)
            {
                return;
            }

            // Tool views with DataGrid context menus (NetworkCartography, PortScanner, etc.)
            var dataGrid = FindAncestor<System.Windows.Controls.DataGrid>(clickSource);
            if (dataGrid is not null && ConnectionTypeCatalog.IsToolConnectionType(session.ConnectionType))
            {
                return; // Let the tool's own ContextMenuOpening handler take over
            }

            // Tool views with TreeView context menus (e.g. NotesToolView)
            var treeView = FindAncestor<System.Windows.Controls.TreeView>(clickSource);
            if (treeView is not null && ConnectionTypeCatalog.IsToolConnectionType(session.ConnectionType))
            {
                return;
            }

            // Also check for ListViewItem inside a split pane (the view might not
            // be a direct ancestor due to ContentPresenter wrapping)
            var listViewItem = FindAncestor<System.Windows.Controls.ListViewItem>(clickSource);
            if (listViewItem is not null && session.IsSplit)
            {
                return;
            }
        }

        // The pane the click landed in, so a split tab copies the output the user pointed at.
        SessionPaneModel? clickedPane = clickSource is null
            ? null
            : SplitTreeHelper.EnumerateLeaves(session.RootContent).FirstOrDefault(pane =>
                pane.HostControl is DependencyObject host && IsSelfOrDescendantOf(clickSource, host));

        var menu = _sessionTabContextMenuFactory.CreateMenu(session, vm, this, clickedPane);
        menu.PlacementTarget = SessionTabControl;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private async Task OnResolutionChangedAsync(SessionPaneModel pane, ResolutionChoice choice)
    {
        if (DataContext is not MainViewModel vm) return;
        if (pane.HostControl is not Views.EmbeddedRdpView rdpView) return;

        switch (choice.Kind)
        {
            case ResolutionChoiceKind.Custom:
                var input = await vm.DialogService.ShowInputAsync(
                    vm.Localize("RdpResolutionCustomTitle"),
                    vm.Localize("RdpResolutionCustomPrompt"),
                    "1920x1080");
                if (!TryParseCustomResolution(input, out var customPreset))
                {
                    vm.StatusText = vm.Localize("RdpResolutionCustomInvalid");
                    return;
                }

                await rdpView.ApplyResolutionChoiceAsync(
                    ResolutionChoice.Fixed(customPreset.Width, customPreset.Height));
                break;

            case ResolutionChoiceKind.SaveAsDefaultForServer:
                await SaveRdpResolutionDefaultForServerAsync(vm, pane, rdpView);
                break;

            default:
                await rdpView.ApplyResolutionChoiceAsync(choice);
                break;
        }
    }

    private static bool TryParseCustomResolution(string? input, out ResolutionPreset preset)
    {
        preset = default;
        if (!ResolutionPresetCatalog.TryParse(input, out var parsed))
        {
            return false;
        }

        if (parsed.Width is < RdpDisplayLimits.MinimumFixedDimension or > RdpDisplayLimits.MaximumFixedWidth
            || parsed.Height is < RdpDisplayLimits.MinimumFixedDimension or > RdpDisplayLimits.MaximumFixedHeight)
        {
            return false;
        }

        preset = new ResolutionPreset(
            Heimdall.Rdp.RdpDisplayHelper.SnapToMultipleOf(parsed.Width, 4),
            parsed.Height);
        return preset.Width > 0;
    }

    private static async Task SaveRdpResolutionDefaultForServerAsync(
        MainViewModel vm,
        SessionPaneModel pane,
        Views.EmbeddedRdpView rdpView)
    {
        string lookupId = pane.ProfileLookupServerId;
        if (string.IsNullOrWhiteSpace(lookupId))
        {
            vm.StatusText = vm.Localize("RdpResolutionSaveDefaultUnavailable");
            return;
        }

        var choice = rdpView.GetCurrentResolutionChoice();
        bool updated = await vm.ConfigManager.MutateServersAsync(servers =>
        {
            Core.Configuration.ServerProfileDto? server = servers.FirstOrDefault(
                candidate => string.Equals(candidate.Id, lookupId, StringComparison.Ordinal));
            if (server is null)
            {
                return false;
            }

            if (choice.Kind == ResolutionChoiceKind.Fixed)
            {
                server.RdpResolutionMode = RdpResolutionMode.Fixed;
                server.RdpFixedWidth = choice.Width;
                server.RdpFixedHeight = choice.Height;
            }
            else
            {
                server.RdpResolutionMode = RdpResolutionMode.FitWindow;
                server.RdpFixedWidth = 0;
                server.RdpFixedHeight = 0;
                server.RdpDynamicResolution = true;
            }

            return true;
        });

        if (!updated)
        {
            vm.StatusText = vm.Localize("RdpResolutionSaveDefaultUnavailable");
            return;
        }

        vm.StatusText = vm.Localize("RdpResolutionSaveDefaultDone");
    }

    /// <summary>
    /// When switching to Tunnels/Scheduled/Settings while sessions are active,
    /// the Sessions Grid must stay visible (for sessions) but TreeView hides.
    /// When returning to Sessions, TreeView restores.
    /// </summary>
    private void UpdateTabVisibility(MainViewModel vm)
    {
        bool isSessions = vm.SelectedTab == ShellTab.Sessions;
        bool hasSessions = vm.Connection.HasActiveSessions;
        bool suppressSidebar = !isSessions && hasSessions;

        Heimdall.Core.Logging.FileLogger.Info(
            $"UpdateTabVisibility: selectedTab={vm.SelectedTab}, isSessions={isSessions}, hasSessions={hasSessions}, sidebarHidden={_uiState.IsSidebarHidden}");

        ApplySidebarLayout(_uiState.SetSidebarSuppressedByTab(
            suppressSidebar,
            SessionTreeColumn.ActualWidth));
    }

    // --- Command Palette event handlers ---

    private void OnCommandPaletteOpened(object sender, EventArgs e)
    {
        UpdatePaletteModeLabel();
        BeginFocusCommandPalette();
    }

    private void UpdatePaletteModeLabel()
    {
        if (DataContext is not MainViewModel vm)
        {
            PaletteModeLabel.Visibility = Visibility.Collapsed;
            return;
        }

        System.Windows.Automation.AutomationProperties.SetName(
            PaletteInput,
            string.IsNullOrWhiteSpace(vm.CommandPalette.Placeholder)
                ? vm.Localize("PaletteSearchPlaceholder")
                : vm.CommandPalette.Placeholder);

        if (vm.CommandPalette.IsInSplitMode)
        {
            PaletteModeLabel.Text = vm.Localize("PaletteModeSplit");
            PaletteModeLabel.Visibility = Visibility.Visible;
        }
        else
        {
            PaletteModeLabel.Visibility = Visibility.Collapsed;
        }
    }

    private void BeginFocusCommandPalette()
    {
        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(FocusCommandPalette));
    }

    private void FocusCommandPalette()
    {
        if (!CommandPalettePopup.IsOpen || !PaletteInput.IsVisible)
        {
            return;
        }

        if (PresentationSource.FromVisual(PaletteInput) is HwndSource source &&
            source.Handle != IntPtr.Zero)
        {
            _ = SetForegroundWindow(source.Handle);
            _ = SetActiveWindow(source.Handle);
            _ = WindowNative.SetFocus(source.Handle);
        }

        _foregroundWatchService.Start();
        Keyboard.Focus(PaletteInput);
        PaletteInput.Focus();
        PaletteInput.SelectAll();
    }

    private void OnCommandPaletteClosed(object? sender, EventArgs e)
    {
        _foregroundWatchService.Stop();
    }

    private void OnForegroundChangedOutsideProcess(object? sender, IntPtr foregroundHwnd)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Normal,
            new Action(CloseCommandPaletteFromForegroundChange));
    }

    private void CloseCommandPaletteFromForegroundChange()
    {
        if (DataContext is not MainViewModel vm || !vm.CommandPalette.IsOpen)
        {
            return;
        }

        _foregroundWatchService.Stop();
        vm.CommandPalette.CloseCommand.Execute(null);
    }

    /// <summary>
    /// Returns whether the command palette should handle Enter for the currently focused element.
    /// Buttons and hyperlinks keep Enter so keyboard users can activate them directly.
    /// </summary>
    /// <param name="focused">The currently focused input element, if any.</param>
    internal static bool PaletteOwnsEnter(IInputElement? focused)
    {
        return focused is not ButtonBase and not Hyperlink;
    }

    private void OnPaletteKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        // Snippet drill-in detail mode owns the keyboard: Enter=send,
        // Ctrl+Enter=copy, Esc=back, Up/Down=move variant selection. Any other
        // key falls through so typing in parameter TextBoxes still works.
        if (vm.CommandPalette.IsSnippetDetailOpen)
        {
            if (e.Key == Key.Escape)
            {
                vm.CommandPalette.BackFromSnippetDetailCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (!PaletteOwnsEnter(Keyboard.FocusedElement)) return;
                vm.CommandPalette.CopySnippetCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                if (!PaletteOwnsEnter(Keyboard.FocusedElement)) return;
                vm.CommandPalette.SendSnippetCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                if (PaletteVariantsList.SelectedIndex < PaletteVariantsList.Items.Count - 1)
                {
                    PaletteVariantsList.SelectedIndex++;
                    PaletteVariantsList.ScrollIntoView(PaletteVariantsList.SelectedItem);
                    FocusSelectedVariantItem();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                if (PaletteVariantsList.SelectedIndex > 0)
                {
                    PaletteVariantsList.SelectedIndex--;
                    PaletteVariantsList.ScrollIntoView(PaletteVariantsList.SelectedItem);
                    FocusSelectedVariantItem();
                }
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            vm.CommandPalette.CloseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!PaletteOwnsEnter(Keyboard.FocusedElement)) return;
            // Ctrl+Enter = connect in split pane
            var target = vm.CommandPalette.SelectedItem ?? vm.CommandPalette.Results.FirstOrDefault();
            _ = vm.CommandPalette.ConnectSplitFromPaletteCommand.ExecuteAsync(target);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (!PaletteOwnsEnter(Keyboard.FocusedElement)) return;
            _ = vm.CommandPalette.ConnectFromPaletteCommand.ExecuteAsync(
                vm.CommandPalette.SelectedItem ?? vm.CommandPalette.Results.FirstOrDefault());
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            if (PaletteResultsList.SelectedIndex < PaletteResultsList.Items.Count - 1)
            {
                PaletteResultsList.SelectedIndex++;
                PaletteResultsList.ScrollIntoView(PaletteResultsList.SelectedItem);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            if (PaletteResultsList.SelectedIndex > 0)
            {
                PaletteResultsList.SelectedIndex--;
                PaletteResultsList.ScrollIntoView(PaletteResultsList.SelectedItem);
            }
            e.Handled = true;
        }
    }

    /// <summary>
    /// Moves keyboard focus to the snippet variants list when the drill-in detail
    /// panel becomes visible, selecting the first variant if none is selected yet.
    /// </summary>
    private void OnSnippetDetailVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!CommandPalettePopup.IsOpen || !PaletteDetailPanel.IsVisible)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(FocusSnippetVariants));
    }

    private void FocusSnippetVariants()
    {
        if (!CommandPalettePopup.IsOpen || !PaletteVariantsList.IsVisible)
        {
            return;
        }

        if (PaletteVariantsList.SelectedIndex < 0 && PaletteVariantsList.Items.Count > 0)
        {
            PaletteVariantsList.SelectedIndex = 0;
        }

        if (PaletteVariantsList.ItemContainerGenerator
                .ContainerFromIndex(PaletteVariantsList.SelectedIndex) is ListBoxItem item)
        {
            _ = item.Focus();
        }
        else
        {
            _ = PaletteVariantsList.Focus();
            FocusSelectedVariantItem();
        }
    }

    /// <summary>
    /// Moves keyboard focus to the currently selected variant's container so the
    /// focus ring and the UIA focus track the selection during arrow navigation.
    /// Deferred to Input priority so the container is realized before focusing.
    /// </summary>
    private void FocusSelectedVariantItem()
    {
        if (PaletteVariantsList.SelectedIndex < 0) return;
        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(() =>
            {
                if (PaletteVariantsList.ItemContainerGenerator
                        .ContainerFromIndex(PaletteVariantsList.SelectedIndex) is ListBoxItem item)
                {
                    _ = item.Focus();
                }
            }));
    }

    /// <summary>
    /// Opens an external documentation link from the palette snippet detail in the
    /// default browser. Mirrors CommandLibraryView.OnLinkNavigate: http/https only,
    /// shell-executed, failures logged without a modal.
    /// </summary>
    private void OnPaletteLinkNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            if (e.Uri.Scheme is not ("http" or "https")) return;

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = e.Uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "[CommandPalette] Failed to open link", ex);
        }
        e.Handled = true;
    }

    /// <summary>
    /// Dismiss the command palette when the user clicks anywhere in the main window
    /// (outside the Popup). The Popup is a separate HWND, so clicks on the main
    /// window surface never reach it - we intercept them here instead.
    /// </summary>
    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Some Popup configurations still route clicks through Window.PreviewMouseDown.
        // Guard against dismissing the palette when the click originates in its popup child.
        if (IsCommandPalettePopupClick(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is MainViewModel vm && vm.CommandPalette.IsOpen)
        {
            vm.CommandPalette.CloseCommand.Execute(null);
        }
    }

    private bool IsCommandPalettePopupClick(DependencyObject? source)
    {
        if (!CommandPalettePopup.IsOpen || CommandPalettePopup.Child is not DependencyObject child)
        {
            return false;
        }

        if (source is not null && IsSelfOrDescendantOf(source, child))
        {
            return true;
        }

        if (child is UIElement { IsMouseOver: true })
        {
            return true;
        }

        if (child is FrameworkElement element)
        {
            var point = Mouse.GetPosition(element);
            return point.X >= 0
                   && point.Y >= 0
                   && point.X <= element.ActualWidth
                   && point.Y <= element.ActualHeight;
        }

        return false;
    }

    private void OnPaletteBorderClick(object sender, MouseButtonEventArgs e)
    {
        // No-op kept for XAML binding. Palette dismissal is centralized in
        // OnWindowPreviewMouseDown, which filters clicks inside this popup.
    }

    /// <summary>
    /// Executes the double-clicked palette item (connects or opens tool).
    /// Captures split state synchronously BEFORE the async command runs,
    /// preventing a race condition where Popup deactivation clears
    /// <c>_splitPaletteSession</c> before <c>ConnectFromPaletteAsync</c> reads it.
    /// Single click only selects (highlights) via standard ListBox behavior.
    /// </summary>
    private void OnPaletteItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (FindAncestor<System.Windows.Controls.ListBoxItem>(e.OriginalSource as DependencyObject) is not
            { DataContext: ViewModels.ServerItemViewModel item })
        {
            return;
        }

        e.Handled = true;
        vm.CommandPalette.ExecuteSelection(item);
    }

    private void OnQuickConnectButtonClick(object sender, RoutedEventArgs e)
    {
        OpenCommandPalette();
    }

    // ── Quick File Server (FileShareService bridge) ──────────────────

    private async void OnShareFolderClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (_fileShareService.IsSharing)
        {
            await _fileShareService.StopAsync();
            return;
        }

        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        if (!await _fileShareService.StartAsync(dialog.SelectedPath, vm.CurrentSettings))
        {
            _dialogService.ShowError(
                vm.Localize("ToolsSharingHelpTitle"),
                FormatFileShareStartFailure(vm, "ToolsSharingStartFailed"));
        }
    }

    /// <summary>The status bar neither wraps nor limits its height, so its text is one line.</summary>
    private string DescribeFileShareStartFailure(MainViewModel vm)
    {
        return FormatFileShareStartFailure(vm, FileShareStartFailedStatusKey);
    }

    private string FormatFileShareStartFailure(MainViewModel vm, string messageKey) =>
        _fileShareService.LastHttpFailure is { } failure
            ? string.Format(vm.Localize(messageKey), failure.Port, failure.Reason)
            : vm.Localize("ToolsSharingStopped");

    /// <summary>
    /// Restarts a running file share so it serves what the settings now say.
    /// </summary>
    /// <remarks>
    /// Called after the settings are saved, never on the checkbox: the setting is already on disk
    /// and in <see cref="MainViewModel.CurrentSettings"/>, so a failure here leaves the share as it
    /// was and is logged, with nothing to roll back.
    /// </remarks>
    private async Task RestartFileShareForSavedSettingsAsync(MainViewModel vm)
    {
        if (vm.CurrentSettings is null
            || !_fileShareService.IsSharing
            || _fileShareService.CurrentDirectory is not { } currentDirectory)
        {
            return;
        }

        try
        {
            _suppressFileShareStartDialog = true;
            await _fileShareService.StopAsync();
            if (!await _fileShareService.StartAsync(currentDirectory, vm.CurrentSettings))
            {
                // Status line only, and after the stop, which wrote its own.
                vm.StatusText = DescribeFileShareStartFailure(vm);
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("[MainWindow] Failed to restart the file share after a settings save", ex);
        }
        finally
        {
            _suppressFileShareStartDialog = false;
        }
    }

    // ── IContextMenuCallbacks ─────────────────────────────────────────
    // Window-layer callbacks surfaced to ContextMenuFactory for actions that
    // require DataContext access, modal dialog ownership, or window-local state.

    /// <inheritdoc />
    void IContextMenuCallbacks.OpenNotesForServer(
        ServerItemViewModel server,
        NoteTemplateKind templateKind)
    {
        if (DataContext is not MainViewModel vm) return;

        var context = new Core.Models.ToolContext(
            TargetHost: server.RemoteServer,
            TargetPort: server.EffectivePort > 0 ? server.EffectivePort : null,
            Argument: $"template:{templateKind.ToString().ToLowerInvariant()}",
            DisplayName: server.DisplayName,
            Username: server.Username,
            ProjectName: server.ProjectName,
            GroupName: server.Group,
            ConnectionType: server.ConnectionType);

        // A notes template opened from a tree entry never counted as a recent tool.
        _ = vm.OpenToolTabAsync("NOTES", server.DisplayName, context, recordRecent: false);
    }

    /// <inheritdoc />
    void IContextMenuCallbacks.LaunchExternalTool(
        ServerItemViewModel server,
        Core.Configuration.ExternalToolDefinition tool)
    {
        if (DataContext is not MainViewModel vm) return;
        _externalToolLaunchService.LaunchConfigured(tool, server, vm.Localize);
    }

    /// <inheritdoc />
    void IContextMenuCallbacks.LaunchDetectedTool(
        ServerItemViewModel server,
        Core.Configuration.ExternalToolInfo tool)
    {
        if (DataContext is not MainViewModel vm) return;
        _externalToolLaunchService.LaunchDetected(tool, server, vm.Localize);
    }

    /// <inheritdoc />
    void IContextMenuCallbacks.AddToolFromMenu(string? group)
    {
        if (DataContext is not MainViewModel vm) return;
        _ = ShowAddToolPickerAsync(vm, group);
    }

    /// <inheritdoc />
    void IContextMenuCallbacks.SelectFolder(string fullPath)
    {
        RefocusFolderRow(fullPath);
    }

    private static FolderViewModel? FindFolderByPath(
        IEnumerable<FolderViewModel> folders,
        string fullPath)
    {
        foreach (FolderViewModel folder in folders)
        {
            if (string.Equals(folder.FullPath, fullPath, StringComparison.Ordinal))
            {
                return folder;
            }

            FolderViewModel? nested = FindFolderByPath(folder.SubFolders, fullPath);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    // ── ISessionTabContextCallbacks ───────────────────────────────────
    // OnResolutionChanged and ToggleFullscreen stay in MainWindow
    // (fullscreen touches named XAML elements via MainWindow.WindowUI.cs;
    // resolution dispatches to the active RDP view). All split/merge/detach
    // operations delegate to SessionWindowService.

    /// <inheritdoc />
    void ISessionTabContextCallbacks.OnResolutionChanged(SessionPaneModel pane, ResolutionChoice choice)
        => _ = OnResolutionChangedAsync(pane, choice);

    /// <inheritdoc />
    void ISessionTabContextCallbacks.ToggleFullscreen()
        => ToggleFullscreen();

    /// <inheritdoc />
    void ISessionTabContextCallbacks.DetachSessionToFloatingWindow(SessionTabViewModel session)
    {
        if (DataContext is not MainViewModel vm) return;
        _sessionWindowService.DetachSessionToFloatingWindow(session, vm);
    }

    /// <inheritdoc />
    void ISessionTabContextCallbacks.DetachSecondaryToFloatingWindow(SessionTabViewModel session)
    {
        if (DataContext is not MainViewModel vm) return;
        _sessionWindowService.DetachSecondaryToFloatingWindow(session, vm);
    }

    /// <inheritdoc />
    void ISessionTabContextCallbacks.RequestSplitSession(
        SessionTabViewModel session,
        Heimdall.Core.Models.SplitOrientation orientation)
    {
        if (DataContext is not MainViewModel vm) return;
        _sessionWindowService.RequestSplitSession(session, orientation, vm);
    }

    /// <inheritdoc />
    void ISessionTabContextCallbacks.UnsplitSession(SessionTabViewModel session)
    {
        if (DataContext is not MainViewModel vm) return;
        _sessionWindowService.UnsplitSession(session, vm);
    }

    /// <inheritdoc />
    void ISessionTabContextCallbacks.RevealServerInTree(string serverId)
    {
        if (string.IsNullOrEmpty(serverId) || DataContext is not MainViewModel vm)
        {
            return;
        }

        // Make sure the sessions tree is actually on screen: expand a hidden
        // sidebar and switch it to the Sessions tab.
        if (_uiState.IsSidebarHidden)
        {
            ToggleSidebar();
        }

        SidebarTabSessions.IsChecked = true;

        // Found in the whole inventory; the tree's search and filters are reset only when they
        // hide the row, so the node exists to expand to and select.
        var server = vm.ServerList.PrepareReveal(serverId);
        if (server is null)
        {
            return;
        }

        // Expand every ancestor folder so the leaf container can be realized.
        ExpandFoldersToServer(vm.ServerList.GroupedServers, server);

        // Defer until WPF has generated the newly expanded containers, then select and
        // scroll. The view model is selected first and the native flag follows with the
        // sync suppressed, so the outcome does not depend on which modifier keys are still
        // down from the gesture that asked for the reveal when this action runs.
        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() =>
            {
                var container = GetOrRealizeSessionTreeItem(server);
                if (container is not null)
                {
                    SelectRowProgrammatically(_treeState, container, server, vm.ServerList.SelectSingle);
                    container.BringIntoView();
                }
                else
                {
                    // Container not realized: at least drive the view model selection.
                    vm.ServerList.SelectSingle(server);
                }

                ShowTreeSelection(vm, server);
            }));
    }

    /// <summary>
    /// Expands every folder on the path to <paramref name="server"/> so its
    /// TreeViewItem becomes realizable. Returns <c>true</c> when the server was
    /// located under <paramref name="folders"/>.
    /// </summary>
    private static bool ExpandFoldersToServer(
        IEnumerable<FolderViewModel> folders,
        ServerItemViewModel server)
    {
        foreach (var folder in folders)
        {
            var containsHere = folder.Servers.Contains(server);
            var containsBelow = ExpandFoldersToServer(folder.SubFolders, server);
            if (containsHere || containsBelow)
            {
                folder.IsExpanded = true;
                return true;
            }
        }

        return false;
    }

    private void OnFileShareSharingStarted(object? sender, FileShareStartedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        Mw_SharingStatusPanel.Visibility = Visibility.Visible;
        Mw_TftpCommandText.Text = e.TftpCommand ?? string.Empty;
        bool showTftpCommand = e.IsTftpEnabled && !string.IsNullOrWhiteSpace(e.TftpCommand);
        Mw_TftpTemplatePanel.Visibility = showTftpCommand
            ? Visibility.Visible
            : Visibility.Collapsed;
        Mw_TftpUnauthenticatedWarning.Visibility = showTftpCommand
            ? Visibility.Visible
            : Visibility.Collapsed;
        Mw_TftpDisabledHint.Visibility = !e.IsTftpEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (e.BaseUrl is null)
        {
            ShowTftpOnlyShare(vm, e);
            return;
        }

        Mw_SharingStatus.Text = e.BaseUrl;
        Mw_CopyShareUrlButton.Visibility = Visibility.Visible;

        if (!_suppressFileShareStartDialog)
        {
            try { CopyShareUrlToClipboard(e.BaseUrl); }
            catch { /* clipboard may fail in some RDP sessions */ }
        }

        string helpMessage;
        if (e.IsHttpLocalOnly)
        {
            helpMessage = string.Format(vm.Localize("ToolsSharingLocalOnlyHelp"),
                e.FolderName,
                e.BaseUrl,
                e.UrlAclCommand);
            if (e.IsTftpEnabled)
            {
                helpMessage += Environment.NewLine + Environment.NewLine
                    + string.Format(vm.Localize("ToolsSharingLocalOnlyTftp"), e.TftpCommand);
            }

            vm.StatusText = string.Format(vm.Localize("ToolsSharingLocalOnlyStatus"), e.UrlAclCommand);
        }
        else
        {
            helpMessage = string.Format(vm.Localize("ToolsSharingHelp"),
                e.FolderName,
                e.BaseUrl,
                e.WgetCommand,
                e.CurlCommand,
                e.TftpCommand ?? vm.Localize("LblTftpDisabledHint"));
            vm.StatusText = string.Format(vm.Localize("ToolsSharingReady"), e.BaseUrl);
        }

        if (e.IsTftpEnabled)
        {
            helpMessage += Environment.NewLine + Environment.NewLine + vm.Localize("LblTftpNoAuthWarning");
        }

        if (!_suppressFileShareStartDialog)
        {
            _dialogService.ShowInfo(vm.Localize("ToolsSharingHelpTitle"), helpMessage);
        }
    }

    /// <summary>
    /// A share that runs without HTTP: there is no address to show or copy, and the user has to
    /// learn why.
    /// </summary>
    private void ShowTftpOnlyShare(MainViewModel vm, FileShareStartedEventArgs e)
    {
        Mw_SharingStatus.Text = string.Empty;
        Mw_CopyShareUrlButton.Visibility = Visibility.Collapsed;

        vm.StatusText = string.Format(vm.Localize("ToolsSharingTftpOnlyStatus"),
            e.HttpPort,
            e.HttpFailure?.Reason);

        if (!_suppressFileShareStartDialog)
        {
            string helpMessage = string.Format(vm.Localize("ToolsSharingTftpOnlyHelp"),
                e.FolderName,
                e.HttpPort,
                e.HttpFailure?.Reason,
                e.TftpCommand)
                + Environment.NewLine + Environment.NewLine + vm.Localize("LblTftpNoAuthWarning");
            _dialogService.ShowInfo(vm.Localize("ToolsSharingHelpTitle"), helpMessage);
        }
    }

    private void OnFileShareSharingStopped(object? sender, EventArgs e)
    {
        Mw_SharingStatusPanel.Visibility = Visibility.Collapsed;
        Mw_SharingStatus.Text = string.Empty;
        Mw_TftpCommandText.Text = string.Empty;
        Mw_TftpTemplatePanel.Visibility = Visibility.Collapsed;
        Mw_TftpUnauthenticatedWarning.Visibility = Visibility.Collapsed;
        Mw_TftpDisabledHint.Visibility = Visibility.Collapsed;

        if (DataContext is MainViewModel vm)
        {
            vm.StatusText = vm.Localize("ToolsSharingStopped");
        }
    }

    private void OnFileShareFileServed(object? sender, string fileName)
    {
        Dispatcher.Invoke(() =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.StatusText = string.Format(
                vm.Localize("ToolsSharingServed"),
                fileName,
                _fileShareService.BaseUrl ?? TftpProtocolName);
        });
    }

    /// <summary>
    /// The share URL goes through the sensitive clipboard path (no history, no cloud sync). It is
    /// not auto-cleared, because the user pastes it to the person receiving the share.
    /// </summary>
    private static void CopyShareUrlToClipboard(string url)
    {
        new WpfClipboardService().SetSensitiveText(url);
    }

    private void OnCopyShareUrlClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_fileShareService.BaseUrl))
        {
            return;
        }

        try
        {
            CopyShareUrlToClipboard(_fileShareService.BaseUrl);

            if (DataContext is MainViewModel vm)
            {
                vm.StatusText = string.Format(vm.Localize("StatusCopiedToClipboard"), _fileShareService.BaseUrl);
            }
        }
        catch
        {
            // Clipboard access may fail in some remote desktop contexts.
        }
    }

    private void RestoreWindowBounds(Heimdall.Core.Configuration.AppSettings settings)
    {
        SidebarLayoutProjection sidebarLayout = WindowBoundsPersistence.RestoreSidebarState(
            _uiState,
            settings);
        ApplySidebarLayout(sidebarLayout);

        if (settings.WindowWidth > 0 && settings.WindowHeight > 0)
        {
            Rect savedBounds = new(
                settings.WindowLeft,
                settings.WindowTop,
                settings.WindowWidth,
                settings.WindowHeight);
            DpiScale dpiScale = VisualTreeHelper.GetDpi(this);
            IReadOnlyList<Rect> workingAreas = WindowWorkingAreaProvider.GetWorkingAreas(dpiScale);
            Rect? restoredBounds = WindowBoundsRestorationPolicy.Resolve(
                savedBounds,
                workingAreas);

            if (restoredBounds is Rect bounds)
            {
                Left = bounds.Left;
                Top = bounds.Top;
                Width = bounds.Width;
                Height = bounds.Height;
            }

            if (settings.WindowMaximized)
            {
                WindowState = WindowState.Maximized;
            }
        }
    }

    /// <summary>The sessions the close confirmation counts: attached and detached alike.</summary>
    private int CountConnectedSessionsForClose(MainViewModel vm)
    {
        return ShutdownDecisions.CountConnectedSessions(vm.Connection.ActiveSessions, _sessionWindowService.DetachedSessions);
    }

    /// <summary>
    /// Confirms with open editors and tool views that an impending shutdown (such as an update
    /// install) may proceed.
    /// </summary>
    internal Task<bool> ConfirmExitForShutdownAsync()
    {
        if (DataContext is not MainViewModel vm)
        {
            return Task.FromResult(true);
        }

        return vm.Connection.ConfirmCloseForExitAsync(vm.IsWorkspaceLocked);
    }

    /// <summary>
    /// Revokes exit consent recorded by <see cref="ConfirmExitForShutdownAsync"/> when the
    /// shutdown is aborted before the application exits.
    /// </summary>
    internal void AbandonExitForShutdown()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.Connection.RevokeExitConsent();
    }

    /// <summary>
    /// Persists what the close gesture persists, without its prompts. For a shutdown
    /// requested elsewhere - an update install - whose shutting-down flag makes
    /// <see cref="OnClosing"/> return before it saves anything.
    /// </summary>
    internal Task PersistStateForShutdownAsync()
    {
        if (DataContext is not MainViewModel vm)
        {
            return Task.CompletedTask;
        }

        _shutdownStatePersistenceStarted = true;
        return CaptureShutdownPersistence(vm)();
    }

    /// <summary>
    /// What a shutdown-time close persists, with the window bounds captured now: a closed
    /// window reports empty restore bounds, so a capture taken at exit would lose them.
    /// </summary>
    private Func<Task> CaptureShutdownPersistence(MainViewModel vm)
    {
        WindowBoundsSnapshot snapshot = CaptureWindowBoundsSnapshot();
        return () => WindowClosingFlow.PersistBeforeShutdownAsync(
            vm.Settings.IsDirty,
            () => vm.Settings.TrySaveAsync(),
            () => vm.ServerList.FlushExpandStateForCloseAsync(),
            () => WindowBoundsPersistence.PersistAsync(vm.ConfigManager, snapshot));
    }

    /// <summary>
    /// On a shutting-down application the close pass prompts for nothing, but the state is
    /// not dropped either: a logoff reaches it with nothing saved, so what it would save is
    /// captured here and the exit tail persists it. An update install has persisted it
    /// already, and it is not repeated.
    /// </summary>
    /// <returns>True when the application is shutting down and the close pass must return.</returns>
    private bool DeferStatePersistenceIfShuttingDown(MainViewModel vm)
    {
        if (Application.Current is not Heimdall.App.App { IsShuttingDown: true } app)
        {
            return false;
        }

        if (_shutdownStatePersistenceStarted)
        {
            return true;
        }

        app.DeferredWindowState.Defer(CaptureShutdownPersistence(vm));
        return true;
    }

    private Task SaveWindowBoundsAsync(MainViewModel vm)
    {
        return WindowBoundsPersistence.PersistAsync(vm.ConfigManager, CaptureWindowBoundsSnapshot());
    }

    private WindowBoundsSnapshot CaptureWindowBoundsSnapshot()
    {
        // Save Normal-state bounds even when maximized
        bool isMaximized = WindowState == WindowState.Maximized;
        Rect bounds = isMaximized
            ? RestoreBounds
            : new Rect(Left, Top, Width, Height);

        return WindowBoundsPersistence.CaptureSnapshot(
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            isMaximized,
            _uiState,
            SessionTreeColumn.ActualWidth);
    }

    /// <summary>
    /// Asks whether to close while sessions are connected. Open sessions are the attached
    /// ones plus the detached ones: a detached session has left the main collection.
    /// </summary>
    private Task<bool> PromptCloseConnectedSessionsAsync(MainViewModel vm, int connectedSessionCount)
    {
        int openSessionCount = vm.Connection.ActiveSessions.Count + _sessionWindowService.DetachedSessions.Count;
        (string title, string message) = ShutdownDecisions.BuildExitConfirmation(
            vm.GetLocalizer(),
            openSessionCount,
            connectedSessionCount);
        return vm.DialogService.ShowConfirmAsync(title, message, "warning");
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>async void</c> is intentional and required: <see cref="Window.OnClosing"/>
    /// is a synchronous override, but the unsaved-settings decision and all config
    /// writes must be awaited without blocking the dispatcher. The standard WPF
    /// pattern is to cancel the close, await preparation, then re-invoke
    /// <see cref="Window.Close"/>.
    /// The <see cref="_closeConfirmed"/> flag prevents infinite recursion on the
    /// second pass through this handler.
    /// </remarks>
    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;

        if (DataContext is not MainViewModel vm) return;

        bool shuttingDown = DeferStatePersistenceIfShuttingDown(vm);
        if (shuttingDown)
        {
            return;
        }

        if (_closeConfirmed)
        {
            // This window will close on the current pass. Arm the shutdown guard
            // before WPF broadcasts Unloaded to the visual tree, so session panes
            // skip reparenting teardown during application shutdown.
            if (Application.Current is Heimdall.App.App app)
            {
                app.IsShuttingDown = true;
            }

            return;
        }

        // Every first close pass is cancelled so all persistence can complete
        // before a guarded second Close() re-enters this handler.
        e.Cancel = true;
        if (_closeInProgress)
        {
            return;
        }

        // Detached sessions too: detaching removes a session from the main collection,
        // and three detached sessions used to produce a count of zero and no question.
        int connectedSessionCount = CountConnectedSessionsForClose(vm);
        Func<Task<bool>> promptCloseConnectedSessions = () => PromptCloseConnectedSessionsAsync(vm, connectedSessionCount);

        _closeInProgress = true;

        // Closing the window raises no LostFocus on the Git token field: the pending token is
        // written before anything else, while the window still exists to report a failure. Taken
        // after the in-progress flag, so a second close request cannot start a second flow while
        // it is written; it never throws, so the flag is always cleared below.
        await CommitPendingCmdLibTokenAsync().ConfigureAwait(true);
        try
        {
            string warningTitle = vm.Localize("SettingsCloseSaveFailedTitle");
            string warningMessage = vm.Localize("SettingsCloseSaveFailedMessage");
            string notConfirmedTitle = vm.Localize("CloseNotConfirmedTitle");
            string notConfirmedMessage = vm.Localize("CloseNotConfirmedMessage");
            bool prepared = await WindowClosingFlow.TryPrepareCloseAsync(
                vm.Settings.IsDirty,
                connectedSessionCount,
                () => vm.DialogService.ShowSaveDiscardCancelAsync(
                    vm.Localize("SettingsUnsavedWarningTitle"),
                    vm.Localize("SettingsUnsavedWarning")),
                () => vm.Settings.TrySaveAsync(),
                promptCloseConnectedSessions,
                () => vm.ServerList.FlushExpandStateForCloseAsync(),
                () => SaveWindowBoundsAsync(vm),
                () => vm.DialogService.ShowWarning(warningTitle, warningMessage),
                () => vm.Settings.DiscardChangesAsync(),
                () => vm.DialogService.ShowWarning(notConfirmedTitle, notConfirmedMessage),
                () => vm.Connection.ConfirmCloseForExitAsync(vm.IsWorkspaceLocked));

            if (!prepared)
            {
                return;
            }

            _closeConfirmed = true;
            if (IsLoaded)
            {
                Close();
            }
            else
            {
                _closeConfirmed = false;

                // The exit does not go ahead: no consent the sweep confirmed stands any more.
                vm.Connection.RevokeExitConsent();
            }
        }
        catch (Exception ex)
        {
            _closeConfirmed = false;
            vm.Connection.RevokeExitConsent();
            Core.Logging.FileLogger.Error("Guarded main window close failed", ex);
            vm.DialogService.ShowWarning(
                vm.Localize("SettingsCloseSaveFailedTitle"),
                vm.Localize("SettingsCloseSaveFailedMessage"));
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        if (!_threadPreprocessMessageHooked)
        {
            ComponentDispatcher.ThreadPreprocessMessage += OnThreadPreprocessMessage;
            _threadPreprocessMessageHooked = true;
        }

        InstallLowLevelKeyboardHook();
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        if (Application.Current is Heimdall.App.App app)
        {
            app.IsShuttingDown = true;
        }

        // Whatever the startup update check is still doing stops here, before the
        // shutdown sequence it would otherwise race for settings.json.
        _startupUpdateCts.Cancel();
        _startupUpdateCts.Dispose();

        CancelRdpImportDragLeaveTimer();
        StopFullscreenChrome();
        DisposeLowLevelKeyboardHook();
        if (_threadPreprocessMessageHooked)
        {
            ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
            _threadPreprocessMessageHooked = false;
        }

        PreviewKeyDown -= OnWindowPreviewKeyDown;
        KeyDown -= OnKeyDown;
        PreviewMouseDown -= OnWindowPreviewMouseDown;

        _themeService.ThemeChanged -= OnThemeServiceThemeChanged;

        // Unsubscribe from long-lived service/ViewModel events. The DataContext
        // is the same MainViewModel instance the constructor wired up; without
        // these unsubscriptions the captured-`this` lambdas would keep this
        // window alive past Close().
        if (DataContext is MainViewModel vm)
        {
            if (_connectionPropertyChangedHandler is not null)
                vm.Connection.PropertyChanged -= _connectionPropertyChangedHandler;
            if (_serverListPropertyChangedHandler is not null)
                vm.ServerList.PropertyChanged -= _serverListPropertyChangedHandler;
            UnwirePropertiesPanel(vm);
            UnwireSessionTreeDensity(vm);
            if (_settingsPropertyChangedHandler is not null)
                vm.Settings.PropertyChanged -= _settingsPropertyChangedHandler;
            if (_fileShareTftpSavedHandler is not null)
                vm.Settings.FileShareTftpSaved -= _fileShareTftpSavedHandler;
            if (_settingsLoadedHandler is not null)
                vm.Settings.SettingsLoaded -= _settingsLoadedHandler;
            if (_credentialProviderUnlockSecretResetHandler is not null)
                vm.Settings.CredentialProviderUnlockSecretReset -= _credentialProviderUnlockSecretResetHandler;
            if (_invalidFieldFocusHandler is not null)
                vm.Settings.InvalidFieldFocusRequested -= _invalidFieldFocusHandler;
            if (_settingNavigationHandler is not null)
                vm.Settings.SettingNavigationRequested -= _settingNavigationHandler;
            if (_trackedExternalToolForPreview is not null
                && _selectedExternalToolPropertyChangedHandler is not null)
            {
                _trackedExternalToolForPreview.PropertyChanged -= _selectedExternalToolPropertyChangedHandler;
            }
            if (_externalToolsChangedHandler is not null)
                vm.ToolRegistry.ExternalToolsChanged -= _externalToolsChangedHandler;
            if (_toolAvailabilityChangedHandler is not null)
                vm.ToolAvailability.Changed -= _toolAvailabilityChangedHandler;
            if (_recipeToolsChangedHandler is not null)
                vm.ToolRegistry.RecipeToolsChanged -= _recipeToolsChangedHandler;
            if (_localeChangedHandler is not null)
                vm.GetLocalizer().LocaleChanged -= _localeChangedHandler;
            vm.ToolsTab.SectionsInvalidated -= OnToolsTabSectionsInvalidated;
            vm.ServerList.HiddenSelectionRestored -= RestoreTreeSelectionRow;
        }

        _fileShareService.SharingStarted -= OnFileShareSharingStarted;
        _fileShareService.SharingStopped -= OnFileShareSharingStopped;
        _fileShareService.FileServed -= OnFileShareFileServed;
        _foregroundWatchService.ForegroundChanged -= OnForegroundChangedOutsideProcess;
        _foregroundWatchService.Stop();
        _sessionWindowService.SplitPaletteRequested -= OnSplitPaletteRequested;
        CommandPalettePopup.Closed -= OnCommandPaletteClosed;
        _ = _fileShareService.DisposeAsync();
        base.OnClosed(e);
    }

    /// <summary>
    /// Rebuilds any code-built tool panel UI after a runtime theme swap.
    /// Most brush properties on the generated elements use
    /// <see cref="FrameworkElement.SetResourceReference(DependencyProperty, object)"/>
    /// so they update automatically; this handler is the safety net for anything
    /// that can't be expressed as a dynamic resource reference (e.g. hover-state
    /// brush toggling driven from code-behind).
    /// </summary>
    private void OnThemeServiceThemeChanged(string themeName)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // The title bar is drawn by DWM from colours handed over once; a theme change has to
            // hand them over again or the frame keeps the previous theme.
            WindowThemeHelper.ApplyCurrentTheme(this);
            if (DataContext is not MainViewModel vm) return;
            if (!string.Equals(vm.SelectedTab, ShellTab.Tools, StringComparison.Ordinal)) return;

            // Re-render the cards so brushes reflect the new theme.
            vm.ToolsTab.InvalidateSections();
        });
    }
}
