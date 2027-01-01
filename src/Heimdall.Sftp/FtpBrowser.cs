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
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;
using FluentFTP.Helpers;
using Heimdall.Core.Certificates;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;

namespace Heimdall.Sftp;

/// <summary>
/// FTP file browser backed by FluentFTP.
/// Provides the same <see cref="IRemoteBrowser"/> surface as <see cref="SftpBrowser"/>
/// so the embedded file browser view can work with both SFTP and FTP.
/// </summary>
public sealed class FtpBrowser
    : IRemoteBrowser, IRemoteListingWithRefusals, IRemoteCopiedTreeDeleter, IRemoteCopiedTreeDeleteCapability
{
    private const int DefaultTimeoutMilliseconds = 30_000;

    /// <summary>The directory used when the server's working directory cannot be used as a path.</summary>
    private const string FallbackInitialDirectory = "/";

    /// <summary>Length of a permission string that carries the entry type as its first character.</summary>
    private const int TypedPermissionsLength = 10;

    /// <summary>Text of the RMD refusal that says the folder still holds something.</summary>
    private const string NotEmptyReplyText = "not empty";

    /// <summary>What a Unix LIST line puts between the name of a link and its target.</summary>
    private const string LinkArrow = " -> ";

    /// <summary>Attempts at removing the temporary file of a cancelled upload.</summary>
    private const int CancelledUploadRollbackAttempts = 3;

    /// <summary>Lets the server finish with a cut transfer before each of those attempts.</summary>
    private static readonly TimeSpan CancelledUploadRollbackPause = TimeSpan.FromMilliseconds(250);
    private const X509ChainStatusFlags NonOverridableChainErrors =
        X509ChainStatusFlags.NotTimeValid
        | X509ChainStatusFlags.NotTimeNested
        | X509ChainStatusFlags.Revoked
        | X509ChainStatusFlags.NotSignatureValid
        | X509ChainStatusFlags.NotValidForUsage
        | X509ChainStatusFlags.Cyclic
        | X509ChainStatusFlags.InvalidExtension
        | X509ChainStatusFlags.InvalidPolicyConstraints
        | X509ChainStatusFlags.InvalidBasicConstraints
        | X509ChainStatusFlags.InvalidNameConstraints
        | X509ChainStatusFlags.HasNotSupportedNameConstraint
        | X509ChainStatusFlags.HasNotDefinedNameConstraint
        | X509ChainStatusFlags.HasNotPermittedNameConstraint
        | X509ChainStatusFlags.HasExcludedNameConstraint
        | X509ChainStatusFlags.CtlNotTimeValid
        | X509ChainStatusFlags.CtlNotSignatureValid
        | X509ChainStatusFlags.CtlNotValidForUsage
        | X509ChainStatusFlags.HasWeakSignature
        | X509ChainStatusFlags.NoIssuanceChainPolicy
        | X509ChainStatusFlags.ExplicitDistrust
        | X509ChainStatusFlags.HasNotSupportedCriticalExtension;

    private readonly SemaphoreSlim _opLock = new SemaphoreSlim(1, 1);

    /// <summary>Remembers which set-aside copies this connection has already named.</summary>
    private readonly FtpBackupResidueReporter _residueReporter = new();

    /// <summary>Token the certificate callback honours while a connect is in flight; none afterwards.</summary>
    private CancellationToken _certificateValidationToken = CancellationToken.None;

    /// <summary>How long a synchronous disconnect waits for the operation lock before forcing the teardown.</summary>
    private static readonly TimeSpan DefaultDisconnectLockTimeout = TimeSpan.FromMilliseconds(250);
    private readonly TimeSpan _disconnectLockTimeout;

    /// <summary>The further wait of a disconnect when the lock is held by a cancelled upload's rollback.</summary>
    private static readonly TimeSpan DefaultCancelledRollbackDisconnectTimeout = TimeSpan.FromSeconds(3);
    private readonly TimeSpan _cancelledRollbackDisconnectTimeout = DefaultCancelledRollbackDisconnectTimeout;

    /// <summary>True only while the temporary file of a cancelled upload is being removed.</summary>
    private volatile bool _cancelledUploadRollbackRunning;

    /// <summary>How long a parent listing read by a delete may answer for another file of that folder.</summary>
    private static readonly TimeSpan KeptListingLifetime = TimeSpan.FromSeconds(10);

    // Read and written under _opLock, except that DisconnectCore also clears it when a forced
    // disconnect could not take the lock.
    private KeptListing? _keptListing;
    private readonly TimeProvider _clock = TimeProvider.System;
    private readonly FtpsCertificateStore _certificateStore;
    private readonly IFtpsCertificateVerifier _certificateVerifier;
    private AsyncFtpClient? _client;
    private string? _host;
    private string? _username;
    private int _port;
    private bool _disposed;
    private bool _connected;
    private bool _useSsl;

    /// <inheritdoc/>
    public event Action<string>? DirectoryChanged;

    /// <inheritdoc/>
    public event Action<SftpTransferProgress>? TransferProgress;

    /// <inheritdoc/>
    public event Action<RemoteOperationWarning>? OperationWarningRaised;

    /// <inheritdoc/>
    public event Action<string?>? Disconnected;

    /// <inheritdoc/>
    public string CurrentDirectory { get; private set; } = "/";

    /// <inheritdoc/>
    public bool IsConnected => _connected;

    /// <summary>Whether FTP over TLS is enabled for the current session.</summary>
    public bool IsTlsEnabled => _useSsl;

    /// <summary>The host the browser is currently connected to, or null when disconnected.</summary>
    public string? Host => _host;

    /// <summary>The port the browser is currently connected to, or 0 when disconnected.</summary>
    public int Port => _port;

    /// <summary>The username used for the current FTP session, or null when disconnected.</summary>
    public string? Username => _username;

    public FtpBrowser()
        : this(new FtpsCertificateStore(), RejectingFtpsCertificateVerifier.Instance)
    {
    }

    public FtpBrowser(
        FtpsCertificateStore certificateStore,
        IFtpsCertificateVerifier certificateVerifier)
        : this(certificateStore, certificateVerifier, DefaultDisconnectLockTimeout)
    {
    }

    /// <summary>
    /// Lets a test choose the disconnect bounds, the way the SFTP browser does. With the default
    /// bounds, a test that holds the lock races its own clock against them.
    /// </summary>
    internal FtpBrowser(TimeSpan disconnectLockTimeout, TimeSpan? cancelledRollbackDisconnectTimeout = null)
        : this(new FtpsCertificateStore(), RejectingFtpsCertificateVerifier.Instance, disconnectLockTimeout)
    {
        _cancelledRollbackDisconnectTimeout =
            cancelledRollbackDisconnectTimeout ?? DefaultCancelledRollbackDisconnectTimeout;
    }

    /// <summary>Lets a test age the kept parent listing.</summary>
    internal FtpBrowser(TimeProvider clock)
        : this(DefaultDisconnectLockTimeout)
    {
        _clock = clock;
    }

    private FtpBrowser(
        FtpsCertificateStore certificateStore,
        IFtpsCertificateVerifier certificateVerifier,
        TimeSpan disconnectLockTimeout)
    {
        if (disconnectLockTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(disconnectLockTimeout));
        }

        _certificateStore = certificateStore;
        _certificateVerifier = certificateVerifier;
        _disconnectLockTimeout = disconnectLockTimeout;
    }

    /// <summary>
    /// Connects to the FTP server with the supplied credentials.
    /// </summary>
    public async Task ConnectAsync(
        string host,
        int port,
        string? username,
        string? password,
        bool passiveMode = true,
        bool useSsl = false,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connected)
        {
            throw new InvalidOperationException("FTP browser is already connected.");
        }

        _host = host;
        _port = port > 0 ? port : DefaultPorts.Ftp;
        _useSsl = useSsl;

        // Anonymous too: no credential travels, the file contents still do.
        if (!useSsl)
        {
            FileLogger.Warn(
                "FtpBrowser: FTP session is using a cleartext channel. Prefer SFTP or FTPS when available.");
        }

        string effectiveUsername = string.IsNullOrEmpty(username) ? "anonymous" : username;
        _username = effectiveUsername;
        FtpConfig config = CreateConfig(passiveMode, useSsl);
        AsyncFtpClient client = new AsyncFtpClient(host, effectiveUsername, password ?? string.Empty, _port, config);
        FtpsCertificateRejectedException? certificateRejection = null;
        client.ValidateCertificate += (_, e) =>
        {
            try
            {
                e.Accept = ValidateServerCertificate(
                    host,
                    _port,
                    e.Certificate,
                    e.Chain,
                    e.PolicyErrors,
                    e.PolicyErrorMessage,
                    _certificateValidationToken);
            }
            catch (FtpsCertificateRejectedException ex)
            {
                certificateRejection = ex;
                e.Accept = false;
            }
        };

        // The callback stays registered for the life of the client, so it must not keep the
        // connect token: a later validation, on a reconnect, would see a token that is long
        // cancelled or belongs to a call that has returned.
        _certificateValidationToken = ct;
        string initialDirectory;
        try
        {
            await client.Connect(ct).ConfigureAwait(false);
            initialDirectory = await ReadInitialDirectoryAsync(client, ct).ConfigureAwait(false);
        }
        catch
        {
            _certificateValidationToken = CancellationToken.None;
            client.Dispose();
            _host = null;
            _username = null;
            _port = 0;
            _connected = false;
            if (certificateRejection is not null)
            {
                throw certificateRejection;
            }

            throw;
        }

        _certificateValidationToken = CancellationToken.None;
        _client = client;
        _connected = true;
        CurrentDirectory = initialDirectory;
        DirectoryChanged?.Invoke(CurrentDirectory);
    }

    /// <summary>
    /// The directory the server put the session in, or the root when it cannot be used. A user who
    /// is not chrooted usually cannot list "/", and listing it first is the wrong place to start.
    /// </summary>
    private static async Task<string> ReadInitialDirectoryAsync(AsyncFtpClient client, CancellationToken ct)
    {
        try
        {
            string workingDirectory = await client.GetWorkingDirectory(ct).ConfigureAwait(false);
            return ResolveInitialDirectory(workingDirectory);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            FileLogger.Warn($"FtpBrowser: PWD failed, starting at the root ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return FallbackInitialDirectory;
        }
    }

    /// <summary>
    /// The initial directory for a server-reported working directory: that directory when it is an
    /// absolute path ("/..."), else the root. Some Windows servers answer a drive path such as
    /// "C:\", which the path handling here, forward slashes from a root, cannot use.
    /// </summary>
    internal static string ResolveInitialDirectory(string? workingDirectory)
    {
        string trimmed = workingDirectory?.Trim() ?? string.Empty;
        return trimmed.StartsWith('/') ? NormalizePath(trimmed) : FallbackInitialDirectory;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(
        string? path = null,
        CancellationToken ct = default)
    {
        (List<SftpFileInfo> result, List<string> rawNames, _) =
            await ReadListingAsync(path, ct).ConfigureAwait(false);

        // Outside the lock on purpose. A subscriber runs on this thread, and the one in the
        // product marshals to the dispatcher, but raising an event while holding the
        // operation lock invites a subscriber that calls straight back into the browser and
        // waits for a lock its own caller is holding.
        RaiseBackupResidueWarnings(result, rawNames);
        return result;
    }

    /// <inheritdoc/>
    public async Task<RemoteListing> ListDirectoryWithRefusalsAsync(
        string? path = null,
        CancellationToken ct = default)
    {
        (List<SftpFileInfo> result, List<string> rawNames, int refused) =
            await ReadListingAsync(path, ct).ConfigureAwait(false);

        // Outside the lock, for the same reason as in ListDirectoryAsync.
        RaiseBackupResidueWarnings(result, rawNames);
        return new RemoteListing(result, refused);
    }

    private async Task<(List<SftpFileInfo> Result, List<string> RawNames, int Refused)> ReadListingAsync(
        string? path,
        CancellationToken ct)
    {
        List<SftpFileInfo> result;
        List<string> rawNames;
        int refused;

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            _keptListing = null;
            string targetPath = NormalizePath(path ?? CurrentDirectory);
            ThrowIfFolderNotSendable(client, targetPath);
            FtpListItem[] items = await client.GetListing(targetPath, ct).ConfigureAwait(false);
            (result, rawNames, refused) = MapListing(items, targetPath);

            if (refused > 0)
            {
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"[FtpBrowser] a directory listing skipped {refused} entries with an unsafe name");
            }
        }
        finally
        {
            _opLock.Release();
        }

        return (result, rawNames, refused);
    }

    /// <summary>
    /// Names the set-aside copies this listing carries, once each per connection.
    /// </summary>
    /// <remarks>
    /// Reporting only, and that is the whole decision. Moving a residue back would race
    /// another client's replacement, which is happening right now in exactly the case the
    /// user most wants fixed, so Heimdall says what it found and touches nothing.
    /// </remarks>
    private void RaiseBackupResidueWarnings(
        IReadOnlyList<SftpFileInfo> entries,
        IReadOnlyCollection<string> rawNames)
    {
        foreach (FtpBackupResidueFinding finding in _residueReporter.Report(entries, rawNames))
        {
            OperationWarningRaised?.Invoke(RemoteOperationWarning.ForBackupResidue(finding));
        }
    }

    /// <inheritdoc/>
    public async Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureConnected();
            return CurrentDirectory;
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task ChangeDirectoryAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? changedDirectory = null;

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            string resolved = ResolvePath(path, CurrentDirectory);
            ThrowIfFolderNotSendable(client, resolved);
            bool exists = await client.DirectoryExists(resolved, ct).ConfigureAwait(false);
            if (!exists)
            {
                throw new DirectoryNotFoundException($"FTP directory not found: {resolved}");
            }

            CurrentDirectory = resolved;
            changedDirectory = CurrentDirectory;
        }
        finally
        {
            _opLock.Release();
        }

        if (changedDirectory is not null)
        {
            DirectoryChanged?.Invoke(changedDirectory);
        }
    }

    /// <inheritdoc/>
    public Task DownloadFileAsync(
        string remotePath,
        string localPath,
        CancellationToken ct = default)
        => DownloadFileAsync(remotePath, localPath, overwrite: true, ct);

    /// <inheritdoc/>
    public async Task DownloadFileAsync(string remotePath, string localPath, bool overwrite, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        string fileName = Path.GetFileName(remotePath);
        string tempPath = AtomicLocalFile.CreateTempPath(localPath);

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            ThrowIfRewritten(client, remotePath);
            try
            {
                long totalBytes = await client.GetFileSize(remotePath, 0, ct).ConfigureAwait(false);
                totalBytes = Math.Max(0, totalBytes);
                IProgress<FtpProgress> progress = CreateProgress(fileName, totalBytes, isUpload: false);
                FtpStatus status = await client.DownloadFile(
                    tempPath,
                    remotePath,
                    FtpLocalExists.Overwrite,
                    FtpVerify.None,
                    progress,
                    ct).ConfigureAwait(false);

                ThrowIfFailed(status, remotePath, "download");
                ct.ThrowIfCancellationRequested();
                AtomicLocalFile.Commit(tempPath, localPath, overwrite);
            }
            catch
            {
                AtomicLocalFile.Rollback(tempPath);
                throw;
            }
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <inheritdoc/>
    public Task UploadFileAsync(
        string localPath,
        string remotePath,
        CancellationToken ct = default)
        => UploadFileAsync(localPath, remotePath, overwrite: true, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Without consent to replace, the commit re-checks the destination after the transfer and
    /// refuses an occupied one instead of moving it aside. FTP offers no commit that fails on an
    /// existing name, so a file created between that check and the move is still replaced: a
    /// documented residual race, accepted because the caller's listing already proved absence.
    /// </remarks>
    public async Task UploadFileAsync(
        string localPath,
        string remotePath,
        bool overwrite,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        string fileName = Path.GetFileName(localPath);
        long totalBytes = LocalUploadSource.GetRequiredRegularFile(localPath).Length;
        string tempRemotePath = CreateUploadTempRemotePath(remotePath);

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            ThrowIfRewritten(client, remotePath);
            _keptListing = null;
            try
            {
                IProgress<FtpProgress> progress = CreateProgress(fileName, totalBytes, isUpload: true);
                FtpStatus status = await client.UploadFile(
                    localPath,
                    tempRemotePath,
                    FtpRemoteExists.Overwrite,
                    false,
                    FtpVerify.None,
                    progress,
                    ct).ConfigureAwait(false);

                ThrowIfFailed(status, tempRemotePath, "upload");

                if (!overwrite)
                {
                    await FtpAtomicUpload.CommitCreateAsync(
                        tempRemotePath,
                        remotePath,
                        (path, token) => client.FileExists(path, token),
                        (source, destination, token) =>
                            client.MoveFile(source, destination, FtpRemoteExists.Skip, token),
                        ct).ConfigureAwait(false);
                    return;
                }

                await FtpAtomicUpload.CommitRenameAsync(
                    tempRemotePath,
                    remotePath,
                    (path, token) => client.FileExists(path, token),
                    (source, destination, token) =>
                        client.MoveFile(source, destination, FtpRemoteExists.Skip, token),
                    (path, token) => client.DeleteFile(path, token),
                    ct,
                    onExistingTargetReplaced: () => OperationWarningRaised?.Invoke(
                        RemoteOperationWarning.CreateFtpExistingTargetReplaced(remotePath)))
                    .ConfigureAwait(false);
            }
            catch
            {
                bool cancelled = ct.IsCancellationRequested;
                _cancelledUploadRollbackRunning = cancelled;
                try
                {
                    await RollbackUploadTempFileAsync(client, tempRemotePath, cancelled).ConfigureAwait(false);
                }
                finally
                {
                    _cancelledUploadRollbackRunning = false;
                }

                throw;
            }
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            ThrowIfRewritten(client, path);
            _keptListing = null;
            await client.CreateDirectory(path, ct).ConfigureAwait(false);
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Only an entry that the parent listing reports as a directory is emptied. A link, an entry of
    /// unknown kind or one the listing does not show is never entered, because FTP commands follow a
    /// link to a folder and a recursive delete would empty its target.
    /// A folder whose real type the server hides (a link shown as a folder) cannot be detected.
    /// </remarks>
    public async Task DeleteAsync(string path, CancellationToken ct = default)
    {
        string normalizedPath = PrepareDeletePath(path);

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            ThrowIfRewritten(client, path);
            int slash = normalizedPath.LastIndexOf('/');
            string parent = slash <= 0 ? "/" : normalizedPath[..slash];
            string name = normalizedPath[(slash + 1)..];

            KeptDelete kept = await TryDeleteKeptFileAsync(client, normalizedPath, parent, name, ct)
                .ConfigureAwait(false);
            if (kept == KeptDelete.Deleted)
            {
                return;
            }

            RemoteEntryKind kind = await ReadEntryKindAsync(client, parent, name, ct)
                .ConfigureAwait(false);

            // The user confirmed the removal of a file, not of everything a folder holds.
            if (kept == KeptDelete.Refused && kind == RemoteEntryKind.Directory)
            {
                throw new RemoteNameRefusedException(RemoteNameRefusalReason.EntryChanged, name);
            }

            switch (kind)
            {
                case RemoteEntryKind.Directory:
                    await DeleteDirectoryWithHiddenRetryAsync(client, normalizedPath, ct).ConfigureAwait(false);
                    break;
                case RemoteEntryKind.File:
                    await client.DeleteFile(normalizedPath, ct).ConfigureAwait(false);
                    break;
                default:
                    await DeleteWithoutRecursionAsync(client, normalizedPath, ct).ConfigureAwait(false);
                    break;
            }

            _keptListing?.Entries.Remove(name);
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <inheritdoc/>
    IRemoteCopiedTreeDeleter? IRemoteCopiedTreeDeleteCapability.CopiedTreeDeleter => this;

    /// <inheritdoc/>
    public async Task DeleteCopiedTreeAsync(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string> directoryPaths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(directoryPaths);

        // Every path is checked before the first removal.
        List<string> files = filePaths.Select(PrepareDeletePath).ToList();
        List<string> directories = directoryPaths
            .Select(PrepareDeletePath)
            .OrderByDescending(static path => path.Count(static c => c == '/'))
            .ToList();

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            foreach (string path in filePaths.Concat(directoryPaths))
            {
                ThrowIfRewritten(client, path);
            }

            _keptListing = null;
            int refused = 0;

            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await client.DeleteFile(file, ct).ConfigureAwait(false);
                }
                catch (FtpCommandException)
                {
                    refused++;
                }
            }

            foreach (string directory in directories)
            {
                try
                {
                    await RemoveEmptyDirectoryAsync(client, directory, ct).ConfigureAwait(false);
                }
                catch (FtpCommandException)
                {
                    // Not empty: something in it was not copied, so it stays.
                    refused++;
                }
            }

            if (refused > 0)
            {
                throw new RemoteCopiedTreeNotRemovedException(refused);
            }
        }
        finally
        {
            _opLock.Release();
        }
    }

    private static async Task DeleteDirectoryWithHiddenRetryAsync(
        AsyncFtpClient client,
        string path,
        CancellationToken ct)
    {
        try
        {
            await DeleteDirectoryTreeAsync(client, path, FtpListOption.Auto, depth: 0, ct).ConfigureAwait(false);
        }
        catch (FtpCommandException ex) when (!ct.IsCancellationRequested && !client.HasFeature(FtpCapability.MLST))
        {
            // Without MLSD (FluentFTP gates it on the MLST capability) the listing is a
            // plain LIST, which many servers answer without dot entries, so the recursive
            // delete never sees a hidden file and the final RMD of the folder is refused.
            // Retry once with the full listing (LIST -a); the first attempt stays as it was
            // so servers that list everything are untouched.
            FileLogger.Warn($"FtpBrowser: recursive delete failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}); retrying once with a full listing.");
            await DeleteDirectoryTreeAsync(client, path, FtpListOption.AllFiles, depth: 0, ct).ConfigureAwait(false);
        }
    }

    private static async Task DeleteDirectoryTreeAsync(
        AsyncFtpClient client,
        string path,
        FtpListOption listOption,
        int depth,
        CancellationToken ct)
    {
        List<FtpListItem> children = await ReadCheckedChildrenAsync(client, path, listOption, depth, ct)
            .ConfigureAwait(false);
        if (depth == 0)
        {
            // A refusal further down must come before the first removal, not halfway through.
            await CheckFoldersBelowAsync(client, path, children, listOption, depth, ct).ConfigureAwait(false);
        }

        foreach (FtpListItem child in children)
        {
            ct.ThrowIfCancellationRequested();
            string childPath = path.TrimEnd('/') + "/" + child.Name;
            switch (ClassifyForDelete(child))
            {
                case RemoteEntryKind.Directory:
                    await DeleteDirectoryTreeAsync(client, childPath, listOption, depth + 1, ct)
                        .ConfigureAwait(false);
                    break;
                case RemoteEntryKind.File:
                    await client.DeleteFile(childPath, ct).ConfigureAwait(false);
                    break;
                default:
                    await DeleteWithoutRecursionAsync(client, childPath, ct).ConfigureAwait(false);
                    break;
            }
        }

        try
        {
            await RemoveEmptyDirectoryAsync(client, path, ct).ConfigureAwait(false);
        }
        catch (FtpCommandException refusal) when (!ct.IsCancellationRequested
            && client.HasFeature(FtpCapability.MLST)
            && refusal.Message.Contains(NotEmptyReplyText, StringComparison.OrdinalIgnoreCase))
        {
            await RemoveUnlistedLinksAsync(client, path, depth, refusal, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// For a folder MLSD shows as empty while RMD says it is not: some servers leave links out of
    /// MLSD. LIST -a is read once, and only when it shows nothing but links are they removed and RMD
    /// sent again. Anything else rethrows the refusal with nothing more removed.
    /// </summary>
    private static async Task RemoveUnlistedLinksAsync(
        AsyncFtpClient client,
        string path,
        int depth,
        FtpCommandException refusal,
        CancellationToken ct)
    {
        List<FtpListItem> remaining = [];
        try
        {
            remaining = await ReadCheckedChildrenAsync(
                client, path, FtpListOption.ForceList | FtpListOption.AllFiles, depth, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A cancelled listing can surface as another error; it is not a refused delete.
            ct.ThrowIfCancellationRequested();
            FileLogger.Warn($"FtpBrowser: full listing after a refused RMD failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            ExceptionDispatchInfo.Throw(refusal);
        }

        if (remaining.Count == 0
            || remaining.Exists(static child => ClassifyForDelete(child) != RemoteEntryKind.SymbolicLink))
        {
            ct.ThrowIfCancellationRequested();
            ExceptionDispatchInfo.Throw(refusal);
        }

        foreach (FtpListItem link in remaining)
        {
            ct.ThrowIfCancellationRequested();

            // DELE only: no RMD may reach what a link points to.
            await client.DeleteFile(path.TrimEnd('/') + "/" + link.Name, ct).ConfigureAwait(false);
        }

        await RemoveEmptyDirectoryAsync(client, path, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The entries of a folder that is about to be emptied, or a refusal when one of them could not be
    /// removed by its own name. Two entries under one name are refused as well: LIST parsers trim
    /// names, and the path would then lead to whichever of them carries the trimmed one.
    /// </summary>
    private static async Task<List<FtpListItem>> ReadCheckedChildrenAsync(
        AsyncFtpClient client,
        string path,
        FtpListOption listOption,
        int depth,
        CancellationToken ct)
    {
        // The listing is the server's word, so an endless tree must not exhaust the stack.
        if (depth > RemoteTransferTreePlanner.MaxTransferDepth)
        {
            throw new IOException(
                $"Refused to delete: remote directory depth exceeds {RemoteTransferTreePlanner.MaxTransferDepth}.");
        }

        ct.ThrowIfCancellationRequested();
        FtpListItem[] items = await client.GetListing(path, listOption, ct).ConfigureAwait(false);
        List<FtpListItem> children = items.Where(static item => item.Name is not ("." or "..")).ToList();

        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (FtpListItem child in children)
        {
            if (!SftpPathGuard.IsValidChildName(child.Name))
            {
                throw new RemoteNameRefusedException(RemoteNameRefusalReason.NameNotSendable, child.Name);
            }

            ThrowIfRewritten(client, path.TrimEnd('/') + "/" + child.Name);
            if (IsNameTrimmedByParser(child))
            {
                throw new RemoteNameRefusedException(RemoteNameRefusalReason.NameNotSendable, child.Name);
            }

            if (!names.Add(child.Name))
            {
                throw new RemoteNameRefusedException(RemoteNameRefusalReason.RepeatedName, child.Name);
            }
        }

        return children;
    }

    /// <summary>
    /// Whether the Unix LIST parser dropped white space ending the name, so that the path built from
    /// it would lead elsewhere. MLSD and DOS lines carry no permissions and are not judged.
    /// </summary>
    private static bool IsNameTrimmedByParser(FtpListItem item)
    {
        if (string.IsNullOrEmpty(item.RawPermissions) || item.Input is null)
        {
            return false;
        }

        string line = item.Input.TrimEnd('\r', '\n');
        if (!string.IsNullOrEmpty(item.LinkTarget))
        {
            return !line.Contains(item.Name + LinkArrow, StringComparison.Ordinal);
        }

        return line != line.TrimEnd() && item.Name == item.Name.TrimEnd();
    }

    /// <summary>Lists every folder below, removing nothing and entering no link.</summary>
    private static async Task CheckFoldersBelowAsync(
        AsyncFtpClient client,
        string path,
        List<FtpListItem> children,
        FtpListOption listOption,
        int depth,
        CancellationToken ct)
    {
        foreach (FtpListItem child in children)
        {
            if (ClassifyForDelete(child) != RemoteEntryKind.Directory)
            {
                continue;
            }

            string childPath = path.TrimEnd('/') + "/" + child.Name;
            List<FtpListItem> below = await ReadCheckedChildrenAsync(client, childPath, listOption, depth + 1, ct)
                .ConfigureAwait(false);
            await CheckFoldersBelowAsync(client, childPath, below, listOption, depth + 1, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The kind of an entry as the listing of its parent reports it, matched by exact name. An entry
    /// that is not listed is unknown: FluentFTP drops some link forms from its listings.
    /// </summary>
    private async Task<RemoteEntryKind> ReadEntryKindAsync(
        AsyncFtpClient client,
        string parent,
        string name,
        CancellationToken ct)
    {
        _keptListing = null;
        long readAt = _clock.GetTimestamp();
        FtpListItem[] items = await client.GetListing(parent, FtpListOption.Auto, ct).ConfigureAwait(false);
        Dictionary<string, List<RemoteEntryKind>> entries = new(StringComparer.Ordinal);
        Dictionary<string, List<RemoteEntryKind>> trusted = new(StringComparer.Ordinal);
        foreach (IGrouping<string, FtpListItem> group in items.GroupBy(static item => item.Name, StringComparer.Ordinal))
        {
            entries[group.Key] = group.Select(ClassifyForDelete).ToList();

            // A name the LIST parser trimmed is not the server's name, so it is never answered from
            // here. MLSD keeps names as they are, and FluentFTP keeps no raw line for it.
            if (client.HasFeature(FtpCapability.MLST)
                || group.All(item => item.Input?.EndsWith(group.Key, StringComparison.Ordinal) == true))
            {
                trusted[group.Key] = entries[group.Key];
            }
        }

        _keptListing = new KeptListing(client, parent, readAt, trusted);

        if (!entries.TryGetValue(name, out List<RemoteEntryKind>? kinds))
        {
            return RemoteEntryKind.Unknown;
        }

        if (kinds.Count > 1)
        {
            throw new RemoteNameRefusedException(RemoteNameRefusalReason.RepeatedName, name);
        }

        return kinds[0];
    }

    /// <summary>
    /// Sends DELE without a new listing for a name the kept listing shows exactly once, as a file.
    /// That is the only thing the kept listing is trusted for: DELE neither recurses nor follows a
    /// link, so a stale answer cannot widen the delete. Anything but a removal needs a fresh listing.
    /// A silent reconnect of FluentFTP keeps the same client, and so the kept listing.
    /// </summary>
    private async Task<KeptDelete> TryDeleteKeptFileAsync(
        AsyncFtpClient client,
        string path,
        string parent,
        string name,
        CancellationToken ct)
    {
        // The client is compared too: a forced disconnect does not hold the lock, so an operation
        // still running can leave a listing behind after it.
        if (_keptListing is not { } kept
            || !ReferenceEquals(kept.Client, client)
            || !string.Equals(kept.Parent, parent, StringComparison.Ordinal)
            || _clock.GetElapsedTime(kept.ReadAt) > KeptListingLifetime
            || !kept.Entries.TryGetValue(name, out List<RemoteEntryKind>? kinds)
            || kinds is not [RemoteEntryKind.File])
        {
            return KeptDelete.NotKept;
        }

        try
        {
            await client.DeleteFile(path, ct).ConfigureAwait(false);
        }
        catch (FtpCommandException)
        {
            return KeptDelete.Refused;
        }

        kept.Entries.Remove(name);
        return KeptDelete.Deleted;
    }

    /// <summary>
    /// Like the listing classification, but a directory must be stated as one by every source that
    /// speaks: it is the only kind whose contents get deleted.
    /// </summary>
    private static RemoteEntryKind ClassifyForDelete(FtpListItem item)
    {
        if (!string.IsNullOrEmpty(item.LinkTarget))
        {
            return RemoteEntryKind.SymbolicLink;
        }

        RemoteEntryKind kind = ClassifyListItem(item);
        bool contradicted = item.Type != FtpObjectType.Directory
            || item.RawPermissions is { Length: >= TypedPermissionsLength } permissions && permissions[0] != 'd';

        return kind == RemoteEntryKind.Directory && contradicted ? RemoteEntryKind.Unknown : kind;
    }

    /// <summary>
    /// Removes what may be a link: one DELE, then one RMD that only succeeds on an empty folder.
    /// When both are refused, the refusal of the DELE is the one reported.
    /// </summary>
    private static async Task DeleteWithoutRecursionAsync(
        AsyncFtpClient client,
        string path,
        CancellationToken ct)
    {
        try
        {
            await client.DeleteFile(path, ct).ConfigureAwait(false);
        }
        catch (FtpCommandException deleteRefusal)
        {
            try
            {
                await RemoveEmptyDirectoryAsync(client, path, ct).ConfigureAwait(false);
            }
            catch (FtpCommandException)
            {
                ExceptionDispatchInfo.Throw(deleteRefusal);
            }
        }
    }

    /// <summary>
    /// A bare RMD: FluentFTP only offers a recursive folder delete. Callers pass paths that have been
    /// through <see cref="PrepareDeletePath"/> or the child name guard, so no line break can
    /// reach the command channel.
    /// </summary>
    private static async Task RemoveEmptyDirectoryAsync(
        AsyncFtpClient client,
        string path,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        FtpReply reply = await client.Execute("RMD " + path, ct).ConfigureAwait(false);
        if (!reply.Success)
        {
            throw new FtpCommandException(reply);
        }
    }

    /// <summary>
    /// Refuses a path that would not reach the server, or its listing, as written. The sanitizer of
    /// FluentFTP 55.1.0 changes some paths silently (white space around the whole path, a backslash)
    /// and throws on others (%, ;, |, "..", bidirectional marks), so it is asked first. A character
    /// the connection's encoding cannot write would be sent as another one. White space
    /// ending any segment is refused too, since that segment is the end of the path whenever its own
    /// folder is listed or removed.
    /// </summary>
    private static void ThrowIfRewritten(AsyncFtpClient client, string path)
    {
        string[] segments = path.Split('/');
        string? padded = Array.Find(segments, static segment => segment != segment.TrimEnd());
        if (padded is null && path == path.TrimStart() && IsSentUnchanged(client, NormalizePath(path)))
        {
            return;
        }

        throw new RemoteNameRefusedException(
            RemoteNameRefusalReason.NameNotSendable,
            padded ?? FindUnsentName(client, path));
    }

    /// <summary>
    /// Refuses to open a folder that would not reach the server as written: a path sent as something
    /// else could show another folder, or an empty one, under the name asked for. White space ending
    /// a parent segment is sent as it is, so it is not refused here.
    /// </summary>
    private static void ThrowIfFolderNotSendable(AsyncFtpClient client, string normalizedPath)
    {
        if (!IsSentUnchanged(client, normalizedPath))
        {
            throw new RemoteNameRefusedException(
                RemoteNameRefusalReason.NameNotSendable,
                FindUnsentName(client, normalizedPath));
        }
    }

    /// <summary>The first name of a refused path that is not sent as written, else its last one.</summary>
    private static string FindUnsentName(AsyncFtpClient client, string path)
    {
        string? unsent = Array.Find(
            NormalizePath(path).Split('/', StringSplitOptions.RemoveEmptyEntries),
            segment => !IsSentUnchanged(client, "/" + segment));
        return unsent
            ?? Array.FindLast(path.Split('/'), static segment => segment.Length > 0)
            ?? path;
    }

    private static bool IsSentUnchanged(AsyncFtpClient client, string path)
    {
        try
        {
            return string.Equals(SanitizerModule.SanitizePath(client, path), path, StringComparison.Ordinal)
                && SurvivesEncoding(client.Encoding, path);
        }
        catch (FtpSanitizeException)
        {
            return false;
        }
    }

    /// <summary>Whether the path reads back unchanged once written in that encoding.</summary>
    internal static bool SurvivesEncoding(Encoding? encoding, string path)
    {
        // Disconnect may dispose the client under a running operation, which clears its encoding;
        // the next command then fails by itself.
        return encoding is null
            || string.Equals(encoding.GetString(encoding.GetBytes(path)), path, StringComparison.Ordinal);
    }

    /// <summary>Checks a path that is about to be removed and returns its normalized form.</summary>
    private static string PrepareDeletePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SftpPathGuard.ThrowIfProtectedRoot(path, "delete");

        string normalizedPath = NormalizePath(path);

        // Collapsing ".." can turn an innocent looking path into the root.
        SftpPathGuard.ThrowIfProtectedRoot(normalizedPath, "delete");
        return normalizedPath;
    }

    /// <inheritdoc/>
    public Task ChmodAsync(string path, short mode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        throw new NotSupportedException("Changing POSIX permissions is not supported for FTP connections.");
    }

    /// <inheritdoc/>
    public async Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);

        // The server is free to accept a folder moved under itself, and the tree is then unreachable.
        string source = NormalizePath(oldPath);
        string destination = NormalizePath(newPath);
        if (destination == source || destination.StartsWith(source.TrimEnd('/') + "/", StringComparison.Ordinal))
        {
            throw new RemoteNameRefusedException(
                RemoteNameRefusalReason.DestinationInsideSource,
                source[(source.LastIndexOf('/') + 1)..]);
        }

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AsyncFtpClient client = GetConnectedClient();
            ThrowIfRewritten(client, oldPath);
            ThrowIfRewritten(client, newPath);

            _keptListing = null;

            // RNFR/RNTO is free to replace the destination on many servers, so an existing
            // file or folder there is refused first. The window between this check and the
            // rename remains; it is the strongest guarantee FTP can give. MoveFile is not
            // used: it only finds a file at the source, so no folder could be renamed.
            if (await EntryExistsAsync(client, newPath, ct).ConfigureAwait(false))
            {
                throw new IOException($"Refused to rename: destination already exists: {newPath}");
            }

            if (!await EntryExistsAsync(client, oldPath, ct).ConfigureAwait(false))
            {
                throw new FileNotFoundException($"Cannot rename: source not found: {oldPath}", oldPath);
            }

            await client.Rename(oldPath, newPath, ct).ConfigureAwait(false);
        }
        finally
        {
            _opLock.Release();
        }
    }

    private static async Task<bool> EntryExistsAsync(AsyncFtpClient client, string path, CancellationToken ct)
        => await client.FileExists(path, ct).ConfigureAwait(false)
            || await client.DirectoryExists(path, ct).ConfigureAwait(false);

    /// <inheritdoc/>
    /// <remarks>
    /// Always refuses. The copy contract requires that an existing destination is never
    /// overwritten, and FTP cannot honour it: every publish available in this client reduces to a
    /// client-side existence check followed by a plain rename, and RFC 959 says nothing about what
    /// a rename onto an existing destination does. A server that silently overwrites is
    /// conformant, so a destination created after the check would be destroyed.
    /// <para>
    /// Refusing is deliberate rather than best-effort. The previous implementation copied by
    /// roundtrip through the ordinary upload, whose commit replaces an existing destination and
    /// reports success, so any missed pre-check became silent data loss. SFTP keeps the feature
    /// because <c>SSH_FXP_RENAME</c> is specified to fail when the target exists, which is a
    /// guarantee this protocol does not provide.
    /// </para>
    /// <para>
    /// Uploading is unaffected: it never promised to preserve an existing destination and still
    /// replaces one when the user asks for it.
    /// </para>
    /// </remarks>
    /// <exception cref="RemoteCopyUnsupportedException">Always thrown.</exception>
    public Task CopyAsync(
        string sourcePath,
        string destinationPath,
        bool recursive,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        throw new RemoteCopyUnsupportedException(sourcePath, destinationPath, "FTP");
    }

    /// <inheritdoc/>
    public void Disconnect()
    {
        if (_disposed && _client is null)
        {
            return;
        }

        // Bounded, the way the SFTP browser decided it: an unbounded wait pinned a thread
        // for the whole of a stalled transfer. When the lock is not obtained the client is
        // torn down under the operation that holds it, which is what unblocks that
        // operation.
        // The rollback of a cancelled upload pauses and may reconnect. It is bounded, and tearing
        // the client down under it leaves the temporary file on the server, so it gets longer.
        bool lockTaken = _opLock.Wait(_disconnectLockTimeout)
            || (_cancelledUploadRollbackRunning && _opLock.Wait(_cancelledRollbackDisconnectTimeout));
        bool disconnected;
        try
        {
            disconnected = DisconnectCore();
        }
        finally
        {
            if (lockTaken)
            {
                _opLock.Release();
            }
        }

        if (disconnected)
        {
            Disconnected?.Invoke(null);
        }
    }

    /// <inheritdoc/>
    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_disposed && _client is null)
        {
            return;
        }

        bool disconnected;
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            disconnected = DisconnectCore();
        }
        finally
        {
            _opLock.Release();
        }

        if (disconnected)
        {
            Disconnected?.Invoke(null);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();

        // The lock is deliberately not disposed: an operation still awaiting it would meet
        // an ObjectDisposedException instead of the client teardown it is about to observe.
        // Same decision as the SFTP browser, which pins it by test.
    }

    private bool DisconnectCore()
    {
        if (_client is null)
        {
            return false;
        }

        _client.Dispose();
        _client = null;
        _keptListing = null;
        _connected = false;
        _host = null;
        _username = null;
        _port = 0;

        // A reconnect is where the user gets a fresh chance to act on a residue, and where
        // the server may have changed under them. Staying silent across it would make the
        // warning depend on how long the application had been running.
        _residueReporter.Reset();
        return true;
    }

    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        // Ensure path starts with /
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        // Collapse . and .. so the current directory cannot accumulate segments that every
        // listed path would then inherit; the collapse also removes a trailing slash.
        return RemotePathNormalizer.Collapse(path);
    }

    internal static string ResolvePath(string path, string currentDirectory)
    {
        if (path.StartsWith('/'))
        {
            return NormalizePath(path);
        }

        // Relative path: resolve against current directory
        string basePath = currentDirectory.TrimEnd('/');
        return NormalizePath($"{basePath}/{path}");
    }

    internal static string CreateUploadTempRemotePath(string finalRemotePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalRemotePath);

        return StagingFileName.BuildRemotePath(finalRemotePath, ".part");
    }

    internal bool ValidateServerCertificate(
        string host,
        int port,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors policyErrors,
        string? policyErrorMessage,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        if (certificate is null)
        {
            throw new FtpsCertificateRejectedException(
                host,
                port,
                "(missing)",
                null,
                FtpsCertificateRejectionReason.NotPresented,
                "FTPS server did not present a certificate.");
        }

        ct.ThrowIfCancellationRequested();

        using var certificate2 = CopyCertificate(certificate);
        string fingerprint = CertificateFingerprint.ComputeSha256(certificate2);
        string validationErrors = BuildValidationErrors(policyErrors, chain, policyErrorMessage);

        var sessionEntry = _certificateStore.GetSessionEntry(host, port);
        if (sessionEntry is not null
            && FtpsCertificateStore.ConstantTimeEquals(sessionEntry.Fingerprint, fingerprint))
        {
            EnsurePinnedCertificateRemainsValid(
                host,
                port,
                certificate2,
                chain,
                policyErrors,
                validationErrors,
                fingerprint,
                sessionEntry.Source,
                isSessionPin: true);
            return true;
        }

        if (sessionEntry is not null)
        {
            throw new FtpsCertificateRejectedException(
                host,
                port,
                fingerprint,
                sessionEntry.Fingerprint,
                FtpsCertificateRejectionReason.Mismatch,
                "FTPS certificate fingerprint mismatch.")
            {
                IsSessionPin = true,
            };
        }

        var storedEntry = _certificateStore.GetEntry(host, port);
        if (storedEntry is not null)
        {
            if (!FtpsCertificateStore.ConstantTimeEquals(storedEntry.Fingerprint, fingerprint))
            {
                throw new FtpsCertificateRejectedException(
                    host,
                    port,
                    fingerprint,
                    storedEntry.Fingerprint,
                    FtpsCertificateRejectionReason.Mismatch,
                    "FTPS certificate fingerprint mismatch.");
            }

            EnsurePinnedCertificateRemainsValid(
                host,
                port,
                certificate2,
                chain,
                policyErrors,
                validationErrors,
                fingerprint,
                storedEntry.Source,
                isSessionPin: false);
            _certificateStore.RefreshLastSeen(host, port);
            return true;
        }

        var entry = CreateCertificateEntry(
            certificate2,
            fingerprint,
            validationErrors,
            policyErrors == SslPolicyErrors.None
                ? FtpsCertificateSource.SystemValidated
                : FtpsCertificateSource.UserConfirmed);

        if (policyErrors == SslPolicyErrors.None)
        {
            _certificateStore.Trust(host, port, entry);
            return true;
        }

        // What the next connection would refuse on the pin is refused now: offering to trust it
        // would give one connection and then a refusal nothing the user did explains.
        FtpsCertificateRejectionReason? firstUseFailure = FindNonOverridableFailure(
            certificate2,
            chain,
            FtpsCertificateSource.UserConfirmed);
        if (firstUseFailure is not null)
        {
            throw new FtpsCertificateRejectedException(
                host,
                port,
                fingerprint,
                null,
                firstUseFailure.Value,
                $"FTPS certificate failed non-overridable validity checks: {validationErrors}")
            {
                NotBefore = entry.NotBefore,
                NotAfter = entry.NotAfter,
            };
        }

        var prompt = new FtpsCertificatePrompt(
            host,
            port,
            fingerprint,
            entry.Subject,
            entry.Issuer,
            entry.NotBefore,
            entry.NotAfter,
            validationErrors);
        FtpsCertificateDecision decision = _certificateVerifier
            .VerifyAsync(prompt, ct)
            .GetAwaiter()
            .GetResult();

        if (decision == FtpsCertificateDecision.Accept)
        {
            _certificateStore.Trust(host, port, entry);
            return true;
        }

        if (decision == FtpsCertificateDecision.TrustOnce)
        {
            _certificateStore.TrustForSession(host, port, entry);
            return true;
        }

        throw new FtpsCertificateRejectedException(
            host,
            port,
            fingerprint,
            null,
            FtpsCertificateRejectionReason.RejectedByUser,
            "FTPS certificate was rejected.");
    }

    private static void EnsurePinnedCertificateRemainsValid(
        string host,
        int port,
        X509Certificate2 certificate,
        X509Chain? chain,
        SslPolicyErrors policyErrors,
        string validationErrors,
        string fingerprint,
        FtpsCertificateSource source,
        bool isSessionPin)
    {
        if (policyErrors == SslPolicyErrors.None
            || FindNonOverridableFailure(certificate, chain, source) is null)
        {
            return;
        }

        throw new FtpsCertificateRejectedException(
            host,
            port,
            fingerprint,
            fingerprint,
            FtpsCertificateRejectionReason.PinnedCertificateInvalid,
            $"FTPS pinned certificate failed non-overridable validity checks: {validationErrors}")
        {
            IsSessionPin = isSessionPin,
        };
    }

    /// <summary>
    /// What refuses a certificate the system does not trust, whatever the user answers; null when
    /// nothing does. Shared by the first-use check and the pinned check, so both agree.
    /// </summary>
    private static FtpsCertificateRejectionReason? FindNonOverridableFailure(
        X509Certificate2 certificate,
        X509Chain? chain,
        FtpsCertificateSource source)
    {
        var now = DateTimeOffset.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime()
            || now > certificate.NotAfter.ToUniversalTime())
        {
            return FtpsCertificateRejectionReason.OutsideValidityPeriod;
        }

        return chain?.ChainStatus.Any(status => IsNonOverridableChainError(status.Status, source)) == true
            ? FtpsCertificateRejectionReason.NonOverridableChainError
            : null;
    }

    /// <summary>
    /// Whether a chain status on a pinned certificate refuses the connection regardless of the pin.
    /// </summary>
    /// <remarks>
    /// A pin the system validated was trusted on the strength of a chain the system could check.
    /// When the revocation status of that chain can no longer be determined, the one adversary a
    /// pin exists against - a stolen, since-revoked key whose holder blocks OCSP and CRL - is
    /// precisely who passes. A self-signed pin the user confirmed never had a checkable status
    /// and keeps its behaviour.
    /// </remarks>
    internal static bool IsNonOverridableChainError(X509ChainStatusFlags status, FtpsCertificateSource source)
    {
        X509ChainStatusFlags nonOverridable = NonOverridableChainErrors;
        if (source == FtpsCertificateSource.SystemValidated)
        {
            nonOverridable |= X509ChainStatusFlags.RevocationStatusUnknown
                | X509ChainStatusFlags.OfflineRevocation;
        }

        return (status & nonOverridable) != 0;
    }

    /// <summary>
    /// Classifies an FTP entry that the library did not report as a link or a directory.
    /// </summary>
    /// <remarks>
    /// The permission string comes in two shapes and they must not be confused. A ten-character value
    /// carries an explicit type character first (<c>-rw-r--r--</c>), so that character is authoritative.
    /// A nine-character value is mode-only (<c>rw-r--r--</c>) and says nothing at all about the type, so
    /// reading its first character as a type would classify a plain file by whichever permission bit
    /// happened to be first.
    /// <para>
    /// Without a type character, the library's own value is all there is. Any value other than
    /// <see cref="FtpObjectType.File"/> is one this build cannot interpret, so the entry is not treated as
    /// a regular file.
    /// <para>
    /// One residue is worth naming rather than hiding: <see cref="FtpObjectType.File"/> is itself that
    /// enum's zero value, so an item whose type was never assigned is indistinguishable here from one
    /// positively reported as a file. That is the same shape this change removed from
    /// <see cref="RemoteEntryKind"/>, and it cannot be fixed from this side without also refusing every
    /// genuine file that a server lists without permissions. Whether the library can ever leave the value
    /// unset is a property of its parsers, not of this mapper.
    /// </para>
    /// </para>
    /// </remarks>
    private static RemoteEntryKind ClassifyFtpEntry(FtpObjectType type, string? rawPermissions)
    {
        if (rawPermissions is { Length: >= TypedPermissionsLength })
        {
            return rawPermissions[0] switch
            {
                'd' => RemoteEntryKind.Directory,
                'l' => RemoteEntryKind.SymbolicLink,
                'p' => RemoteEntryKind.Fifo,
                's' => RemoteEntryKind.Socket,
                'c' or 'b' => RemoteEntryKind.Device,
                '-' => RemoteEntryKind.File,

                // An explicit type character this build does not recognise. The server stated a type and
                // we cannot read it, which is precisely the case that must not become a regular file.
                _ => RemoteEntryKind.Unknown,
            };
        }

        return type == FtpObjectType.File ? RemoteEntryKind.File : RemoteEntryKind.Unknown;
    }

    private static RemoteEntryKind ClassifyListItem(FtpListItem item)
        => item.Type switch
        {
            FtpObjectType.Link => RemoteEntryKind.SymbolicLink,
            FtpObjectType.Directory => RemoteEntryKind.Directory,
            _ => ClassifyFtpEntry(item.Type, item.RawPermissions),
        };

    /// <summary>
    /// Maps a raw listing: the kept entries, the raw names, and how many names were refused.
    /// The dot entries are skipped and are not a refusal.
    /// </summary>
    internal static (List<SftpFileInfo> Entries, List<string> RawNames, int Refused) MapListing(
        IReadOnlyCollection<FtpListItem> items,
        string parentPath)
    {
        List<SftpFileInfo> result = new();

        // Presence is read from the RAW listing, not from the mapped one. The mapper
        // drops entries whose name fails the path guard, so a residue whose original is
        // sitting right there, unmapped, would otherwise be reported as orphaned.
        List<string> rawNames = new(items.Count);
        int refused = 0;

        foreach (FtpListItem item in items)
        {
            if (item.Name is "." or "..")
            {
                continue;
            }

            rawNames.Add(item.Name);

            SftpFileInfo? mapped = MapFtpItemToFileInfo(item, parentPath);
            if (mapped is not null)
            {
                result.Add(mapped);
            }
            else
            {
                refused++;
            }
        }

        return (result, rawNames, refused);
    }

    internal static SftpFileInfo? MapFtpItemToFileInfo(FtpListItem item, string parentPath)
    {
        // The server names the entry, and that name becomes a path every operation trusts.
        // A name that is not a single clean segment is refused here, at the boundary.
        if (!SftpPathGuard.IsValidChildName(item.Name))
        {
            return null;
        }

        RemoteEntryKind kind = ClassifyListItem(item);
        bool isDirectory = kind == RemoteEntryKind.Directory;
        long size = isDirectory ? 0 : Math.Max(0, item.Size);
        DateTime lastModified = item.Modified == default
            ? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
            : DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc);
        string permissions = string.IsNullOrEmpty(item.RawPermissions)
            ? isDirectory ? "rwxr-xr-x" : "rw-r--r--"
            : item.RawPermissions.Length >= TypedPermissionsLength
                ? item.RawPermissions[1..TypedPermissionsLength]
                : item.RawPermissions;
        string owner = string.IsNullOrEmpty(item.RawOwner) ? "-" : item.RawOwner;
        string group = string.IsNullOrEmpty(item.RawGroup) ? "-" : item.RawGroup;
        string fullPath = parentPath.TrimEnd('/') + "/" + item.Name;

        return new SftpFileInfo(
            Name: item.Name,
            FullPath: fullPath,
            Kind: kind,
            Size: size,
            LastModified: lastModified,
            Permissions: permissions,
            Owner: owner,
            Group: group);
    }

    /// <summary>
    /// Builds the FluentFTP configuration for a connection attempt.
    /// </summary>
    /// <remarks>
    /// Revocation checking is enabled with encryption rather than unconditionally: FluentFTP maps
    /// it onto the TLS chain policy, so turning it on for a plaintext connection would configure a
    /// check that never runs. Without it the chain is built with
    /// <c>X509RevocationMode.NoCheck</c>, so <c>X509ChainStatusFlags.Revoked</c> can never reach
    /// the pinned-certificate guard and its non-overridable check is unreachable in practice.
    /// </remarks>
    internal static FtpConfig CreateConfig(bool passiveMode, bool useSsl)
    {
        return new FtpConfig
        {
            EncryptionMode = useSsl ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None,
            DataConnectionEncryption = useSsl,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ValidateCertificateRevocation = useSsl,
            DataConnectionType = passiveMode
                ? FtpDataConnectionType.AutoPassive
                : FtpDataConnectionType.AutoActive,
            ConnectTimeout = DefaultTimeoutMilliseconds,
            ReadTimeout = DefaultTimeoutMilliseconds,
            DataConnectionConnectTimeout = DefaultTimeoutMilliseconds,
            DataConnectionReadTimeout = DefaultTimeoutMilliseconds,
        };
    }

    private static void ThrowIfFailed(FtpStatus status, string remotePath, string operation)
    {
        if (status == FtpStatus.Failed)
        {
            throw new IOException($"FTP {operation} failed for '{remotePath}'.");
        }
    }

    /// <summary>
    /// Removes what a failed upload left, without ever throwing. After a cancellation a server can
    /// answer errors for a moment while it ends the transfer, so the attempt is repeated; a dead
    /// link is given up at once, since the operation lock is held meanwhile.
    /// </summary>
    private static async Task RollbackUploadTempFileAsync(
        AsyncFtpClient client,
        string tempRemotePath,
        bool cancelled)
    {
        int attempts = cancelled ? CancelledUploadRollbackAttempts : 1;
        Exception? failure = null;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (cancelled)
            {
                await Task.Delay(CancelledUploadRollbackPause, CancellationToken.None).ConfigureAwait(false);
            }

            try
            {
                if (await client.FileExists(tempRemotePath, CancellationToken.None).ConfigureAwait(false))
                {
                    await client.DeleteFile(tempRemotePath, CancellationToken.None).ConfigureAwait(false);
                    return;
                }

                failure = null;
            }
            catch (FtpException ex) when (!IsConnectionFailure(ex))
            {
                failure = ex;
            }
            catch (Exception ex)
            {
                failure = ex;
                break;
            }
        }

        if (failure is not null)
        {
            FileLogger.Warn($"FTP temp upload rollback failed ({failure.GetType().Name}, HResult 0x{failure.HResult:X8}).");
        }
    }

    /// <summary>Whether a timeout or a socket error is the exception or one it wraps.</summary>
    private static bool IsConnectionFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is TimeoutException or IOException or SocketException)
            {
                return true;
            }
        }

        return false;
    }

    private static X509Certificate2 CopyCertificate(X509Certificate certificate)
    {
        var rawCertificate = certificate.Export(X509ContentType.Cert);
        return X509CertificateLoader.LoadCertificate(rawCertificate);
    }

    private static FtpsCertificateEntry CreateCertificateEntry(
        X509Certificate2 certificate,
        string fingerprint,
        string validationErrors,
        FtpsCertificateSource source)
    {
        var now = DateTimeOffset.UtcNow;
        return new FtpsCertificateEntry(
            fingerprint,
            now,
            now,
            string.IsNullOrWhiteSpace(certificate.Subject) ? "(unknown)" : certificate.Subject,
            string.IsNullOrWhiteSpace(certificate.Issuer) ? "(unknown)" : certificate.Issuer,
            new DateTimeOffset(certificate.NotBefore),
            new DateTimeOffset(certificate.NotAfter),
            source)
        {
            ValidationErrors = validationErrors
        };
    }

    private static string BuildValidationErrors(
        SslPolicyErrors policyErrors,
        X509Chain? chain,
        string? policyErrorMessage)
    {
        if (!string.IsNullOrWhiteSpace(policyErrorMessage))
        {
            return policyErrorMessage.Trim();
        }

        if (policyErrors == SslPolicyErrors.None)
        {
            return "None";
        }

        if (chain?.ChainStatus is { Length: > 0 } statuses)
        {
            var details = statuses
                .Select(static status => status.StatusInformation.Trim())
                .Where(static status => !string.IsNullOrWhiteSpace(status))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (details.Length > 0)
            {
                return string.Join("; ", details);
            }
        }

        return policyErrors.ToString();
    }

    private IProgress<FtpProgress> CreateProgress(string fileName, long totalBytes, bool isUpload)
    {
        return new SynchronousFtpProgress(progress =>
        {
            long transferredBytes = Math.Max(0, progress.TransferredBytes);
            TransferProgress?.Invoke(new SftpTransferProgress(
                fileName,
                transferredBytes,
                totalBytes,
                isUpload));
        });
    }

    private enum KeptDelete
    {
        NotKept,
        Deleted,
        Refused,
    }

    private sealed record KeptListing(
        AsyncFtpClient Client,
        string Parent,
        long ReadAt,
        Dictionary<string, List<RemoteEntryKind>> Entries);

    private sealed class SynchronousFtpProgress : IProgress<FtpProgress>
    {
        private readonly Action<FtpProgress> _handler;

        public SynchronousFtpProgress(Action<FtpProgress> handler)
        {
            _handler = handler;
        }

        public void Report(FtpProgress value)
        {
            _handler(value);
        }
    }

    private void EnsureConnected()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_connected || _host is null || _client is null)
        {
            throw new InvalidOperationException("FTP browser is not connected.");
        }
    }

    private AsyncFtpClient GetConnectedClient()
    {
        EnsureConnected();
        return _client!;
    }
}
