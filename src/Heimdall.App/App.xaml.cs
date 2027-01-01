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

using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.Services.SessionSnapshot;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Onboarding;
using Heimdall.App.ViewModels.Settings;
using Heimdall.App.ViewModels.Shell;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Certificates;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Recipes;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.SessionHealth;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Core.Updates;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using HistoryVaultSecretStore = TwinShell.Persistence.Security.HistoryVaultSecretStore;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;
using SshKnownHostsExporter = Heimdall.Ssh.KnownHostsExporter;
using SshKnownHostsImporter = Heimdall.Ssh.KnownHostsImporter;

namespace Heimdall.App;

/// <summary>
/// Application entry point. Configures dependency injection
/// and initializes core services before showing the main window.
/// </summary>
public partial class App : System.Windows.Application
{
    private ServiceProvider? _serviceProvider;

    /// <summary>Held for the process lifetime while this instance owns the data root.</summary>
    private SingleInstanceGuard? _singleInstanceGuard;
    private InstallationRunningMutex? _installationRunningMutex;
    private MainViewModel? _mainViewModel;
    private string? _dataRoot;
    private string? _notesStoragePath;

    // Timeout for the single long-lived updater HttpClient (no magic number inline).
    private static readonly TimeSpan UpdateHttpTimeout = TimeSpan.FromSeconds(30);

    // How long a pooled connection of that client may be reused before it is
    // re-established. A singleton HttpClient keeps its sockets, and with them the DNS
    // answer they were opened against, for the life of the process: a session left open
    // across a GitHub DNS change would keep dialling an address that has moved. Two
    // minutes is the documented remedy for a long-lived client and costs one handshake.
    private static readonly TimeSpan UpdateConnectionLifetime = TimeSpan.FromMinutes(2);

    // Vault unlock-gate brute-force lockout (defense-in-depth on top of Argon2id,
    // which is the primary per-attempt rate-limiter). Mirrors the PIN gate defaults.
    private const int VaultUnlockMaxAttempts = 5;
    private static readonly TimeSpan VaultUnlockLockoutDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The product container once startup has built it; otherwise the one an in-process
    /// host supplied through <see cref="HostServices"/>.
    /// </summary>
    public IServiceProvider? Services => _serviceProvider ?? HostServices;

    /// <summary>
    /// The container of a host that set <see cref="SuppressProductLifecycle"/>: views resolve
    /// their services from <see cref="Services"/>, and such a host never builds the product
    /// one. Never consulted once the product container exists.
    /// </summary>
    internal IServiceProvider? HostServices { get; set; }

    public bool IsShuttingDown { get; internal set; }

    /// <summary>
    /// Set by an in-process host that builds this application only for its resources and
    /// dispatcher, such as the UI test host, before the application is constructed.
    /// </summary>
    /// <remarks>
    /// WPF queues the startup event from the Application constructor, so a host that
    /// constructs the application and pumps its dispatcher runs <see cref="OnStartup"/>
    /// without ever calling Run. That startup resolves the real data root, which cannot be
    /// redirected, and from there starts the scheduled task engine, the health monitor and
    /// every writer of the user's profile: an overdue task opened an RDP session from inside
    /// a test run. A static property rather than an environment variable on purpose: a
    /// variable would be inherited by the real executable an end-to-end test launches.
    /// </remarks>
    internal static bool SuppressProductLifecycle { get; set; }

    /// <summary>
    /// Ceiling on the window state persistence a shutdown-time close deferred to exit: the
    /// expand state, the window bounds and any unsaved settings.
    /// </summary>
    private static readonly TimeSpan ExitWindowStatePersistBudget = TimeSpan.FromSeconds(5);

    /// <summary>How long exit waits for the session snapshot to reach disk.</summary>
    private static readonly TimeSpan ExitSnapshotSaveBudget = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Ceiling on the service container's asynchronous disposal at exit. It was the only
    /// unbounded await on the exit path: a service whose DisposeAsync blocked hung the
    /// exit, and on the update path that is the relauncher's wait expiring.
    /// </summary>
    private static readonly TimeSpan ExitContainerDisposeBudget = TimeSpan.FromSeconds(5);

    /// <summary>Ceiling on the trusted host key flush at exit.</summary>
    private static readonly TimeSpan ExitHostKeyFlushBudget = TimeSpan.FromSeconds(5);

    /// <summary>Ceiling on the RDP certificate trust flush at exit.</summary>
    private static readonly TimeSpan ExitRdpTrustFlushBudget = TimeSpan.FromSeconds(5);

    /// <summary>What the exit tail adds to the sum of its step budgets: the step logging and pumping.</summary>
    private static readonly TimeSpan ExitTailMargin = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Ceiling on the whole asynchronous exit tail, which <see cref="OnExit"/> waits for in
    /// one nested frame. Each step is bounded on its own, so this is their sum plus a
    /// margin: it is reached only when a step's own bound did not hold.
    /// </summary>
    private static readonly TimeSpan ExitTailBudget =
        ExitWindowStatePersistBudget + ExitSnapshotSaveBudget + ExitRdpTrustFlushBudget
        + ExitContainerDisposeBudget + ExitHostKeyFlushBudget + ExitTailMargin;

    /// <summary>
    /// How long the crashing thread waits for the unhandled-exception dialog it posted to the
    /// UI thread. The process ends when the handler returns, so it waits for the user to read
    /// the dialog; bounded, so a UI thread that never runs the dialog cannot hold the process.
    /// </summary>
    private static readonly TimeSpan UnhandledExceptionDialogWait = TimeSpan.FromMinutes(1);

    /// <summary>The startup stages timed in the log.</summary>
    private const string ConfigInitStage = "configuration init";
    private const string LocalizationLoadStage = "localization load";

    /// <summary>The exit tail steps, as the log names them.</summary>
    private const string WindowStatePersistStep = "window state persistence";
    private const string ExitTailStartStep = "session snapshot and close";
    private const string RdpTrustFlushStep = "RDP trust flush";
    private const string ContainerDisposalStep = "service container disposal";
    private const string HostKeyFlushStep = "trusted host key flush";

    /// <summary>
    /// Exit code of a launch that failed before the main window. Nothing in the
    /// application consumes it - the relauncher waits on the process id, by design - but
    /// a shell reads it, and -1 showed there as 4294967295.
    /// </summary>
    private const int StartupFailureExitCode = 1;

    // WPF's startup hook is event-like. Keeping async void here lets the splash
    // stay visible while awaited initialization completes on the dispatcher.
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (SuppressProductLifecycle)
        {
            return;
        }

        // First, before anything resolves a path: a second instance with its own data directory
        // (a hand test, a demo profile) shares nothing with the user's own, its single-instance
        // lock included, which is keyed on the data root.
        if (DataDirectoryArgument.Find(e.Args) is { } dataDirectory)
        {
            ApplicationDataPathResolver.UseDataRoot(dataDirectory);
        }

        // Headless privilege launch mode: the app was re-launched elevated
        // via UAC to perform token-based process creation (SYSTEM / TrustedInstaller).
        // Do the work and exit immediately - no UI, no DI, no splash.
        var privExitCode = PrivilegeLauncher.HandlePrivilegeLaunchArgs(e.Args);
        if (privExitCode.HasValue)
        {
            Shutdown(privExitCode.Value);
            return;
        }

        // Show splash screen during initialization (custom window for controlled size).
        // Temporarily switch to explicit shutdown so closing the splash doesn't kill the app
        // (WPF treats the first Window shown as MainWindow when ShutdownMode is OnMainWindowClose).
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Register global exception handlers BEFORE any awaits - async void
        // resumes on the dispatcher, so unhandled exceptions from awaited calls
        // must already be caught at this point.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SessionEnding += OnSessionEnding;

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // Not a crash: the exception is marked observed below and the process goes on. The whole
            // aggregate is described, so every inner exception is in the line and not only the first.
            Heimdall.Core.Logging.FileLogger.ErrorDetailed("Unobserved task exception", args.Exception);
            Heimdall.Core.Logging.FileLogger.Flush();
            args.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;

        _dataRoot = ApplicationDataPathResolver.Resolve();
        InitializeLogging(_dataRoot);
        Heimdall.Core.Logging.FileLogger.Info("Heimdall starting");

        // Before any configuration is read. Two instances sharing one data root both
        // load servers.json and both write it back, and the second write discards the
        // first one's edits without a word - ConfigManager's write lock is
        // process-local and says so itself.
        switch (SingleInstanceGuard.TryAcquire(
            _dataRoot, RequestActivationFromSecondInstance, out var instanceGuard))
        {
            case SingleInstanceOutcome.AlreadyRunning:
                Heimdall.Core.Logging.FileLogger.Info(
                    "Another Heimdall owns this configuration directory; handing over to it."
                    + $" (root={_dataRoot}, pid {Environment.ProcessId})");
                Heimdall.Core.Logging.FileLogger.Flush();
                Shutdown();
                return;

            case SingleInstanceOutcome.Owner:
                _singleInstanceGuard = instanceGuard;
                Heimdall.Core.Logging.FileLogger.Info(
                    $"[SingleInstance] owning {_dataRoot} (pid {Environment.ProcessId})");
                break;

            case SingleInstanceOutcome.Unavailable:
                // Already logged by the guard. Starting is the lesser failure.
                break;
        }

        // After the single-instance decision, deliberately: a second launch used to
        // flash the full splash before handing over to the running instance.
        var splash = CreateSplashWindow();

        LogMsTscAxRegistration();

        // Register Windows-1252 codepage for MobaXterm .ini import
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        try
        {
            var services = new ServiceCollection();
            ConfigureServices(services, _dataRoot);
            _serviceProvider = services.BuildServiceProvider();

            _installationRunningMutex = InstallationRunningMutex.TryHold(
                UpdateSource.RunningMutexName,
                _serviceProvider.GetRequiredService<IVariantDetector>().IsInstalledInPlace());

            // Initialize core services
            var configManager = _serviceProvider.GetRequiredService<IConfigManager>();
            await StartupStageTimer.RunAsync(ConfigInitStage, configManager.InitializeAsync);

            var localization = _serviceProvider.GetRequiredService<LocalizationManager>();

            // A disable that did not finish leaves a journal: undo it before the vault state is read, so
            // the application never starts as disabled while one exists. When the undo cannot be
            // written yet, the start goes ahead as an enabled vault in memory.
            VaultDisableJournal? unrestoredJournal = await VaultDisableJournal.RecoverAsync(configManager);
            var settings = await LoadStartupSettingsAsync(configManager);
            unrestoredJournal?.ApplyTo(settings);
            _notesStoragePath = ResolveNotesStoragePath(settings, _dataRoot);

            await StartupStageTimer.RunAsync(
                LocalizationLoadStage,
                () => localization.LoadAsync(
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "locales"),
                    settings.DefaultLocale));

            // Bridge the DI LocalizationManager to the WPF binding system
            // so that {loc:Translate} markup extensions can resolve keys
            LocalizationSource.Instance.Initialize(localization);

            // Apply sleep prevention setting. Every continuous request goes to the UI thread, because
            // Windows lets only the thread that set it clear it. Always queued, even from the UI
            // thread, so requests keep their order; never waited on, because the caller holds a lock.
            Dispatcher uiDispatcher = Dispatcher;
            SleepPrevention.ContinuousStateThread = action =>
            {
                if (uiDispatcher.HasShutdownStarted)
                {
                    action();
                }
                else
                {
                    _ = uiDispatcher.BeginInvoke(action);
                }
            };
            SleepPrevention.Enabled = settings.PreventSleepDuringSession;
            SleepPrevention.IntervalSeconds =
                SettingRanges.Of(nameof(AppSettings.SleepPreventionIntervalSeconds)).Clamp(settings.SleepPreventionIntervalSeconds);
            // Clamped: a hand-edited -1 became an infinite timer (a save arriving mid-upload was
            // never retried) and anything lower made Timer.Change throw.
            Heimdall.Sftp.RemoteFileEditor.UploadDebounceInterval = TimeSpan.FromMilliseconds(
                SettingRanges.Of(nameof(AppSettings.SftpUploadDebounceMs)).Clamp(settings.SftpUploadDebounceMs));

            // Initialize TwinShell command library (DB + seed on first launch).
            // Awaited to ensure seed completes before tools can be opened.
            await TwinShellBootstrapper.InitializeAsync(_serviceProvider);

            // Pre-warm RDP COM/DLL chain and WinForms runtime on a background STA thread.
            // Forces loading of mstscax.dll + 22 static dependencies (~300-500ms) at startup
            // instead of on the first RDP connection.
            PreWarmRdpRuntime();

            // Remove editor working directories left by earlier sessions. They are kept
            // deliberately when the application is torn down while a save is in flight -
            // that retention preserves the user's typed text - but nothing ever removed
            // them afterwards, so each one survived forever holding a file's contents.
            // Off the startup path: tidying is never a reason to delay a launch.
            _ = Task.Run(() =>
            {
                int removed = EditorTempSweeper.Sweep(
                    EditorTempPaths.Root,
                    DateTimeOffset.UtcNow);
                if (removed > 0)
                {
                    Heimdall.Core.Logging.FileLogger.Info(
                        $"Swept {removed} stale editor working director{(removed == 1 ? "y" : "ies")}");
                }

                // The same janitor for external RDP launches: the temporary .rdp file and the
                // Credential Manager entry a launch writes are both released by a deferred task
                // that dies with the process. Before this ran only ahead of the next external
                // launch, so a stranded password waited for one.
                RdpHandler.SweepStaleArtifactsAtStartup();

                // Cross-server paste staging copies a killed session never deleted.
                CrossServerPasteStaging.SweepStale();

                // And for update attempts: a staging directory survives every ending but
                // three, with the installer inside it, and the relauncher transcripts
                // accumulate one per attempt.
                string dataRoot = _dataRoot ?? ApplicationDataPathResolver.Resolve();
                int staging = UpdateStagingSweeper.SweepStaging(
                    ApplicationDataPathResolver.GetUpdatesDirectory(dataRoot),
                    DateTimeOffset.UtcNow);
                int logs = UpdateStagingSweeper.SweepRelaunchLogs(
                    ApplicationDataPathResolver.GetLogsDirectory(dataRoot),
                    DateTimeOffset.UtcNow);
                if (staging > 0 || logs > 0)
                {
                    Heimdall.Core.Logging.FileLogger.Info(
                        $"Swept {staging} stale update staging director{(staging == 1 ? "y" : "ies")} and {logs} relauncher transcript{(logs == 1 ? "" : "s")}");
                }

                // Unsaved remote edits kept for the user are deleted once their retention is
                // over. The store logs the count itself and never throws.
                _ = _serviceProvider.GetRequiredService<RecoveredEditStore>().Purge(DateTimeOffset.UtcNow);

                // The purge counted what is left: the entry that opens the kept edits reads it.
                _ = Dispatcher.BeginInvoke(() => _mainViewModel?.RefreshRecoveredEditsAvailability());
            });

            // Respect Windows "Show animations" accessibility setting (WCAG 2.1 § 2.3.3).
            // When disabled, override animation durations to zero for instant state transitions.
            if (!SystemParameters.MenuAnimation)
            {
                Resources["AnimationFast"] = new Duration(TimeSpan.Zero);
                Resources["AnimationMedium"] = new Duration(TimeSpan.Zero);
            }

            // Initialize HMAC key for credential protection
            await InitializeHmacKeyAsync(configManager, settings);

            // Make the write-downgrade guard live from the start: when a vault is
            // configured, Protect fails closed until the DEK is unlocked below.
            CredentialProtector.SetVaultEnabled(settings.VaultEnabled);

            // Load trusted SSH host keys into the TOFU store
            var hostKeyStore = _serviceProvider.GetRequiredService<HostKeyStore>();
            if (settings.TrustedHostKeysV2.Count > 0)
            {
                var entries = settings.TrustedHostKeysV2.Select(kvp =>
                {
                    HostKeyFormats.ParseStoredKey(kvp.Key, out string host, out int port);
                    return (host, port, (HostKeyEntry?)kvp.Value);
                });
                hostKeyStore.LoadEntriesFromConfig(entries);
            }
            else if (settings.TrustedHostKeys.Count > 0)
            {
                var entries = settings.TrustedHostKeys.Select(kvp =>
                {
                    HostKeyFormats.ParseStoredKey(kvp.Key, out string host, out int port);
                    return (host, port, (string?)kvp.Value);
                });
                hostKeyStore.LoadFromConfig(entries);
            }

            // Load persisted additional algorithms for multi-key hosts before wiring persistence events.
            hostKeyStore.LoadAdditionalEntriesFromConfig(settings.TrustedHostKeysAdditional);

            // Load persisted @cert-authority and @revoked policy rules first, then merge the
            // @revoked rules of the default ~/.ssh/known_hosts without triggering a rewrite. A
            // @cert-authority line in that file is never loaded: a CA is trusted only with consent.
            hostKeyStore.LoadPoliciesFromConfig(
                settings.TrustedCertAuthorities,
                settings.RevokedHostKeys);
            Heimdall.App.Services.KnownHostsStartupSync.LoadRevokedRulesAtStartup(
                new Heimdall.Ssh.HostKeyTrustService(hostKeyStore));

            // Persist newly trusted host keys back to settings via transactional merge.
            // Fire-and-forget on purpose: TOFU acceptance must not block the caller path.
            // Batched: a known_hosts sync raises one event per line, and each write is a
            // full settings load, serialize, atomic write and settings-changed broadcast.
            var hostKeyTrustService = _serviceProvider.GetRequiredService<IHostKeyTrustService>();
            var hostKeyPersistence = _serviceProvider.GetRequiredService<HostKeyPersistenceCoalescer>();
            hostKeyPersistence.RemovalNotSaved += () => Dispatcher.BeginInvoke(new Action(WarnHostKeyRemovalNotSaved));
            hostKeyTrustService.EntryTrusted += (key, entry) => hostKeyPersistence.Upsert(key, entry);
            hostKeyTrustService.EntryReplaced += (key, oldEntry, entry) => hostKeyPersistence.Upsert(key, entry);
            hostKeyTrustService.EntryRemoved += key => hostKeyPersistence.Remove(key);
            hostKeyStore.AdditionalKeyTrusted += (key, entry) => hostKeyPersistence.UpsertAdditional(key, entry);
            hostKeyStore.AdditionalKeyRemoved += key => hostKeyPersistence.RemoveAdditional(key);
            hostKeyPersistence.WatchPolicies(hostKeyStore);

            // Removal of a hashed entry by a detached trust service (connection factory) reaches
            // persistence only through the store. A second Remove of the same key is a no-op: the
            // coalescer keeps one pending change per key.
            hostKeyStore.KeyRemoved += key => hostKeyPersistence.Remove(key);

            // A removal that leaves no plain trusted key for the host and port must not be undone by
            // the gateway "HostKeyFingerprint" that seeds the store at the next load. Covers the
            // service's removals and the store's own (hashed twins never match a gateway).
            void ForgetGatewayFingerprintWhenUntrusted(string key)
            {
                if (HostKeyFormats.TryParseKey(key, out string removedHost, out int removedPort)
                    && hostKeyStore.GetEntry(removedHost, removedPort) is null)
                {
                    hostKeyPersistence.ClearGatewayFingerprints(key);
                }
                else if (HostKeyFormats.TryParseStoredKey(key, out string storedHost, out int storedPort)
                    && hostKeyStore.GetEntry(storedHost, storedPort) is null)
                {
                    // A bracketed host name gives a key the strict parser refuses.
                    hostKeyPersistence.ClearGatewayFingerprints(key);
                }
            }

            hostKeyTrustService.EntryRemoved += ForgetGatewayFingerprintWhenUntrusted;
            hostKeyStore.KeyRemoved += ForgetGatewayFingerprintWhenUntrusted;

            hostKeyStore.HostKeyEvent += (key, fingerprint, trusted) =>
            {
                if (!trusted)
                {
                    return;
                }

                if (hostKeyStore.GetAllEntries().TryGetValue(key, out var entry))
                {
                    hostKeyPersistence.Upsert(key, entry);
                }
                else
                {
                    hostKeyPersistence.UpsertFingerprint(key, fingerprint);
                }
            };

            var ftpsCertificateStore = _serviceProvider.GetRequiredService<FtpsCertificateStore>();
            ftpsCertificateStore.LoadEntriesFromConfig(settings.TrustedFtpsCertificates);
            ftpsCertificateStore.CertificateTrusted += (key, entry) =>
            {
                _ = PersistTrustedFtpsCertificateEntryAsync(configManager, key, entry, ftpsCertificateStore);
            };

            var webCertificateTrust = _serviceProvider.GetRequiredService<WebCertificateTrust>();
            webCertificateTrust.LoadEntriesFromConfig(settings.TrustedWebCertificates);
            webCertificateTrust.CertificateTrusted += (key, entry) =>
            {
                _ = PersistTrustedWebCertificateEntryAsync(configManager, key, entry);
            };

            var webZoomMemory = _serviceProvider.GetRequiredService<WebZoomMemory>();
            webZoomMemory.LoadFromConfig(settings.WebConsoleZoomByProfile);
            webZoomMemory.ZoomChanged += (profileId, zoom) =>
            {
                _ = PersistWebConsoleZoomAsync(configManager, profileId, zoom);
            };

            var rdpCertificateStore = _serviceProvider.GetRequiredService<RdpCertificateTrustStore>();
            LoadTrustedRdpCertificates(rdpCertificateStore, settings);
            _serviceProvider.GetRequiredService<RdpCertificatePersistence>();

            _serviceProvider.GetRequiredService<KnownHostsStartupSync>().StartIfEnabled(settings);

            // Subscribe to runtime settings changes for logging and theme updates
            configManager.SettingsChanged += OnSettingsChanged;

            // Apply the saved theme and accent before showing any window.
            var themeService = _serviceProvider.GetRequiredService<HeimdallThemeService>();
            themeService.ApplyTheme(settings.DefaultTheme);
            themeService.ApplyAccentTint(settings.AccentTint);

            // A damaged inventory is only found by reading it, so it is read before the notice.
            await configManager.LoadServersAsync();

            // A configuration file left unreadable (a power cut mid-save) was loaded from its last
            // good copy: say so, because whatever was saved after that copy is missing.
            if (configManager is ConfigManager concreteConfig
                && concreteConfig.DocumentsRecoveredFromBackup is { Count: > 0 } recovered)
            {
                _serviceProvider.GetRequiredService<IDialogService>().ShowWarning(
                    localization["ConfigRecoveredFromBackupTitle"],
                    localization.Format("ConfigRecoveredFromBackupMessage", string.Join(", ", recovered)));
            }

            // Check for legacy Heimdall installation and offer migration on first run
            await TryMigrateLegacyAsync(
                configManager,
                localization,
                _serviceProvider.GetRequiredService<IDialogService>());

            // One time, for an install that predates the Recipes pack: list it among the packs
            // that are off. Before anything asks which packs are enabled.
            await RunToolPackMigrationAsync(configManager);

            // Scan for external tools (NirSoft, Sysinternals) on a background thread.
            // Fire-and-forget: results land in ToolRegistry via Dispatcher callback.
            _ = Task.Run(() => ScanExternalTools(settings));

            // Boot the background session health monitor. It reads the latest
            // inventory from disk on every cycle so adds/removes via the server
            // dialog are picked up automatically; it also re-arms its timer when
            // the user changes the interval in Settings via SettingsChanged.
            _serviceProvider.GetRequiredService<SessionHealthMonitor>().Start(settings);

            // Read the imported recipes before the main window exists, so what was skipped is in
            // the log from the first start. The recipe tools themselves are not registered yet.
            LoadImportedRecipes();

            // Close splash before showing main window
            splash.Close();

            // PIN gate: when a PIN is configured, require it before the main window is shown.
            // The lockout state is restored from (and persisted back to) settings so brute-force
            // protection survives an application restart (F1-D10-7).
            if (!string.IsNullOrEmpty(settings.PinHash) && !string.IsNullOrEmpty(settings.PinSalt))
            {
                PinManager pinManager = _serviceProvider.GetRequiredService<PinManager>();
                pinManager.RestoreLockoutState(settings.PinFailureCount, settings.PinLockoutUntilUtc);

                // Persist lockout state at the moment it changes, so a lockout reached mid-prompt
                // survives even if the process is killed without closing the dialog.
                pinManager.StateChanged += () =>
                {
                    _ = configManager.MergeSettingAsync((AppSettings persistedSettings) =>
                    {
                        persistedSettings.PinFailureCount = pinManager.FailureCount;
                        persistedSettings.PinLockoutUntilUtc = pinManager.LockoutUntilUtc;
                    });
                };

                IDialogService dialogService = _serviceProvider.GetRequiredService<IDialogService>();
                PinDialogViewModel pinViewModel =
                    new PinDialogViewModel(pinManager, localization, settings.PinHash!, settings.PinSalt!);
                await dialogService.ShowPinDialogAsync(pinViewModel);

                // Final awaited persist covers the clean-close path (verify resets; cancel keeps lockout).
                await configManager.MergeSettingAsync((AppSettings persistedSettings) =>
                {
                    persistedSettings.PinFailureCount = pinManager.FailureCount;
                    persistedSettings.PinLockoutUntilUtc = pinManager.LockoutUntilUtc;
                });

                if (!pinViewModel.IsVerified)
                {
                    Heimdall.Core.Logging.FileLogger.Info("PIN gate not satisfied; exiting.");
                    Shutdown(0);
                    return;
                }

                Heimdall.Core.Logging.FileLogger.Info("PIN gate satisfied.");
            }

            // Vault unlock gate: when a master-password vault is configured, the user
            // must enter the master password (unwrapping the DEK) before the main
            // window. Runs AFTER the PIN gate. Fail-closed: a cancel/close exits the
            // app, mirroring the PIN gate, so MainWindow is never reached locked.
            if (VaultUnlockGate.ShouldShowUnlockGate(settings))
            {
                VaultLifecycleService vaultLifecycle =
                    _serviceProvider.GetRequiredService<VaultLifecycleService>();

                PinManager vaultLockout = new PinManager(VaultUnlockMaxAttempts, VaultUnlockLockoutDuration);
                vaultLockout.RestoreLockoutState(
                    settings.VaultUnlockFailureCount, settings.VaultUnlockLockoutUntilUtc);

                // Persist lockout state as it changes, so a lockout reached mid-prompt
                // survives even if the process is killed without closing the dialog.
                vaultLockout.StateChanged += () =>
                {
                    _ = configManager.MergeSettingAsync((AppSettings persistedSettings) =>
                    {
                        persistedSettings.VaultUnlockFailureCount = vaultLockout.FailureCount;
                        persistedSettings.VaultUnlockLockoutUntilUtc = vaultLockout.LockoutUntilUtc;
                    });
                };

                IDialogService dialogService = _serviceProvider.GetRequiredService<IDialogService>();
                bool showHelloUnlock = VaultHelloUnlockOfferPolicy.ShouldOfferHelloUnlock(
                    settings,
                    DateTimeOffset.UtcNow);
                VaultUnlockDialogViewModel vaultViewModel = new VaultUnlockDialogViewModel(
                    masterPassword => vaultLifecycle.UnlockAsync(masterPassword),
                    vaultLockout,
                    localization,
                    settings.VaultMigrationState == VaultMigrationState.InProgress,
                    () => vaultLifecycle.UnlockWithHelloDetailedAsync(),
                    showHelloUnlock,
                    () => dialogService.ShowConfirmAsync(
                        localization["VaultHelloReenrollTitle"],
                        localization["VaultHelloReenrollPrompt"],
                        "warning"),
                    () => vaultLifecycle.EnrollHelloAsync(),
                    () => dialogService.ShowWarning(
                        localization["VaultHelloReenrollTitle"],
                        localization["VaultHelloReenrollError"]));

                await dialogService.ShowVaultUnlockDialogAsync(vaultViewModel);

                // Final awaited persist covers the clean-close path.
                await configManager.MergeSettingAsync((AppSettings persistedSettings) =>
                {
                    persistedSettings.VaultUnlockFailureCount = vaultLockout.FailureCount;
                    persistedSettings.VaultUnlockLockoutUntilUtc = vaultLockout.LockoutUntilUtc;
                });

                if (!vaultViewModel.IsVerified)
                {
                    Heimdall.Core.Logging.FileLogger.Info("Vault unlock gate not satisfied; exiting.");
                    Shutdown(0);
                    return;
                }

                Heimdall.Core.Logging.FileLogger.Info("Vault unlock gate satisfied.");
            }

            // Configure the workspace lock (manual + idle auto-lock). No-op when no
            // vault is enabled. Re-applied on settings changes (idle minutes / policy).
            var workspaceLock = _serviceProvider.GetRequiredService<WorkspaceLockService>();
            workspaceLock.Configure(
                settings.VaultEnabled, settings.AutoLockIdleMinutes, settings.DisconnectOnLock);
            // Posted, never waited for: this is raised from inside the vault operations, and a wait on
            // the UI thread there is one more way for two threads to wait on each other.
            configManager.SettingsChanged += changed => _ = Dispatcher.BeginInvoke(() =>
                workspaceLock.Configure(
                    changed.VaultEnabled, changed.AutoLockIdleMinutes, changed.DisconnectOnLock));
            workspaceLock.LockRefused += () => _ = Dispatcher.BeginInvoke(() =>
            {
                if (_mainViewModel is not null)
                {
                    _mainViewModel.StatusText = localization["VaultLockRefusedPending"];
                }
            });

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            _mainViewModel = mainWindow.DataContext as MainViewModel;
            if (_mainViewModel is not null)
            {
                _mainViewModel.RecoveredEdits = _serviceProvider.GetRequiredService<RecoveredEditsService>();
                _mainViewModel.RefreshRecoveredEditsAvailability();
            }

            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();

            // A store the master password could not be applied to is reported in the status line,
            // once a session; the unlock itself never waits for it.
            var vaultStores = _serviceProvider.GetRequiredService<VaultLifecycleService>();
            var commandLibrary = _serviceProvider.GetRequiredService<CommandLibraryState>();
            void ShowUnsealedStores(IReadOnlyList<string> storeNameKeys) =>
                Dispatcher.BeginInvoke(() => ShowUnsealedStoresStatus(
                    storeNameKeys, commandLibrary.IsUnavailable, localization));
            vaultStores.UnsealedStoresDetected += ShowUnsealedStores;
            if (vaultStores.UnsealedStoreNameKeys.Count > 0)
            {
                ShowUnsealedStores(vaultStores.UnsealedStoreNameKeys);
            }

            StartCommandLibrarySync(settings, localization);
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Fatal("Startup failure", ex);

            try
            {
                splash.Close();
            }
            catch
            {
                // Best-effort splash cleanup during fatal startup failure.
            }

            ShowUnhandledException(ex);
            Shutdown(StartupFailureExitCode);
        }
    }

    /// <summary>Tells the user that a removed or revoked host key could not be saved.</summary>
    private void WarnHostKeyRemovalNotSaved()
    {
        if (ShutdownDecisions.ShouldShowHostKeyNotSavedWarning(IsShuttingDown)
            && _serviceProvider?.GetService<LocalizationManager>() is { } localization)
        {
            _serviceProvider.GetService<IDialogService>()?.ShowWarning(
                localization["TrustedHostKeysNotSavedTitle"],
                localization["TrustedHostKeysNotSavedMessage"]);
        }
    }

    /// <summary>
    /// Names on the status line the stores the master password could not be applied to.
    /// </summary>
    /// <remarks>
    /// The command history lives in the library's database, so an unavailable library fails
    /// that store too. The line then keeps the library's own sentence, whichever of the two
    /// messages is written last.
    /// </remarks>
    private void ShowUnsealedStoresStatus(
        IReadOnlyList<string> storeNameKeys, bool libraryUnavailable, LocalizationManager localization)
    {
        string[] names = storeNameKeys
            .Where(key => !libraryUnavailable || key != HistoryVaultSecretStore.NameKey)
            .Select(key => localization.GetString(key))
            .ToArray();
        if (names.Length == 0 || _mainViewModel is null)
        {
            return;
        }

        string notice = localization.Format("VaultStoresUnsealedNotice", string.Join(", ", names));
        _mainViewModel.StatusText = libraryUnavailable
            ? $"{localization[CommandLibraryState.UnavailableMessageKey]} {notice}"
            : notice;
    }

    /// <summary>
    /// Starts the startup sync of the command library, or, when the library could not be opened,
    /// says so on the status line and lets no sync write into it.
    /// </summary>
    private void StartCommandLibrarySync(AppSettings settings, LocalizationManager localization)
    {
        CommandLibraryState libraryState = _serviceProvider!.GetRequiredService<CommandLibraryState>();
        if (libraryState.IsUnavailable)
        {
            if (_mainViewModel is not null)
            {
                _mainViewModel.StatusText = localization[CommandLibraryState.UnavailableMessageKey];
            }

            return;
        }

        // After the unlock gate, so a Git token held by the vault can be read.
        _ = RunStartupGitSyncAsync(
            settings,
            _serviceProvider!.GetRequiredService<TwinShell.Core.Interfaces.ISettingsService>(),
            _serviceProvider!.GetRequiredService<TwinShell.Core.Interfaces.IGitSyncService>(),
            localization);
    }

    /// <summary>
    /// Runs the startup sync of the command library off the UI thread and reports a failure on
    /// the status bar. Never throws: a sync is not a reason to disturb a running application.
    /// </summary>
    private async Task RunStartupGitSyncAsync(
        AppSettings settings,
        TwinShell.Core.Interfaces.ISettingsService settingsBridge,
        TwinShell.Core.Interfaces.IGitSyncService gitSync,
        LocalizationManager localization)
    {
        try
        {
            bool failed = await Task.Run(() => TwinShellBootstrapper.SyncOnStartupAsync(settings, settingsBridge, gitSync));
            if (failed && _mainViewModel is { } mainViewModel)
            {
                await Dispatcher.InvokeAsync(() =>
                    mainViewModel.StatusText = localization["StatusCmdLibStartupSyncFailed"]);
            }
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn("[TwinShell] Startup Git sync report failed", ex);
        }
    }

    /// <summary>
    /// Loads the settings the startup works from, and applies the logging switch they carry.
    /// </summary>
    /// <remarks>
    /// Only a settings change applied the switch before: logging turned off came back on at every
    /// start until some unrelated write happened to raise SettingsChanged.
    /// </remarks>
    private static async Task<AppSettings> LoadStartupSettingsAsync(IConfigManager configManager)
    {
        AppSettings settings = await configManager.LoadSettingsAsync();
        Core.Logging.FileLogger.SetEnabled(settings.EnableLogging);
        return settings;
    }

    /// <summary>
    /// Creates a borderless splash window with the splash image scaled to 600x448
    /// (preserving the aspect ratio). Centered on screen, topmost. The image is 1200x896:
    /// one image pixel per screen pixel at 200% scaling, and a larger one only costs
    /// decode time and memory at every start.
    /// </summary>
    private static Window CreateSplashWindow()
    {
        var splashPath = System.IO.Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Assets", "splash-screen.png");

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Topmost = true,
            ShowInTaskbar = false,
            Width = 600,
            Height = 448,
            ResizeMode = ResizeMode.NoResize
        };

        if (System.IO.File.Exists(splashPath))
        {
            var bitmap = new System.Windows.Media.Imaging.BitmapImage(new Uri(splashPath));
            window.Content = new System.Windows.Controls.Image
            {
                Source = bitmap,
                Stretch = System.Windows.Media.Stretch.Uniform
            };
        }

        window.Show();
        return window;
    }

    private static void LogMsTscAxRegistration()
    {
        try
        {
            using var curVerKey = Registry.ClassesRoot.OpenSubKey(@"MsTscAx.MsTscAx\CurVer");
            var curVer = curVerKey?.GetValue(null)?.ToString();
            var resolvedProgId = string.IsNullOrWhiteSpace(curVer) ? "MsTscAx.MsTscAx" : curVer;

            using var progIdKey = Registry.ClassesRoot.OpenSubKey(resolvedProgId);
            using var clsidKey = progIdKey?.OpenSubKey("CLSID");
            var clsid = clsidKey?.GetValue(null)?.ToString();
            var comType = Type.GetTypeFromProgID("MsTscAx.MsTscAx", throwOnError: false);

            Heimdall.Core.Logging.FileLogger.Info(
                $"MsTscAx.MsTscAx registration: CurVer={curVer ?? "<missing>"} resolvedProgId={resolvedProgId} CLSID={clsid ?? "<missing>"} TypeFromProgID={comType?.FullName ?? "<null>"}");
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Info(
                $"MsTscAx.MsTscAx registration lookup threw {Heimdall.Core.Logging.ExceptionLogText.Describe(ex)}");
        }
    }

    /// <summary>
    /// Scans for external third-party tools (NirSoft, Sysinternals) and registers
    /// detected tools in the ToolRegistry so they appear in the External category.
    /// </summary>
    private void ScanExternalTools(AppSettings settings)
    {
        if (_serviceProvider is null) return;
        var providerService = _serviceProvider.GetRequiredService<ExternalToolProviderService>();
        var toolRegistry = _serviceProvider.GetRequiredService<ToolRegistry>();

        providerService.ScanAll(settings);

        if (providerService.DetectedTools.Count > 0)
        {
            toolRegistry.RegisterExternalTools(providerService.DetectedTools);
            Core.Logging.FileLogger.Info(
                $"[App] Registered {providerService.DetectedTools.Count} external tool(s)");
        }
    }

    private static async Task RunToolPackMigrationAsync(IConfigManager configManager)
    {
        try
        {
            if (await ToolPackMigration.RunAsync(configManager))
            {
                Core.Logging.FileLogger.Info("[App] The Recipes pack was listed among the packs that are off");
            }
        }
        catch (Exception ex)
        {
            // A failed step leaves the marker unset, so it runs again at the next start.
            Core.Logging.FileLogger.Error("[App] The tool pack migration failed", ex);
        }
    }

    /// <summary>
    /// Starts the registrar of the recipe tools: it loads the imported recipes and registers their
    /// tools while the Recipes pack is on and not forbidden, logging every file it skips by code and
    /// file name only. Does nothing while the pack is off, which is the default, so a user who never
    /// turned it on has nothing read from disk. It then follows the pack for the rest of the run.
    /// </summary>
    private void LoadImportedRecipes()
    {
        if (_serviceProvider is null) return;

        try
        {
            _serviceProvider.GetRequiredService<RecipeToolRegistrar>().Start();
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error("[App] Recipes could not be loaded", ex);
        }
    }

    /// <summary>Stops the registrar from following the Recipes pack.</summary>
    private void ReleaseRecipeTools()
    {
        try
        {
            _serviceProvider?.GetService<RecipeToolRegistrar>()?.Dispose();
        }
        catch (Exception ex) { Core.Logging.FileLogger.Warn($"[App] recipe tools cleanup ({ex.GetType().Name})"); }
    }

    // A shutdown counts as a dialog being up: the offer is skipped and nothing is marked.
    private bool IsAnotherStartupDialogOpen()
    {
        return IsShuttingDown || System.Windows.Interop.ComponentDispatcher.IsThreadModal || _mainViewModel?.IsOnboardingActive == true;
    }

    // Built here rather than inline so the unlock subscription is a statement a test can read.
    private RecoveredEditsLaunchOffer CreateRecoveredEditsLaunchOffer(IServiceProvider sp)
    {
        WorkspaceLockService workspaceLock = sp.GetRequiredService<WorkspaceLockService>();
        RecoveredEditsLaunchOffer offer = new(
            sp.GetRequiredService<RecoveredEditStore>(),
            sp.GetRequiredService<InlineEditRecovery>().ProcessId,
            sp.GetRequiredService<RecoveredEditsService>(),
            sp.GetRequiredService<LocalizationManager>(),
            () => workspaceLock.IsWorkspaceLocked,
            IsAnotherStartupDialogOpen,
            work => Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, work));
        workspaceLock.LockStateChanged += offer.OnWorkspaceLockStateChanged;
        return offer;
    }

    private void ConfigureServices(IServiceCollection services, string dataRoot)
    {
        // Core services
        services.AddSingleton<IConfigManager>(_ => new ConfigManager(
            AppDomain.CurrentDomain.BaseDirectory,
            dataRoot));
        services.AddSingleton<ConfigManager>(sp =>
            (ConfigManager)sp.GetRequiredService<IConfigManager>());
        services.AddSingleton<LocalizationManager>();
        services.AddSingleton<ConnectionStateMachine>();
        services.AddSingleton<ApplicationStatusMachine>();
        services.AddSingleton<HostKeyStore>();
        services.AddSingleton<IHostKeyTrustService, HostKeyTrustService>();
        services.AddSingleton<KnownHostsStartupSync>();
        services.AddSingleton(provider => new HostKeyPersistenceCoalescer(provider.GetRequiredService<IConfigManager>()));
        services.AddSingleton<TrustPromptCoordinator>();
        services.AddSingleton<IHostKeyVerifier>(sp => new DialogHostKeyVerifier(
            sp.GetRequiredService<LocalizationManager>(),
            sp.GetRequiredService<TrustPromptCoordinator>(),
            () => sp.GetService<ConfigManager>()?.CurrentSettings?.SshVerifyHostKeyDnsSshfp ?? true));
        services.AddSingleton<FtpsCertificateStore>();
        services.AddSingleton<WebCertificateTrust>();
        services.AddSingleton<WebZoomMemory>();
        services.AddSingleton<WebGatewayProxyPorts>();
        services.AddSingleton<RdpCertificateTrustStore>();
        services.AddSingleton<RdpCertificatePersistence>();
        services.AddSingleton<IRdpCertificateProbe>(_ => new RdpCertificateProbe());
        services.AddSingleton<RdpTrustPromptSurfaceRegistry>();
        services.AddSingleton<RdpTrustQuestionCoalescer>();
        services.AddSingleton<IRdpCertificateTrustPrompt, PaneRdpCertificateTrustPrompt>();
        services.AddSingleton<RdpCertificateVerifier>();
        services.AddSingleton<IFtpsCertificateVerifier, DialogFtpsCertificateVerifier>();
        services.AddSingleton<PinManager>();

        // Vault lifecycle owns the session DEK holder, so a single instance.
        services.AddSingleton<ITpmPresenceService, WindowsTpmPresenceService>();
        services.AddSingleton<IVaultHelloService, WindowsVaultHelloService>();
        VaultServiceRegistration.Register(services, ApplicationDataPathResolver.Resolve());
        services.AddSingleton<WorkspaceLockService>();

        // SSH/Tunnel services
        services.AddSingleton<TunnelManager>();
        services.AddSingleton<IPlinkHostKeyProbe, DefaultPlinkHostKeyProbe>();
        services.AddSingleton<ITunnelService, TunnelService>();
        services.AddSingleton<IRecentConnectionTracker, RecentConnectionTracker>();

        // Application services
        services.AddSingleton<X11ServerManager>();
        services.AddSingleton<IX11ServerManager>(sp => sp.GetRequiredService<X11ServerManager>());
        services.AddSingleton<ExternalToolProviderService>();
        services.AddSingleton<ToolRegistry>();

        // The organisation veto on optional tool packs, read once from the machine policy key, and
        // the single decision on whether a tool may be used (registry pack, user setting, policy).
        services.AddSingleton<ToolPackPolicy>(_ => new ToolPackPolicy());
        services.AddSingleton<IToolAvailability, ToolAvailability>();

        // The imported recipes, under the data directory like the other writable state, so a
        // --data-dir instance shares nothing with the user's own.
        services.AddSingleton<IRecipeStore>(
            _ => new RecipeStore(_dataRoot ?? ApplicationDataPathResolver.Resolve()));
        services.AddSingleton<IRecipeWorkFolders>(
            _ => new RecipeWorkFolders(RecipeWorkFolders.DefaultRoot(_dataRoot ?? ApplicationDataPathResolver.Resolve())));

        // Registers the tool of each imported recipe while the Recipes pack is on. Each recipe view
        // reads the folders the user allowed in Settings at the moment a run starts.
        services.AddSingleton<RecipeToolRegistrar>(sp =>
        {
            ConfigManager configManager = sp.GetRequiredService<ConfigManager>();
            IToolAvailability availability = sp.GetRequiredService<IToolAvailability>();
            IRecipeWorkFolders workFolders = sp.GetRequiredService<IRecipeWorkFolders>();
            RecipeToolViewFactory viewFactory = new(new RecipeToolServices(
                new RecipeRunner(),
                new RecipeProgramResolver(),
                workFolders,
                availability,
                () => (IReadOnlyList<string>?)configManager.CurrentSettings?.RecipeProgramFolders ?? [],
                sp.GetRequiredService<IRecipeStore>(),
                sp.GetRequiredService<IUiDispatcher>()));
            return new RecipeToolRegistrar(
                sp.GetRequiredService<ToolRegistry>(),
                availability,
                sp.GetRequiredService<IRecipeStore>(),
                viewFactory.Create,
                workFolders);
        });

        // Importing, replacing, exporting and removing recipes from Settings. The pickers are a seam so
        // that no test opens a real dialog; a change reloads the recipe tools, so the Tools tab, the
        // sidebar and the palette follow without a restart.
        services.AddSingleton<IRecipeFileDialogs>(
            sp => new Win32RecipeFileDialogs(sp.GetRequiredService<LocalizationManager>()));
        services.AddSingleton<RecipeImportService>(sp => new RecipeImportService(
            sp.GetRequiredService<IRecipeStore>(),
            new RecipeProgramResolver(),
            sp.GetRequiredService<IToolAvailability>()));
        services.AddTransient<RecipeSettingsViewModel>(sp =>
        {
            RecipeToolRegistrar registrar = sp.GetRequiredService<RecipeToolRegistrar>();
            return new RecipeSettingsViewModel(
                sp.GetRequiredService<IRecipeStore>(),
                sp.GetRequiredService<RecipeImportService>(),
                sp.GetRequiredService<IConfigManager>(),
                sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<LocalizationManager>(),
                sp.GetRequiredService<IRecipeFileDialogs>(),
                registrar.Reload,
                sp.GetRequiredService<IUiDispatcher>());
        });

        // The single place the real preset location is resolved. Neither the storage nor the
        // view model can reach it any more: their parameterless constructors are gone.
        services.AddSingleton<IPasswordPresetStorage>(
            _ => new PasswordPresetStorage(ApplicationDataPathResolver.Resolve()));
        services.AddSingleton<ISftpBrowserStateStore>(
            _ => new SftpBrowserStateStore(_dataRoot ?? ApplicationDataPathResolver.Resolve()));
        services.AddSingleton<HeimdallThemeService>();

        // Updater services (no UI wiring yet)
        services.AddSingleton<IAppVersionProvider, AppVersionProvider>();
        services.AddSingleton(_ => CreateUpdateHttpClient());
        services.AddSingleton<IGitHubReleaseClient>(sp => new GitHubReleaseClient(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<IAppVersionProvider>().Current?.ToString() ?? "unknown"));
        services.AddSingleton<IVariantDetector>(_ => new VariantDetector());
        // The organisation cap on running refused SFTP operations as root: read once from the
        // machine policy key, so one instance serves every pane. The provider below is what a pane
        // calls on each act: the stricter of the live setting and that cap, so a change in Settings
        // applies to panes that are already open.
        services.AddSingleton<SftpSudoFallbackPolicy>(_ => new SftpSudoFallbackPolicy());
        services.AddSingleton<Func<Heimdall.Core.Models.SftpSudoFallbackMode>>(sp =>
        {
            SftpSudoFallbackPolicy policy = sp.GetRequiredService<SftpSudoFallbackPolicy>();
            ConfigManager configManager = sp.GetRequiredService<ConfigManager>();
            return () => policy.Effective(
                configManager.CurrentSettings?.SftpSudoFallback ?? Heimdall.Core.Models.SftpSudoFallbackMode.Ask);
        });
        services.AddSingleton<IUpdateService>(sp => new UpdateService(
            sp.GetRequiredService<IGitHubReleaseClient>(),
            sp.GetRequiredService<IVariantDetector>(),
            _dataRoot ?? ApplicationDataPathResolver.Resolve()));

        // The same root as the outcome store below: the relauncher writes its failure
        // record where the host says, and the store reads where it was told. Two
        // resolutions of the root were only ever equal by coincidence of production.
        services.AddSingleton<IUpdateInstallerHost>(_ => new SystemUpdateInstallerHost(
            _dataRoot ?? ApplicationDataPathResolver.Resolve()));
        services.AddSingleton<IUpdateInstaller, UpdateInstaller>();
        services.AddSingleton<IApplicationLifecycle, ApplicationLifecycle>();

        // Lives in the application's own data directory, not beside the installed
        // binaries: the installer replaces the install directory, so a record kept there
        // would not reliably survive the event it exists to describe.
        services.AddSingleton<IUpdateOutcomeStore>(_ => new UpdateOutcomeStore(
            ApplicationDataPathResolver.GetUpdatesDirectory(
                _dataRoot ?? ApplicationDataPathResolver.Resolve())));
        services.AddSingleton<IUpdateInstallFlow, UpdateInstallFlow>();
        services.AddSingleton<IBrowserLauncher, BrowserLauncher>();
        services.AddSingleton<IConnectionService, ConnectionService>();
        services.AddSingleton<ConnectionService>(sp =>
            (ConnectionService)sp.GetRequiredService<IConnectionService>());
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<ICredentialGuardService, CredentialGuardService>();
        services.AddSingleton<IRdpExternalClientLauncher, MstscRdpExternalClientLauncher>();
        services.AddSingleton<IProtocolHandler, RdpHandler>();
        services.AddSingleton<IProtocolHandler, SshHandler>();
        services.AddSingleton<IProtocolHandler, SftpHandler>();
        services.AddSingleton<IProtocolHandler, VncHandler>();
        services.AddSingleton<IProtocolHandler, WebHandler>();
        services.AddSingleton<IProtocolHandler, TelnetHandler>();
        services.AddSingleton<IProtocolHandler, FtpHandler>();
        services.AddSingleton<IProtocolHandler, CitrixHandler>();
        services.AddSingleton<IProtocolHandler, LocalShellHandler>();
        services.AddSingleton<IProtocolHandler, WinRmHandler>();
        // Session transcript writer (Lot 1b). Root directory is resolved once at first
        // resolution (after settings load) from the writable base FileLogger uses; the gate that
        // auto-starts logging is applied per-connect in the terminal view.
        services.AddSingleton<ISessionLogService>(sp =>
        {
            ConfigManager configManager = sp.GetRequiredService<ConfigManager>();
            AppSettings currentSettings = configManager.CurrentSettings ?? new AppSettings();
            LocalizationManager localizer = sp.GetRequiredService<LocalizationManager>();
            ILogger<SessionLogService> logger = sp.GetRequiredService<ILogger<SessionLogService>>();

            // A relative SessionLogDirectory (default "logs/sessions") is rooted beneath the
            // same user-writable data root as the diagnostic logger.
            string root = SessionLogPathResolver.Resolve(currentSettings, dataRoot);

            SessionLogService service = new SessionLogService(
                root,
                SessionLogOptions.CreateDefault(),
                logger,
                localizer.GetString);

            // Opt-in retention: nothing is deleted unless the user set a number of days. It runs
            // once here, off the UI thread, and again whenever the settings are saved, so a new
            // value applies without a restart.
            _ = Task.Run(() => service.PruneExpiredTranscripts(currentSettings.SessionLogRetentionDays));
            configManager.SettingsChanged += saved =>
                _ = Task.Run(() => service.PruneExpiredTranscripts(saved.SessionLogRetentionDays));

            return service;
        });

        // Session event log (Lot 2): single shared append-only NDJSON record of graphical-protocol
        // (RDP/VNC/Citrix) connect/disconnect events. Same writable base + root as the transcript
        // service. This sink is a dumb writer with no gate of its own; the per-connect protocol +
        // LIVE-toggle gate (SessionEventGatePolicy against ConfigManager.CurrentSettings) is applied
        // by the views, so the global toggle takes effect without a restart. The DI container
        // disposes this singleton on shutdown alongside the transcript service.
        services.AddSingleton<ISessionEventLog>(sp =>
        {
            ConfigManager configManager = sp.GetRequiredService<ConfigManager>();
            AppSettings currentSettings = configManager.CurrentSettings ?? new AppSettings();

            string root = SessionLogPathResolver.Resolve(currentSettings, dataRoot);

            return new SessionEventLog(
                root,
                AppConstants.DefaultSessionEventLogMaxBytes,
                AppConstants.SessionLogFlushIntervalMs);
        });

        // Session operations log (Lot 3): single shared append-only NDJSON record of SFTP/FTP
        // file-transfer operations (upload/download/delete/rename/mkdir). Same writable base + root as
        // the transcript and event logs. This sink is a dumb writer with no gate of its own; the
        // per-operation protocol + LIVE-toggle gate (SessionOperationGatePolicy against
        // ConfigManager.CurrentSettings) is applied at the seam, so the global toggle takes effect
        // without a restart. The DI container disposes this singleton on shutdown alongside the other
        // session logs.
        services.AddSingleton<ISessionOperationLog>(sp =>
        {
            ConfigManager configManager = sp.GetRequiredService<ConfigManager>();
            AppSettings currentSettings = configManager.CurrentSettings ?? new AppSettings();

            string root = SessionLogPathResolver.Resolve(currentSettings, dataRoot);

            return new SessionOperationLog(
                root,
                AppConstants.DefaultSessionOperationLogMaxBytes,
                AppConstants.SessionLogFlushIntervalMs);
        });
        // The one store of unsaved remote edits kept for the user, over the resolved data root (a
        // --data-dir override included): the startup sweep and the teardown recovery share it, so
        // its in-memory count and lock mean something.
        services.AddSingleton(_ => new RecoveredEditStore(dataRoot));
        services.AddSingleton(_ => new KeptCopyIdentity(dataRoot));
        services.AddSingleton(sp => new InlineEditRecovery(
            sp.GetRequiredService<RecoveredEditStore>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<LocalizationManager>(),
            () => IsShuttingDown,
            () => sp.GetRequiredService<WorkspaceLockService>().IsWorkspaceLocked,
            keptCopyIdentity: sp.GetRequiredService<KeptCopyIdentity>()));

        // The dialog of the kept edits: it owns the store, the Save as picker and the lock state,
        // and reaches the main view model as a property because that constructor is pinned.
        services.AddSingleton<IRecoveredEditFileDialogs>(
            sp => new Win32RecoveredEditFileDialogs(sp.GetRequiredService<LocalizationManager>()));
        services.AddSingleton(sp => new RecoveredEditsService(
            sp.GetRequiredService<RecoveredEditStore>(),
            sp.GetRequiredService<IRecoveredEditFileDialogs>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<LocalizationManager>(),
            sp.GetRequiredService<IUiDispatcher>(),
            () => sp.GetRequiredService<WorkspaceLockService>().IsWorkspaceLocked));

        // The offer of the edits an earlier session kept: started from the main window once it has
        // loaded, never from here, and resumed after an unlock when a lock came in first. Another
        // modal dialog or the onboarding overlay on screen at that moment skips this launch.
        services.AddSingleton(CreateRecoveredEditsLaunchOffer);

        // Built by hand so the container can hand the manager its recovery as a property: the
        // constructor is pinned, and a manager built anywhere else (a test) has none.
        services.AddSingleton<IEmbeddedSessionManager>(sp =>
        {
            EmbeddedSessionManager manager = ActivatorUtilities.CreateInstance<EmbeddedSessionManager>(sp);
            manager.EditRecovery = sp.GetRequiredService<InlineEditRecovery>();

            // The warning for an edit that is only in a temporary copy, or lost, goes through the
            // dialog service; a lock of the workspace holds the notices back until it is lifted.
            manager.EditRecovery.ShowWarning = (title, message) =>
                sp.GetRequiredService<IDialogService>().ShowWarning(title, message);
            sp.GetRequiredService<WorkspaceLockService>().LockStateChanged +=
                manager.EditRecovery.FlushQueuedNotices;
            return manager;
        });
        services.AddSingleton<EmbeddedSessionManager>(sp =>
            (EmbeddedSessionManager)sp.GetRequiredService<IEmbeddedSessionManager>());
        // Registered before the split service that consumes it. One instance for the whole app:
        // clearance obtained in a gesture must be visible to every close path that gesture reaches.
        services.AddSingleton<IPaneCloseArbiter, PaneCloseArbiter>();
        services.AddSingleton(LocalCopyRegistry.Shared);
        services.AddSingleton<ISplitService, SplitService>();
        services.AddSingleton<SplitService>(sp =>
            (SplitService)sp.GetRequiredService<ISplitService>());
        services.AddSingleton<ContextMenuFactory>();
        services.AddSingleton<SessionTabContextMenuFactory>();
        services.AddSingleton<ISessionWindowService, SessionWindowService>();
        services.AddSingleton<FileShareService>();
        services.AddSingleton<KeyboardShortcutService>();
        services.AddSingleton<IForegroundWatchService, ForegroundWatchService>();
        services.AddSingleton<IToolContextProvider, ToolContextProvider>();
        services.AddSingleton<CredentialProviderPresetService>();
        services.AddSingleton<Core.Security.ICredentialProviderFactory, Core.Security.CredentialProviderFactory>();
        services.AddSingleton<IWindowsHelloService, WindowsHelloService>();
        services.AddSingleton<CommandLibrarySettingsService>();
        services.AddSingleton<ExternalToolSettingsService>();
        services.AddSingleton<ExternalToolLaunchService>();
        services.AddSingleton<IHealthProbe, TcpHealthProbe>();
        services.AddSingleton<IWebHealthProbe, HttpHealthProbe>();

        // Shared MobaXterm sessions: one provider holds them in memory, and every read path finds
        // profiles through the one lookup (servers.json first, then the shared sources).
        // The offline copies live in the data root of this process, and the files are watched: a
        // test builds its provider without either.
        // The passwords a user chose to remember for them are kept beside, never in the settings.
        // Removing a source forgets both its passwords and the post-connect approvals of its sessions.
        services.AddSingleton(_ => SharedSessionSecretStore.ForDataRoot());
        services.AddSingleton<ISharedSessionProvider>(sp => new SharedSessionProvider(
            sp.GetRequiredService<LocalizationManager>(),
            SharedSessionSourceCache.ForDataRoot(),
            watchSourceFiles: true,
            secrets: sp.GetRequiredService<SharedSessionSecretStore>(),
            approvals: new SharedPostConnectTrust(sp.GetRequiredService<IConfigManager>())));
        services.AddSingleton(sp => new SharedCredentialApplier(
            sp.GetRequiredService<SharedSessionSecretStore>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<LocalizationManager>()));
        services.AddSingleton<IProfileLookup, ProfileLookup>();
        // The organisation veto on background probes, shared by the monitor and the Settings panel.
        services.AddSingleton<SessionHealthMonitorPolicy>(_ => new SessionHealthMonitorPolicy());
        services.AddSingleton<SessionHealthMonitor>();
        services.AddSingleton<NetworkScannerService>();
        services.AddSingleton<ToolsTabPopulationService>();
        services.AddSingleton<ICertificateGeneratorService, CertificateGeneratorService>();
        services.AddSingleton<IBase64ToolService, Base64ToolService>();
        services.AddSingleton<IUrlEncoderToolService, UrlEncoderToolService>();
        services.AddSingleton<ITextCaseConverterService, TextCaseConverterService>();
        services.AddSingleton<IIpConverterToolService, IpConverterToolService>();
        services.AddSingleton<IJsonFormatterToolService, JsonFormatterToolService>();
        services.AddSingleton<IArpTableReader, DefaultArpTableReader>();
        services.AddSingleton<NotesStorageService>(sp =>
            new NotesStorageService(GetNotesStoragePath()));
        services.AddSingleton<INotesStorageService>(sp =>
            sp.GetRequiredService<NotesStorageService>());
        services.AddSingleton<IRegexTesterToolService, RegexTesterToolService>();
        services.AddSingleton<ITextDiffToolService, TextDiffToolService>();
        services.AddSingleton<IUuidGeneratorToolService, UuidGeneratorToolService>();
        services.AddSingleton<IUlidGeneratorToolService, UlidGeneratorToolService>();
        services.AddSingleton<IDateTimeConverterToolService, DateTimeConverterToolService>();
        services.AddSingleton<IChmodCalculatorToolService, ChmodCalculatorToolService>();
        services.AddSingleton<IJwtParserToolService, JwtParserToolService>();
        services.AddSingleton<IHashGeneratorService, HashGeneratorService>();
        services.AddSingleton<IHmacGeneratorService, HmacGeneratorService>();
        services.AddSingleton<IOtpGeneratorService, OtpGeneratorService>();
        services.AddSingleton<ISessionSnapshotService, SessionSnapshotService>();
        services.AddSingleton<ISessionRestoreCoordinator, SessionRestoreCoordinator>();
        services.AddSingleton<IRdpImportService, RdpImportService>();
        services.AddSingleton<IProfileImportService, ProfileImportService>();
        services.AddSingleton<ICommandLibraryTransferService, CommandLibraryTransferService>();
        services.AddSingleton<IPuttySessionRegistry, WindowsPuttySessionRegistry>();
        services.AddSingleton<IPuttySessionRegistrySource, WindowsPuttyRegistrySource>();
        services.AddTransient<OpenSshConfigImporter>();
        services.AddTransient<PuttySessionImporter>();
        services.AddTransient<KnownHostsImporter>(sp => new KnownHostsImporter(
            sp.GetRequiredService<IConfigManager>(),
            sp.GetRequiredService<IHostKeyTrustService>()));
        services.AddTransient<SshKnownHostsImporter>();
        services.AddTransient<SshKnownHostsExporter>();
        services.AddSingleton<IPostConnectSequenceRunner, PostConnectSequenceRunner>();
        services.AddSingleton<IPostConnectStepResolver, CommandLibraryStepResolver>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IGitIdentityReader, GitConfigIdentityReader>();
        services.AddSingleton<IRemoteClipboardService, RemoteClipboardService>();
        services.AddSingleton<IDialogService, WpfDialogService>();

        // TwinShell command library
        TwinShellBootstrapper.RegisterServices(services);

        // ViewModels
        // Transient like its owner: the palette is built per MainViewModel, and the factory holds
        // only dependencies that are themselves safe to resolve from the root.
        services.AddTransient<ICommandPaletteViewModelFactory, CommandPaletteViewModelFactory>();
        services.AddTransient<ITunnelsViewModelFactory, TunnelsViewModelFactory>();
        services.AddTransient<MainViewModel>();
        services.AddTransient<UpdateBannerViewModel>();
        services.AddTransient<ServerListViewModel>();
        services.AddTransient<ConnectionViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddSingleton<IKnownHostsImportFileDialogs>(
            sp => new Win32KnownHostsImportFileDialogs(sp.GetRequiredService<LocalizationManager>()));
        services.AddTransient<TrustedHostKeysSettingsViewModel>();
        services.AddTransient<TrustedRdpCertificatesSettingsViewModel>();
        services.AddTransient<TrustedWebCertificatesSettingsViewModel>();
        services.AddTransient<TrustedFtpsCertificatesSettingsViewModel>();
        // CommandLibraryViewModel and NotesToolViewModel are deliberately NOT registered: both are
        // IDisposable and owned by their tool view, which builds them through ToolViewModelFactory.
        // A disposable transient resolved from the root is kept by the container until exit.
        services.AddSingleton<CommandLibrarySessionMemory>();
        services.AddTransient<ImportOpenSshConfigDialogViewModel>();
        services.AddTransient<ImportPuttySessionsDialogViewModel>();
        services.AddTransient<ImportKnownHostsDialogViewModel>();
        services.AddTransient<ImportKnownHostsConflictDialogViewModel>();
        services.AddTransient<TrustedHostKeyDetailsDialogViewModel>();
        services.AddTransient<OnboardingFlowViewModel>();

        // Windows
        services.AddTransient<MainWindow>();
    }

    /// <summary>
    /// The single long-lived HTTP client of the updater.
    /// </summary>
    /// <remarks>
    /// A named factory rather than an object initialiser in the container build, so the
    /// handler and its lifetime are two statements a test can read as steps of a method
    /// body instead of a fragment of text that a false branch could hide.
    /// </remarks>
    private static HttpClient CreateUpdateHttpClient()
    {
        // The handler is the whole point: a singleton client keeps its pooled sockets, and
        // with them the DNS answer they were opened against, for the life of the process.
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = UpdateConnectionLifetime, AllowAutoRedirect = false };

        return new HttpClient(handler) { Timeout = UpdateHttpTimeout };
    }

    internal static string ResolveNotesStoragePath(AppSettings settings, string basePath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);

        if (!string.IsNullOrWhiteSpace(settings.NotesDirectory))
        {
            return Path.IsPathRooted(settings.NotesDirectory)
                ? settings.NotesDirectory
                : Path.Combine(basePath, settings.NotesDirectory);
        }

        return Path.Combine(
            basePath,
            AppConstants.BundledConfigDirectoryName,
            AppConstants.NotesDirectoryName);
    }

    internal static void InitializeLogging(string dataRoot)
    {
        string logDirectory = ApplicationDataPathResolver.GetLogsDirectory(dataRoot);

        try
        {
            Heimdall.Core.Logging.FileLogger.Initialize(logDirectory);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"File logging is unavailable: {ex.Message}");
        }

        try
        {
            Heimdall.Core.Logging.ConnectionHistory.Initialize(logDirectory);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Connection history logging is unavailable: {ex.Message}");
        }
    }

    internal static async Task PersistTrustedHostKeyAsync(
        IConfigManager configManager,
        string key,
        string fingerprint)
    {
        try
        {
            await configManager.MergeHostKeyAsync(key, fingerprint);
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Failed to persist a host key", ex);
        }
    }

    internal static async Task PersistTrustedHostKeyEntryAsync(
        IConfigManager configManager,
        string key,
        HostKeyEntry entry)
    {
        try
        {
            await configManager.MergeSettingAsync(settings =>
            {
                settings.TrustedHostKeysV2[key] = entry;
                settings.TrustedHostKeys[key] = entry.Fingerprint;
            });
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Failed to persist host key metadata", ex);
        }
    }

    /// <summary>Writes back the whole trusted set of one profile.</summary>
    /// <param name="configManager">Where settings are merged.</param>
    /// <param name="profileId">The profile whose set changed.</param>
    /// <param name="entries">The set as the store now holds it.</param>
    /// <remarks>
    /// Writes the SET the store handed over, never a delta: a persister that appended
    /// would keep a certificate the user just removed, and one that replaced with a single
    /// value would reproduce the Windows defect this whole feature exists to escape.
    /// <para>
    /// An empty set removes the key rather than storing an empty list, so forgetting the
    /// last certificate leaves no trace of the profile in the file.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Every durable RDP certificate approval the settings hold, both owners' scopes together, in
    /// the shape <see cref="RdpCertificateTrustStore.LoadFromConfig"/> takes.
    /// </summary>
    /// <remarks>
    /// One sequence for one load call: the store replaces its durable state wholesale on each
    /// load, so loading the two dictionaries in two calls would keep only the second.
    /// </remarks>
    internal static IEnumerable<(RdpTrustKey Key, IEnumerable<RdpCertificateEntry> Entries)>
        ReadTrustedRdpCertificates(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        foreach (KeyValuePair<string, List<RdpCertificateEntry>> pair in settings.TrustedRdpCertificates)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key))
            {
                yield return (RdpTrustKey.ForProfile(pair.Key), pair.Value ?? []);
            }
        }

        foreach (KeyValuePair<string, List<RdpCertificateEntry>> pair
            in settings.TrustedRdpCertificatesForTypedDestinations)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key))
            {
                yield return (RdpTrustKey.ForTypedDestination(pair.Key), pair.Value ?? []);
            }
        }
    }

    /// <summary>Loads both trust scopes into the store, in the one call the store requires.</summary>
    /// <remarks>
    /// A method of its own so a test can run the startup's load against a real store and real
    /// settings holding both dictionaries, and read both scopes back. The startup sequence
    /// itself runs inside a try block that no source reading in this repository can reach.
    /// </remarks>
    internal static void LoadTrustedRdpCertificates(RdpCertificateTrustStore store, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.LoadFromConfig(ReadTrustedRdpCertificates(settings));
    }

    internal static async Task PersistRemovedHostKeyAsync(
        IConfigManager configManager,
        string key)
    {
        try
        {
            await configManager.MergeSettingAsync(settings =>
            {
                settings.TrustedHostKeys.Remove(key);
                settings.TrustedHostKeysV2.Remove(key);
            });
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Failed to persist a host key removal", ex);
        }
    }

    internal static async Task PersistTrustedFtpsCertificateEntryAsync(
        IConfigManager configManager,
        string key,
        FtpsCertificateEntry entry,
        FtpsCertificateStore? store = null)
    {
        try
        {
            await configManager.MergeSettingAsync(settings =>
            {
                // Asked inside the merge: a pin forgotten since this write was raised stays so.
                if (store is not null && !store.GetAllEntries().ContainsKey(key))
                {
                    return;
                }

                settings.TrustedFtpsCertificates[key] = entry;
            });
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Failed to persist FTPS certificate metadata", ex);
        }
    }

    internal static async Task PersistWebConsoleZoomAsync(
        IConfigManager configManager,
        string profileId,
        double? zoom)
    {
        try
        {
            await configManager.MergeSettingAsync(settings =>
            {
                if (zoom is double kept)
                {
                    settings.WebConsoleZoomByProfile[profileId] = kept;
                }
                else
                {
                    settings.WebConsoleZoomByProfile.Remove(profileId);
                }
            });
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Failed to persist the web console zoom for {Heimdall.Core.Logging.LogIdentity.Profile(profileId)}", ex);
        }
    }

    internal static async Task PersistTrustedWebCertificateEntryAsync(
        IConfigManager configManager,
        string key,
        FtpsCertificateEntry entry)
    {
        try
        {
            await configManager.MergeSettingAsync(settings =>
            {
                settings.TrustedWebCertificates[key] = entry;
            });
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"Failed to persist web certificate metadata", ex);
        }
    }

    /// <summary>
    /// Pre-warms the RDP COM control and WinForms runtime on a background STA thread.
    /// This forces mstscax.dll and its 22+ static dependencies into process memory,
    /// eliminating the 300-500ms cold-start penalty on the first actual RDP connection.
    /// </summary>
    private static void PreWarmRdpRuntime()
    {
        var thread = new System.Threading.Thread(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // Force COM activation of MsTscAx - loads mstscax.dll + all static dependencies.
                // Do NOT create WindowsFormsHost here: it is a WPF FrameworkElement and
                // initializing the WPF-WinForms bridge on a background thread corrupts
                // the interop layer for the real UI thread.
                using var host = new Heimdall.Rdp.ActiveX.RdpActiveXHost();
                _ = host.Handle;

                sw.Stop();
                Heimdall.Core.Logging.FileLogger.Info(
                    $"RDP COM pre-warm completed in {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                sw.Stop();
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"RDP COM pre-warm failed after {sw.ElapsedMilliseconds}ms", ex);
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
    }

    /// <summary>
    /// Ensures an HMAC key exists in settings and initializes the
    /// <see cref="CredentialProtector"/> for use across the application.
    /// Generates a new key on first run.
    /// </summary>
    private static async Task InitializeHmacKeyAsync(
        IConfigManager configManager, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.HmacKey))
        {
            // First run: generate and persist an HMAC key
            settings.HmacKey = HmacIntegrity.GenerateKey();
            settings.HmacKeyCreatedAt = DateTime.UtcNow;
            await configManager.SaveSettingsAsync(settings);
            Heimdall.Core.Logging.FileLogger.Info("HMAC key generated for credential integrity");
        }

        ApplyHmacKey(settings.HmacKey);
    }

    /// <summary>Hands the DPAPI-protected HMAC key, in raw form, to <see cref="CredentialProtector"/>.</summary>
    private static void ApplyHmacKey(string? protectedKey)
    {
        // Decrypt the DPAPI-protected HMAC key to raw form for CredentialProtector
        try
        {
            var rawKey = DpapiProvider.Unprotect(protectedKey!);
            CredentialProtector.Initialize(rawKey);
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Error(
                "Failed to initialize HMAC key - credentials will use plain DPAPI", ex);
            CredentialProtector.Initialize(null);
        }
    }

    /// <summary>
    /// Detects a legacy Heimdall (PowerShell) installation by searching
    /// for the legacy app folder up the directory tree.
    /// Only prompts on first run (when servers.json does not yet contain data).
    /// </summary>
    private static async Task TryMigrateLegacyAsync(
        IConfigManager configManager,
        LocalizationManager localization,
        IDialogService dialogService)
    {
        // Only offer migration when servers.json is empty or missing (first run)
        var existingServers = await configManager.LoadServersAsync();
        if (existingServers.Count > 0)
        {
            return;
        }

        // Walk up from the base directory looking for the legacy app folder
        var searchDir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        string? legacyPath = null;

        while (searchDir?.Parent != null)
        {
            var candidate = Path.Combine(searchDir.Parent.FullName, AppConstants.LegacyAppFolderName);
            if (MigrationService.DetectLegacyInstallation(candidate))
            {
                legacyPath = candidate;
                break;
            }

            candidate = Path.Combine(searchDir.FullName, AppConstants.LegacyAppFolderName);
            if (MigrationService.DetectLegacyInstallation(candidate))
            {
                legacyPath = candidate;
                break;
            }

            searchDir = searchDir.Parent;
        }

        if (legacyPath is null)
        {
            return;
        }

        LegacyMigrationOffer? offer = null;
        try
        {
            offer = await LegacyMigrationDecisionPolicy.CreateOfferAsync(legacyPath);
        }
        catch (IOException ex)
        {
            Heimdall.Core.Logging.FileLogger.Error(
                "Could not fingerprint legacy migration source; decline will not be persisted.",
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            Heimdall.Core.Logging.FileLogger.Error(
                "Could not fingerprint legacy migration source; decline will not be persisted.",
                ex);
        }

        if (offer is not null)
        {
            AppSettings settings = await configManager.LoadSettingsAsync();
            if (!LegacyMigrationDecisionPolicy.ShouldOffer(settings, offer))
            {
                return;
            }
        }

        var confirmed = await dialogService.ShowConfirmAsync(
            localization["MigrationTitle"],
            localization["MigrationDetectedPrompt"],
            "info");

        if (!confirmed)
        {
            if (offer is not null)
            {
                try
                {
                    await LegacyMigrationDecisionPolicy.RecordDeclineAsync(
                        configManager,
                        offer);
                }
                catch (Exception ex)
                {
                    Heimdall.Core.Logging.FileLogger.Error(
                        "Could not persist the declined legacy migration offer.",
                        ex);
                }
            }

            return;
        }

        MigrationService migrationService = new(configManager, localization);
        MigrationResult result = await migrationService.ImportFromLegacyAsync(legacyPath);
        if (result.Success)
        {
            // The migration can bring the legacy HMAC key in place of the one this run generated:
            // the protector must use the key now on disk, or the imported passwords fail to verify
            // and anything protected for the rest of the session is unreadable after a restart.
            ApplyHmacKey((await configManager.LoadSettingsAsync()).HmacKey);
        }

        MigrationPresentation presentation = MigrationPresentationPolicy.Create(
            result,
            localization);

        if (presentation.Kind == MigrationPresentationKind.Info)
        {
            dialogService.ShowInfo(
                localization["MigrationTitle"],
                presentation.Message);
        }
        else
        {
            dialogService.ShowWarning(
                localization["MigrationTitle"],
                presentation.Message);
        }
    }

    /// <summary>
    /// Handles runtime settings changes by updating logging state and theme.
    /// Invoked on the thread that saved the settings; theme swap is dispatched
    /// to the UI thread.
    /// </summary>
    private void OnSettingsChanged(Core.Configuration.AppSettings newSettings)
    {
        // Update logging state
        Core.Logging.FileLogger.SetEnabled(newSettings.EnableLogging);

        // Delegate theme swap to the centralized service on the UI thread.
        // Idempotent: HeimdallThemeService skips the swap when the theme is unchanged.
        var themeService = _serviceProvider?.GetService<HeimdallThemeService>();
        if (themeService is not null)
        {
            Dispatcher.InvokeAsync(() =>
            {
                themeService.ApplyTheme(newSettings.DefaultTheme);
                themeService.ApplyAccentTint(newSettings.AccentTint);
            });
        }
    }

    private string GetNotesStoragePath()
    {
        return _notesStoragePath
            ?? ResolveNotesStoragePath(
                new AppSettings(),
                _dataRoot ?? ApplicationDataPathResolver.Resolve());
    }

    /// <summary>
    /// Brings this instance forward when a later launch asks for it.
    /// </summary>
    /// <remarks>
    /// Runs on a thread-pool thread, so every touch of the window is marshalled.
    /// <see cref="Window.MainWindow" /> is read inside the dispatcher callback and
    /// not captured at registration time, because the guard is acquired before any
    /// window exists.
    /// </remarks>
    private void RequestActivationFromSecondInstance()
    {
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is not { } window)
                {
                    return;
                }

                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.Show();
                window.Activate();
            });
        }
        catch (Exception ex)
        {
            // A failure to surface must not take down the instance that is working.
            Heimdall.Core.Logging.FileLogger.Warn(
                "[SingleInstance] could not surface the existing window", ex);
        }
    }

    /// <summary>
    /// The dispatcher's unhandled-exception hook. Logged and flushed only while shutting
    /// down: a modal box on the way out stops the process from ending - the update
    /// relauncher's wait expires, and a logoff shows the "this app is preventing
    /// shutdown" screen.
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        Heimdall.Core.Logging.FileLogger.Fatal("Unhandled exception", args.Exception);
        if (ShutdownDecisions.ShouldShowUnhandledExceptionDialog(IsShuttingDown))
        {
            ShowUnhandledException(args.Exception);
        }
        else
        {
            Heimdall.Core.Logging.FileLogger.Flush();
        }

        args.Handled = true;
    }

    /// <summary>
    /// The last handler a thread's unhandled exception reaches, on the crashing thread. Logged
    /// and flushed first, since the process ends when this returns. The dialog follows the
    /// same shutdown decision as the dispatcher hook, and while shutting down the crashing
    /// thread is never made to wait on the UI thread.
    /// </summary>
    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is not Exception exception)
        {
            return;
        }

        Core.Logging.FileLogger.Fatal("AppDomain unhandled exception", exception);
        Core.Logging.FileLogger.Flush();
        UnhandledExceptionRoute route = ShutdownDecisions.RouteAppDomainUnhandledException(IsShuttingDown, Dispatcher.HasShutdownStarted, Dispatcher.CheckAccess());
        switch (route)
        {
            case UnhandledExceptionRoute.ShowInline:
                ShowUnhandledException(exception);
                break;
            case UnhandledExceptionRoute.ShowOnDispatcher:
                // Posted, then waited for with a bound: an unbounded Invoke held the crashing
                // thread for as long as the UI thread never ran the dialog.
                Dispatcher.BeginInvoke(() => ShowUnhandledException(exception)).Wait(UnhandledExceptionDialogWait);
                break;
            default:
                // Logged and flushed above; nothing may hold the exit.
                break;
        }
    }

    /// <summary>
    /// Windows logoff or shutdown. WPF closes every window with the cancellation ignored
    /// and then shuts down; without this the main window took its full interactive close
    /// pass - prompts during a logoff - and a refused or thrown confirmation returned
    /// before the expand state and window bounds were saved.
    /// </summary>
    /// <remarks>
    /// <para>Only marks the state. The persistence started here and left died with the
    /// process at its first write that yielded, and waiting for it here is not an option:
    /// this runs inside WM_QUERYENDSESSION, an input-synchronous cross-process call, where
    /// pumping COM or ActiveX work fails and holding the reply brings up the "this app is
    /// preventing shutdown" screen.</para>
    /// <para>WPF then closes the windows and calls <see cref="OnExit"/>: the main window's
    /// close pass captures the state it skipped into <see cref="DeferredWindowState"/>, and
    /// the exit tail persists it first, inside its bounded frame.</para>
    /// </remarks>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs args)
    {
        IsShuttingDown = true;
        PreserveUnsavedInlineEdits();
        Core.Logging.FileLogger.Info("Session ending: state is persisted by the exit tail");
        Core.Logging.FileLogger.Flush();
    }

    /// <summary>
    /// Keeps the unsaved inline edits of the open file panes before the session ends: a sign-out can
    /// end the process before the pane teardown that would have kept them. Bounded by the recovery's
    /// own budget; never throws.
    /// </summary>
    private void PreserveUnsavedInlineEdits()
    {
        try
        {
            Services?.GetService<InlineEditRecovery>()?.PreserveAllNow();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.Logging.FileLogger.Warn($"Unsaved inline edits could not be preserved at session end: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// The window state a shutdown-time close skipped, run as the first step of the exit tail.
    /// </summary>
    internal DeferredShutdownPersistence DeferredWindowState { get; } = new();

    private void ShowUnhandledException(Exception exception)
    {
        // Written here rather than at the three call sites: this is the chokepoint every
        // unhandled failure passes through. Flushed immediately because the queue is
        // drained on a timer and on OnExit, neither of which is guaranteed to run when
        // the process is on its way down.
        Core.Logging.FileLogger.Fatal("Unhandled exception", exception);
        Core.Logging.FileLogger.Flush();

        // Hardcoded last-resort copy for the case where localization itself is broken.
        // English-only by design - this path runs when DI / locale loading failed.
        const string LastResortTitle = "Heimdall Error";
        const string LastResortBody = "An unexpected error occurred. A diagnostic log may be available in %LOCALAPPDATA%\\Heimdall\\logs.";

        string errorTitle = LastResortTitle;
        string errorBody = $"{LastResortBody}\n\n{exception.Message}";

        try
        {
            var loc = _serviceProvider?.GetService<LocalizationManager>();
            if (loc is not null)
            {
                errorTitle = loc["ErrorUnhandledTitle"];
                errorBody = loc.Format("ErrorUnhandledBody", exception.Message);
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("[App] localization lookup", ex);
        }

        try
        {
            // Themed dialog path. Never includes the stack trace - that goes to the log only.
            var dialogService = _serviceProvider?.GetService<IDialogService>();
            if (dialogService is not null)
            {
                dialogService.ShowError(errorTitle, errorBody);
                return;
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn("[App] themed error dialog failed", ex);
        }

        // Last-resort fallback: the themed path is unreachable (DI broken, dispatcher
        // shutting down, theme resources missing). This is the ONLY MessageBox.Show
        // call allowed in the codebase - see audit-UX-A and codex/ux-a1-dialog-service.
        MessageBox.Show(
            errorBody,
            errorTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    /// <remarks>
    /// Synchronous on purpose. WPF calls this from inside <c>Application.DoShutdown</c> and
    /// shuts the dispatcher down as soon as it returns; as an <c>async void</c> override it
    /// returned at its first incomplete await, and the continuations queued behind it never
    /// ran. The shipped logs of 2026-10-25 and 2026-10-26 stop at "Session snapshot saved":
    /// the RDP trust flush, the container disposal and the host key flush were all lost, and
    /// a trust approved just before an update was asked about again. The asynchronous tail
    /// now runs inside one bounded nested frame, which keeps the dispatcher pumping for the
    /// continuations that need the UI thread while this method waits.
    /// </remarks>
    protected override void OnExit(ExitEventArgs e)
    {
        // Some WPF teardown paths can unload visual children after window
        // closing has completed. Keep the shutdown guard armed for those
        // late Unloaded broadcasts as well.
        IsShuttingDown = true;

        if (SuppressProductLifecycle)
        {
            base.OnExit(e);
            return;
        }

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;

        // Started before the tail, waited for at its end: a trust change made in the last
        // quiet window would otherwise be lost with the process.
        Task hostKeyPersistenceFlush = _serviceProvider?.GetService<HostKeyPersistenceCoalescer>()?.FlushAsync()
            ?? Task.CompletedTask;

        // Resolved here, while the container is whole; its queue is waited for in the tail,
        // after the sessions are closed and before the container that owns the settings
        // writer goes.
        RdpCertificatePersistence? rdpTrustPersistence = _serviceProvider?.GetService<RdpCertificatePersistence>();

        // Everything that releases a resource outside this process runs here, before the
        // tail starts: synchronous steps that need no pumping, so a tail that overruns its
        // budget cannot cost them. Each is a step of this body, where the exit-path guard
        // reads their order.
        ReleaseRdpArtifacts();
        ReleaseTunnels();
        ReleaseRecipeTools();
        StopScheduler();
        StopX11Server();
        ReleaseSleepPrevention();

        // The log so far, while the process is still whole. The tail of a shutdown is the
        // part hardest to reproduce.
        Core.Logging.FileLogger.Flush();

        string currentStep = WindowStatePersistStep;
        Task tail = RunExitTailAsync(rdpTrustPersistence, hostKeyPersistenceFlush, step => currentStep = step);
        bool tailCompleted = BoundedDispatcherWait.Wait(Dispatcher, tail, ExitTailBudget, Core.Logging.FileLogger.Warn);
        if (tailCompleted)
        {
            Core.Logging.FileLogger.Info("Heimdall shutdown complete");
        }
        else
        {
            Core.Logging.FileLogger.Warn(
                $"Heimdall shutdown complete without its tail: the {currentStep} did not finish within {ExitTailBudget.TotalSeconds:0.#} s.");
        }

        Core.Logging.FileLogger.Flush();

        // Last: its existence tells Setup and the uninstaller that this installed copy is still
        // running, which it is until the tail above is done.
        _installationRunningMutex?.Dispose();
        _installationRunningMutex = null;
        base.OnExit(e);
    }

    /// <summary>
    /// The asynchronous steps of exit, in order, each bounded and logged as it starts so a
    /// log shows where an exit stopped. Never throws: every step contains its own failure.
    /// </summary>
    private async Task RunExitTailAsync(
        RdpCertificatePersistence? rdpTrustPersistence,
        Task hostKeyPersistenceFlush,
        Action<string> enterStep)
    {
        EnterExitStep(enterStep, WindowStatePersistStep);
        await ExitStep.RunBoundedAsync(WindowStatePersistStep, DeferredWindowState.RunAsync, ExitWindowStatePersistBudget, Core.Logging.FileLogger.Warn);
        EnterExitStep(enterStep, ExitTailStartStep);
        await SaveSnapshotAndCloseSessionsAsync();
        EnterExitStep(enterStep, RdpTrustFlushStep);
        await FlushRdpTrustAsync(rdpTrustPersistence, ExitRdpTrustFlushBudget, Core.Logging.FileLogger.Warn);
        EnterExitStep(enterStep, ContainerDisposalStep);
        await DisposeContainerBoundedAsync();
        EnterExitStep(enterStep, HostKeyFlushStep);
        await ExitStep.RunBoundedAsync(
            HostKeyFlushStep,
            () => hostKeyPersistenceFlush,
            ExitHostKeyFlushBudget,
            Core.Logging.FileLogger.Warn);
    }

    private static void EnterExitStep(Action<string> enterStep, string step)
    {
        enterStep(step);
        Core.Logging.FileLogger.Info($"[App] exit step: {step}");
    }

    /// <summary>
    /// Releases the .rdp files and Credential Manager entries whose deferred cleanup has
    /// not fired yet. The cleanup task is unobserved and dies with the process; without
    /// this an exit inside the window leaves the password readable until logoff.
    /// </summary>
    private void ReleaseRdpArtifacts()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        try
        {
            foreach (RdpHandler rdpHandler in
                _serviceProvider.GetServices<IProtocolHandler>().OfType<RdpHandler>())
            {
                rdpHandler.FlushPendingCleanups();
            }
        }
        catch (Exception ex) { Core.Logging.FileLogger.Warn("[App] RDP artifact cleanup", ex); }
    }

    /// <summary>Closes every active tunnel (Plink tunnel processes).</summary>
    private void ReleaseTunnels()
    {
        try
        {
            _serviceProvider?.GetService<TunnelManager>()?.Dispose();
        }
        catch (Exception ex) { Core.Logging.FileLogger.Warn($"[App] tunnel cleanup: {ex.GetType().Name} HResult 0x{ex.HResult:X8}"); }
    }

    /// <summary>Stops the scheduled task engine.</summary>
    private void StopScheduler()
    {
        try
        {
            _mainViewModel?.StopScheduler();
        }
        catch (Exception ex) { Core.Logging.FileLogger.Warn("[App] scheduler cleanup", ex); }
    }

    /// <summary>Stops the managed X11 server.</summary>
    private void StopX11Server()
    {
        try
        {
            _serviceProvider?.GetService<X11ServerManager>()?.Stop();
        }
        catch (Exception ex) { Core.Logging.FileLogger.Warn("[App] X11 cleanup", ex); }
    }

    /// <summary>Releases sleep prevention.</summary>
    private static void ReleaseSleepPrevention()
    {
        try
        {
            SleepPrevention.ForceRelease();
        }
        catch (Exception ex) { Core.Logging.FileLogger.Warn("[App] sleep prevention cleanup", ex); }
    }

    /// <summary>
    /// The sessions are closed BEFORE this method first yields, and the sequence records
    /// why: when OnExit was asynchronous, WPF cleared Application.Current the moment it
    /// returned to DoShutdown at this first incomplete await, and closing after it tore
    /// every host down inside an application that no longer existed. OnExit now waits for
    /// the tail in a nested frame; the order stays, so the close never depends on it.
    /// </summary>
    private async Task SaveSnapshotAndCloseSessionsAsync()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        ISessionSnapshotService? snapshotService = _mainViewModel is null
            ? null
            : _serviceProvider.GetService<ISessionSnapshotService>();

        await ApplicationExitSequence.SaveSnapshotAndCloseSessionsAsync(
            () => _mainViewModel!.GetSessionSnapshotEntries(),
            () =>
            {
                _mainViewModel?.Connection.CloseAllSessionsSilently();

                // The closed sessions hand their RDP controls back to the pool; release
                // the pool here, on the UI thread and before the first await, so the idle
                // controls are torn down inside an application that still exists.
                _serviceProvider.GetService<EmbeddedSessionManager>()?.Dispose();
            },
            snapshotService,
            ExitSnapshotSaveBudget,
            Core.Logging.FileLogger.Warn);
    }

    /// <summary>
    /// Waits, bounded, for the RDP certificate trust writes already queued. An approval made
    /// just before exit is written by a task nobody awaits; without this it dies with the
    /// process and the certificate is asked about again at the next start. Never throws.
    /// </summary>
    internal static Task<bool> FlushRdpTrustAsync(
        RdpCertificatePersistence? persistence,
        TimeSpan budget,
        Action<string> logWarn)
    {
        return ExitStep.RunBoundedAsync(
            RdpTrustFlushStep,
            () => persistence?.PendingWrites ?? Task.CompletedTask,
            budget,
            logWarn);
    }

    /// <summary>
    /// The container must be disposed asynchronously because some registered services
    /// (e.g. FileShareService) only implement IAsyncDisposable; a sync Dispose() on it
    /// would throw. Bounded: it was the only unbounded await on the exit path.
    /// </summary>
    private async Task DisposeContainerBoundedAsync()
    {
        if (_serviceProvider is not IAsyncDisposable asyncProvider)
        {
            _serviceProvider?.Dispose();
            return;
        }

        await ExitStep.RunBoundedAsync(
            ContainerDisposalStep,
            () => asyncProvider.DisposeAsync().AsTask(),
            ExitContainerDisposeBudget,
            Core.Logging.FileLogger.Warn);
    }
}
