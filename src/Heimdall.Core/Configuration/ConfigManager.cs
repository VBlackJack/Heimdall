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

using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Configuration;

/// <summary>
/// Manages application configuration files (settings.json, servers.json).
/// Handles first-run initialization, loading, saving, and file ACL protection.
/// </summary>
public sealed class ConfigManager : IConfigManager, IConfigTransactionalWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Canonical settings property that carries the embedded RDP connect watchdog timeout.
    /// </summary>
    private const string RdpConnectWatchdogTimeoutKey = "rdpConnectWatchdogTimeoutMs";

    /// <summary>
    /// Legacy settings property superseded by <see cref="RdpConnectWatchdogTimeoutKey"/>.
    /// No runtime consumer reads it; it is only recognized to carry an existing value forward.
    /// </summary>
    private const string LegacyEmbeddedRdpTimeoutKey = "embeddedRdpTimeoutMs";

    private readonly string _installPath;
    private readonly string _dataPath;
    private readonly string _configPath;
    private const string SettingsFileName = "settings.json";

    private readonly string _settingsPath;
    private readonly string _serversPath;
    private readonly string _settingsDefaultPath;
    private readonly string _serversDefaultPath;
    private readonly string _logsPath;
    // Process-local serialization only. TODO: add cross-process locking and revision/CAS
    // before supporting multiple Heimdall instances that share one configuration directory.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Test-only injection point invoked immediately after the transactional server write.
    /// </summary>
    /// <remarks>
    /// Null in production, so behaviour there is unchanged. It exists because the second write
    /// can modify its target and then fail before returning, and that window is otherwise not
    /// reachable deterministically from a test, which would leave the server rollback unprovable.
    /// </remarks>
    internal Func<Task>? AfterTransactionalServerWriteAsync { get; set; }

    /// <summary>
    /// Test seam raised when a writer has to wait for an earlier writer's notification. Null in
    /// production.
    /// </summary>
    internal Action? NotificationTurnAwaited { get; set; }
    private readonly object _settingsPublicationLock = new();
    private readonly Func<Task> _beforeSettingsLoadPublishAsync;
    private long _nextSettingsRevision;
    private Task _lastNotification = Task.CompletedTask; // guarded by _writeLock
    private PublishedSettingsSnapshot? _publishedSettings;

    /// <summary>
    /// Initializes a ConfigManager with the legacy co-located install and writable layout.
    /// This overload is retained for compatibility with isolated consumers and tests.
    /// </summary>
    /// <param name="basePath">Root directory containing the bundled config directory.</param>
    public ConfigManager(string basePath)
        : this(
            basePath,
            Path.Combine(basePath, AppConstants.BundledConfigDirectoryName))
    {
    }

    /// <summary>
    /// Initializes a ConfigManager with separate read-only install and writable data roots.
    /// </summary>
    /// <param name="installPath">Application install root containing bundled defaults.</param>
    /// <param name="dataPath">User-writable application data root.</param>
    public ConfigManager(string installPath, string dataPath)
        : this(installPath, dataPath, beforeSettingsLoadPublishAsync: null)
    {
    }

    internal ConfigManager(
        string installPath,
        string dataPath,
        Func<Task>? beforeSettingsLoadPublishAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);

        _installPath = installPath;
        _dataPath = dataPath;
        _configPath = dataPath;
        _settingsPath = Path.Combine(_configPath, SettingsFileName);
        _serversPath = Path.Combine(_configPath, "servers.json");

        string bundledConfigPath =
            Path.Combine(installPath, AppConstants.BundledConfigDirectoryName);
        _settingsDefaultPath = Path.Combine(bundledConfigPath, "settings.default.json");
        _serversDefaultPath = Path.Combine(bundledConfigPath, "servers.default.json");
        _logsPath = ApplicationDataPathResolver.GetLogsDirectory(dataPath);
        _beforeSettingsLoadPublishAsync =
            beforeSettingsLoadPublishAsync ?? (static () => Task.CompletedTask);
    }

    /// <summary>
    /// Path to the config directory.
    /// </summary>
    public string ConfigPath => _configPath;

    /// <summary>
    /// Path to the runtime settings file.
    /// </summary>
    public string SettingsPath => _settingsPath;

    /// <summary>
    /// Path to the runtime servers file.
    /// </summary>
    public string ServersPath => _serversPath;

    /// <summary>
    /// Raised after settings are successfully saved, providing the new settings
    /// snapshot so subscribers can react to configuration changes at runtime
    /// without requiring an application restart.
    /// </summary>
    public event Action<AppSettings>? SettingsChanged;

    /// <summary>
    /// The most recently loaded or persisted settings snapshot, or <c>null</c> before the first
    /// load. Lets composition-root factories read the current configuration synchronously without
    /// re-reading the settings file or blocking on the async load path.
    /// </summary>
    /// <remarks>
    /// Publication is revision-ordered: a load or a write that finishes after a newer one never
    /// replaces it. Each read returns a fresh clone, so a caller may keep or change what it gets
    /// without touching the published copy. Read by the composition root and by
    /// <c>MainViewModel</c>, which prefers it to a <see cref="SettingsChanged"/> argument or a
    /// load result that may be older.
    /// </remarks>
    public AppSettings? CurrentSettings
    {
        get
        {
            lock (_settingsPublicationLock)
            {
                return _publishedSettings is null
                    ? null
                    : CloneSettings(_publishedSettings.Settings);
            }
        }
    }

    internal long CurrentSettingsRevision
    {
        get
        {
            lock (_settingsPublicationLock)
            {
                return _publishedSettings?.Revision ?? 0;
            }
        }
    }

    /// <summary>
    /// Performs first-run initialization: creates directories,
    /// copies default files if runtime files are missing, and sets file/directory ACLs.
    /// ACL enforcement is fail-closed during initialization - if ACLs cannot be
    /// applied to sensitive directories, the error is logged but initialization
    /// proceeds (config may be on a non-NTFS filesystem).
    /// </summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_configPath);
        Directory.CreateDirectory(_logsPath);

        // Apply directory-level ACLs (inheritable to new files)
        if (OperatingSystem.IsWindows())
        {
            try
            {
                Security.AclEnforcer.SetDirectoryAcl(_configPath);
            }
            catch (Exception ex)
            {
                Logging.FileLogger.Warn("Failed to set ACL on config directory", ex);
            }

            try
            {
                Security.AclEnforcer.SetDirectoryAcl(_logsPath);
            }
            catch (Exception ex)
            {
                Logging.FileLogger.Warn("Failed to set ACL on logs directory", ex);
            }
        }

        MigrateLegacyData();

        // A missing document with a good backup is restored, never replaced by defaults: the
        // next save would copy those defaults over the only copy of the user's configuration.
        if (!File.Exists(_settingsPath)
            && !await RestoreMissingDocumentFromBackupAsync(_settingsPath, SettingsDocumentName).ConfigureAwait(false))
        {
            if (File.Exists(_settingsDefaultPath))
            {
                var defaultContent = await File.ReadAllTextAsync(_settingsDefaultPath, Utf8NoBom)
                    .ConfigureAwait(false);
                await WriteTextAsync(_settingsPath, defaultContent).ConfigureAwait(false);
            }
            else
            {
                var defaults = new AppSettings();
                await SaveSettingsAsync(defaults).ConfigureAwait(false);
            }
        }

        if (!File.Exists(_serversPath)
            && !await RestoreMissingDocumentFromBackupAsync(_serversPath, ServersDocumentName).ConfigureAwait(false))
        {
            if (File.Exists(_serversDefaultPath))
            {
                var defaultContent = await File.ReadAllTextAsync(_serversDefaultPath, Utf8NoBom);
                await WriteTextAsync(_serversPath, defaultContent);
            }
            else
            {
                await SaveServersAsync(new List<ServerProfileDto>());
            }
        }

        ApplyFileAcl(_settingsPath);
        ApplyFileAcl(_serversPath);
    }

    // Copies the data of the old layout (beside the program) once. The sources are never removed,
    // so without the marker every file deleted since came back at the next start.
    private void MigrateLegacyData()
    {
        string markerPath = Path.Combine(_dataPath, AppConstants.LegacyDataMigratedMarkerFileName);
        if (File.Exists(markerPath))
        {
            return;
        }

        // A data root that already has its settings, or their backup, is in use.
        if (!File.Exists(_settingsPath) && !File.Exists(BackupPathFor(_settingsPath)))
        {
            CopyLegacyData();
        }

        try
        {
            File.WriteAllBytes(markerPath, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing is lost: the settings now present keep the next start from copying again.
            Logging.FileLogger.Warn("Failed to record the copy of the old data layout", ex);
        }
    }

    private void CopyLegacyData()
    {
        string legacyConfigPath =
            Path.Combine(_installPath, AppConstants.BundledConfigDirectoryName);

        string[] legacyRuntimeFiles =
        [
            "servers.json",
            "password-presets.json",
            AppConstants.NetworkKnowledgeBaseFileName,
            "session-snapshot.json",
            "split-layouts.json"
        ];

        foreach (string fileName in legacyRuntimeFiles)
        {
            CopyFileIfMissing(
                Path.Combine(legacyConfigPath, fileName),
                Path.Combine(_dataPath, fileName));
        }

        CopyDirectoryContentsWithoutOverwrite(
            Path.Combine(legacyConfigPath, AppConstants.NetworkScansDirectoryName),
            ApplicationDataPathResolver.GetNetworkScansDirectory(_dataPath));

        CopyDirectoryContentsWithoutOverwrite(
            Path.Combine(legacyConfigPath, AppConstants.NotesDirectoryName),
            Path.Combine(
                _dataPath,
                AppConstants.BundledConfigDirectoryName,
                AppConstants.NotesDirectoryName));

        CopyDirectoryContentsWithoutOverwrite(
            Path.Combine(_installPath, AppConstants.MacrosDirectoryName),
            ApplicationDataPathResolver.GetMacrosDirectory(_dataPath));

        CopyDirectoryContentsWithoutOverwrite(
            Path.Combine(_installPath, AppConstants.LogsDirectoryName),
            _logsPath);

        // Last: its presence is what marks a data root as in use, so a copy that stopped part way
        // is completed at the next start.
        CopyFileIfMissing(Path.Combine(legacyConfigPath, SettingsFileName), _settingsPath);
    }

    private static void CopyFileIfMissing(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath) || File.Exists(destinationPath))
        {
            return;
        }

        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        File.Copy(sourcePath, destinationPath, overwrite: false);
    }

    private static void CopyDirectoryContentsWithoutOverwrite(
        string sourceDirectory,
        string destinationDirectory)
    {
        if (!Directory.Exists(sourceDirectory))
        {
            return;
        }

        foreach (string sourcePath in Directory.EnumerateFiles(
                     sourceDirectory,
                     "*",
                     SearchOption.AllDirectories))
        {
            string relativePath = Path.GetRelativePath(sourceDirectory, sourcePath);
            CopyFileIfMissing(sourcePath, Path.Combine(destinationDirectory, relativePath));
        }
    }

    /// <summary>
    /// Loads and deserializes settings.json, falling back to defaults for missing properties.
    /// </summary>
    public async Task<AppSettings> LoadSettingsAsync()
    {
        long revision = ReserveSettingsRevision();
        AppSettings settings;
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            settings = await LoadSettingsInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }

        await _beforeSettingsLoadPublishAsync().ConfigureAwait(false);
        TryPublishSettingsSnapshot(revision, settings);
        return settings;
    }

    /// <summary>
    /// Serializes and saves settings to settings.json (UTF-8 without BOM).
    /// </summary>
    public async Task SaveSettingsAsync(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        AppSettings? settingsToPublish = null;
        Task previousNotification = Task.CompletedTask;
        TaskCompletionSource? notificationTurn = null;
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            AppSettings currentSettings = await LoadSettingsInternalAsync(
                requireSupportedSchemaForWrite: true).ConfigureAwait(false);
            AppSettings settingsToSave = CloneSettings(settings);
            RejectSharedIdentifierArrivals(
                SettingsDocumentName,
                GatewaysCollectionName,
                currentSettings.SshGateways.Select(gateway => gateway.Id),
                settingsToSave.SshGateways.Select(gateway => gateway.Id));
            MergeExtensionData(currentSettings.ExtensionData, settingsToSave.ExtensionData);
            settingsToSave.SchemaVersion = AppSettings.CurrentSchemaVersion;
            NormalizeCollections(settingsToSave);
            NormalizeTrustedHostKeys(settingsToSave);
            ValidateSettingsWriteInvariants(settingsToSave);
            var json = JsonSerializer.Serialize(settingsToSave, JsonOptions);
            await WriteTextAsync(_settingsPath, json).ConfigureAwait(false);
            TryPublishSettingsSnapshot(ReserveSettingsRevision(), settingsToSave);
            settingsToPublish = CloneSettings(settingsToSave);
            (previousNotification, notificationTurn) = ReserveNotificationTurn();
        }
        finally
        {
            _writeLock.Release();
        }

        await RaiseSettingsChangedInTurnAsync(previousNotification, notificationTurn, settingsToPublish)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Atomically merges a trusted host key into settings.json.
    /// The load, mutation, and save happen under the write lock so concurrent
    /// TOFU events cannot overwrite each other.
    /// </summary>
    /// <param name="hostPortKey">Host key in "host:port" or "[ipv6]:port" format.</param>
    /// <param name="fingerprint">SHA256 fingerprint of the host key.</param>
    /// <returns>True if the key was actually persisted (new entry), false if already present.</returns>
    public async Task<bool> MergeHostKeyAsync(string hostPortKey, string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPortKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var settings = await LoadSettingsInternalAsync(
                requireSupportedSchemaForWrite: true).ConfigureAwait(false);
            if (settings.TrustedHostKeysV2.ContainsKey(hostPortKey))
            {
                return false;
            }

            var entry = CreateUserConfirmedHostKeyEntry(fingerprint);
            settings.TrustedHostKeysV2[hostPortKey] = entry;
            settings.TrustedHostKeys.TryAdd(hostPortKey, fingerprint);
            settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
            ValidateSettingsWriteInvariants(settings);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await WriteTextAsync(_settingsPath, json).ConfigureAwait(false);
            TryPublishSettingsSnapshot(ReserveSettingsRevision(), settings);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Atomically merges a batch of trusted host keys into settings.json.
    /// Existing entries are preserved and never overwritten.
    /// </summary>
    public async Task<int> MergeTrustedHostKeysAsync(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var settings = await LoadSettingsInternalAsync(
                requireSupportedSchemaForWrite: true).ConfigureAwait(false);
            var added = 0;
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value))
                {
                    continue;
                }

                if (settings.TrustedHostKeysV2.ContainsKey(entry.Key))
                {
                    continue;
                }

                settings.TrustedHostKeysV2[entry.Key] = CreateUserConfirmedHostKeyEntry(entry.Value);
                settings.TrustedHostKeys.TryAdd(entry.Key, entry.Value);
                added++;
            }

            if (added > 0)
            {
                settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
                ValidateSettingsWriteInvariants(settings);
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                await WriteTextAsync(_settingsPath, json).ConfigureAwait(false);
                TryPublishSettingsSnapshot(ReserveSettingsRevision(), settings);
            }

            return added;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Atomically loads settings, applies a mutation, and saves back under the write lock.
    /// Use this for any targeted property update that must not race with other settings writers.
    /// </summary>
    public async Task MergeSettingAsync(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        AppSettings settings;
        Task previousNotification = Task.CompletedTask;
        TaskCompletionSource? notificationTurn = null;
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            settings = await LoadSettingsInternalAsync(
                requireSupportedSchemaForWrite: true).ConfigureAwait(false);
            List<string> originalGatewayIds = settings.SshGateways.Select(gateway => gateway.Id).ToList();
            mutate(settings);
            RejectSharedIdentifierArrivals(
                SettingsDocumentName,
                GatewaysCollectionName,
                originalGatewayIds,
                (settings.SshGateways ?? []).Select(gateway => gateway.Id));
            settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
            NormalizeCollections(settings);
            NormalizeTrustedHostKeys(settings);
            ValidateSettingsWriteInvariants(settings);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await WriteTextAsync(_settingsPath, json).ConfigureAwait(false);
            TryPublishSettingsSnapshot(ReserveSettingsRevision(), settings);
            settings = CloneSettings(settings);
            (previousNotification, notificationTurn) = ReserveNotificationTurn();
        }
        finally
        {
            _writeLock.Release();
        }

        await RaiseSettingsChangedInTurnAsync(previousNotification, notificationTurn, settings)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Internal settings load that does NOT acquire the write lock (caller must hold it).
    /// </summary>
    private async Task<AppSettings> LoadSettingsInternalAsync(
        bool requireSupportedSchemaForWrite = false)
    {
        string json;
        if (File.Exists(_settingsPath))
        {
            json = await ReadDocumentTextAsync(_settingsPath, SettingsDocumentName).ConfigureAwait(false);
        }
        else if (await ReadLastGoodCopyAsync(_settingsPath, SettingsDocumentName, MissingDocumentState)
            .ConfigureAwait(false) is { } lastGood)
        {
            // Deleted after start: a save from defaults here would be the one that empties the
            // backup at the save after it.
            json = lastGood;
        }
        else
        {
            return new AppSettings();
        }

        var settings = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions) ?? new AppSettings();
        ValidateSchemaVersion(
            "settings",
            _settingsPath,
            settings.SchemaVersion,
            AppSettings.CurrentSchemaVersion,
            requireSupportedSchemaForWrite);
        MigrateLegacyRdpTimeoutKey(json, settings);
        NormalizeCollections(settings);
        NormalizeTrustedHostKeys(settings);
        List<ValidationDiagnostic> diagnostics = [.. SchemaValidator.DiagnoseSettingsLoad(settings).Diagnostics];
        for (int index = 0; index < settings.SshGateways.Count; index++)
        {
            foreach (ValidationDiagnostic diagnostic in
                SchemaValidator.DiagnoseGatewayLoad(settings.SshGateways[index]).Diagnostics)
            {
                diagnostics.Add(diagnostic with
                {
                    Message = $"SshGateways[{index}].{diagnostic.Message}"
                });
            }
        }

        LogValidationDiagnostics("settings.json", diagnostics);
        return settings;
    }

    private long ReserveSettingsRevision() => Interlocked.Increment(ref _nextSettingsRevision);

    /// <inheritdoc />
    public async Task CommitMigrationAsync(
        Action<AppSettings> applySettingsMutation,
        Action<List<ServerProfileDto>> applyServersMutation)
    {
        ArgumentNullException.ThrowIfNull(applySettingsMutation);
        ArgumentNullException.ThrowIfNull(applyServersMutation);

        AppSettings? settingsToNotify = null;
        Task previousNotification = Task.CompletedTask;
        TaskCompletionSource? notificationTurn = null;
        byte[]? settingsBaseline = null;
        byte[]? serversBaseline = null;

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Captured before anything is written, so a rollback restores what was really there rather
            // than a re-serialisation of it.
            bool settingsExisted = File.Exists(_settingsPath);
            settingsBaseline = settingsExisted
                ? await File.ReadAllBytesAsync(_settingsPath).ConfigureAwait(false)
                : null;
            bool serversExisted = File.Exists(_serversPath);
            serversBaseline = serversExisted
                ? await File.ReadAllBytesAsync(_serversPath).ConfigureAwait(false)
                : null;

            try
            {
                // Settings: freshly loaded HERE, under the lock. A snapshot prepared outside would be
                // stale by exactly the window in which another writer can persist a trust decision.
                AppSettings settings = await LoadSettingsInternalAsync(
                    requireSupportedSchemaForWrite: true).ConfigureAwait(false);
                List<string> originalGatewayIds = settings.SshGateways.Select(gateway => gateway.Id).ToList();
                applySettingsMutation(settings);
                RejectSharedIdentifierArrivals(
                    SettingsDocumentName,
                    GatewaysCollectionName,
                    originalGatewayIds,
                    settings.SshGateways.Select(gateway => gateway.Id));
                settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
                NormalizeCollections(settings);
                NormalizeTrustedHostKeys(settings);
                ValidateSettingsWriteInvariants(settings);
                await WriteTextAsync(
                    _settingsPath,
                    JsonSerializer.Serialize(settings, JsonOptions)).ConfigureAwait(false);

                // Servers: the target state decides whether a physical write is needed. There is no
                // guard on the incoming count, so an empty legacy inventory still empties a populated
                // target instead of being mistaken for "nothing to do".
                ServerInventoryDocument document = await LoadServerInventoryInternalAsync(
                    requireSupportedSchemaForWrite: true).ConfigureAwait(false);
                List<ServerProfileDto> servers = document.Servers;
                Dictionary<string, CredentialReferenceSnapshot> credentialReferences =
                    CaptureCredentialReferences(servers);
                Dictionary<string, IReadOnlyDictionary<string, JsonElement>> extensionData =
                    CaptureServerExtensionData(servers);
                string originalJson = JsonSerializer.Serialize(servers, JsonOptions);
                List<string> originalServerIds = servers.Select(server => server.Id).ToList();
                applyServersMutation(servers);
                RejectSharedIdentifierArrivals(
                    ServersDocumentName,
                    ServersCollectionName,
                    originalServerIds,
                    servers.Select(server => server.Id));
                FreezeCredentialReferencesAcrossRenames(credentialReferences, servers);
                PreserveServerExtensionData(extensionData, servers);
                string mutatedJson = JsonSerializer.Serialize(servers, JsonOptions);

                // Everything able to fail is prepared here, while a rollback is still possible: the
                // snapshot to publish, the copy to notify with, and the revision. After the second write
                // the only remaining act is an assignment that cannot throw.
                PublishedSettingsSnapshot publication =
                    new(ReserveSettingsRevision(), CloneSettings(settings));
                AppSettings candidate = CloneSettings(settings);

                if (!string.Equals(originalJson, mutatedJson, StringComparison.Ordinal))
                {
                    await SaveServerInventoryInternalAsync(document).ConfigureAwait(false);
                }

                if (AfterTransactionalServerWriteAsync is not null)
                {
                    await AfterTransactionalServerWriteAsync().ConfigureAwait(false);
                }

                if (!TryPublishPreparedSnapshot(publication))
                {
                    // A refusal is never a silent success: the rollback below puts both files
                    // back rather than leaving them committed to a state nobody published.
                    throw new InvalidOperationException(
                        "Migration could not be committed: a newer settings revision is already published.");
                }

                settingsToNotify = candidate;
                (previousNotification, notificationTurn) = ReserveNotificationTurn();
            }
            catch (Exception commitFailure)
            {
                List<Exception> recoveryFailures = [];
                await TryRestoreAsync(_settingsPath, settingsExisted, settingsBaseline, recoveryFailures)
                    .ConfigureAwait(false);
                await TryRestoreAsync(_serversPath, serversExisted, serversBaseline, recoveryFailures)
                    .ConfigureAwait(false);

                if (recoveryFailures.Count > 0)
                {
                    // Never claim the baselines are back when they are not.
                    recoveryFailures.Insert(0, commitFailure);
                    throw new AggregateException(
                        "Migration failed and the configuration could not be fully restored.",
                        recoveryFailures);
                }

                throw;
            }
        }
        finally
        {
            // Baselines can hold encrypted secrets and credential references.
            if (settingsBaseline is not null)
            {
                Array.Clear(settingsBaseline);
            }

            if (serversBaseline is not null)
            {
                Array.Clear(serversBaseline);
            }

            _writeLock.Release();
        }

        await RaiseSettingsChangedInTurnAsync(previousNotification, notificationTurn, settingsToNotify)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Puts one file back to its captured bytes, or back to not existing, collecting any failure.
    /// </summary>
    /// <remarks>
    /// Each restoration is attempted independently: one failing must not prevent the other from being
    /// tried, because a half-restored pair is worse than either alone.
    /// </remarks>
    private static async Task TryRestoreAsync(
        string path,
        bool existedBefore,
        byte[]? baseline,
        List<Exception> failures)
    {
        try
        {
            if (existedBefore && baseline is not null)
            {
                if (OperatingSystem.IsWindows())
                {
                    await Heimdall.Core.Security.SecureFileWriter
                        .WriteAllBytesAtomicAsync(path, baseline).ConfigureAwait(false);
                }
                else
                {
                    // Mirrors the forward write path, which is likewise non-atomic off Windows.
                    await File.WriteAllBytesAsync(path, baseline).ConfigureAwait(false);
                }

                return;
            }

            if (File.Exists(path))
            {
                // It did not exist when the transaction started; leaving an empty or serialised file
                // behind would be a durable change of its own.
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            failures.Add(ex);
        }
    }

    /// <summary>
    /// Notifies every subscriber, isolating each one from the others.
    /// </summary>
    /// <remarks>
    /// Called outside <see cref="_writeLock"/>: a handler is free to read configuration, and invoking it
    /// under the lock would deadlock on the non-reentrant semaphore.
    /// <para>
    /// Two guarantees a bare multicast invocation does not give. Each subscriber receives <b>its own
    /// clone</b>, so one that mutates its argument cannot hand a corrupted object to the next. And a
    /// subscriber that throws is logged and skipped rather than aborting the chain, so an observer's
    /// failure never turns an already-durable write into a failure for everyone downstream.
    /// </para>
    /// </remarks>
    private void RaiseSettingsChanged(AppSettings settings)
    {
        Delegate[]? subscribers = SettingsChanged?.GetInvocationList();
        if (subscribers is null)
        {
            return;
        }

        foreach (Delegate subscriber in subscribers)
        {
            try
            {
                ((Action<AppSettings>)subscriber)(CloneSettings(settings));
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Error("Settings change subscriber failed", ex);
            }
        }
    }

    /// <summary>
    /// Reserves this writer's place in the notification order. Called under the write lock as the
    /// last statement of a successful write, so the order of turns is the order of the writes.
    /// </summary>
    private (Task Previous, TaskCompletionSource Turn) ReserveNotificationTurn()
    {
        Task previous = _lastNotification;
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastNotification = turn.Task;
        return (previous, turn);
    }

    /// <summary>
    /// Waits for the previous writer's notification, raises this one, and hands the turn on. The
    /// raise happens before the returned task completes, so a writer still sees its own event
    /// delivered before its await returns. The turn is always completed, or every later writer
    /// would wait forever.
    /// </summary>
    private async Task RaiseSettingsChangedInTurnAsync(
        Task previous,
        TaskCompletionSource? turn,
        AppSettings? settings)
    {
        if (turn is null || settings is null)
        {
            return;
        }

        try
        {
            if (!previous.IsCompleted)
            {
                NotificationTurnAwaited?.Invoke();
            }

            await previous.ConfigureAwait(false);
            RaiseSettingsChanged(settings);
        }
        finally
        {
            turn.SetResult();
        }
    }

    private bool TryPublishSettingsSnapshot(long revision, AppSettings settings)
        => TryPublishPreparedSnapshot(revision, CloneSettings(settings));

    /// <summary>
    /// Publishes a snapshot that has already been cloned by the caller.
    /// </summary>
    /// <remarks>
    /// The transactional commit builds its snapshot and reserves its revision <b>before</b> the second
    /// write, so that everything able to fail has failed while a rollback is still possible. Publishing
    /// must therefore not clone again: recloning after the second write would reintroduce a fallible
    /// step past the point where the files can no longer be put back.
    /// </remarks>
    private bool TryPublishPreparedSnapshot(long revision, AppSettings immutableSnapshot)
        => TryPublishPreparedSnapshot(new PublishedSettingsSnapshot(revision, immutableSnapshot));

    /// <summary>
    /// Publishes a snapshot record the caller has already constructed.
    /// </summary>
    /// <remarks>
    /// The transactional commit builds this record before its second write, so the only thing left
    /// afterwards is a reference assignment under a lock. Allocating the record after that write would
    /// put an operation that can fail past the point where the files can still be put back.
    /// </remarks>
    private bool TryPublishPreparedSnapshot(PublishedSettingsSnapshot snapshot)
    {
        lock (_settingsPublicationLock)
        {
            if (_publishedSettings is not null && snapshot.Revision <= _publishedSettings.Revision)
            {
                return false;
            }

            _publishedSettings = snapshot;
            return true;
        }
    }

    private const string ServersDocumentName = "servers.json";
    private const string SettingsDocumentName = "settings.json";
    private const string ServersCollectionName = "Servers";
    private const string GatewaysCollectionName = "SshGateways";

    /// <summary>
    /// Refuses a write that brings an identifier from the shared session namespace into a
    /// collection that did not already hold it.
    /// </summary>
    /// <remarks>
    /// <para>The door, rather than each caller: shared profiles and gateways are held in memory by
    /// the shared session provider, and a connection hands a settings copy holding the shared
    /// gateways down the pipeline, so any writer that persisted what it was given - a whole-object
    /// save of that copy, an import of a profile carrying such an identifier - would otherwise turn
    /// a read-only shared entry into a local one.</para>
    /// <para>Arrivals only. An identifier already on disk is a resident: refusing every write that
    /// still carried one would make the whole file unwritable over an entry nobody can remove from
    /// inside the application.</para>
    /// </remarks>
    internal static void RejectSharedIdentifierArrivals(
        string documentName,
        string collectionName,
        IEnumerable<string?> before,
        IEnumerable<string?> after)
    {
        HashSet<string> residents = before.OfType<string>().ToHashSet(StringComparer.Ordinal);
        List<string> errors = after
            .OfType<string>()
            .Where(id => SharedSessionIds.IsShared(id) && !residents.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .Select(id => $"{collectionName}: '{id}' is reserved for shared sessions, which are never saved.")
            .ToList();

        if (errors.Count > 0)
        {
            throw new ConfigurationValidationException(documentName, errors);
        }
    }

    internal static AppSettings CloneSettings(AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        return JsonSerializer.Deserialize<AppSettings>(json, ReadOptions)
            ?? throw new JsonException("Failed to clone application settings.");
    }

    private static void MergeExtensionData(
        IReadOnlyDictionary<string, JsonElement> source,
        IDictionary<string, JsonElement> destination)
    {
        foreach ((string key, JsonElement value) in source)
        {
            if (!destination.ContainsKey(key))
            {
                destination[key] = value.Clone();
            }
        }
    }

    /// <summary>
    /// Carries the legacy embedded RDP timeout of the current .NET settings document onto the
    /// canonical watchdog property. This load path is distinct from the legacy PowerShell import,
    /// which maps the same key inside its own importer: a settings.json written by a previous
    /// .NET build never goes through that importer and would otherwise keep an unread value.
    /// The canonical key always wins, so the legacy key only supplies a value when the canonical
    /// key is absent from the document. Presence is read from the JSON document itself, and
    /// case-insensitively, because a deserialized default value is indistinguishable from an
    /// absent property. A recognized legacy key is dropped from the extension data so a later
    /// normal save stops re-emitting a setting no consumer reads; unrelated extension data, and a
    /// legacy key whose value is not an integer, are left untouched.
    /// </summary>
    /// <param name="json">Raw content of the settings document being loaded.</param>
    /// <param name="settings">Deserialized settings, migrated in place.</param>
    private static void MigrateLegacyRdpTimeoutKey(string json, AppSettings settings)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        bool hasCanonicalKey = false;
        bool hasLegacyTimeout = false;
        int legacyTimeoutMs = 0;
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (IsPropertyNamed(property, RdpConnectWatchdogTimeoutKey))
            {
                hasCanonicalKey = true;
            }
            else if (IsPropertyNamed(property, LegacyEmbeddedRdpTimeoutKey)
                && property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt32(out int parsedTimeoutMs))
            {
                hasLegacyTimeout = true;
                legacyTimeoutMs = parsedTimeoutMs;
            }
        }

        if (!hasLegacyTimeout)
        {
            return;
        }

        if (!hasCanonicalKey)
        {
            settings.RdpConnectWatchdogTimeoutMs = legacyTimeoutMs;
        }

        RemoveExtensionDataKeys(settings.ExtensionData, LegacyEmbeddedRdpTimeoutKey);
    }

    private static bool IsPropertyNamed(JsonProperty property, string propertyName) =>
        string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Removes every case-insensitive match of a property name from an extension data bag.
    /// The bag compares its keys with ordinal semantics and keeps the casing found on disk,
    /// so a single ordinal removal would miss a document that spells the key differently.
    /// </summary>
    /// <param name="extensionData">Extension data bag to prune in place.</param>
    /// <param name="propertyName">Property name to remove, in any casing.</param>
    private static void RemoveExtensionDataKeys(
        IDictionary<string, JsonElement> extensionData,
        string propertyName)
    {
        List<string> matchingKeys =
        [
            .. extensionData.Keys.Where(key =>
                string.Equals(key, propertyName, StringComparison.OrdinalIgnoreCase))
        ];
        foreach (string matchingKey in matchingKeys)
        {
            extensionData.Remove(matchingKey);
        }
    }

    private static void ValidateSchemaVersion(
        string documentName,
        string documentPath,
        int foundVersion,
        int supportedVersion,
        bool requireSupportedSchemaForWrite)
    {
        if (foundVersion <= supportedVersion)
        {
            return;
        }

        Logging.FileLogger.Warn(
            $"{documentName} schema version {foundVersion} is newer than supported version " +
            $"{supportedVersion}. The document is read-only and will not be overwritten: " +
            documentPath);

        if (requireSupportedSchemaForWrite)
        {
            throw new ConfigurationSchemaVersionException(
                documentName,
                documentPath,
                foundVersion,
                supportedVersion);
        }
    }

    /// <summary>
    /// Replaces every null collection with an empty one and drops null entries and values.
    /// </summary>
    /// <remarks>
    /// Only the gateway list used to be guarded: a settings file holding <c>"trustedHostKeysV2":
    /// null</c>, <c>"externalTools": null</c> or a null inside any list or dictionary threw on load
    /// or at first use and stopped the application at startup. A null carries no entry, so nothing a
    /// user wrote is lost. Driven by reflection so a collection added later is covered without
    /// anyone remembering to list it here.
    /// </remarks>
    internal static void NormalizeCollections(AppSettings settings)
    {
        foreach (System.Reflection.PropertyInfo property in NormalizedCollectionProperties)
        {
            object? value = property.GetValue(settings);
            if (value is null)
            {
                property.SetValue(settings, EmptyCollectionFor(property));
                continue;
            }

            DropNullEntries(value);
        }
    }

    private static readonly System.Reflection.PropertyInfo[] NormalizedCollectionProperties =
        typeof(AppSettings)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(property => property.CanRead
                && property.CanWrite
                && property.GetIndexParameters().Length == 0
                && property.GetCustomAttributes(typeof(JsonExtensionDataAttribute), inherit: true).Length == 0
                && (property.PropertyType.IsArray
                    || typeof(System.Collections.IList).IsAssignableFrom(property.PropertyType)
                    || typeof(System.Collections.IDictionary).IsAssignableFrom(property.PropertyType)))
            .ToArray();

    private static object EmptyCollectionFor(System.Reflection.PropertyInfo property)
    {
        Type type = property.PropertyType;
        if (property.Name == nameof(AppSettings.RdpResolutionPresets))
        {
            // The presets list has a meaningful default: a missing list means "the usual sizes".
            return AppSettings.DefaultRdpResolutionPresets.ToArray();
        }

        return type.IsArray
            ? Array.CreateInstance(type.GetElementType()!, 0)
            : Activator.CreateInstance(type)!;
    }

    private static void DropNullEntries(object collection)
    {
        switch (collection)
        {
            case Array:
                // Fixed size: a null element is left for the consumer, which already skips it.
                return;
            case System.Collections.IList list:
                for (int index = list.Count - 1; index >= 0; index--)
                {
                    if (list[index] is null)
                    {
                        list.RemoveAt(index);
                    }
                }

                return;
            case System.Collections.IDictionary dictionary:
                List<object> emptyKeys = [];
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    if (entry.Value is null)
                    {
                        emptyKeys.Add(entry.Key);
                    }
                    else if (entry.Value is System.Collections.IList inner)
                    {
                        DropNullEntries(inner);
                    }
                }

                foreach (object key in emptyKeys)
                {
                    dictionary.Remove(key);
                }

                return;
        }
    }

    private static void NormalizeTrustedHostKeys(AppSettings settings)
    {
        // Every legacy entry the v2 map lacks, not only when the v2 map is empty: a trust that
        // still reaches the legacy map (the fingerprint-only upsert path) after a v2 entry exists
        // was otherwise dropped on the next load, and the host prompted again.
        foreach (var (key, fingerprint) in settings.TrustedHostKeys)
        {
            if (!string.IsNullOrWhiteSpace(key)
                && !string.IsNullOrWhiteSpace(fingerprint)
                && !settings.TrustedHostKeysV2.ContainsKey(key))
            {
                settings.TrustedHostKeysV2[key] = new HostKeyEntry(
                    fingerprint,
                    DateTimeOffset.MinValue,
                    DateTimeOffset.MinValue,
                    "unknown",
                    HostKeySource.Unknown);
            }
        }

        foreach (var (key, entry) in settings.TrustedHostKeysV2)
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(entry.Fingerprint))
            {
                settings.TrustedHostKeys.TryAdd(key, entry.Fingerprint);
            }
        }
    }

    private static HostKeyEntry CreateUserConfirmedHostKeyEntry(string fingerprint)
    {
        var now = DateTimeOffset.UtcNow;
        return new HostKeyEntry(
            fingerprint,
            now,
            now,
            "unknown",
            HostKeySource.UserConfirmed);
    }

    /// <summary>
    /// Loads and deserializes the server inventory from servers.json.
    /// </summary>
    public async Task<List<ServerProfileDto>> LoadServersAsync()
    {
        ServerInventoryDocument document =
            await LoadServerInventoryInternalAsync().ConfigureAwait(false);
        return document.Servers;
    }

    /// <summary>
    /// Atomically loads, mutates, and persists the server inventory under the process-local
    /// write lock. The synchronous delegate must not call back into this manager.
    /// </summary>
    public async Task<TResult> MutateServersAsync<TResult>(
        Func<List<ServerProfileDto>, TResult> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            ServerInventoryDocument document = await LoadServerInventoryInternalAsync(
                requireSupportedSchemaForWrite: true).ConfigureAwait(false);
            List<ServerProfileDto> servers = document.Servers;
            Dictionary<string, CredentialReferenceSnapshot> credentialReferences =
                CaptureCredentialReferences(servers);
            Dictionary<string, IReadOnlyDictionary<string, JsonElement>> extensionData =
                CaptureServerExtensionData(servers);
            string originalJson = JsonSerializer.Serialize(servers, JsonOptions);
            List<string> originalIds = servers.Select(server => server.Id).ToList();
            TResult result = mutate(servers);
            RejectSharedIdentifierArrivals(
                ServersDocumentName,
                ServersCollectionName,
                originalIds,
                servers.Select(server => server.Id));
            FreezeCredentialReferencesAcrossRenames(credentialReferences, servers);
            PreserveServerExtensionData(extensionData, servers);
            string mutatedJson = JsonSerializer.Serialize(servers, JsonOptions);
            if (!string.Equals(originalJson, mutatedJson, StringComparison.Ordinal))
            {
                await SaveServerInventoryInternalAsync(document).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Loads the server inventory without acquiring the write lock.
    /// </summary>
    private async Task<ServerInventoryDocument> LoadServerInventoryInternalAsync(
        bool requireSupportedSchemaForWrite = false)
    {
        string json;
        if (File.Exists(_serversPath))
        {
            json = await ReadDocumentTextAsync(_serversPath, ServersDocumentName).ConfigureAwait(false);
        }
        else if (await ReadLastGoodCopyAsync(_serversPath, ServersDocumentName, MissingDocumentState)
            .ConfigureAwait(false) is { } lastGood)
        {
            json = lastGood;
        }
        else
        {
            return new ServerInventoryDocument();
        }

        using JsonDocument parsed = JsonDocument.Parse(json);
        ServerInventoryDocument document;
        if (parsed.RootElement.ValueKind == JsonValueKind.Array)
        {
            document = new ServerInventoryDocument
            {
                Servers = JsonSerializer.Deserialize<List<ServerProfileDto>>(json, ReadOptions) ?? []
            };
        }
        else if (parsed.RootElement.ValueKind == JsonValueKind.Object)
        {
            document = JsonSerializer.Deserialize<ServerInventoryDocument>(json, ReadOptions)
                ?? new ServerInventoryDocument();
            document.Servers ??= [];
        }
        else
        {
            throw new JsonException(
                "servers.json must contain either a legacy array or a versioned object document.");
        }

        ValidateSchemaVersion(
            "server inventory",
            _serversPath,
            document.SchemaVersion,
            ServerInventoryDocument.CurrentSchemaVersion,
            requireSupportedSchemaForWrite);

        foreach (var server in document.Servers)
        {
            PostConnectMigration.Migrate(server);
            RdpResolutionProfileMigration.Migrate(server);
        }

        List<ValidationDiagnostic> diagnostics = [];
        for (int index = 0; index < document.Servers.Count; index++)
        {
            foreach (ValidationDiagnostic diagnostic in
                SchemaValidator.DiagnoseServerLoad(document.Servers[index]).Diagnostics)
            {
                diagnostics.Add(diagnostic with
                {
                    Message = $"Servers[{index}].{diagnostic.Message}"
                });
            }
        }

        LogValidationDiagnostics("servers.json", diagnostics);

        return document;
    }

    private static void ValidateSettingsWriteInvariants(AppSettings settings)
    {
        List<string> errors = [.. SchemaValidator.ValidateSettingsWriteInvariants(settings).Errors];
        for (int index = 0; index < settings.SshGateways.Count; index++)
        {
            foreach (string error in SchemaValidator
                .ValidateGatewayWriteInvariants(settings.SshGateways[index]).Errors)
            {
                errors.Add($"SshGateways[{index}].{error}");
            }
        }

        if (errors.Count > 0)
        {
            throw new ConfigurationValidationException("settings.json", errors);
        }
    }

    /// <summary>
    /// How many individual diagnostics a warning line carries before the rest
    /// are counted instead of quoted. A settings refresh over a large inventory
    /// can produce hundreds of identically shaped diagnostics, and one line
    /// holding all of them buries whatever else was logged in the same refresh.
    /// </summary>
    internal const int MaxQuotedValidationDiagnostics = 5;

    /// <summary>The diagnostics last written to the log, by document name.</summary>
    private readonly Dictionary<string, string> _lastLoggedDiagnostics = new(StringComparer.Ordinal);

    /// <summary>
    /// Writes the diagnostics of a loaded document, once, then again only when they change.
    /// </summary>
    /// <remarks>
    /// The reachability monitor loads the inventory at every cycle, so writing them at each load
    /// repeated the same lines for as long as the application ran. What is met while logging is
    /// off is not remembered: it was not written.
    /// </remarks>
    private void LogValidationDiagnostics(
        string documentName,
        IReadOnlyCollection<ValidationDiagnostic> diagnostics)
    {
        lock (_lastLoggedDiagnostics)
        {
            if (diagnostics.Count == 0 || !Logging.FileLogger.IsEnabled)
            {
                _lastLoggedDiagnostics.Remove(documentName);
                return;
            }

            string detail = BuildValidationDiagnosticsDetail(documentName, diagnostics);
            if (_lastLoggedDiagnostics.TryGetValue(documentName, out string? lastDetail)
                && string.Equals(detail, lastDetail, StringComparison.Ordinal))
            {
                return;
            }

            _lastLoggedDiagnostics[documentName] = detail;
            Logging.FileLogger.Warn(BuildValidationDiagnosticsSummary(documentName, diagnostics));

            if (diagnostics.Count > MaxQuotedValidationDiagnostics)
            {
                Logging.FileLogger.Debug(detail);
            }
        }
    }

    /// <summary>
    /// Builds the warning line: the total, then the most severe few diagnostics.
    /// <para>
    /// Severity decides which ones survive the trim, not collection order. The
    /// diagnostics arrive in document order - settings-level first, then one
    /// gateway at a time - so quoting by position lets five harmless hostname
    /// warnings push out the single Error that will block the next write, which
    /// is the burial this line was shortened to prevent. Ordering is stable
    /// within a severity, so the quoted ones stay in document order.
    /// </para>
    /// </summary>
    internal static string BuildValidationDiagnosticsSummary(
        string documentName,
        IReadOnlyCollection<ValidationDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        string quoted = string.Join(
            "; ",
            diagnostics
                .OrderByDescending(diagnostic => diagnostic.Severity)
                .Take(MaxQuotedValidationDiagnostics)
                .Select(FormatValidationDiagnostic));

        if (diagnostics.Count <= MaxQuotedValidationDiagnostics)
        {
            return $"Configuration diagnostics for {documentName}: {diagnostics.Count} total: {quoted}";
        }

        int remaining = diagnostics.Count - MaxQuotedValidationDiagnostics;
        return $"Configuration diagnostics for {documentName}: {diagnostics.Count} total, "
            + $"{MaxQuotedValidationDiagnostics} most severe: {quoted}; {remaining} more at Debug.";
    }

    /// <summary>
    /// Builds the Debug line holding every diagnostic, so nothing summarized out
    /// of the warning line is lost.
    /// </summary>
    internal static string BuildValidationDiagnosticsDetail(
        string documentName,
        IReadOnlyCollection<ValidationDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        string detail = string.Join("; ", diagnostics.Select(FormatValidationDiagnostic));
        return $"Configuration diagnostics for {documentName} (all {diagnostics.Count}): {detail}";
    }

    private static string FormatValidationDiagnostic(ValidationDiagnostic diagnostic) =>
        $"[{diagnostic.Severity}] {diagnostic.Message}";

    /// <summary>
    /// Serializes and saves the server inventory to servers.json (UTF-8 without BOM).
    /// </summary>
    public async Task SaveServersAsync(List<ServerProfileDto> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            ServerInventoryDocument currentDocument = await LoadServerInventoryInternalAsync(
                requireSupportedSchemaForWrite: true).ConfigureAwait(false);
            List<ServerProfileDto> currentServers = currentDocument.Servers;
            RejectSharedIdentifierArrivals(
                ServersDocumentName,
                ServersCollectionName,
                currentServers.Select(server => server.Id),
                servers.Select(server => server.Id));
            Dictionary<string, CredentialReferenceSnapshot> credentialReferences =
                CaptureCredentialReferences(currentServers);
            Dictionary<string, IReadOnlyDictionary<string, JsonElement>> extensionData =
                CaptureServerExtensionData(currentServers);
            FreezeCredentialReferencesAcrossRenames(credentialReferences, servers);
            PreserveServerExtensionData(extensionData, servers);
            currentDocument.Servers = servers;
            await SaveServerInventoryInternalAsync(currentDocument).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A document that is not readable JSON is not copied: it would replace the one good copy
    /// there is. Unlike the copy taken before a save, a failure to write is not swallowed, since
    /// the caller relies on the copies being current.
    /// </remarks>
    public async Task RefreshLastGoodCopiesAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (string path in new[] { _settingsPath, _serversPath })
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                string current = await ReadSharedTextAsync(path).ConfigureAwait(false);
                if (IsReadableJson(current))
                {
                    await WriteFileAsync(BackupPathFor(path), current).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Persists the server inventory without acquiring the write lock.
    /// </summary>
    private async Task SaveServerInventoryInternalAsync(ServerInventoryDocument document)
    {
        document.SchemaVersion = ServerInventoryDocument.CurrentSchemaVersion;
        foreach (var server in document.Servers)
        {
            PostConnectMigration.PrepareForSave(server);
            RdpResolutionProfileMigration.PrepareForSave(server);
        }

        var json = JsonSerializer.Serialize(document, JsonOptions);
        await WriteTextAsync(_serversPath, json).ConfigureAwait(false);
    }

    private static Dictionary<string, CredentialReferenceSnapshot> CaptureCredentialReferences(
        IEnumerable<ServerProfileDto> servers)
    {
        var snapshots = new Dictionary<string, CredentialReferenceSnapshot>(StringComparer.Ordinal);
        foreach (ServerProfileDto server in servers)
        {
            if (!string.IsNullOrEmpty(server.Id))
            {
                snapshots.TryAdd(
                    server.Id,
                    new CredentialReferenceSnapshot(
                        server.DisplayName,
                        server.VaultEntryName,
                        server.CredentialLookupConfirmed));
            }
        }

        return snapshots;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, JsonElement>>
        CaptureServerExtensionData(IEnumerable<ServerProfileDto> servers)
    {
        var snapshots =
            new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal);
        foreach (ServerProfileDto server in servers)
        {
            if (string.IsNullOrEmpty(server.Id))
            {
                continue;
            }

            var extensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            MergeExtensionData(server.ExtensionData, extensionData);
            snapshots.TryAdd(server.Id, extensionData);
        }

        return snapshots;
    }

    private static void PreserveServerExtensionData(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>> previousProfiles,
        IEnumerable<ServerProfileDto> updatedProfiles)
    {
        foreach (ServerProfileDto updatedProfile in updatedProfiles)
        {
            if (previousProfiles.TryGetValue(
                    updatedProfile.Id,
                    out IReadOnlyDictionary<string, JsonElement>? extensionData))
            {
                MergeExtensionData(extensionData, updatedProfile.ExtensionData);
            }
        }
    }

    private static void FreezeCredentialReferencesAcrossRenames(
        IReadOnlyDictionary<string, CredentialReferenceSnapshot> previousProfiles,
        IEnumerable<ServerProfileDto> updatedProfiles)
    {
        foreach (ServerProfileDto updatedProfile in updatedProfiles)
        {
            if (!previousProfiles.TryGetValue(updatedProfile.Id, out CredentialReferenceSnapshot previousProfile)
                // An unconfirmed profile's name came from a file: it must not become the key a
                // stored secret is looked up by once the profile is confirmed.
                || !previousProfile.LookupConfirmed
                || string.Equals(previousProfile.DisplayName, updatedProfile.DisplayName, StringComparison.Ordinal)
                || !string.IsNullOrWhiteSpace(previousProfile.VaultEntryName)
                || !string.IsNullOrWhiteSpace(updatedProfile.VaultEntryName))
            {
                continue;
            }

            updatedProfile.VaultEntryName = previousProfile.DisplayName;
        }
    }

    private readonly record struct CredentialReferenceSnapshot(
        string DisplayName,
        string? VaultEntryName,
        bool LookupConfirmed);

    private sealed record PublishedSettingsSnapshot(
        long Revision,
        AppSettings Settings);

    /// <summary>
    /// Writes text content to a file using UTF-8 without BOM encoding.
    /// Ensures the parent directory exists.
    /// </summary>
    private static async Task WriteTextAsync(string path, string content)
    {
        RefuseOrphanedVaultBlobs(path, content);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await BackUpLastGoodCopyAsync(path).ConfigureAwait(false);
        await WriteFileAsync(path, content).ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses to write a vault-sealed secret into a configuration document once the vault is off.
    /// </summary>
    /// <remarks>
    /// A writer that sealed a secret before the vault was disabled and writes it afterwards would
    /// leave a blob that no key can open. Every configuration writer ends here, under the write lock
    /// that also serialises the erase of the vault, so the check needs no cooperation from the
    /// writers: a write that comes after the erase meets a disabled vault and no key and is refused,
    /// and one that comes before it is found by the check that follows the erase. The test is cheap
    /// for everyone else: a substring search that finds nothing ends it.
    /// </remarks>
    private static void RefuseOrphanedVaultBlobs(string path, string content)
    {
        if (!OperatingSystem.IsWindows()
            || CredentialProtector.IsVaultUnlocked
            || !content.Contains(VaultSecretBlob.EncodedPrefix, StringComparison.Ordinal))
        {
            return;
        }

        // When the settings cannot be read the process-wide flag decides: a vault that is on in
        // memory without its key is a locked vault, and rewriting what is sealed is ordinary; with
        // the flag off, nothing could open the blob once written.
        if (VaultEnabledOnDisk(path, content) ?? CredentialProtector.IsVaultEnabled)
        {
            return;
        }

        using JsonDocument document = JsonDocument.Parse(content);
        if (VaultConfigurationScan.ContainsSecretBlob(document.RootElement))
        {
            throw new VaultLockedException();
        }
    }

    /// <summary>Whether the settings say the vault is on: null when that cannot be told.</summary>
    private static bool? VaultEnabledOnDisk(string path, string content)
    {
        try
        {
            string settingsText = string.Equals(Path.GetFileName(path), SettingsFileName, StringComparison.OrdinalIgnoreCase)
                ? content
                : File.ReadAllText(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, SettingsFileName));
            using JsonDocument settings = JsonDocument.Parse(settingsText);
            foreach (JsonProperty property in settings.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, nameof(AppSettings.VaultEnabled), StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return property.Value.GetBoolean();
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The last good copy kept beside a configuration document.</summary>
    internal static string BackupPathFor(string path) => path + ".bak";

    /// <summary>
    /// Copies the document about to be replaced to its backup, when it is readable JSON.
    /// </summary>
    /// <remarks>
    /// A damaged file is never copied: it would replace the one good copy there is. The copy goes
    /// through the same restricted write as the document, since it holds the same secrets.
    /// </remarks>
    private static async Task BackUpLastGoodCopyAsync(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            string current = await ReadSharedTextAsync(path).ConfigureAwait(false);
            if (IsReadableJson(current))
            {
                await WriteFileAsync(BackupPathFor(path), current).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The write itself still goes ahead: a missing backup must not cost the user a save.
            Logging.FileLogger.Warn($"Could not keep a backup of {path}", ex);
        }
    }

    /// <summary>
    /// Reads a configuration document, falling back to its backup when the document itself is not
    /// readable JSON.
    /// </summary>
    /// <remarks>
    /// A file left empty or zeroed by a power cut stopped the application at startup, and the
    /// trusted keys, the vault material and the HMAC key went with it. The backup is only read here;
    /// the damaged file is replaced by the next save, which runs under the write lock. When there
    /// is no usable backup the original text is returned and fails as it always did.
    /// </remarks>
    private async Task<string> ReadDocumentTextAsync(string path, string documentName)
    {
        string text = await ReadSharedTextAsync(path).ConfigureAwait(false);
        if (IsReadableJson(text))
        {
            return text;
        }

        return await ReadLastGoodCopyAsync(path, documentName, UnreadableDocumentState).ConfigureAwait(false)
            ?? text;
    }

    /// <summary>
    /// Opens a document for reading without blocking a concurrent atomic save (temporary file
    /// then replace or move over it), which needs the reader to share Write and Delete.
    /// </summary>
    internal static FileStream OpenSharedRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            SharedReadBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private const int SharedReadBufferBytes = 4096;

    private static async Task<string> ReadSharedTextAsync(string path)
    {
        await using FileStream stream = OpenSharedRead(path);
        using StreamReader reader = new(stream, Utf8NoBom);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    /// <summary>How the log names a document that is there but is not readable JSON.</summary>
    private const string UnreadableDocumentState = "not readable";

    /// <summary>How the log names a document that is not there at all.</summary>
    private const string MissingDocumentState = "missing";

    /// <summary>
    /// The backup of a configuration document when it is readable JSON, recorded as a recovery;
    /// otherwise null.
    /// </summary>
    /// <remarks>
    /// A missing document is treated like an unreadable one. Started on defaults, the application
    /// wrote them into the empty place, and the next save copied those defaults over the backup:
    /// the trusted keys, the vault material and the HMAC key the backup still held were gone.
    /// </remarks>
    private async Task<string?> ReadLastGoodCopyAsync(string path, string documentName, string documentState)
    {
        string backupPath = BackupPathFor(path);
        if (!File.Exists(backupPath))
        {
            return null;
        }

        string backup = await ReadSharedTextAsync(backupPath).ConfigureAwait(false);
        if (!IsReadableJson(backup))
        {
            return null;
        }

        Logging.FileLogger.Error(
            $"{documentName} is {documentState}; loaded the last good copy from {backupPath}. "
            + "The document is replaced at the next save.");
        lock (_recoveredDocuments)
        {
            _recoveredDocuments.Add(documentName);
        }

        return backup;
    }

    /// <summary>
    /// Puts the last good copy back in place of a document that is missing, before anything
    /// writes defaults there.
    /// </summary>
    /// <returns>True when the document was restored from its backup.</returns>
    private async Task<bool> RestoreMissingDocumentFromBackupAsync(string path, string documentName)
    {
        string? lastGood = await ReadLastGoodCopyAsync(path, documentName, MissingDocumentState)
            .ConfigureAwait(false);
        if (lastGood is null)
        {
            return false;
        }

        await WriteFileAsync(path, lastGood).ConfigureAwait(false);
        return true;
    }

    private readonly HashSet<string> _recoveredDocuments = new(StringComparer.Ordinal);

    /// <summary>
    /// The documents (e.g. "settings.json") that were unreadable this run and were loaded from their
    /// backup instead, so the application can tell the user.
    /// </summary>
    public IReadOnlyCollection<string> DocumentsRecoveredFromBackup
    {
        get
        {
            lock (_recoveredDocuments)
            {
                return [.. _recoveredDocuments];
            }
        }
    }

    private static bool IsReadableJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task WriteFileAsync(string path, string content)
    {
        if (OperatingSystem.IsWindows())
        {
            // Atomic write-temp-then-rename with the restrictive ACL applied at
            // temp-create: a crash mid-write can never truncate the target, and the
            // final file always carries the restrictive ACL (no separate post-write
            // ApplyFileAcl needed for these paths).
            await Security.SecureFileWriter.WriteAllTextAtomicAsync(path, content).ConfigureAwait(false);
        }
        else
        {
            await File.WriteAllTextAsync(path, content, Utf8NoBom).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Restricts file access to the current user, Administrators, and SYSTEM.
    /// Fails silently if ACLs cannot be applied (non-NTFS, insufficient privileges).
    /// </summary>
    private static void ApplyFileAcl(string filePath)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            var fileInfo = new FileInfo(filePath);
            var security = fileInfo.GetAccessControl();

            // Remove inherited rules
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var existingRules = security.GetAccessRules(
                includeExplicit: true, includeInherited: true,
                typeof(SecurityIdentifier));

            foreach (FileSystemAccessRule rule in existingRules)
            {
                security.RemoveAccessRule(rule);
            }

            // Grant access: current user, Administrators, SYSTEM
            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser is not null)
            {
                security.AddAccessRule(new FileSystemAccessRule(
                    currentUser, FileSystemRights.FullControl,
                    AccessControlType.Allow));
            }

            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));

            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));

            fileInfo.SetAccessControl(security);
        }
        catch (Exception ex)
        {
            Logging.FileLogger.Warn("ACL application skipped (non-NTFS or restricted)", ex);
        }
    }
}

/// <summary>
/// Raised when a settings write would persist a configuration that violates
/// a security-critical invariant.
/// </summary>
public sealed class ConfigurationValidationException : InvalidOperationException
{
    public ConfigurationValidationException(
        string documentName,
        IReadOnlyCollection<string> errors)
        : base($"{documentName} cannot be saved: {string.Join("; ", errors)}")
    {
        DocumentName = documentName;
        Errors = errors.ToArray();
    }

    public string DocumentName { get; }

    public IReadOnlyList<string> Errors { get; }
}
