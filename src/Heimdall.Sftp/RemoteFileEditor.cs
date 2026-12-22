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
using System.Diagnostics;
using System.Globalization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Renci.SshNet;

namespace Heimdall.Sftp;

/// <summary>
/// Manages remote file editing sessions: downloads a file to a local temp directory,
/// opens it in an external editor, and auto-uploads changes via a
/// <see cref="FileSystemWatcher"/> with debounce protection.
/// </summary>
public sealed class RemoteFileEditor : IDisposable
{
    /// <summary>
    /// Process-wide minimum interval between consecutive auto-uploads for the
    /// same file.
    /// </summary>
    /// <remarks>
    /// This is a process-wide setting applied once at application startup from
    /// AppSettings.SftpUploadDebounceMs (see App.xaml.cs). It is not intended
    /// to change at runtime.
    /// </remarks>
    public static TimeSpan UploadDebounceInterval { get; set; } = TimeSpan.FromSeconds(2);
    internal const long MaxSudoEditFileBytes = 16L * 1024 * 1024;
    private const int CopyBufferBytes = 81920;
    private static readonly TimeSpan UploadDrainTimeout = TimeSpan.FromSeconds(2);

    private readonly IRemoteBrowser _browser;
    private readonly string _editorPath;
    private readonly HostKeyStore _hostKeyStore;
    private readonly IHostKeyVerifier _hostKeyVerifier;
    private readonly ConcurrentDictionary<string, EditSession> _activeSessions = new();
    private long _sessionTransitions;
    private bool _disposed;
    private readonly object _sessionGate = new();

    // Serializes every keeper call and every mark of a staged copy. Taken only after a session was
    // drained and never while _sessionGate is held: a keeper may encrypt a large copy.
    private readonly object _keepGate = new();
    private readonly Dictionary<string, string> _keptEntryIds = new(StringComparer.Ordinal);
    private const int KeptEntryIdLength = 32;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _openingGate = new(1, 1);

    /// <summary>
    /// Raised after an auto-upload attempt. Parameters: remote path, success flag.
    /// </summary>
    public event Action<string, bool>? FileUploaded;

    /// <summary>
    /// Raised when an auto-upload is rejected because the host key changed
    /// after the sudo edit session was opened.
    /// </summary>
    public event Action<HostKeyRotationEvent>? HostKeyRotatedDuringUpload;

    /// <summary>
    /// Raised after a privileged (sudo) auto-upload completes, on BOTH success and failure, carrying
    /// the true remote target and the local edited file path. The App layer subscribes to record an
    /// operations entry. The non-sudo branch never raises this; it is logged via the browser decorator.
    /// </summary>
    public event Action<RemoteEditorSudoSaveCompleted>? SudoSaveCompleted;

    /// <summary>
    /// Raised once per attempt when the server refused an auto-upload for a reason that another
    /// attempt cannot change, carrying the refusal so the application can explain it. Such an
    /// attempt is not retried by the debounce timer, and <see cref="FileUploaded"/> is not raised
    /// for it; the next save of the file tries again.
    /// </summary>
    public event Action<string, Exception>? FileUploadRefused;

    /// <summary>
    /// Raised when the user chose to reload a file that changed on the server: the editor sent
    /// nothing, and the application reopens the file through its normal path. Parameters: remote
    /// path, whether the session saved the file as root.
    /// </summary>
    /// <remarks>
    /// Raised after the upload that asked has returned and released its lock, so the handler may
    /// close this session without waiting on itself.
    /// </remarks>
    public event Action<string, bool>? ReloadRequested;

    /// <summary>
    /// Raised when a session ended while the last save of its file had not reached the server, and
    /// the staged copy was kept on this computer instead of being deleted. Parameter: the file name
    /// only, never a path. Raised from whichever call ended the session, including
    /// <see cref="Dispose"/>, so a handler must be safe to run on that thread.
    /// </summary>
    public event Action<string>? UnsentSaveKept;

    /// <summary>
    /// Raised when a re-open of a file replaced an edit session whose external editor may still be
    /// running: that editor keeps the old staged copy open, its saves are no longer sent to the
    /// server, and the copy stays on this computer. Parameter: the file name only, never a path.
    /// Raised from the thread that ran the re-open, so a handler must be safe to run on it.
    /// </summary>
    public event Action<string>? PreviousCopyStillOpen;

    /// <summary>
    /// Asks the user what to do when a saved file differs on the server from the one that was
    /// opened. With no resolver the answer is <see cref="RemoteEditConflictChoice.Cancel"/>: a
    /// save is never sent over a change nobody was asked about.
    /// </summary>
    /// <remarks>
    /// Assigned by the application after construction. The resolver runs while the file's upload
    /// lock is held, so one question is open per file at a time.
    /// </remarks>
    public Func<RemoteEditConflict, CancellationToken, Task<RemoteEditConflictChoice>>? ConflictResolver { get; set; }

    /// <summary>
    /// Keeps a copy that must outlive its edit session somewhere safer than a plaintext folder.
    /// With none, a copy that is kept stays as a marked plaintext file only.
    /// </summary>
    /// <remarks>
    /// Assigned by the application after construction. It is called outside the registry lock,
    /// one call at a time, and an exception it throws is a failed keep: the plaintext copy stays.
    /// </remarks>
    public IExternalKeptCopyKeeper? KeptCopyKeeper { get; set; }

    /// <summary>
    /// Creates a new <see cref="RemoteFileEditor"/> backed by the given SFTP browser.
    /// </summary>
    /// <param name="browser">Connected SFTP browser used for file transfers.</param>
    /// <param name="hostKeyStore">TOFU host key store for server verification on SSH connections.</param>
    /// <param name="hostKeyVerifier">Verifier used when a host key is unknown or changed.</param>
    /// <param name="editorPath">
    /// Path to the external editor executable (defaults to <c>notepad.exe</c>).
    /// </param>
    public RemoteFileEditor(
        IRemoteBrowser browser,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        string editorPath = "notepad.exe")
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);
        _browser = browser;
        _editorPath = editorPath;
        _hostKeyStore = hostKeyStore;
        _hostKeyVerifier = hostKeyVerifier;
    }

    /// <summary>
    /// Opens a remote file for editing: downloads it locally, launches the
    /// configured editor, and starts watching for changes to auto-upload.
    /// </summary>
    /// <param name="remotePath">Full remote path to the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">
    /// The file is already open for editing in another session.
    /// </exception>
    public Task EditFileAsync(string remotePath, CancellationToken ct = default)
        => RunOpeningAsync(
            token => ReopenAroundAsync(remotePath, previous => EditFileCoreAsync(remotePath, previous, token), token),
            ct);

    private async Task EditFileCoreAsync(string remotePath, EditSession? previous, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        string localPath = CreateTempFilePath(remotePath);
        RemoteFileBaseline baseline;

        try
        {
            // Read before the download: a change that lands between the two reads as a conflict at
            // the first save, and never as a miss.
            baseline = new RemoteFileBaseline(await ReadStampOrNullAsync(remotePath, ct).ConfigureAwait(false));
            await _browser.DownloadFileAsync(remotePath, localPath, ct).ConfigureAwait(false);
        }
        catch
        {
            CleanupTempFile(localPath);
            throw;
        }

        var session = new EditSession
        {
            RemotePath = remotePath,
            LocalPath = localPath,
            IsSudo = false,
            Baseline = baseline,
            LastUploadTime = DateTime.UtcNow
        };

        RegisterAndLaunch(session, previous, ct);
    }

    /// <summary>
    /// Opens a privileged (sudo) remote file for editing. The file is downloaded
    /// through a symlink-refusing held descriptor and streamed back through a
    /// root-owned same-directory temp file followed by an atomic rename.
    /// </summary>
    /// <param name="remotePath">Full remote path to the privileged file.</param>
    /// <param name="sshParams">SSH connection parameters for the sudo SSH session.</param>
    /// <param name="saveAuthorizer">
    /// Asked at every save, before anything is sent as root, whether the save may run as root now.
    /// The consent given when the file was opened is not carried over: the setting is read again.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    public Task EditFileSudoAsync(
        string remotePath,
        SshConnectionParams sshParams,
        Func<CancellationToken, Task<RemoteEditSudoAuthorization>> saveAuthorizer,
        CancellationToken ct = default)
        => RunOpeningAsync(
            token => ReopenAroundAsync(
                remotePath,
                previous => EditFileSudoCoreAsync(remotePath, sshParams, saveAuthorizer, previous, token),
                token),
            ct);

    private async Task EditFileSudoCoreAsync(
        string remotePath,
        SshConnectionParams sshParams,
        Func<CancellationToken, Task<RemoteEditSudoAuthorization>> saveAuthorizer,
        EditSession? previous,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentNullException.ThrowIfNull(sshParams);
        ArgumentNullException.ThrowIfNull(saveAuthorizer);

        string localPath = CreateTempFilePath(remotePath);

        PinnedFingerprintVerifier pinnedVerifier;
        RemoteFileBaseline baseline;

        try
        {
            pinnedVerifier = await SshConnectionFactory.ResolveHostKeyAsync(
                    sshParams,
                    _hostKeyStore,
                    _hostKeyVerifier,
                    ct)
                .ConfigureAwait(false);

            // Download with sudo via SSH command
            using var sshClient = SshConnectionFactory.CreateSshClient(sshParams);

            SshConnectionFactory.AttachPinnedHostKeyVerification(
                sshClient,
                sshParams,
                pinnedVerifier);

            // The handshake observes the token here; the blocking Connect could not be
            // interrupted at all, whatever the wrapper checked before calling it.
            await SshConnectionFactory.ConnectWithCancellationAsync(sshClient, ct).ConfigureAwait(false);

            try
            {
                // Every command below is written for the login shell: a fish one is refused first.
                await EnsureLoginShellSupportedAsync(sshClient, ct).ConfigureAwait(false);

                // Read before the read body, on the same connection: a change that lands between
                // the two reads as a conflict at the first save, and never as a miss.
                PrivilegedCommandResult statResult = await PrivilegedFileTransfer.ExecuteCommandAsync(
                        sshClient,
                        PrivilegedFileCommands.BuildNoFollowStatBody(remotePath),
                        sshParams.Password,
                        ct)
                    .ConfigureAwait(false);
                ThrowIfSudoRefusedThePasswordAtOpen(statResult);
                RemoteFileStamp? openedStamp = null;
                if (statResult.ExitStatus == 0
                    && PrivilegedFileCommands.TryParseStamp(statResult.Result, out RemoteFileStamp parsedStamp))
                {
                    openedStamp = parsedStamp;
                }

                baseline = new RemoteFileBaseline(openedStamp);

                string readBody = PrivilegedFileCommands.BuildNoFollowBase64ReadBody(
                    remotePath,
                    MaxSudoEditFileBytes);
                PrivilegedCommandResult downloadResult = await PrivilegedFileTransfer.ExecuteCommandAsync(
                        sshClient,
                        readBody,
                        sshParams.Password,
                        ct)
                    .ConfigureAwait(false);

                if (downloadResult.ExitStatus == PrivilegedFileCommands.FileTooLargeExitStatus
                    && TryParseSudoFileSize(downloadResult.Result, out long remoteSize))
                {
                    EnsureSudoEditFileSizeWithinLimit(remotePath, remoteSize);
                }

                if (downloadResult.ExitStatus != 0)
                {
                    EntryRefusalReason? refusal = PrivilegedFileCommands.ParseTransferRefusal(
                        downloadResult.Error,
                        downloadResult.ExitStatus);
                    if (refusal is not null)
                    {
                        throw new PrivilegedTransferRefusedException(refusal.Value, remotePath);
                    }

                    throw SudoReadFailed(downloadResult);
                }

                await WriteBase64DecodedFileAsync(
                    localPath,
                    downloadResult.Result,
                    ct).ConfigureAwait(false);
            }
            finally
            {
                sshClient.Disconnect();
            }
        }
        catch
        {
            CleanupTempFile(localPath);
            throw;
        }

        var session = new EditSession
        {
            RemotePath = remotePath,
            LocalPath = localPath,
            IsSudo = true,
            SshParams = sshParams,
            Verifier = pinnedVerifier,
            SudoAuthorizer = saveAuthorizer,
            Baseline = baseline,
            LastUploadTime = DateTime.UtcNow
        };

        RegisterAndLaunch(session, previous, ct);
    }

    /// <summary>
    /// Runs one open of a file. The previous session for the file stays registered, with its staged
    /// copy, until the new one is downloaded and launched: a failed re-open must cost the user
    /// nothing.
    /// </summary>
    private async Task ReopenAroundAsync(string remotePath, Func<EditSession?, Task> open, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        EditSession? previous = await BeginReopenAsync(remotePath, ct).ConfigureAwait(false);
        try
        {
            await open(previous).ConfigureAwait(false);
        }
        catch
        {
            AbortReopen(previous);
            throw;
        }
    }

    /// <summary>
    /// Finds the session being replaced, if any, and pauses it: its watcher stops and an upload in
    /// flight is awaited. Non-sudo SFTP writes are not atomic, so a download started while one runs
    /// would read a torn file.
    /// </summary>
    private async Task<EditSession?> BeginReopenAsync(string remotePath, CancellationToken ct)
    {
        if (!_activeSessions.TryGetValue(remotePath, out EditSession? previous))
        {
            return null;
        }

        previous.Pause();
        try
        {
            // An upload that passed the pause check just before it took effect may not be tracked
            // yet: the semaphore it holds is the barrier. Once taken and given back, any upload
            // that starts later sees the pause and stands down.
            try
            {
                await previous.UploadSemaphore.WaitAsync(ct).ConfigureAwait(false);
                previous.UploadSemaphore.Release();
            }
            catch (ObjectDisposedException)
            {
                // The session was closed meanwhile: there is nothing left to wait for.
            }

            Task? upload;
            while ((upload = previous.CurrentUpload) is { IsCompleted: false })
            {
                try
                {
                    await upload.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // The upload handles and reports its own failure; only the wait matters here.
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"RemoteFileEditor re-open wait observed a fault ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
                }
            }
        }
        catch
        {
            AbortReopen(previous);
            throw;
        }

        return previous;
    }

    /// <summary>
    /// Gives a session paused for a re-open back its watcher after the re-open failed. A save made
    /// meanwhile raised no event: it is picked up by arming the debounce timer.
    /// </summary>
    private void AbortReopen(EditSession? previous)
    {
        if (previous is null)
        {
            return;
        }

        // A session closed while the re-open ran is gone and released: it is not given back.
        bool stillRegistered;
        lock (_sessionGate)
        {
            stillRegistered = _activeSessions.TryGetValue(previous.RemotePath, out EditSession? current)
                && ReferenceEquals(current, previous);
        }

        if (!stillRegistered)
        {
            return;
        }

        previous.Resume();
        if (previous.HasUnsentSave())
        {
            ArmDebounceTimer(previous);
        }
    }

    private async Task RunOpeningAsync(Func<CancellationToken, Task> open, CancellationToken ct)
    {
        CancellationTokenSource linked;
        lock (_sessionGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
        }

        using (linked)
        {
            await _openingGate.WaitAsync(linked.Token).ConfigureAwait(false);
            try { await open(linked.Token).ConfigureAwait(false); }
            finally { _openingGate.Release(); }
        }
    }

    private void RegisterAndLaunch(EditSession session, EditSession? previous, CancellationToken ct)
    {
        bool replaced = false;
        lock (_sessionGate)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, this);

                // The paused session may have been closed during the download: then this is a normal
                // open, and the editor is never started for a swap that cannot happen.
                bool previousStillRegistered = previous is not null
                    && _activeSessions.TryGetValue(session.RemotePath, out EditSession? current)
                    && ReferenceEquals(current, previous);
                bool registered = !previousStillRegistered;
                if (registered)
                {
                    if (!_activeSessions.TryAdd(session.RemotePath, session))
                    {
                        throw new InvalidOperationException("The remote file is already being edited.");
                    }

                    Interlocked.Increment(ref _sessionTransitions);
                }

                // What the server was given: the copy as downloaded. Read before the watcher starts,
                // so an untouched copy is never taken for an unsent save.
                session.LastSentLocalCopy = session.ReadLocalCopyStamp();
                StartWatcher(session);
                AttachEditor(session, registered);

                if (!registered)
                {
                    // The editor started: only now does the new session take the place of the old one,
                    // in one step, so the registry never holds no session for the file.
                    if (!_activeSessions.TryUpdate(session.RemotePath, session, previous!))
                    {
                        throw new InvalidOperationException("The remote file is already being edited.");
                    }

                    Interlocked.Increment(ref _sessionTransitions);
                    replaced = true;
                }
            }
            catch
            {
                if (_activeSessions.TryRemove(new KeyValuePair<string, EditSession>(session.RemotePath, session)))
                {
                    Interlocked.Increment(ref _sessionTransitions);
                }

                // AttachEditor already drains an unsuccessful launch. Dispose is idempotent below.
                DrainSession(session);
                CleanupTempFile(session.LocalPath);
                throw;
            }
        }

        // Outside the lock: the drain waits for an upload, up to its timeout. The new session is
        // live and registered by now: a failure of the release is logged, never reported as a
        // failed open.
        if (replaced)
        {
            // Read before the release: the drain disposes the process object.
            bool previousEditorRunning = previous!.IsEditorRunning;
            string previousFileName = Path.GetFileName(previous.RemotePath);
            try
            {
                ReleaseSession(previous);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"RemoteFileEditor release of the replaced session failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            }

            if (previousEditorRunning)
            {
                NotifyPreviousCopyStillOpen(previousFileName);
            }
        }
    }

    /// <summary>
    /// Closes an active edit session, stopping the file watcher and cleaning up
    /// the temporary local file.
    /// </summary>
    /// <param name="remotePath">Remote path of the file being edited.</param>
    public void CloseEdit(string remotePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        EditSession? session;
        lock (_sessionGate)
        {
            _activeSessions.TryRemove(remotePath, out session);
        }
        if (session is not null)
        {
            ReleaseSession(session);
        }
    }

    /// <summary>Returns the list of remote paths currently open for editing.</summary>
    public IReadOnlyList<string> GetActiveEdits()
    {
        return _activeSessions.Keys.ToList();
    }

    /// <summary>
    /// A counter that only ever increases, moved every time an edit session opens or closes.
    /// The pane's close guard folds it into its change stamp, so a consent given while no file
    /// was open outside cannot be spent on a close that happens after one was opened.
    /// </summary>
    public long EditSessionTransitions => Interlocked.Read(ref _sessionTransitions);

    /// <summary>
    /// Whether a session of this instance holds a save that has not reached the server. The pane's
    /// close guard asks it to say so before the pane is closed.
    /// </summary>
    public bool HasUnsentSaves
    {
        get
        {
            foreach (EditSession session in _activeSessions.Values)
            {
                if (session.HasUnsentSave())
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The editor executable this instance launches, as configured.</summary>
    internal string EditorPath => _editorPath;

    internal IReadOnlyDictionary<string, EditSession> ActiveSessionsForTesting => _activeSessions;

    internal bool AddSessionForTesting(EditSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return _activeSessions.TryAdd(session.RemotePath, session);
    }

    internal void TriggerOnFileChangedForTesting(EditSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        OnFileChanged(session);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        EditSession[] sessions;
        lock (_sessionGate)
        {
            if (_disposed) return;
            _disposed = true;
            sessions = _activeSessions.Values.ToArray();
            _activeSessions.Clear();
        }
        // Cancellation callbacks run outside the registration lock.
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
        foreach (EditSession session in sessions)
        {
            ReleaseSession(session);
        }
    }

    // ------------------------------------------------------------------
    // Private helpers
    // ------------------------------------------------------------------

    private static string CreateTempFilePath(string remotePath)
    {
        // The remote path still drives the upload: only the staged copy's name is cleaned, so a
        // colon cannot open an alternate data stream and a device name cannot open a device.
        string fileName = Heimdall.Core.Utilities.LocalFileNameSafety.Sanitize(Path.GetFileName(remotePath));

        // The one factory both editors use: the root is defined once, and the restrictive ACL is
        // applied there, so a root-owned file read through sudo is never staged in a directory
        // every account can read.
        string tempDir = Heimdall.Core.Utilities.EditorTempPaths.CreateWorkingDirectory();
        return Path.Combine(tempDir, fileName);
    }

    /// <summary>
    /// Unregisters a session: stops its watcher and drains its upload, then removes the staged
    /// copy unless the external editor still has it open.
    /// </summary>
    /// <remarks>
    /// Deleting the file under a running editor turned the user's next Ctrl+S into a file that
    /// nothing watched: the save landed on disk and never reached the server. A copy left behind
    /// is removed by the startup sweeper once it is old enough.
    /// </remarks>
    private void ReleaseSession(EditSession session)
    {
        Interlocked.Increment(ref _sessionTransitions);

        // Both read before the drain, which disposes the process object.
        bool mayStillRun = session.IsEditorRunning || session.EditorMayOutliveProcess;
        DrainSession(session);

        // Right after the drain and before HasUnsentSave: the stamp a later watch compares against
        // is the copy this release judges. Read any later, a save made in between would be taken
        // for the baseline and never kept.
        LocalCopyStamp? releasedStamp = session.ReadLocalCopyStamp();

        // After the drain, so an upload that finished or was cancelled by it is judged by what it
        // left. This, not the editor process, is the protection of the user's last save:
        // IsEditorRunning is unreliable for a launcher that exits at once (the notepad stub,
        // code.cmd, a Notepad++ instance that hands the file to a running one).
        if (session.HasUnsentSave())
        {
            KeepUnsentCopy(session, mayStillRun, releasedStamp);
            return;
        }

        if (mayStillRun)
        {
            KeepOpenCopy(session, releasedStamp);
            return;
        }

        CleanupTempFile(session.LocalPath);
    }

    /// <summary>
    /// Leaves the staged copy of a session whose editor may still hold it open, marked so the
    /// sweeper holds it for the longer retention: a later save in that editor is not swept.
    /// </summary>
    /// <remarks>
    /// Nothing is stored and nobody is told at release: the copy holds nothing the server lacks. The
    /// copy is then handed to the keeper to be watched, so a later save in the editor is kept.
    /// </remarks>
    private void KeepOpenCopy(EditSession session, LocalCopyStamp? releasedStamp)
    {
        string? identity = TryComputeIdentity(KeptCopyKeeper, session.RemotePath);
        bool marked;
        lock (_keepGate)
        {
            marked = Heimdall.Core.Utilities.EditorTempPaths.TryMarkKept(
                Path.GetDirectoryName(session.LocalPath),
                identity);
        }

        Heimdall.Core.Logging.FileLogger.Info(
            $"RemoteFileEditor left the staged copy in place: the external editor may still hold it (sudo: {session.IsSudo}, marked: {marked}).");

        TryWatch(session, releasedStamp);
    }

    /// <summary>
    /// Hands a released copy whose editor may still save it to the keeper, which watches it for the
    /// life of the application. Never throws: a watch that cannot start must not fail a close.
    /// </summary>
    /// <param name="session">The released session.</param>
    /// <param name="releasedStamp">The stamp of the copy at release, or null when it could not be read.</param>
    private void TryWatch(EditSession session, LocalCopyStamp? releasedStamp)
    {
        IExternalKeptCopyKeeper? keeper = KeptCopyKeeper;
        if (keeper is null || releasedStamp is not { } stamp)
        {
            return;
        }

        try
        {
            keeper.WatchReleased(new ReleasedExternalCopy(
                session.LocalPath,
                session.RemotePath,
                session.IsSudo,
                stamp.Length,
                stamp.LastWriteTimeUtc));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor could not watch a released copy ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
        }
    }

    /// <summary>
    /// Whether a path names an editor that hands the file to another process and exits at once, or
    /// to a window that outlives the process it started: its process says nothing about whether the
    /// file is still open.
    /// </summary>
    /// <param name="path">The resolved editor executable path.</param>
    internal static bool IsHandOffLauncher(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fileName = Path.GetFileName(path.Trim());
        if (HandOffEditors.Contains(fileName))
        {
            return true;
        }

        string extension = Path.GetExtension(fileName);
        return string.Equals(extension, ".cmd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".bat", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> HandOffEditors = new(StringComparer.OrdinalIgnoreCase)
    {
        "notepad.exe",
        "notepad++.exe",
        "code.exe",
        "code-insiders.exe",
        "subl.exe",
    };

    private static string? TryComputeIdentity(IExternalKeptCopyKeeper? keeper, string remotePath)
    {
        if (keeper is null)
        {
            return null;
        }

        try
        {
            return keeper.ComputeIdentity(remotePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor kept copy identity failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return null;
        }
    }

    private static ExternalKeptCopyResult TryKeep(IExternalKeptCopyKeeper keeper, ExternalKeptCopyRequest request)
    {
        try
        {
            return keeper.Keep(request) ?? new ExternalKeptCopyResult(ExternalKeptCopyStatus.Failed, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor kept copy store failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return new ExternalKeptCopyResult(ExternalKeptCopyStatus.Failed, null);
        }
    }

    private static bool IsValidKeptEntryId(string? id)
        => id is not null
            && id.Length == KeptEntryIdLength
            && id.All(static c => c is >= '0' and <= '9' || c is >= 'a' and <= 'f');

    /// <summary>
    /// Marks the staged copy and hands it to the keeper. Returns the keeper's answer, with the id
    /// it gave recorded for the next keep of the same remote file. Call with _keepGate held.
    /// </summary>
    private ExternalKeptCopyResult MarkAndKeep(
        EditSession session,
        IExternalKeptCopyKeeper keeper,
        bool mayStillRun,
        ExternalKeepTrigger trigger,
        out bool marked)
    {
        string? identity = TryComputeIdentity(keeper, session.RemotePath);
        marked = Heimdall.Core.Utilities.EditorTempPaths.TryMarkKept(
            Path.GetDirectoryName(session.LocalPath),
            identity);

        _keptEntryIds.TryGetValue(session.RemotePath, out string? replaceId);
        ExternalKeptCopyResult result = TryKeep(
            keeper,
            new ExternalKeptCopyRequest(
                session.LocalPath,
                session.RemotePath,
                session.IsSudo,
                replaceId,
                mayStillRun,
                trigger));

        if (result.Status == ExternalKeptCopyStatus.Stored && IsValidKeptEntryId(result.EntryId))
        {
            _keptEntryIds[session.RemotePath] = result.EntryId!;
        }

        return result;
    }

    /// <summary>
    /// Removes a plaintext copy that is stored: the file, then its marker, then its folder. The
    /// order leaves, after a crash, a marked copy or an empty marked folder, never an unmarked copy.
    /// </summary>
    /// <returns>True when the file is gone.</returns>
    private static bool TryRemoveStoredPlaintext(string localPath)
    {
        string? directory = Path.GetDirectoryName(localPath);
        try
        {
            File.Delete(localPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor could not remove a stored staged copy ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return false;
        }

        if (directory is not null && Heimdall.Core.Utilities.EditorTempPaths.TryUnmark(directory))
        {
            try
            {
                Directory.Delete(directory, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"RemoteFileEditor could not remove the folder of a stored staged copy ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            }
        }

        return true;
    }

    /// <summary>
    /// Stores the copy of every live session whose last save the server has not got, without
    /// ending any session: the files stay, the sessions stay registered and watched, and nothing is
    /// deleted. For the moment the application learns that the window is going away.
    /// </summary>
    /// <returns>The number of copies stored.</returns>
    /// <remarks>Never throws. With no keeper it does nothing.</remarks>
    public int PreserveUnsentNow()
    {
        IExternalKeptCopyKeeper? keeper = KeptCopyKeeper;
        if (keeper is null)
        {
            return 0;
        }

        EditSession[] sessions;
        lock (_sessionGate)
        {
            sessions = _activeSessions.Values.ToArray();
        }

        int stored = 0;
        foreach (EditSession session in sessions)
        {
            try
            {
                lock (_keepGate)
                {
                    // Judged inside the gate: a release that drained the session meanwhile is
                    // waiting for it, and keeps or deletes the file only afterwards.
                    if (session.IsReleased || !session.HasUnsentSave())
                    {
                        continue;
                    }

                    bool mayStillRun = session.IsEditorRunning || session.EditorMayOutliveProcess;
                    ExternalKeptCopyResult result = MarkAndKeep(
                        session, keeper, mayStillRun, ExternalKeepTrigger.SessionEnding, out bool marked);
                    if (result.Status == ExternalKeptCopyStatus.Stored)
                    {
                        stored++;
                    }

                    Heimdall.Core.Logging.FileLogger.Info(
                        $"RemoteFileEditor preserved a save that was not sent (sudo: {session.IsSudo}, marked: {marked}, status: {result.Status}).");
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"RemoteFileEditor preserve failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            }
        }

        return stored;
    }

    /// <summary>Tells the application that the editor of a replaced session may still hold its copy open.</summary>
    private void NotifyPreviousCopyStillOpen(string fileName)
    {
        try
        {
            PreviousCopyStillOpen?.Invoke(fileName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor previous copy notice failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
        }
    }

    /// <summary>
    /// Keeps the staged copy of a save that never reached the server, marks its directory so the
    /// sweeper holds it for the longer retention, and tells the application.
    /// </summary>
    /// <remarks>
    /// Sudo-staged copies are kept the same way: the directory is restricted to the current user,
    /// Administrators and SYSTEM. Logs carry no path and no file name.
    /// </remarks>
    private void KeepUnsentCopy(EditSession session, bool mayStillRun, LocalCopyStamp? releasedStamp)
    {
        bool watchAfter = false;
        IExternalKeptCopyKeeper? keeper = KeptCopyKeeper;
        if (keeper is null)
        {
            bool markedLegacy;
            lock (_keepGate)
            {
                markedLegacy = Heimdall.Core.Utilities.EditorTempPaths.TryMarkKept(Path.GetDirectoryName(session.LocalPath));
            }

            Heimdall.Core.Logging.FileLogger.Info(
                $"RemoteFileEditor kept the staged copy of a save that was not sent (sudo: {session.IsSudo}, marked: {markedLegacy}).");
        }
        else
        {
            lock (_keepGate)
            {
                ExternalKeptCopyResult result = MarkAndKeep(
                    session, keeper, mayStillRun, ExternalKeepTrigger.Released, out bool marked);
                bool plaintextRemoved = result.Status == ExternalKeptCopyStatus.Stored
                    && !mayStillRun
                    && TryRemoveStoredPlaintext(session.LocalPath);
                Heimdall.Core.Logging.FileLogger.Info(
                    $"RemoteFileEditor kept a save that was not sent (sudo: {session.IsSudo}, marked: {marked}, status: {result.Status}, mayStillRun: {mayStillRun}, plaintextRemoved: {plaintextRemoved}).");

                // A copy too large for the store stays in plaintext and a watch could never store
                // a later save of it either.
                watchAfter = mayStillRun && result.Status != ExternalKeptCopyStatus.TooLarge;
            }
        }

        if (watchAfter)
        {
            TryWatch(session, releasedStamp);
        }

        try
        {
            UnsentSaveKept?.Invoke(Path.GetFileName(session.RemotePath));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor unsent save notice failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
        }
    }

    /// <summary>
    /// Starts the external editor on a registered session, and unregisters the session when the
    /// editor cannot be started.
    /// </summary>
    private void AttachEditor(EditSession session, bool registered)
    {
        try
        {
            session.EditorProcess = LaunchEditor(_editorPath, session.LocalPath);

            // After a successful launch only: a session whose editor never started has no editor
            // that could outlive anything.
            session.EditorMayOutliveProcess = IsHandOffLauncher(ResolveEditorPath(_editorPath));
        }
        catch (ExternalEditorLaunchException)
        {
            // Registered and watching before the editor failed to start: a session with no editor
            // would otherwise watch, for the life of the pane, a file nobody edits. A session that
            // replaces another is not registered yet: the one in the registry is not this one.
            if (registered
                && _activeSessions.TryRemove(new KeyValuePair<string, EditSession>(session.RemotePath, session)))
            {
                Interlocked.Increment(ref _sessionTransitions);
                DrainSession(session);
                CleanupTempFile(session.LocalPath);
            }

            throw;
        }
    }

    /// <summary>
    /// Copies the local copy for one send and returns the stamp of what was copied. The source is
    /// opened without write sharing, so a file that is still being written fails here with the
    /// sharing violation and the save is retried.
    /// </summary>
    private static async Task<LocalCopyStamp> CopyForSendAsync(
        string sourcePath,
        string copyPath,
        CancellationToken ct)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: CopyBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        // From the handle that is read, so the stamp cannot describe another content.
        LocalCopyStamp stamp = new(source.Length, File.GetLastWriteTimeUtc(source.SafeFileHandle));

        await using var copy = new FileStream(
            copyPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: CopyBufferBytes,
            FileOptions.Asynchronous);
        await source.CopyToAsync(copy, ct).ConfigureAwait(false);
        return stamp;
    }

    private static void CleanupTempFile(string localPath)
    {
        try
        {
            if (File.Exists(localPath))
            {
                File.Delete(localPath);
            }

            string? dir = Path.GetDirectoryName(localPath);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: false);
            }
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor temp cleanup failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
        }
    }

    private void StartWatcher(EditSession session)
    {
        string? directory = Path.GetDirectoryName(session.LocalPath);
        string fileName = Path.GetFileName(session.LocalPath);

        if (directory is null)
        {
            return;
        }

        var watcher = new FileSystemWatcher(directory, fileName)
        {
            // Atomic-save editors (VS Code, Notepad++, Sublime) write to a temp file
            // then rename, so we need FileName and Size in addition to LastWrite.
            NotifyFilter = NotifyFilters.LastWrite
                          | NotifyFilters.FileName
                          | NotifyFilters.Size
        };

        watcher.Changed += (_, _) => OnFileChanged(session);
        watcher.Created += (_, _) => OnFileChanged(session);
        watcher.Renamed += (_, _) => OnFileChanged(session);

        session.Watcher = watcher;
        session.DebounceTimer = new System.Threading.Timer(
            _ => OnFileChanged(session),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        watcher.EnableRaisingEvents = true;
    }

    private void OnFileChanged(EditSession session)
    {
        // A released session is gone: its editor may still be saving the old copy, and none of
        // those saves is sent.
        if (session.IsReleased || session.IsPaused)
        {
            return;
        }

        CancellationToken ct;
        try
        {
            ct = session.UploadCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        Task upload = OnFileChangedAsync(session, ct);
        session.TrackUploadIfReplaceable(upload);

        _ = upload.ContinueWith(
            static task =>
            {
                if (task.Exception is { } exception)
                {
                    Exception fault = exception.GetBaseException();
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"RemoteFileEditor auto-upload task faulted unexpectedly ({fault.GetType().Name}, HResult 0x{fault.HResult:X8}).");
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private enum SaveOutcome
    {
        /// <summary>The local copy was sent and the remote stamp was read again.</summary>
        Uploaded,

        /// <summary>The user answered Cancel: nothing was sent and the local copy is left alone.</summary>
        Cancelled,

        /// <summary>The user answered Reload: nothing was sent and the application reopens the file.</summary>
        Reload,
    }

    private async Task OnFileChangedAsync(EditSession session, CancellationToken ct)
    {
        var enteredSemaphore = false;
        if (session.IsReleased)
        {
            return;
        }

        session.IsRetryArmed = false;

        // A save the user already answered with Cancel is not asked again until the file is saved
        // again: the watcher raises several events for one save, and the timer would ask on each.
        if (session.IsLocalCopySuppressed())
        {
            return;
        }

        if (!session.ShouldUpload)
        {
            // The editor raises several events for one save: the ones that arrive after it was
            // sent would arm a retry that sends the same content again. A null stamp never
            // matches: a copy that cannot be read is still retried.
            if (session.LastSentLocalCopy is { } sent && session.ReadLocalCopyStamp() == sent)
            {
                return;
            }

            ArmDebounceTimer(session);
            return;
        }

        bool success;
        Exception? refusal = null;
        SaveOutcome outcome = SaveOutcome.Uploaded;
        string? snapshotPath = null;
        try
        {
            // Serialize uploads per file - prevents concurrent saves from overlapping. The question
            // of a conflict is asked inside this lock, so one is open per file at a time.
            if (!await session.UploadSemaphore.WaitAsync(0, ct).ConfigureAwait(false))
            {
                ArmDebounceTimer(session);
                return; // Another upload is in progress, skip (debounce will catch the next one)
            }

            enteredSemaphore = true;
            ct.ThrowIfCancellationRequested();

            // Paused after the check in OnFileChanged: the re-open owns the file now, and what was
            // saved is picked up again if that re-open fails.
            if (session.IsPaused || session.IsReleased)
            {
                return;
            }

            // Read before anything is asked or sent: this is the content the user's answer covers.
            // A copy of it is what gets sent, so the editor can save again while the send runs.
            LocalCopyStamp? attempted;
            if (File.Exists(session.LocalPath))
            {
                snapshotPath = Path.Combine(
                    Heimdall.Core.Utilities.EditorTempPaths.CreateWorkingDirectory(),
                    Path.GetFileName(session.LocalPath));
                attempted = await CopyForSendAsync(session.LocalPath, snapshotPath, ct).ConfigureAwait(false);
                session.SendPath = snapshotPath;
            }
            else
            {
                attempted = session.ReadLocalCopyStamp();
            }

            outcome = session.IsSudo && session.SshParams is not null
                ? await SaveSudoAsync(session, attempted, ct).ConfigureAwait(false)
                : await SaveDirectAsync(session, attempted, ct).ConfigureAwait(false);

            if (outcome == SaveOutcome.Uploaded)
            {
                session.LastUploadTime = DateTime.UtcNow;
                session.AcknowledgeLocalCopy(attempted);
            }
            else if (outcome == SaveOutcome.Reload)
            {
                // The user chose to reopen the file from the server: this copy is answered for, and
                // a close that follows has nothing unsent to keep.
                session.AcknowledgeLocalCopy(attempted);
            }

            success = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || session.IsReleased)
        {
            // A released session reports nothing: its copy was handed back to its editor, and
            // there is nobody left to tell that a save did not go.
            if (session.IsReleased)
            {
                return;
            }

            Heimdall.Core.Logging.FileLogger.Info("RemoteFileEditor auto-upload cancelled.");
            FileUploaded?.Invoke(session.RemotePath, false);
            return;
        }
        catch (Heimdall.Ssh.HostKeyRejectedException ex)
        {
            // A host key change between the open-edit step and the upload step
            // is a security event, not a benign upload failure.
            Heimdall.Core.Logging.FileLogger.Error(
                "RemoteFileEditor: host key rejected during upload. Upload aborted.");
            HostKeyRotatedDuringUpload?.Invoke(new HostKeyRotationEvent(
                session.RemotePath,
                ex.PresentedFingerprint,
                ex.StoredFingerprint,
                ex.Host,
                ex.Port));
            FileUploaded?.Invoke(session.RemotePath, false);
            return;
        }
        catch (Exception ex) when (IsDeterministicRefusal(ex))
        {
            // Retrying cannot change this answer: re-arming used to re-attempt it every debounce
            // interval for as long as the file stayed open, each time with the same generic
            // failure. It is reported once, with its reason, and the next save tries again.
            success = false;
            refusal = ex;
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor auto-upload refused ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}); "
                + "not retrying until the next save.");
        }
        catch (Exception ex)
        {
            success = false;
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor auto-upload failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            ArmDebounceTimer(session);
        }
        finally
        {
            if (enteredSemaphore)
            {
                // Before the lock is given back: the next send sets its own.
                session.SendPath = null;
                if (snapshotPath is not null)
                {
                    CleanupTempFile(snapshotPath);
                }

                try
                {
                    session.UploadSemaphore.Release();
                }
                catch (ObjectDisposedException)
                {
                    // The session may have been closed while a non-cancellable
                    // upload API was still unwinding.
                }
            }
        }

        if (refusal is not null)
        {
            FileUploadRefused?.Invoke(session.RemotePath, refusal);
            return;
        }

        switch (outcome)
        {
            case SaveOutcome.Cancelled:
                return;
            case SaveOutcome.Reload:
                ReloadRequested?.Invoke(session.RemotePath, session.IsSudo);
                return;
        }

        FileUploaded?.Invoke(session.RemotePath, success);
    }

    /// <summary>Saves a session that writes as root: authorize, check the file, write, read its stamp again.</summary>
    private async Task<SaveOutcome> SaveSudoAsync(EditSession session, LocalCopyStamp? attempted, CancellationToken ct)
    {
        // Before any connection: the setting is read again, whatever was agreed when the file opened.
        await AuthorizeSudoSaveAsync(session, ct).ConfigureAwait(false);

        RemoteFileStamp? stamp;
        try
        {
            stamp = await UploadSudoAndReportAsync(session, checkStamp: session.Baseline is not null, ct)
                .ConfigureAwait(false);
        }
        catch (RemoteFileChangedException)
        {
            switch (await ResolveConflictAsync(session, ct).ConfigureAwait(false))
            {
                case RemoteEditConflictChoice.Overwrite:
                    stamp = await UploadSudoAndReportAsync(session, checkStamp: false, ct).ConfigureAwait(false);
                    break;
                case RemoteEditConflictChoice.Reload:
                    return SaveOutcome.Reload;
                default:
                    session.SuppressLocalCopy(attempted, ArmDebounceTimer);
                    return SaveOutcome.Cancelled;
            }
        }

        session.RecordUploaded(stamp);
        return SaveOutcome.Uploaded;
    }

    /// <summary>Saves a session that writes through the browser: stat, ask on a change, write, stat again.</summary>
    private async Task<SaveOutcome> SaveDirectAsync(EditSession session, LocalCopyStamp? attempted, CancellationToken ct)
    {
        if (session.Baseline is not null)
        {
            RemoteFileStamp? current = await ReadStampAsync(session.RemotePath, ct).ConfigureAwait(false);
            if (RemoteFileConflictCheck.IsConflict(session.Baseline, current))
            {
                switch (await ResolveConflictAsync(session, ct).ConfigureAwait(false))
                {
                    case RemoteEditConflictChoice.Overwrite:
                        break;
                    case RemoteEditConflictChoice.Reload:
                        return SaveOutcome.Reload;
                    default:
                        session.SuppressLocalCopy(attempted, ArmDebounceTimer);
                        return SaveOutcome.Cancelled;
                }
            }
        }

        if (session.SendPath is { } copy && _browser is IRemoteCopyUpload copyUpload)
        {
            await copyUpload.UploadCopyAsync(copy, session.LocalPath, session.RemotePath, ct)
                .ConfigureAwait(false);
        }
        else
        {
            await _browser.UploadFileAsync(
                session.SendPath ?? session.LocalPath,
                session.RemotePath,
                ct).ConfigureAwait(false);
        }

        // Read again, never derived from the local file: the server dates the overwritten file with
        // its own write time, so a stamp computed here would call our own save a change at the next
        // one.
        RemoteFileStamp? written = session.Baseline is not null
            ? await ReadStampOrNullAsync(session.RemotePath, ct).ConfigureAwait(false)
            : null;
        session.RecordUploaded(written);
        return SaveOutcome.Uploaded;
    }

    private static async Task AuthorizeSudoSaveAsync(EditSession session, CancellationToken ct)
    {
        Func<CancellationToken, Task<RemoteEditSudoAuthorization>>? authorizer = session.SudoAuthorizer;
        RemoteEditSudoAuthorization authorization = authorizer is null
            ? RemoteEditSudoAuthorization.Declined
            : await authorizer(ct).ConfigureAwait(false);

        if (authorization != RemoteEditSudoAuthorization.Allowed)
        {
            throw new RemoteEditSudoNotAuthorizedException(authorization);
        }
    }

    /// <summary>
    /// Runs the privileged write and signals its outcome. A refusal because the file changed is not a
    /// completed save and is not signalled: nothing was written, and the caller asks what to do.
    /// </summary>
    private async Task<RemoteFileStamp?> UploadSudoAndReportAsync(EditSession session, bool checkStamp, CancellationToken ct)
    {
        try
        {
            RemoteFileStamp? stamp = await UploadWithSudoAsync(
                    session, ct, session.Baseline, checkStamp, session.SendPath)
                .ConfigureAwait(false);
            SudoSaveCompleted?.Invoke(new RemoteEditorSudoSaveCompleted(
                session.RemotePath, session.LocalPath, Success: true));
            return stamp;
        }
        catch (RemoteFileChangedException)
        {
            throw;
        }
        catch
        {
            // Signal the failure (the App layer records it), then rethrow so the existing
            // FileUploaded / HostKeyRotatedDuringUpload handling runs unchanged.
            SudoSaveCompleted?.Invoke(new RemoteEditorSudoSaveCompleted(
                session.RemotePath, session.LocalPath, Success: false));
            throw;
        }
    }

    /// <summary>Asks the resolver; no resolver, or one that fails, is a Cancel: nothing is sent over a doubt.</summary>
    private async Task<RemoteEditConflictChoice> ResolveConflictAsync(EditSession session, CancellationToken ct)
    {
        Func<RemoteEditConflict, CancellationToken, Task<RemoteEditConflictChoice>>? resolver = ConflictResolver;
        if (resolver is null || ct.IsCancellationRequested || session.IsReleased)
        {
            return RemoteEditConflictChoice.Cancel;
        }

        try
        {
            // A re-open of the file cancels the question (the old behavior of closing the session)
            // and leaves the save unsent; the copy is then kept.
            using CancellationTokenSource question = CancellationTokenSource.CreateLinkedTokenSource(
                ct,
                session.PromptToken);
            RemoteEditConflictChoice choice = await resolver(
                    new RemoteEditConflict(session.RemotePath, session.IsSudo),
                    question.Token)
                .ConfigureAwait(false);

            // A session closed during the question drops the answer: there is nothing left to send to.
            question.Token.ThrowIfCancellationRequested();

            // A question still open when the session was released (a dialog nobody closed) is
            // answered for nobody: neither Overwrite nor Reload may go on to touch the server.
            if (session.IsReleased)
            {
                throw new OperationCanceledException();
            }

            return choice;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor conflict question failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return RemoteEditConflictChoice.Cancel;
        }
    }

    /// <summary>
    /// Reads the remote stamp before a save is judged. A file the server reports as missing has no
    /// stamp, and that compares as a change; a read that failed for any other reason throws, so the
    /// save is retried and its copy is kept rather than a question put about a file nobody saw.
    /// </summary>
    private async Task<RemoteFileStamp?> ReadStampAsync(string remotePath, CancellationToken ct)
    {
        try
        {
            return await _browser.GetFileStampAsync(remotePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Type and HResult only: the remote path can carry an account name.
            Heimdall.Core.Logging.FileLogger.Warn(
                $"RemoteFileEditor could not read the remote stamp ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            throw;
        }
    }

    /// <summary>
    /// Reads the remote stamp for a record that does not decide a save (the open, the read after
    /// an upload): a read that fails leaves no stamp, which the next save compares as a change.
    /// </summary>
    private async Task<RemoteFileStamp?> ReadStampOrNullAsync(string remotePath, CancellationToken ct)
    {
        try
        {
            return await ReadStampAsync(remotePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether an auto-upload failure is a refusal that a later attempt of the same content
    /// cannot change.
    /// </summary>
    /// <remarks>
    /// The replacement's metadata cannot be reproduced (a capability, an ACL, another owner), the
    /// destination is not a regular file, or the server denied permission, which is also how it
    /// refuses to hand the replacement to a group the account is not a member of. Each one holds
    /// until somebody changes the server, so retrying on a timer only repeats it. A transport
    /// failure is not in this list: that one may well succeed on the next attempt.
    /// </remarks>
    internal static bool IsDeterministicRefusal(Exception ex)
        => ex is SftpMetadataPreservationException
            or PrivilegedWriteFailedException { Kind: not PrivilegedWriteFailureKind.StagingFailed }
            or RemoteUploadTargetUnsupportedException
            or PrivilegedTransferRefusedException
            or SudoMetadataNotPreservedException
            or RemoteEditSudoNotAuthorizedException
            or RemoteLoginShellUnsupportedException
            or Renci.SshNet.Common.SftpPermissionDeniedException;

    private static void ArmDebounceTimer(EditSession session)
    {
        // A released session is never retried: arming would only run the upload of a copy that
        // was handed back to its editor.
        if (session.IsReleased)
        {
            return;
        }

        session.IsRetryArmed = true;
        try
        {
            session.DebounceTimer?.Change(
                UploadDebounceInterval,
                Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // The session was torn down while a drop path was unwinding.
        }
    }

    internal static bool TryParseSudoFileSize(string? output, out long fileSize)
    {
        fileSize = 0;
        string? trimmed = output?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return long.TryParse(
                trimmed,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out fileSize)
            && fileSize >= 0;
    }

    internal static void EnsureSudoEditFileSizeWithinLimit(string remotePath, long fileSizeBytes)
    {
        if (fileSizeBytes > MaxSudoEditFileBytes)
        {
            throw new SudoEditFileTooLargeException(
                remotePath,
                fileSizeBytes,
                MaxSudoEditFileBytes);
        }
    }

    internal static async Task WriteBase64DecodedFileAsync(
        string localPath,
        string? base64Content,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64Content ?? "");
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException(
                "sudo base64 returned invalid base64 output.",
                ex);
        }

        await File.WriteAllBytesAsync(localPath, bytes, ct).ConfigureAwait(false);
    }

    internal static bool ShouldReplaceTrackedUpload(Task? current) =>
        current is null || current.IsCompleted;

    /// <summary>
    /// Writes the local copy as root and returns the remote stamp read after the write, on the same
    /// connection, when the session tracks one.
    /// </summary>
    /// <param name="session">The privileged edit session.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="expected">What the session recorded, or null when it records nothing.</param>
    /// <param name="checkStamp">
    /// Whether to read the remote stamp before the write and refuse it when it differs from
    /// <paramref name="expected"/>.
    /// </param>
    /// <param name="contentPath">The file to read the content from; the local copy when null.</param>
    /// <exception cref="RemoteFileChangedException">The file changed; nothing was written.</exception>
    internal static async Task<RemoteFileStamp?> UploadWithSudoAsync(
        EditSession session,
        CancellationToken ct = default,
        RemoteFileBaseline? expected = null,
        bool checkStamp = false,
        string? contentPath = null)
    {
        if (session.SshParams is null)
        {
            throw new InvalidOperationException("SSH parameters required for sudo upload.");
        }

        if (session.Verifier is null)
        {
            throw new InvalidOperationException(
                "Sudo edit session must have a cached pinned verifier; was the session created via EditFileSudoAsync?");
        }

        using var sshClient = SshConnectionFactory.CreateSshClient(session.SshParams);

        SshConnectionFactory.AttachPinnedHostKeyVerification(
            sshClient,
            session.SshParams,
            session.Verifier);

        // Same as the download path: the token reaches the handshake itself.
        await SshConnectionFactory.ConnectWithCancellationAsync(sshClient, ct).ConfigureAwait(false);

        try
        {
            // No cache: each save asks the connection it is about to use.
            await EnsureLoginShellSupportedAsync(sshClient, ct).ConfigureAwait(false);

            // On the connection that writes, so no other change can slip in between the two on a
            // second one. SFTP has no compare-and-swap: a change landing after this read and before
            // the rename is a residual window, documented in the user guide.
            if (checkStamp)
            {
                PrivilegedCommandResult before = await PrivilegedFileTransfer.ExecuteCommandAsync(
                        sshClient,
                        PrivilegedFileCommands.BuildNoFollowStatBody(session.RemotePath),
                        session.SshParams.Password,
                        ct)
                    .ConfigureAwait(false);
                RemoteFileStamp? current = ParseSudoStatBeforeWrite(before);

                if (RemoteFileConflictCheck.IsConflict(expected, current))
                {
                    throw new RemoteFileChangedException();
                }
            }

            await using var fileStream = new FileStream(
                contentPath ?? session.LocalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            PrivilegedCommandResult result = await PrivilegedFileTransfer.ExecuteAtomicWriteAsync(
                    sshClient,
                    session.RemotePath,
                    overwrite: true,
                    fileStream,
                    session.SshParams.Password,
                    ct)
                .ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            EnsureSudoWriteSucceeded(result, session.RemotePath);

            if (expected is null)
            {
                return null;
            }

            // Read again, never derived locally: the replacement carries the server's own write time.
            PrivilegedCommandResult after = await PrivilegedFileTransfer.ExecuteCommandAsync(
                    sshClient,
                    PrivilegedFileCommands.BuildNoFollowStatBody(session.RemotePath),
                    session.SshParams.Password,
                    ct)
                .ConfigureAwait(false);
            return after.ExitStatus == 0
                && PrivilegedFileCommands.TryParseStamp(after.Result, out RemoteFileStamp writtenStamp)
                    ? writtenStamp
                    : null;
        }
        finally
        {
            sshClient.Disconnect();
        }
    }

    /// <summary>
    /// Stops an open as root when the stat that precedes the read says sudo refused the password:
    /// going on would be a second failed sudo login for one wrong password, and a lockout policy
    /// counts them. Any other answer goes on. The text is the one a failed read gives, which the
    /// view model classifies.
    /// </summary>
    internal static void ThrowIfSudoRefusedThePasswordAtOpen(PrivilegedCommandResult result)
    {
        if (result.ExitStatus != 0 && PrivilegedFileTransfer.IsPasswordRejectedMessage(result.Error))
        {
            throw SudoReadFailed(result);
        }
    }

    private static InvalidOperationException SudoReadFailed(PrivilegedCommandResult result)
        => new($"sudo base64 failed (exit {result.ExitStatus}): {result.Error}");

    /// <summary>
    /// Reads the stamp a privileged save looked at before it writes. A stat that exited with a
    /// failure is a failed read, not an answer: it throws and the copy is kept, unless the file is
    /// reported missing, which has no stamp and compares as a change. A failure that sudo itself
    /// gave (a rejected or missing password, an account that may not use sudo, no sudo) is named
    /// like the write path names it, so the save is not retried: each retry is one more failed
    /// sudo login, and a lockout policy counts them.
    /// </summary>
    /// <exception cref="PrivilegedWriteFailedException">sudo refused or could not run; retrying cannot help.</exception>
    /// <exception cref="InvalidOperationException">The stat failed for another reason than a missing file.</exception>
    internal static RemoteFileStamp? ParseSudoStatBeforeWrite(PrivilegedCommandResult result)
    {
        if (result.ExitStatus == 0)
        {
            return PrivilegedFileCommands.TryParseStamp(result.Result, out RemoteFileStamp stamp) ? stamp : null;
        }

        PrivilegedWriteFailureKind kind = PrivilegedFileTransfer.ClassifyWrite(result);
        if (kind is PrivilegedWriteFailureKind.PasswordRejected
            or PrivilegedWriteFailureKind.NotPermitted
            or PrivilegedWriteFailureKind.SudoMissing
            or PrivilegedWriteFailureKind.PasswordUnavailable)
        {
            // No remote text: it can name an account.
            throw new PrivilegedWriteFailedException(kind, string.Empty);
        }

        if (result.Error?.Contains(MissingFileStatMessage, StringComparison.OrdinalIgnoreCase) == true)
        {
            return null;
        }

        // The exit status only: the error text can name an account or a path.
        throw new InvalidOperationException($"sudo stat failed (exit {result.ExitStatus}).");
    }

    private const string MissingFileStatMessage = "No such file or directory";

    /// <summary>
    /// Refuses a fish login shell on this connection before any command line is sent through it.
    /// A new check each time: the answer is never kept past the connection that gave it.
    /// </summary>
    private static Task EnsureLoginShellSupportedAsync(SshClient sshClient, CancellationToken ct)
        => new LoginShellCheck().EnsureSupportedAsync(
            async (probe, token) =>
            {
                using SshCommand probeCommand = sshClient.CreateCommand(probe);
                probeCommand.CommandTimeout = PrivilegedFileTransfer.ControlCommandTimeout;
                await probeCommand.ExecuteAsync(token).ConfigureAwait(false);
                return probeCommand.ExitStatus;
            },
            ct);

    /// <summary>
    /// Turns a failed privileged write into its exception. A failure of the stages before the
    /// installer (staging, a refused or missing sudo) is named by its kind so the caller can say
    /// what happened; a failure of the installer itself stays a generic failed write.
    /// </summary>
    internal static void EnsureSudoWriteSucceeded(PrivilegedCommandResult result, string remotePath = "")
    {
        if (result.ExitStatus == 0)
        {
            return;
        }

        // Before any reading of sudo's own messages: a refusal of the path or of the file is the
        // script's own answer, and it holds until the server changes.
        EntryRefusalReason? refusal = PrivilegedFileCommands.ParseTransferRefusal(result.Error, result.ExitStatus);
        if (refusal is not null)
        {
            throw new PrivilegedTransferRefusedException(refusal.Value, remotePath);
        }

        PrivilegedFileTransfer.EnsureStageSucceeded(result);

        // The script could not carry the replaced file's owner and attributes over, so it refused
        // before publishing anything: the target is as it was, and the same attempt would fail again.
        if (result.ExitStatus == PrivilegedFileCommands.MetadataPreservationFailedExitStatus)
        {
            throw new SudoMetadataNotPreservedException();
        }

        throw new InvalidOperationException(
            $"sudo atomic write failed (exit {result.ExitStatus}): "
            + PrivilegedFileTransfer.CleanWriteError(result.Error));
    }

    internal static void DrainSession(EditSession session)
    {
        // First, before anything is cancelled or waited for: from here on no event of this session
        // starts, retries or answers anything.
        session.MarkReleased();

        try
        {
            session.UploadCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            session.DebounceTimer?.Change(
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }

        var pendingUpload = session.CurrentUpload;
        if (pendingUpload is not null && !pendingUpload.IsCompleted)
        {
            try
            {
                if (!pendingUpload.Wait(UploadDrainTimeout))
                {
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"RemoteFileEditor upload drain timed out.");
                }
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(static inner =>
                inner is OperationCanceledException or TaskCanceledException))
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // Type and HResult only: a remote refusal can name an account, and the remote path
                // can carry one.
                Exception fault = ex.GetBaseException();
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"RemoteFileEditor upload drain observed a fault ({fault.GetType().Name}, HResult 0x{fault.HResult:X8}).");
            }
        }

        session.Dispose();
    }

    /// <summary>
    /// Resolves the configured editor to a concrete executable path.
    /// </summary>
    /// <param name="editorPath">Configured editor path, or null/empty for the default editor.</param>
    /// <returns>The editor executable path to launch.</returns>
    internal static string ResolveEditorPath(string? editorPath)
    {
        var trimmed = editorPath?.Trim();
        var isDefault = string.IsNullOrEmpty(trimmed)
            || string.Equals(trimmed, "notepad.exe", StringComparison.OrdinalIgnoreCase);

        if (isDefault && OperatingSystem.IsWindows())
        {
            var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
            return Path.Combine(systemDirectory, "notepad.exe");
        }

        return string.IsNullOrEmpty(trimmed) ? "notepad.exe" : trimmed;
    }

    /// <summary>
    /// Starts the editor and returns its process, kept so the session knows whether the editor
    /// still has the staged copy open when the session closes.
    /// </summary>
    /// <exception cref="ExternalEditorLaunchException">The editor could not be started.</exception>
    private static Process? LaunchEditor(string editorPath, string localPath)
    {
        var resolvedEditorPath = ResolveEditorPath(editorPath);
        var psi = new ProcessStartInfo
        {
            FileName = resolvedEditorPath,
            UseShellExecute = false
        };

        // ArgumentList performs proper Win32-aware quoting per arg, so a
        // local path containing quotes, spaces, or shell metacharacters
        // cannot break out of the editor argument.
        psi.ArgumentList.Add(localPath);

        try
        {
            return Process.Start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException
            or FileNotFoundException
            or PlatformNotSupportedException)
        {
            throw new ExternalEditorLaunchException(resolvedEditorPath, ex);
        }
    }
}

/// <summary>
/// Carries details for a host-key rotation detected during a sudo auto-upload.
/// </summary>
public sealed record HostKeyRotationEvent(
    string RemotePath,
    string PresentedFingerprint,
    string? StoredFingerprint,
    string Host,
    int Port);

/// <summary>
/// Carries the outcome of a privileged (sudo) editor auto-upload so the App layer can record an
/// operations entry. The non-sudo branch is logged via the browser decorator and never raises this.
/// </summary>
/// <param name="RemotePath">The true remote target path of the edited file.</param>
/// <param name="LocalPath">The local edited file path (the upload source).</param>
/// <param name="Success">Whether the privileged save completed successfully.</param>
public sealed record RemoteEditorSudoSaveCompleted(
    string RemotePath,
    string LocalPath,
    bool Success);

/// <summary>
/// Indicates that a privileged edit was refused because the remote file is too large to buffer safely.
/// </summary>
public sealed class SudoEditFileTooLargeException : InvalidOperationException
{
    public SudoEditFileTooLargeException(
        string remotePath,
        long fileSizeBytes,
        long maxSizeBytes)
        : base(
            $"Sudo edit refused for '{remotePath}' because the file is {fileSizeBytes} bytes and the limit is {maxSizeBytes} bytes.")
    {
        RemotePath = remotePath;
        FileSizeBytes = fileSizeBytes;
        MaxSizeBytes = maxSizeBytes;
    }

    public string RemotePath { get; }

    public long FileSizeBytes { get; }

    public long MaxSizeBytes { get; }
}

/// <summary>The length and the write time of a local staged copy.</summary>
internal readonly record struct LocalCopyStamp(long Length, DateTime LastWriteTimeUtc);

/// <summary>
/// Tracks state for a single remote file editing session.
/// </summary>
internal sealed class EditSession : IDisposable
{
    private int _disposeState;
    private bool _isRetryArmed;
    private readonly object _currentUploadLock = new();
    private Task? _currentUpload;

    /// <summary>Full remote path of the file being edited.</summary>
    public required string RemotePath { get; init; }

    /// <summary>Local temp file path.</summary>
    public required string LocalPath { get; init; }

    /// <summary>Whether this file requires sudo for writes.</summary>
    public bool IsSudo { get; init; }

    /// <summary>SSH connection parameters for sudo operations. Null for non-sudo edits.</summary>
    public SshConnectionParams? SshParams { get; init; }

    /// <summary>
    /// Pinned host-key verifier resolved when the sudo edit session opened.
    /// Non-null for sudo sessions; null for direct-browser sessions.
    /// </summary>
    public PinnedFingerprintVerifier? Verifier { get; init; }

    /// <summary>
    /// Asked at every save of a privileged session whether root may be used now. Null for a
    /// non-sudo session, and for a session built without one, which refuses.
    /// </summary>
    public Func<CancellationToken, Task<RemoteEditSudoAuthorization>>? SudoAuthorizer { get; init; }

    /// <summary>
    /// What was recorded about the remote file when it was opened, and after each save. Null means
    /// the session records nothing and no change is looked for.
    /// </summary>
    public RemoteFileBaseline? Baseline { get; set; }

    /// <summary>
    /// The local copy as it was when the user answered Cancel to a conflict. While the copy still
    /// looks like this, its watcher events are ignored: the answer covers that content.
    /// </summary>
    internal LocalCopyStamp? SuppressedLocalCopy { get; set; }

    /// <summary>File system watcher for auto-upload on save.</summary>
    public FileSystemWatcher? Watcher { get; set; }

    private bool _isPaused;
    private bool _released;
    private CancellationTokenSource _promptCts = new();

    /// <summary>
    /// Whether the session was given up (closed, replaced by a re-open, or drained after a failed
    /// launch). Never reset: a session that is gone neither starts an upload, nor arms a retry, nor
    /// lets a question still open send anything. A pause is not a release.
    /// </summary>
    internal bool IsReleased => Volatile.Read(ref _released);

    /// <summary>Marks the session as given up; see <see cref="IsReleased"/>.</summary>
    internal void MarkReleased() => Volatile.Write(ref _released, true);

    /// <summary>Cancelled when the session is paused, so a question left open does not hold a re-open.</summary>
    internal CancellationToken PromptToken => Volatile.Read(ref _promptCts).Token;

    /// <summary>
    /// Whether the session is held while the file is re-opened: the watcher and the timer start no
    /// upload.
    /// </summary>
    internal bool IsPaused => Volatile.Read(ref _isPaused);

    /// <summary>Stops the watcher and the debounce timer from starting an upload.</summary>
    internal void Pause()
    {
        Volatile.Write(ref _isPaused, true);
        try
        {
            Volatile.Read(ref _promptCts).Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            if (Watcher is { } watcher)
            {
                watcher.EnableRaisingEvents = false;
            }

            DebounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Lets the watcher start uploads again.</summary>
    internal void Resume()
    {
        // A new source before the flag drops: a question asked after the resume is not born cancelled.
        Interlocked.Exchange(ref _promptCts, new CancellationTokenSource());
        Volatile.Write(ref _isPaused, false);
        try
        {
            if (Watcher is { } watcher)
            {
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Whether the debounce timer was last armed to re-attempt the upload, rather than left idle
    /// until the next save.
    /// </summary>
    internal bool IsRetryArmed
    {
        get => Volatile.Read(ref _isRetryArmed);
        set => Volatile.Write(ref _isRetryArmed, value);
    }

    /// <summary>
    /// The staged copy as it was when the server last got it or the user last answered for it:
    /// the download, then each saved copy that was sent. Null for a session that records none,
    /// which is never reported as holding an unsent save.
    /// </summary>
    internal LocalCopyStamp? LastSentLocalCopy { get; set; }

    /// <summary>
    /// The copy the send in progress reads, or null to read the local copy itself. Set and cleared
    /// under <see cref="UploadSemaphore"/>.
    /// </summary>
    internal string? SendPath { get; set; }

    /// <summary>The external editor started on the staged copy, when one was.</summary>
    public Process? EditorProcess { get; set; }

    /// <summary>
    /// Whether the editor that was launched may keep the staged copy open after its process ended
    /// (it hands the file to a running window, or is a script that starts one). Set only by a
    /// successful launch of a known hand-off editor; a session built without a launch never has it.
    /// </summary>
    internal bool EditorMayOutliveProcess { get; set; }

    /// <summary>Whether the external editor still runs, and so may still hold the staged copy.</summary>
    public bool IsEditorRunning
    {
        get
        {
            try
            {
                return EditorProcess is { HasExited: false };
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// One-shot timer that re-checks for a pending upload after the debounce
    /// interval elapses (trailing-edge debounce).
    /// </summary>
    public System.Threading.Timer? DebounceTimer { get; set; }

    /// <summary>Serializes upload operations per file to prevent concurrent save races.</summary>
    public SemaphoreSlim UploadSemaphore { get; } = new(1, 1);

    /// <summary>Cancels in-flight auto-upload work when the edit session closes.</summary>
    public CancellationTokenSource UploadCts { get; } = new();

    /// <summary>Most recent auto-upload task, retained so teardown can observe it.</summary>
    public Task? CurrentUpload
    {
        get
        {
            lock (_currentUploadLock)
            {
                return _currentUpload;
            }
        }
    }

    /// <summary>Timestamp of the last successful upload (UTC).</summary>
    public DateTime LastUploadTime { get; set; }

    /// <summary>Reads the length and the write time of the local copy; null when it cannot be read.</summary>
    internal LocalCopyStamp? ReadLocalCopyStamp()
    {
        try
        {
            FileInfo info = new(LocalPath);
            return info.Exists ? new LocalCopyStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Records <paramref name="attempted"/> as the copy the server got or the user answered for.</summary>
    internal void AcknowledgeLocalCopy(LocalCopyStamp? attempted)
    {
        if (attempted is not null)
        {
            LastSentLocalCopy = attempted;
        }
    }

    /// <summary>
    /// Whether the staged copy holds a save that the server has not got: an upload still in flight
    /// (after a drain, one that did not end), a retry waiting on the timer, or a copy that differs
    /// from the last one sent. False for a session that records no stamp, and when no copy is left
    /// on disk to keep.
    /// </summary>
    internal bool HasUnsentSave()
    {
        if (LastSentLocalCopy is not { } sent)
        {
            return false;
        }

        LocalCopyStamp current;
        try
        {
            // FileInfo.Exists swallows every error and says "missing": the attributes throw instead,
            // so a copy that cannot be read is told apart from one the user deleted.
            _ = File.GetAttributes(LocalPath);
            FileInfo info = new(LocalPath);
            current = new LocalCopyStamp(info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (IsUnreadableCopyFailure(ex))
        {
            // A copy that cannot be read is not a copy that is gone: it may well hold a save.
            return true;
        }

        Task? upload = CurrentUpload;
        return (upload is not null && !upload.IsCompleted) || IsRetryArmed || current != sent;
    }

    /// <summary>
    /// Whether a failure to read the staged copy's stamp says the copy cannot be read, as opposed
    /// to being gone (a missing file or folder is not a failure of this kind).
    /// </summary>
    internal static bool IsUnreadableCopyFailure(Exception ex)
        => ex is (IOException or UnauthorizedAccessException)
            and not (FileNotFoundException or DirectoryNotFoundException);

    /// <summary>Whether the local copy is still the one the user answered Cancel for.</summary>
    internal bool IsLocalCopySuppressed()
        => SuppressedLocalCopy is { } suppressed && ReadLocalCopyStamp() == suppressed;

    /// <summary>
    /// Remembers that the user cancelled the save of <paramref name="attempted"/> and stops the retry
    /// timer. A save made while the question was open changes the copy: that one is still owed an
    /// answer, so the timer is armed again for it.
    /// </summary>
    internal void SuppressLocalCopy(LocalCopyStamp? attempted, Action<EditSession> armRetry)
    {
        SuppressedLocalCopy = attempted;
        IsRetryArmed = false;
        try
        {
            DebounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }

        if (ReadLocalCopyStamp() != attempted)
        {
            armRetry(this);
        }
    }

    /// <summary>Records the remote stamp read after a successful save and forgets any cancelled one.</summary>
    internal void RecordUploaded(RemoteFileStamp? written)
    {
        SuppressedLocalCopy = null;
        if (Baseline is not null)
        {
            Baseline = new RemoteFileBaseline(written);
        }
    }

    /// <summary>
    /// Returns true if enough time has elapsed since the last upload to allow
    /// another upload (debounce guard).
    /// </summary>
    public bool ShouldUpload =>
        (DateTime.UtcNow - LastUploadTime) >= RemoteFileEditor.UploadDebounceInterval;

    /// <summary>
    /// Tracks an upload task only when no upload is tracked or the tracked one
    /// is complete. The decision and assignment are atomic per edit session.
    /// </summary>
    public void TrackUploadIfReplaceable(Task upload)
    {
        ArgumentNullException.ThrowIfNull(upload);

        lock (_currentUploadLock)
        {
            if (RemoteFileEditor.ShouldReplaceTrackedUpload(_currentUpload))
            {
                _currentUpload = upload;
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0) return;
        Watcher?.Dispose();
        DebounceTimer?.Dispose();
        UploadSemaphore.Dispose();
        UploadCts.Dispose();
        Volatile.Read(ref _promptCts).Dispose();
        EditorProcess?.Dispose();
        GC.SuppressFinalize(this);
    }
}
