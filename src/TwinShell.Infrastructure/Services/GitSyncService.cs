/*
 * Copyright 2025 Julien Bombled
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
using LibGit2Sharp;
using LibGit2Sharp.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TwinShell.Core.Constants;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Core.Utilities;

namespace TwinShell.Infrastructure.Services;

/// <summary>
/// Service for Git-based synchronization of TwinShell data.
/// Uses LibGit2Sharp for Git operations with retry logic and detailed progress.
/// Thread-safe: uses SemaphoreSlim to prevent concurrent sync operations.
/// </summary>
public sealed class GitSyncService : IGitSyncService, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly ILogger<GitSyncService> _logger;
    private readonly ILocalizationService _localization;
    private readonly IServiceScopeFactory _serviceScopeFactory;

    // Retry configuration
    private const int MaxRetryAttempts = 3;
    private static readonly int[] RetryDelaysMs = { 1000, 2000, 4000 };

    // Sync operation lock to prevent concurrent operations
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private volatile bool _isOperationInProgress;

    // Cancellation support
    private readonly object _ctsLock = new();
    private CancellationTokenSource? _currentCancellationTokenSource;
    private bool _disposed;

    private string _statusMessage = "Not configured";
    private SyncPhase _currentPhase = SyncPhase.Idle;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Settings?.GitRemoteUrl)
                                && !string.IsNullOrWhiteSpace(Settings?.GitRepositoryPath);

    public bool IsOperationInProgress => _isOperationInProgress;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            _statusMessage = value;
            RaiseStatusChanged(value);
        }
    }

    public event EventHandler<GitSyncStatusEventArgs>? StatusChanged;

    private UserSettings? Settings => _settingsService.CurrentSettings;

    public GitSyncService(
        ISettingsService settingsService,
        ILogger<GitSyncService> logger,
        ILocalizationService localization,
        IServiceScopeFactory serviceScopeFactory)
    {
        _settingsService = settingsService;
        _logger = logger;
        _localization = localization;
        _serviceScopeFactory = serviceScopeFactory;
    }

    /// <summary>
    /// Imports the YAML tree into the database through a fresh DI scope.
    /// <see cref="ISyncService"/> is scoped (it depends on the per-request
    /// <c>DbContext</c> and repositories); resolving it here - rather than
    /// holding it in a field on this singleton - avoids a captive dependency
    /// that would pin one <c>DbContext</c> for the whole application lifetime.
    /// </summary>
    private async Task<SyncImportResult> ImportFromYamlAsync(string localPath, CancellationToken cancellationToken)
    {
        using IServiceScope scope = _serviceScopeFactory.CreateScope();
        ISyncService syncService = scope.ServiceProvider.GetRequiredService<ISyncService>();
        return await syncService.ImportDataFromYamlAsync(localPath, cancellationToken);
    }

    /// <summary>
    /// Exports the database to a YAML tree through a fresh DI scope. See
    /// <see cref="ImportFromYamlAsync"/> for why the scoped service is resolved
    /// per operation instead of being captured in a field.
    /// </summary>
    private async Task<SyncExportResult> ExportToYamlAsync(string localPath, CancellationToken cancellationToken)
    {
        using IServiceScope scope = _serviceScopeFactory.CreateScope();
        ISyncService syncService = scope.ServiceProvider.GetRequiredService<ISyncService>();
        return await syncService.ExportDataToYamlAsync(localPath, cancellationToken);
    }

    /// <summary>
    /// Gets a localized string for the given key
    /// </summary>
    private string L(string key) => _localization.GetString(key);

    /// <summary>
    /// Gets a formatted localized string
    /// </summary>
    private string LF(string key, params object[] args) => _localization.GetFormattedString(key, args);

    /// <summary>
    /// Executes a sync operation with locking to prevent concurrent operations.
    /// Returns an error result if another operation is already in progress.
    /// Supports cancellation via CancelOperation().
    /// </summary>
    private async Task<GitOperationResult> ExecuteWithLockAsync(
        Func<CancellationToken, Task<GitOperationResult>> operation,
        string operationName)
    {
        if (!await _syncLock.WaitAsync(TimeSpan.Zero))
        {
            _logger.LogWarning("Sync operation '{Operation}' blocked - another operation is in progress", operationName);
            return GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultBusy),
                GitSyncErrorCode.Unknown,
                L(MessageKeys.GitSyncResultBusyDetails));
        }

        // Create new cancellation token source for this operation
        CancellationTokenSource cancellationTokenSource = new();
        lock (_ctsLock)
        {
            _currentCancellationTokenSource?.Dispose();
            _currentCancellationTokenSource = cancellationTokenSource;
        }

        CancellationToken cancellationToken = cancellationTokenSource.Token;

        try
        {
            _isOperationInProgress = true;
            return await operation(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Sync operation '{Operation}' was cancelled", operationName);
            RaiseStatusChanged(L(MessageKeys.GitSyncResultCancelled), SyncPhase.Idle);
            return GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultCancelled),
                GitSyncErrorCode.Cancelled,
                L(MessageKeys.GitSyncResultCancelledDetails));
        }
        finally
        {
            _isOperationInProgress = false;
            lock (_ctsLock)
            {
                if (ReferenceEquals(_currentCancellationTokenSource, cancellationTokenSource))
                {
                    _currentCancellationTokenSource = null;
                }

                cancellationTokenSource.Dispose();
            }

            _syncLock.Release();
        }
    }

    /// <summary>
    /// Cancels any currently running sync operation.
    /// </summary>
    public void CancelOperation()
    {
        CancellationTokenSource? cancellationTokenSource;
        lock (_ctsLock)
        {
            cancellationTokenSource = _currentCancellationTokenSource;
        }

        if (cancellationTokenSource == null || cancellationTokenSource.IsCancellationRequested)
        {
            return;
        }

        try
        {
            _logger.LogInformation("Cancellation requested for current sync operation");
            cancellationTokenSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_ctsLock)
        {
            _currentCancellationTokenSource?.Dispose();
            _currentCancellationTokenSource = null;
        }

        _syncLock.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// Logs a sync operation to the history repository
    /// </summary>
    private async Task LogSyncOperationAsync(
        GitOperationResult result,
        string operationType,
        DateTime startedAt,
        string? recordedDetails = null)
    {
        try
        {
            // Create a scope to get a scoped repository instance
            using IServiceScope scope = _serviceScopeFactory.CreateScope();
            ISyncHistoryRepository? syncHistoryRepository = scope.ServiceProvider.GetService<ISyncHistoryRepository>();

            if (syncHistoryRepository == null)
            {
                return;
            }

            SyncHistoryEntry entry = SyncHistoryEntry.FromResult(
                result,
                operationType,
                startedAt,
                GitUrlSanitizer.SanitizeForLogging(Settings?.GitRemoteUrl),
                Settings?.GitBranch);
            entry.ErrorDetails = GitUrlSanitizer.RedactCredentials(recordedDetails ?? entry.ErrorDetails);

            await syncHistoryRepository.AddAsync(entry);
            await syncHistoryRepository.DeleteBeyondNewestPerRemoteAsync(
                ValidationConstants.MaxSyncHistoryEntriesPerRemote);
        }
        catch (Exception ex)
        {
            // Don't let history logging failures break the sync operation
            _logger.LogWarning(ex, "Failed to log sync operation to history");
        }
    }

    /// <summary>
    /// Raises StatusChanged event with detailed progress information
    /// </summary>
    private void RaiseStatusChanged(
        string status,
        SyncPhase? phase = null,
        double? progress = null,
        string? currentFile = null,
        int totalFiles = 0,
        int processedFiles = 0,
        string? entityType = null)
    {
        if (phase.HasValue)
        {
            _currentPhase = phase.Value;
        }

        StatusChanged?.Invoke(this, new GitSyncStatusEventArgs
        {
            Status = status,
            IsOperationInProgress = _currentPhase != SyncPhase.Idle &&
                                    _currentPhase != SyncPhase.Completed &&
                                    _currentPhase != SyncPhase.Failed,
            Phase = _currentPhase,
            Progress = progress,
            CurrentFile = currentFile,
            TotalFiles = totalFiles,
            ProcessedFiles = processedFiles,
            CurrentEntityType = entityType
        });
    }

    /// <summary>
    /// Executes an async operation with retry logic for transient failures
    /// </summary>
    private async Task<T> ExecuteWithRetryAsync<T>(
        Func<Task<T>> operation,
        string operationName,
        CancellationToken cancellationToken,
        Func<Exception, bool>? shouldRetry = null)
    {
        shouldRetry ??= IsTransientError;

        for (int attempt = 0; attempt < MaxRetryAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxRetryAttempts - 1 && shouldRetry(ex))
            {
                var delay = RetryDelaysMs[attempt];
                _logger.LogWarning(ex,
                    "Attempt {Attempt}/{MaxAttempts} for {Operation} failed, retrying in {Delay}ms",
                    attempt + 1, MaxRetryAttempts, operationName, delay);

                RaiseStatusChanged(
                    LF(MessageKeys.GitSyncRetrying, operationName, attempt + 2, MaxRetryAttempts),
                    phase: _currentPhase);

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        // Final attempt without catch
        cancellationToken.ThrowIfCancellationRequested();
        return await operation().ConfigureAwait(false);
    }

    /// <summary>
    /// Determines if an exception represents a transient error worth retrying
    /// </summary>
    private static bool IsTransientError(Exception ex)
    {
        // Network-related transient errors
        if (ex is LibGit2SharpException gitEx)
        {
            var message = gitEx.Message.ToLowerInvariant();
            return message.Contains("network") ||
                   message.Contains("connection") ||
                   message.Contains("timeout") ||
                   message.Contains("ssl") ||
                   message.Contains("tls") ||
                   message.Contains("socket") ||
                   message.Contains("temporarily unavailable");
        }

        return ex is TimeoutException ||
               ex is IOException ||
               ex is System.Net.Http.HttpRequestException;
    }

    /// <summary>
    /// Maps LibGit2Sharp exceptions to GitSyncErrorCode
    /// </summary>
    private static GitSyncErrorCode MapExceptionToErrorCode(Exception ex)
    {
        if (ex is NonFastForwardException)
            return GitSyncErrorCode.PushRejected;

        if (ex is LibGit2SharpException gitEx)
        {
            var message = gitEx.Message.ToLowerInvariant();

            if (message.Contains("authentication") || message.Contains("401") || message.Contains("403"))
                return GitSyncErrorCode.AuthenticationFailed;

            if (message.Contains("not found") || message.Contains("404") || message.Contains("does not exist"))
                return GitSyncErrorCode.RepositoryNotFound;

            if (message.Contains("network") || message.Contains("connection") || message.Contains("timeout"))
                return GitSyncErrorCode.NetworkError;

            if (message.Contains("conflict") || message.Contains("merge"))
                return GitSyncErrorCode.MergeConflict;
        }

        if (ex is IOException || ex is UnauthorizedAccessException)
            return GitSyncErrorCode.FileSystemError;

        if (ex is OperationCanceledException)
            return GitSyncErrorCode.Cancelled;

        if (ex is TimeoutException)
            return GitSyncErrorCode.Timeout;

        return GitSyncErrorCode.Unknown;
    }

    public Task<GitOperationResult> InitializeRepositoryAsync()
    {
        return ExecuteWithLockAsync(InitializeRepositoryInternalAsync, "initialize");
    }

    private async Task<GitOperationResult> InitializeRepositoryInternalAsync(CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsConfigured)
        {
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultNotConfigured),
                GitSyncErrorCode.InvalidConfiguration);
            await LogSyncOperationAsync(failResult, SyncOperationType.Initialize, startedAt);
            return failResult;
        }

        UserSettings settings = Settings!;
        string localPath = settings.GitRepositoryPath!;
        string remoteUrl = settings.GitRemoteUrl!.Trim();
        bool hasToken = !string.IsNullOrWhiteSpace(settings.GitAccessToken);

        // SECURITY: Validate repository path
        if (!IsValidRepositoryPath(localPath))
        {
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultInvalidPath),
                GitSyncErrorCode.InvalidConfiguration,
                L(MessageKeys.GitSyncResultInvalidPathDetails));
            await LogSyncOperationAsync(failResult, SyncOperationType.Initialize, startedAt);
            return failResult;
        }

        if (!GitUrlValidator.IsAllowed(remoteUrl, hasToken, out string remoteUrlReason))
        {
            GitOperationResult failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultInvalidRemoteUrl),
                GitSyncErrorCode.InvalidConfiguration,
                DescribeRefusedUrl(remoteUrl!, hasToken, remoteUrlReason));
            await LogSyncOperationAsync(failResult, SyncOperationType.Initialize, startedAt);
            return failResult;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncCheckingRepository), SyncPhase.Initializing, 0);

            // Check if directory exists and is a git repo
            if (Directory.Exists(localPath))
            {
                if (Repository.IsValid(localPath))
                {
                    RaiseStatusChanged(L(MessageKeys.GitSyncRepositoryInitialized), SyncPhase.Completed, 100);
                    return GitOperationResult.Ok(L(MessageKeys.GitSyncResultRepositoryReady));
                }
                else
                {
                    // Directory exists but not a git repo - check if empty
                    if (Directory.GetFileSystemEntries(localPath).Length > 0)
                    {
                        RaiseStatusChanged(L(MessageKeys.GitSyncInvalidDirectory), SyncPhase.Failed);
                        return GitOperationResult.Fail(
                            L(MessageKeys.GitSyncResultDirectoryNotEmpty),
                            GitSyncErrorCode.InvalidConfiguration,
                            L(MessageKeys.GitSyncResultDirectoryNotEmptyDetails));
                    }
                }
            }
            else
            {
                Directory.CreateDirectory(localPath);
            }

            // Clone the repository with retry logic
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncCloning), SyncPhase.Initializing, 25);

            await ExecuteWithRetryAsync(async () =>
            {
                await Task.Run(() =>
                {
                    CloneOptions options = new()
                    {
                        BranchName = ConfiguredBranch
                    };
                    options.FetchOptions.CredentialsProvider = GetCredentialsHandler();
                    options.FetchOptions.OnTransferProgress = _ => !cancellationToken.IsCancellationRequested;

                    Repository.Clone(remoteUrl, localPath, options);
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return true;
            }, "clone", cancellationToken);

            RaiseStatusChanged(L(MessageKeys.GitSyncCloneSuccess), SyncPhase.Completed, 100);
            _logger.LogInformation(
                "Repository cloned successfully to {LocalPath}",
                localPath);
            var successResult = GitOperationResult.Ok(L(MessageKeys.GitSyncResultCloned));
            await LogSyncOperationAsync(successResult, SyncOperationType.Initialize, startedAt);
            return successResult;
        }
        catch (UserCancelledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LibGit2SharpException ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncCloneFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Failed to clone repository");
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultCloneFailed), errorCode, ex.Message);
            await LogSyncOperationAsync(failResult, SyncOperationType.Initialize, startedAt);
            return failResult;
        }
        catch (Exception ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncInitFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Failed to initialize repository at {LocalPath}", localPath);
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultInitializeFailed), errorCode, ex.Message);
            await LogSyncOperationAsync(failResult, SyncOperationType.Initialize, startedAt);
            return failResult;
        }
    }

    public Task<GitOperationResult> PullAndImportAsync()
    {
        return ExecuteWithLockAsync(PullAndImportInternalAsync, "pull");
    }

    private async Task<GitOperationResult> PullAndImportInternalAsync(CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsConfigured)
        {
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultNotConfigured), GitSyncErrorCode.InvalidConfiguration);
            await LogSyncOperationAsync(failResult, SyncOperationType.Pull, startedAt);
            return failResult;
        }

        var localPath = Settings!.GitRepositoryPath!;

        // SECURITY: Validate repository path
        if (!IsValidRepositoryPath(localPath))
        {
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultInvalidPath),
                GitSyncErrorCode.InvalidConfiguration,
                L(MessageKeys.GitSyncResultInvalidPathDetails));
            await LogSyncOperationAsync(failResult, SyncOperationType.Pull, startedAt);
            return failResult;
        }

        if (!Repository.IsValid(localPath))
        {
            // Use internal method to avoid deadlock (we already hold the lock)
            var initResult = await InitializeRepositoryInternalAsync(cancellationToken);
            if (!initResult.Success)
            {
                return initResult;
            }
        }

        if (CheckManagedClone(localPath) is { } refusal)
        {
            await LogSyncOperationAsync(refusal.Result, SyncOperationType.Pull, startedAt, refusal.RecordedDetails);
            return refusal.Result;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncFetching), SyncPhase.Fetching, 10);

            int commitsMerged = 0;

            // Before anything is fetched: a sync stopped during its export leaves the clone
            // dirty, and a pull refuses to write over it.
            await Task.Run(() => RestoreCleanClone(localPath), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // Fetch with retry logic
            await ExecuteWithRetryAsync(async () =>
            {
                await Task.Run(() =>
                {
                    using var repo = new Repository(localPath);

                    // Fetch from remote
                    var remote = repo.Network.Remotes["origin"];
                    var refSpecs = remote.FetchRefSpecs.Select(x => x.Specification);

                    Commands.Fetch(repo, remote.Name, refSpecs, new FetchOptions
                    {
                        CredentialsProvider = GetCredentialsHandler(),
                        OnTransferProgress = _ => !cancellationToken.IsCancellationRequested
                    }, "Fetching from origin");
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return true;
            }, "fetch", cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncMerging), SyncPhase.Merging, 30);

            // Merge changes and detect conflicts
            List<string>? conflictedFiles = null;
            bool hasConflicts = false;

            await Task.Run(() =>
            {
                using var repo = new Repository(localPath);

                // Configure signature for merge commits
                var signature = GetSignature();

                // Get tracking branch
                var trackingBranch = repo.Head.TrackedBranch;
                if (trackingBranch != null)
                {
                    // Check if we're behind
                    var divergence = repo.ObjectDatabase.CalculateHistoryDivergence(repo.Head.Tip, trackingBranch.Tip);
                    commitsMerged = divergence.BehindBy ?? 0;

                    if (commitsMerged > 0)
                    {
                        Commit preMergeTip = repo.Head.Tip;
                        RemoveLeftoversInTheWay(repo, trackingBranch.Tip);

                        // Pull (fetch + merge) and capture result
                        var mergeResult = Commands.Pull(repo, signature, new PullOptions
                        {
                            FetchOptions = new FetchOptions
                            {
                                CredentialsProvider = GetCredentialsHandler(),
                                OnTransferProgress = _ => !cancellationToken.IsCancellationRequested
                            },
                            MergeOptions = new MergeOptions
                            {
                                FastForwardStrategy = FastForwardStrategy.Default,
                                // Don't fail on conflict, we'll handle it ourselves
                                FailOnConflict = false
                            }
                        });

                        // Check for merge conflicts
                        if (mergeResult.Status == MergeStatus.Conflicts)
                        {
                            hasConflicts = true;
                            conflictedFiles = repo.Index.Conflicts
                                .Select(c => c.Ancestor?.Path ?? c.Ours?.Path ?? c.Theirs?.Path ?? "unknown")
                                .Distinct()
                                .ToList();

                            _logger.LogWarning("Merge conflicts detected in {Count} files", conflictedFiles.Count);

                            // Left half-done, the next push staged the conflict markers and
                            // committed a merge that reverted the remote side.
                            TakeRemoteAfterConflict(repo, preMergeTip);
                        }
                    }
                }
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // The branch now sits on the remote side: the import below brings it into the
            // database (newer wins, a newer local entry is kept), and the export and push after
            // it put the local entries back on top.
            bool tookRemote = hasConflicts && conflictedFiles is { Count: > 0 };
            if (tookRemote)
            {
                RaiseStatusChanged(
                    LF(MessageKeys.SyncMergeConflict, conflictedFiles!.Count),
                    SyncPhase.DetectingConflicts);
            }

            // Import YAML files into database
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncImporting), SyncPhase.Importing, 50, entityType: "Actions");
            var importResult = await ImportFromYamlAsync(localPath, cancellationToken);

            if (importResult.Success)
            {
                var totalImported = importResult.TotalCreated + importResult.TotalUpdated;
                RaiseStatusChanged(
                    LF(MessageKeys.GitSyncImportComplete, importResult.TotalCreated, importResult.TotalUpdated),
                    SyncPhase.Completed, 100);
                _logger.LogInformation(
                    "Pull and import completed: {CommitsMerged} commits merged, {Created} created, {Updated} updated",
                    commitsMerged, importResult.TotalCreated, importResult.TotalUpdated);

                // The import keeps the local copy of an entity that is newer than the
                // remote one. Carried out with the result so the library can say which ones,
                // instead of the operator finding out later that their edit did not travel.
                var keptLocal = importResult.Conflicts
                    .Where(conflict => conflict.Resolution == SyncConflictResolution.KeepLocal)
                    .Select(conflict => new SyncConflict
                    {
                        EntityType = conflict.EntityType,
                        EntityId = conflict.EntityId,
                        EntityName = conflict.EntityName,
                        LocalModifiedAt = conflict.LocalUpdatedAt,
                        RemoteModifiedAt = conflict.RemoteUpdatedAt,
                        Resolution = ConflictResolution.KeepLocal,
                    })
                    .ToList();

                if (tookRemote && Settings?.GitAutoPush != true)
                {
                    // The push option is off: the remote side is taken and imported, and what
                    // the local commits held stays in the database.
                    var keptResult = new GitOperationResult
                    {
                        Success = true,
                        Message = LF(MessageKeys.GitSyncResultMergeConflictsNotPushed, conflictedFiles!.Count),
                        ItemsImported = totalImported,
                        ItemsUpdated = importResult.TotalUpdated,
                        CommitsMerged = commitsMerged,
                        ConflictsDetected = keptLocal.Count,
                        Conflicts = keptLocal,
                        ConflictedFiles = conflictedFiles!,
                        Warnings = DescribeUnsynced(importResult.UnsyncedEntries)
                    };
                    await LogSyncOperationAsync(keptResult, SyncOperationType.Pull, startedAt);
                    return keptResult;
                }

                if (tookRemote)
                {
                    GitOperationResult pushResult = await ExportAndPushInternalAsync(null, cancellationToken);
                    var resolvedResult = new GitOperationResult
                    {
                        Success = pushResult.Success,
                        Message = pushResult.Success
                            ? LF(MessageKeys.GitSyncResultMergeConflicts, conflictedFiles!.Count)
                            : pushResult.Message,
                        ErrorCode = pushResult.Success ? GitSyncErrorCode.None : pushResult.ErrorCode,
                        ErrorDetails = pushResult.Success ? null : pushResult.ErrorDetails,
                        ItemsImported = totalImported,
                        ItemsUpdated = importResult.TotalUpdated,
                        ItemsExported = pushResult.ItemsExported,
                        CommitsMerged = commitsMerged,
                        ConflictsDetected = keptLocal.Count,
                        Conflicts = keptLocal,
                        ConflictedFiles = conflictedFiles!,
                        Warnings = DescribeUnsynced(importResult.UnsyncedEntries)
                            .Concat(pushResult.Warnings)
                            .Distinct()
                            .ToList()
                    };
                    await LogSyncOperationAsync(resolvedResult, SyncOperationType.Pull, startedAt);
                    return resolvedResult;
                }

                var successResult = new GitOperationResult
                {
                    Success = true,
                    Message = LF(MessageKeys.GitSyncResultPullCompleted, commitsMerged),
                    ItemsImported = totalImported,
                    ItemsUpdated = importResult.TotalUpdated,
                    CommitsMerged = commitsMerged,
                    ConflictsDetected = keptLocal.Count,
                    Conflicts = keptLocal,
                    Warnings = DescribeUnsynced(importResult.UnsyncedEntries)
                };
                await LogSyncOperationAsync(successResult, SyncOperationType.Pull, startedAt);
                return successResult;
            }
            else
            {
                RaiseStatusChanged(L(MessageKeys.GitSyncImportFailed), SyncPhase.Failed);
                _logger.LogWarning("Pull succeeded but import failed: {ErrorCount} error(s)", importResult.Errors.Count);
                var failResult = GitOperationResult.Fail(
                    L(MessageKeys.GitSyncResultImportFailed),
                    GitSyncErrorCode.ValidationError,
                    string.Join(", ", importResult.Errors));
                await LogSyncOperationAsync(failResult, SyncOperationType.Pull, startedAt);
                return failResult;
            }
        }
        catch (UserCancelledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LibGit2SharpException ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncPullFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Failed to pull changes from remote");
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultPullFailed), errorCode, ex.Message);
            await LogSyncOperationAsync(failResult, SyncOperationType.Pull, startedAt);
            return failResult;
        }
        catch (Exception ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncSyncFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Failed to sync repository");
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultSyncFailed), errorCode, ex.Message);
            await LogSyncOperationAsync(failResult, SyncOperationType.Pull, startedAt);
            return failResult;
        }
    }

    public Task<GitOperationResult> ExportAndPushAsync(string? commitMessage = null)
    {
        return ExecuteWithLockAsync(cancellationToken => ExportAndPushInternalAsync(commitMessage, cancellationToken), "push");
    }

    private async Task<GitOperationResult> ExportAndPushInternalAsync(string? commitMessage, CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsConfigured)
        {
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultNotConfigured), GitSyncErrorCode.InvalidConfiguration);
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }

        var localPath = Settings!.GitRepositoryPath!;

        // SECURITY: Validate repository path
        if (!IsValidRepositoryPath(localPath))
        {
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultInvalidPath),
                GitSyncErrorCode.InvalidConfiguration,
                L(MessageKeys.GitSyncResultInvalidPathDetails));
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }

        if (!Repository.IsValid(localPath))
        {
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultRepositoryNotInitialized),
                GitSyncErrorCode.RepositoryNotInitialized);
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }

        // A repository in the middle of a merge, a rebase or a cherry-pick holds the other
        // side's changes in its working tree: staging everything would commit them as ours.
        CurrentOperation pendingOperation = ReadCurrentOperation(localPath);
        if (pendingOperation != CurrentOperation.None)
        {
            RaiseStatusChanged(L(MessageKeys.GitSyncResultOperationInProgress), SyncPhase.Failed);
            _logger.LogWarning("Push refused - the repository is in the middle of {Operation}", pendingOperation);
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultOperationInProgress),
                GitSyncErrorCode.MergeConflict,
                pendingOperation.ToString());
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }

        if (CheckManagedClone(localPath) is { } refusal)
        {
            await LogSyncOperationAsync(refusal.Result, SyncOperationType.Push, startedAt, refusal.RecordedDetails);
            return refusal.Result;
        }

        // What the export could not send is said whatever the push ends with.
        List<string> unsyncedOnExport = [];

        try
        {
            // Export database to YAML
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncExporting), SyncPhase.Exporting, 10, entityType: "Actions");
            var exportResult = await ExportToYamlAsync(localPath, cancellationToken);

            if (!exportResult.Success)
            {
                RaiseStatusChanged(L(MessageKeys.GitSyncExportFailed), SyncPhase.Failed);
                _logger.LogWarning("Failed to export data: {ErrorCount} error(s)", exportResult.Errors.Count);
                var failResult = GitOperationResult.Fail(
                    L(MessageKeys.GitSyncResultExportFailed),
                    GitSyncErrorCode.FileSystemError,
                    string.Join(", ", exportResult.Errors));
                await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
                return failResult;
            }

            unsyncedOnExport = DescribeUnsynced(exportResult.UnsyncedEntries);

            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncStaging), SyncPhase.Staging, 40);

            bool hasChanges = false;
            bool hasUnsentCommits = false;

            await Task.Run(() =>
            {
                using var repo = new Repository(localPath);

                // Stage all changes
                Commands.Stage(repo, "*");

                // Check if there are changes to commit
                var status = repo.RetrieveStatus();
                hasChanges = status.IsDirty;

                // A push that failed after its commit leaves a clean tree with commits to send.
                hasUnsentCommits = !hasChanges && HasUnsentCommits(repo, ConfiguredBranch);
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (!hasChanges && !hasUnsentCommits)
            {
                RaiseStatusChanged(L(MessageKeys.GitSyncNoChanges), SyncPhase.Completed, 100);
                _logger.LogInformation("No changes to push - repository is up to date");
                var noChangesResult = new GitOperationResult
                {
                    Success = true,
                    Message = L(MessageKeys.GitSyncResultNothingToPush),
                    ItemsExported = exportResult.TotalExported,
                    Warnings = unsyncedOnExport
                };
                await LogSyncOperationAsync(noChangesResult, SyncOperationType.Push, startedAt);
                return noChangesResult;
            }

            if (hasChanges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RaiseStatusChanged(L(MessageKeys.GitSyncCommitting), SyncPhase.Committing, 60);

                await Task.Run(() =>
                {
                    using var repo = new Repository(localPath);

                    var signature = GetSignature();
                    var message = commitMessage ?? $"TwinShell sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss}";

                    repo.Commit(message, signature, signature);
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            // Push to remote with retry logic
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncPushing), SyncPhase.Pushing, 80);

            PushOutcome outcome = await ExecuteWithRetryAsync(async () =>
            {
                PushOutcome attempt = await Task.Run(() =>
                {
                    using var repo = new Repository(localPath);

                    var remote = repo.Network.Remotes["origin"];
                    var pushRefSpec = $"refs/heads/{ConfiguredBranch}";

                    // A server that refuses the branch (protection, hook) does not make Push
                    // throw: it only says so through this callback.
                    string? refusal = null;
                    repo.Network.Push(remote, pushRefSpec, new PushOptions
                    {
                        CredentialsProvider = GetCredentialsHandler(),
                        OnPushTransferProgress = (_, _, _) => !cancellationToken.IsCancellationRequested,
                        OnPushStatusError = error => refusal = error.Message
                    });

                    return new PushOutcome(refusal, !HasUnsentCommits(repo, ConfiguredBranch));
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return attempt;
            }, "push", cancellationToken);

            if (outcome.Refusal is not null || !outcome.Received)
            {
                RaiseStatusChanged(L(MessageKeys.GitSyncPushRejected), SyncPhase.Failed);
                _logger.LogWarning("Push not accepted by the server");
                GitOperationResult refusedResult = GitOperationResult.Fail(
                    L(MessageKeys.GitSyncResultPushRefused),
                    GitSyncErrorCode.PushRejected,
                    outcome.Refusal is null
                        ? LF(MessageKeys.GitSyncResultPushUnconfirmedDetails, ConfiguredBranch)
                        : LF(
                            MessageKeys.GitSyncResultPushRefusedDetails,
                            ConfiguredBranch,
                            GitUrlSanitizer.RedactCredentials(outcome.Refusal)!));
                refusedResult.Warnings = unsyncedOnExport;
                await LogSyncOperationAsync(refusedResult, SyncOperationType.Push, startedAt);
                return refusedResult;
            }

            RaiseStatusChanged(LF(MessageKeys.GitSyncPushSuccess, exportResult.TotalExported), SyncPhase.Completed, 100);
            _logger.LogInformation("Successfully pushed {ItemCount} items to remote", exportResult.TotalExported);
            var successResult = new GitOperationResult
            {
                Success = true,
                Message = L(MessageKeys.GitSyncResultPushed),
                ItemsExported = exportResult.TotalExported,
                Warnings = unsyncedOnExport
            };
            await LogSyncOperationAsync(successResult, SyncOperationType.Push, startedAt);
            return successResult;
        }
        catch (UserCancelledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NonFastForwardException ex)
        {
            RaiseStatusChanged(L(MessageKeys.GitSyncPushRejected), SyncPhase.Failed);
            _logger.LogWarning(ex, "Push rejected - remote has changes that need to be pulled first");
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultPushRejected),
                GitSyncErrorCode.PushRejected,
                L(MessageKeys.GitSyncResultPushRejectedDetails));
            failResult.Warnings = unsyncedOnExport;
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }
        catch (LibGit2SharpException ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncPushFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Export succeeded but push failed");
            var failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultPushFailed),
                errorCode,
                ex.Message);
            failResult.Warnings = unsyncedOnExport;
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }
        catch (Exception ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncPushFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Failed to export and push");
            var failResult = GitOperationResult.Fail(LF(MessageKeys.GitSyncResultExportAndPushFailed, ex.GetType().Name), errorCode, ex.Message);
            failResult.Warnings = unsyncedOnExport;
            await LogSyncOperationAsync(failResult, SyncOperationType.Push, startedAt);
            return failResult;
        }
    }

    public Task<GitOperationResult> FullSyncAsync()
    {
        return ExecuteWithLockAsync(FullSyncInternalAsync, "full-sync");
    }

    private async Task<GitOperationResult> FullSyncInternalAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _logger.LogInformation("Starting full sync operation");

        // First pull and import (use internal method to avoid deadlock)
        var pullResult = await PullAndImportInternalAsync(cancellationToken);
        if (!pullResult.Success)
        {
            _logger.LogWarning("Full sync aborted - pull failed with error code {ErrorCode}", pullResult.ErrorCode);
            return pullResult;
        }

        // A pull that conflicted already exported and pushed as the push option says, and its
        // result is the one that says which side was taken.
        if (pullResult.ConflictedFiles.Count > 0)
        {
            return pullResult;
        }

        // Then export and push (if auto-push enabled)
        if (Settings?.GitAutoPush == true)
        {
            // Use internal method to avoid deadlock
            cancellationToken.ThrowIfCancellationRequested();
            var pushResult = await ExportAndPushInternalAsync(null, cancellationToken);

            // Consider sync successful if pull succeeded, even if push had issues
            // (push failures are usually credential issues, not data issues)
            var message = pushResult.Success
                ? LF(MessageKeys.GitSyncResultSyncComplete, pullResult.ItemsImported, pushResult.ItemsExported)
                : LF(MessageKeys.GitSyncResultSyncCompletePushFailed, pullResult.ItemsImported, pushResult.ItemsExported, pushResult.ErrorDetails ?? string.Empty);

            _logger.LogInformation(
                "Full sync completed: {Imported} imported, {Exported} exported, {Merged} commits merged, push success: {PushSuccess}",
                pullResult.ItemsImported, pushResult.ItemsExported, pullResult.CommitsMerged, pushResult.Success);

            return new GitOperationResult
            {
                Success = pushResult.Success,
                Message = message,
                ErrorCode = pushResult.Success ? GitSyncErrorCode.None : pushResult.ErrorCode,
                ErrorDetails = pushResult.Success ? null : pushResult.ErrorDetails,
                ItemsImported = pullResult.ItemsImported,
                ItemsUpdated = pullResult.ItemsUpdated,
                ItemsExported = pushResult.ItemsExported,
                CommitsMerged = pullResult.CommitsMerged,
                ConflictsDetected = pullResult.ConflictsDetected,
                Conflicts = pullResult.Conflicts,
                Warnings = pullResult.Warnings
                    .Concat(pushResult.Success ? [] : [pushResult.Message])
                    .Concat(pushResult.Warnings)
                    .Distinct()
                    .ToList()
            };
        }

        _logger.LogInformation("Full sync completed (pull only): {Imported} imported, {Merged} commits merged",
            pullResult.ItemsImported, pullResult.CommitsMerged);
        return pullResult;
    }

    public Task<GitOperationResult> TestConnectionAsync()
    {
        return ExecuteWithLockAsync(
            cancellationToken => TestConnectionInternalAsync(Settings?.GitRemoteUrl, branch: null, cancellationToken),
            "test-connection");
    }

    /// <inheritdoc />
    public Task<GitOperationResult> TestConnectionAsync(string remoteUrl, string? branch)
    {
        return ExecuteWithLockAsync(
            cancellationToken => TestConnectionInternalAsync(remoteUrl, branch, cancellationToken),
            "test-connection");
    }

    private async Task<GitOperationResult> TestConnectionInternalAsync(
        string? candidateUrl,
        string? branch,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(candidateUrl))
        {
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultNotConfigured), GitSyncErrorCode.InvalidConfiguration);
            await LogSyncOperationAsync(failResult, SyncOperationType.TestConnection, startedAt);
            return failResult;
        }

        string remoteUrl = candidateUrl.Trim();
        bool hasToken = !string.IsNullOrWhiteSpace(Settings?.GitAccessToken);
        if (!GitUrlValidator.IsAllowed(remoteUrl, hasToken, out string remoteUrlReason))
        {
            GitOperationResult failResult = GitOperationResult.Fail(
                L(MessageKeys.GitSyncResultInvalidRemoteUrl),
                GitSyncErrorCode.InvalidConfiguration,
                DescribeRefusedUrl(remoteUrl!, hasToken, remoteUrlReason));
            await LogSyncOperationAsync(failResult, SyncOperationType.TestConnection, startedAt);
            return failResult;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            RaiseStatusChanged(L(MessageKeys.GitSyncTestingConnection), SyncPhase.Validating, 50);
            _logger.LogDebug("Testing connection to the remote repository");

            // Test connection with retry logic. Listing the remote references proves the URL and
            // the credentials; the branch is then looked for among them.
            List<string> referenceNames = await ExecuteWithRetryAsync(async () =>
            {
                List<string> names = await Task.Run(
                    () => Repository.ListRemoteReferences(remoteUrl, GetCredentialsHandler())
                        .Select(reference => reference.CanonicalName)
                        .ToList(),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return names;
            }, "connection test", cancellationToken);

            if (!string.IsNullOrWhiteSpace(branch)
                && !referenceNames.Contains(BranchReferencePrefix + branch.Trim(), StringComparer.Ordinal))
            {
                GitOperationResult branchResult = GitOperationResult.Fail(
                    L(MessageKeys.GitSyncResultBranchNotFound),
                    GitSyncErrorCode.BranchNotFound,
                    branch.Trim());
                await LogSyncOperationAsync(branchResult, SyncOperationType.TestConnection, startedAt);
                return branchResult;
            }

            RaiseStatusChanged(L(MessageKeys.GitSyncConnectionSuccess), SyncPhase.Completed, 100);
            _logger.LogInformation("Connection test successful");
            var successResult = GitOperationResult.Ok(L(MessageKeys.GitSyncResultConnected));
            await LogSyncOperationAsync(successResult, SyncOperationType.TestConnection, startedAt);
            return successResult;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LibGit2SharpException ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncConnectionFailed), SyncPhase.Failed);
            _logger.LogWarning(ex, "Failed to connect to the remote repository");
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultConnectFailed), errorCode, ex.Message);
            await LogSyncOperationAsync(failResult, SyncOperationType.TestConnection, startedAt);
            return failResult;
        }
        catch (Exception ex)
        {
            var errorCode = MapExceptionToErrorCode(ex);
            RaiseStatusChanged(L(MessageKeys.GitSyncConnectionFailed), SyncPhase.Failed);
            _logger.LogError(ex, "Connection test failed");
            var failResult = GitOperationResult.Fail(L(MessageKeys.GitSyncResultConnectionTestFailed), errorCode, ex.Message);
            await LogSyncOperationAsync(failResult, SyncOperationType.TestConnection, startedAt);
            return failResult;
        }
    }

    public async Task<GitRepositoryStatus> GetRepositoryStatusAsync()
    {
        var status = new GitRepositoryStatus
        {
            RemoteUrl = Settings?.GitRemoteUrl
        };

        if (!IsConfigured || string.IsNullOrWhiteSpace(Settings?.GitRepositoryPath))
        {
            _logger.LogDebug("Repository not configured, returning empty status");
            return status;
        }

        var localPath = Settings.GitRepositoryPath;

        if (!Repository.IsValid(localPath))
        {
            _logger.LogDebug("Repository at {LocalPath} is not valid, returning empty status", localPath);
            return status;
        }

        try
        {
            await Task.Run(() =>
            {
                using var repo = new Repository(localPath);

                status.IsInitialized = true;
                status.CurrentBranch = repo.Head.FriendlyName;
                status.HasLocalChanges = repo.RetrieveStatus().IsDirty;

                if (repo.Head.Tip != null)
                {
                    status.LastCommitMessage = repo.Head.Tip.MessageShort;
                    status.LastSyncTime = repo.Head.Tip.Author.When.DateTime;
                }

                var trackingBranch = repo.Head.TrackedBranch;
                if (trackingBranch != null)
                {
                    var divergence = repo.ObjectDatabase.CalculateHistoryDivergence(
                        repo.Head.Tip, trackingBranch.Tip);
                    status.CommitsAhead = divergence.AheadBy ?? 0;
                    status.CommitsBehind = divergence.BehindBy ?? 0;
                }
            });

            _logger.LogDebug(
                "Repository status: Branch={Branch}, Ahead={Ahead}, Behind={Behind}, HasChanges={HasChanges}",
                status.CurrentBranch, status.CommitsAhead, status.CommitsBehind, status.HasLocalChanges);
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            // Git operation failed - return partial status without divergence info
            _logger.LogWarning(ex, "Failed to retrieve full repository status, returning partial status");
        }

        return status;
    }

    /// <summary>The most names the sentence about unsynced entries lists.</summary>
    private const int MaxUnsyncedNamesListed = 3;

    /// <summary>
    /// The sentence saying how many entries did not sync, with a few of their names, or
    /// nothing when all did. The log gets the count only.
    /// </summary>
    private List<string> DescribeUnsynced(IReadOnlyList<string> entries)
    {
        List<string> names = entries.Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            return [];
        }

        _logger.LogWarning("{Count} entries did not sync", names.Count);
        string listed = string.Join(", ", names.Take(MaxUnsyncedNamesListed))
            + (names.Count > MaxUnsyncedNamesListed ? ", ..." : string.Empty);
        return [LF(MessageKeys.GitSyncResultEntriesNotSynced, names.Count, listed)];
    }

    /// <summary>What one push attempt ended with: the server's refusal, and whether it took.</summary>
    private sealed record PushOutcome(string? Refusal, bool Received);

    /// <summary>
    /// True when the checked out branch holds commits the remote one is not known to have,
    /// or the remote one does not exist yet.
    /// </summary>
    private static bool HasUnsentCommits(Repository repo, string branch)
    {
        Commit? head = repo.Head.Tip;
        if (head is null)
        {
            return false;
        }

        Commit? remoteTip = repo.Branches["origin/" + branch]?.Tip;
        return remoteTip is null
            || repo.ObjectDatabase.CalculateHistoryDivergence(head, remoteTip).AheadBy != 0;
    }

    /// <summary>
    /// After a merge that conflicted: aborts it (back to <paramref name="preMergeTip"/>, merge
    /// state cleared), then moves the local branch to the remote one.
    /// </summary>
    /// <remarks>
    /// The local commits this drops hold nothing the database does not: every file under the
    /// sync folder is written by the export from the database, which the pull then re-exports
    /// on top of the remote side.
    /// </remarks>
    private static void TakeRemoteAfterConflict(Repository repo, Commit preMergeTip)
    {
        repo.Reset(ResetMode.Hard, preMergeTip);
        Commit remoteTip = repo.Head.TrackedBranch.Tip;
        repo.Reset(ResetMode.Hard, remoteTip);
    }

    /// <summary>
    /// Brings the managed clone back to its last commit: a half-written or half-staged export,
    /// or a merge left half-done, is dropped. Nothing is lost that the database does not hold,
    /// since the export writes the folder from it.
    /// </summary>
    private void RestoreCleanClone(string localPath)
    {
        using Repository repo = new(localPath);

        // A clone of an empty repository has no commit to go back to. Untracked files alone
        // are left for RemoveLeftoversInTheWay, which knows what the pull brings.
        if (repo.Head.Tip is null
            || (repo.Info.CurrentOperation == CurrentOperation.None
                && repo.RetrieveStatus().All(entry => entry.State is FileStatus.NewInWorkdir or FileStatus.Ignored)))
        {
            return;
        }

        _logger.LogWarning("The local clone held unfinished changes; restoring its last commit");
        repo.Reset(ResetMode.Hard, repo.Head.Tip);
    }

    /// <summary>
    /// Removes the untracked files of the folders the export writes that the incoming commit
    /// also has: a stopped export left them, and the pull refuses to write over them. Other
    /// untracked files are kept.
    /// </summary>
    private static void RemoveLeftoversInTheWay(Repository repo, Commit incoming)
    {
        List<string> leftovers = repo.RetrieveStatus(new StatusOptions { RecurseUntrackedDirs = true })
            .Untracked
            .Select(entry => entry.FilePath)
            .Where(path => IsWrittenByTheExport(path) && incoming[path] is not null)
            .ToList();
        foreach (string leftover in leftovers)
        {
            File.Delete(Path.Combine(repo.Info.WorkingDirectory, leftover));
        }
    }

    /// <summary>Whether a path of the sync folder, with git's separators, is one the export writes.</summary>
    private static bool IsWrittenByTheExport(string relativePath)
        => string.Equals(relativePath, JsonSyncService.TombstoneFileName, StringComparison.OrdinalIgnoreCase)
            || ExportedFolders.Any(folder => relativePath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));

    private static readonly string[] ExportedFolders =
    [
        SyncServiceBase.ActionsFolderName,
        SyncServiceBase.BatchesFolderName,
        SyncServiceBase.TemplatesFolderName,
        SyncServiceBase.CategoriesFolderName
    ];

    private static CurrentOperation ReadCurrentOperation(string localPath)
    {
        using Repository repo = new(localPath);
        return repo.Info.CurrentOperation;
    }

    /// <summary>The branch of the settings, trimmed; a blank one means the default.</summary>
    private string ConfiguredBranch => string.IsNullOrWhiteSpace(Settings?.GitBranch)
        ? UserSettings.Default.GitBranch
        : Settings.GitBranch.Trim();

    /// <summary>
    /// Refuses, before anything is fetched or pushed, a local clone that does not belong to the
    /// configured repository and branch, and one that would carry the token over clear HTTP.
    /// Returns null when the sync may go on.
    /// </summary>
    /// <remarks>
    /// The clone is made once and keeps the origin and branch of that day. Nothing is cloned
    /// again or moved here: switching repositories would send the whole library to the new one,
    /// which is the operator's decision.
    /// </remarks>
    private CloneRefusal? CheckManagedClone(string localPath)
    {
        using Repository repo = new(localPath);

        // The stored text, not Remote.Url, which applies the "insteadOf" rewrites.
        string? originUrl = repo.Config.Get<string>(OriginUrlConfigKey)?.Value;
        bool otherUrl = originUrl is not null
            && !IsSameRemoteAddress(originUrl.Trim(), Settings!.GitRemoteUrl!.Trim());

        // A clone of an empty repository has no commit, so no branch of its own yet.
        string checkedOut = repo.Head.FriendlyName;
        bool otherBranch = repo.Head.Tip is not null
            && !string.Equals(checkedOut, ConfiguredBranch, StringComparison.Ordinal);

        if (otherUrl || otherBranch)
        {
            _logger.LogWarning("Sync refused - the local clone does not match the configured repository or branch");
            RaiseStatusChanged(L(MessageKeys.GitSyncResultRepositoryMismatch), SyncPhase.Failed);
            string shownUrl = GitUrlSanitizer.ForDisplay(originUrl, out bool leftOutPart);
            string cutNote = leftOutPart
                ? " " + L(MessageKeys.GitSyncResultRepositoryMismatchAddressCut)
                : string.Empty;
            string Details(string url)
                => LF(MessageKeys.GitSyncResultRepositoryMismatchDetails, localPath, url, checkedOut) + cutNote;

            // The history is kept: it takes the address without the user name.
            return new CloneRefusal(
                GitOperationResult.Fail(
                    L(MessageKeys.GitSyncResultRepositoryMismatch),
                    GitSyncErrorCode.InvalidConfiguration,
                    Details(shownUrl)),
                Details(GitUrlSanitizer.SanitizeForLogging(originUrl)));
        }

        if (string.IsNullOrWhiteSpace(Settings?.GitAccessToken))
        {
            return null;
        }

        Remote? origin = repo.Network.Remotes["origin"];
        foreach (string? url in new[] { origin?.Url, origin?.PushUrl })
        {
            if (IsClearHttp(url) && !GitUrlValidator.IsAllowed(url, hasToken: true, out string reason))
            {
                _logger.LogWarning("Sync refused - the token would be sent over clear HTTP");
                RaiseStatusChanged(L(MessageKeys.GitSyncResultInvalidRemoteUrl), SyncPhase.Failed);
                return new CloneRefusal(
                    GitOperationResult.Fail(
                        L(MessageKeys.GitSyncResultInvalidRemoteUrl),
                        GitSyncErrorCode.InvalidConfiguration,
                        DescribeRefusedUrl(url!, hasToken: true, reason)),
                    RecordedDetails: null);
            }
        }

        return null;
    }

    /// <summary>
    /// True when both texts name one repository. An https address may differ by its user part,
    /// which a settings export leaves out; scheme, host, port, path and query must match, so the
    /// token reaches no other server. Any other address must match exactly: an SSH user name
    /// decides what the path means, and clear HTTP gets no relaxation.
    /// </summary>
    private static bool IsSameRemoteAddress(string originUrl, string configuredUrl)
    {
        if (string.Equals(originUrl, configuredUrl, StringComparison.Ordinal))
        {
            return true;
        }

        return HttpsAddress(originUrl) is { } origin
            && HttpsAddress(configuredUrl) is { } configured
            && string.Equals(WithoutUser(origin), WithoutUser(configured), StringComparison.Ordinal)
            && AddsNothingToUserPart(origin.UserInfo, configured.UserInfo);
    }

    /// <summary>
    /// True when the configured user part is absent, the origin's, or its user name alone. Only
    /// the origin is used to fetch and push, so a new password, token or user name written in
    /// Settings would be silently ignored.
    /// </summary>
    private static bool AddsNothingToUserPart(string originUserPart, string configuredUserPart)
    {
        if (configuredUserPart.Length == 0
            || string.Equals(configuredUserPart, originUserPart, StringComparison.Ordinal))
        {
            return true;
        }

        return !configuredUserPart.Contains(UserPasswordSeparator)
            && originUserPart.StartsWith(configuredUserPart + UserPasswordSeparator, StringComparison.Ordinal);
    }

    private static Uri? HttpsAddress(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : null;

    private static string WithoutUser(Uri uri)
        => uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);

    /// <summary>A refused clone: the result to show, and the details the history takes instead.</summary>
    private sealed record CloneRefusal(GitOperationResult Result, string? RecordedDetails);

    /// <summary>
    /// The validator's reasons are English. The one a working setup can meet, a token and an
    /// http address, has its own localized text.
    /// </summary>
    private string DescribeRefusedUrl(string url, bool hasToken, string reason)
        => hasToken && IsClearHttp(url) ? L(MessageKeys.GitSyncResultClearHttpDetails) : reason;

    private static bool IsClearHttp(string? url)
        => url is not null && url.TrimStart().StartsWith(Uri.UriSchemeHttp + Uri.SchemeDelimiter, StringComparison.OrdinalIgnoreCase);

    private const string OriginUrlConfigKey = "remote.origin.url";

    /// <summary>Separates the user name from the password in the user part of an address.</summary>
    private const char UserPasswordSeparator = ':';

    /// <summary>The prefix of a branch in a remote's reference list.</summary>
    private const string BranchReferencePrefix = "refs/heads/";

    private CredentialsHandler GetCredentialsHandler()
    {
        return (url, usernameFromUrl, types) =>
        {
            // HTTPS with token - most common case
            // SECURITY NOTE: LibGit2Sharp doesn't support SecureString, so we minimize
            // token exposure by not storing intermediate references. The token is retrieved
            // directly from the encrypted settings and passed to LibGit2Sharp.
            // Token is cleared from memory when UsernamePasswordCredentials is disposed.
            var token = Settings?.GitAccessToken;
            if (!string.IsNullOrWhiteSpace(token) && !IsClearHttp(url))
            {
                return new UsernamePasswordCredentials
                {
                    Username = ChooseLogin(usernameFromUrl, Settings?.GitUserName),
                    Password = token
                };
            }

            // If no token configured, use default credentials (will work for public repos or system SSH agent)
            return new DefaultCredentials();
        };
    }

    /// <summary>
    /// The login sent with the token: the one written in the repository URL, else the commit
    /// author name, else the placeholder the token-only servers accept.
    /// </summary>
    internal static string ChooseLogin(string? usernameFromUrl, string? authorName)
        => string.IsNullOrWhiteSpace(usernameFromUrl)
            ? authorName ?? DefaultLogin
            : usernameFromUrl;

    private const string DefaultLogin = "git";

    private Signature GetSignature()
    {
        var name = Settings?.GitUserName ?? "TwinShell User";
        var email = Settings?.GitUserEmail ?? "twinshell@local";
        return new Signature(name, email, DateTimeOffset.Now);
    }

    /// <summary>
    /// Validates a repository path for security
    /// </summary>
    private static bool IsValidRepositoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        // SECURITY: Check for path traversal attempts
        if (path.Contains("..") || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        // Ensure path doesn't contain dangerous characters
        var invalidChars = Path.GetInvalidPathChars();
        if (path.Any(c => invalidChars.Contains(c)))
        {
            return false;
        }

        return true;
    }
}
