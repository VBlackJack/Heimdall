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

namespace Heimdall.Sftp;

/// <summary>
/// Common interface for remote file browser implementations (SFTP, FTP).
/// Allows the embedded file browser view to work with any transport protocol.
/// </summary>
/// <remarks>
/// This interface is the deliberate common subset shared by the SFTP and FTP
/// implementations. Protocol-specific signals, such as SSH security events on
/// <see cref="SftpBrowser"/> and TLS state on <see cref="FtpBrowser"/>, are
/// exposed on the concrete types rather than on this interface.
/// </remarks>
public interface IRemoteBrowser : IDisposable
{
    /// <summary>Raised when the current working directory changes.</summary>
    event Action<string>? DirectoryChanged;

    /// <summary>Raised during file transfers to report progress.</summary>
    event Action<SftpTransferProgress>? TransferProgress;

    // This event is shared because both SFTP and FTP replacement fallbacks can be non-atomic.
    /// <summary>
    /// Raised with an informational caveat for an operation that still succeeded.
    /// Consumers must not treat the warning as an error.
    /// </summary>
    event Action<RemoteOperationWarning>? OperationWarningRaised;

    /// <summary>
    /// Raised when the connection is lost. The parameter contains an error
    /// message if the disconnection was unexpected, or null for a clean disconnect.
    /// </summary>
    event Action<string?>? Disconnected;

    /// <summary>Current remote working directory.</summary>
    string CurrentDirectory { get; }

    /// <summary>Whether the browser is connected to the remote host.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// Lists all entries in the specified directory, or the current directory if
    /// <paramref name="path"/> is null.
    /// </summary>
    Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default);

    /// <summary>Returns the current remote working directory path.</summary>
    Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default);

    /// <summary>Changes the current directory and raises <see cref="DirectoryChanged"/>.</summary>
    Task ChangeDirectoryAsync(string path, CancellationToken ct = default);

    /// <summary>Downloads a remote file to a local path.</summary>
    Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default);

    /// <summary>Downloads with explicit permission to replace a local destination.</summary>
    Task DownloadFileAsync(string remotePath, string localPath, bool overwrite, CancellationToken ct = default)
        => overwrite ? DownloadFileAsync(remotePath, localPath, ct)
            : throw new NotSupportedException("The browser does not support exclusive local publication.");

    /// <summary>Uploads a local file to a remote path.</summary>
    Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default);

    /// <summary>Uploads, stating whether the caller consented to replacing the remote destination.</summary>
    /// <remarks>
    /// <paramref name="overwrite"/> false means the caller established, from a listing, that the
    /// destination was absent, and did not consent to replacing anything. A transport whose own
    /// commit can refuse an existing name overrides this and raises
    /// <see cref="RemoteDestinationExistsException"/> for a destination that appeared since the
    /// listing. A transport with no such commit falls back here to its ordinary upload: the listing
    /// is then the only proof of absence, and a destination created between the listing and the
    /// commit is a residual race this default does not close.
    /// <para>
    /// Deliberately not routed through <see cref="IRemoteNoClobberCapability"/>. That publisher
    /// needs an SSH exec channel and a new connection per file, which chrooted
    /// <c>internal-sftp</c> accounts, Windows OpenSSH and SFTP gateways refuse; an upload of a new
    /// file must not depend on it. And refusing outright, as this default once did, made every new
    /// file on a transport that did not override it fail.
    /// </para>
    /// </remarks>
    Task UploadFileAsync(string localPath, string remotePath, bool overwrite, CancellationToken ct = default)
        => UploadFileAsync(localPath, remotePath, ct);

    /// <summary>Creates a directory on the remote host.</summary>
    Task CreateDirectoryAsync(string path, CancellationToken ct = default);

    /// <summary>Deletes a file or directory.</summary>
    Task DeleteAsync(string path, CancellationToken ct = default);

    /// <summary>Changes the POSIX permissions of a remote file or directory.</summary>
    /// <exception cref="NotSupportedException">
    /// The remote protocol does not support changing POSIX permissions.
    /// </exception>
    Task ChmodAsync(string path, short mode, CancellationToken ct = default);

    /// <summary>Renames (moves) a remote file or directory.</summary>
    Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default);

    /// <summary>
    /// Copies a remote file or directory to another path on the SAME server.
    /// <paramref name="recursive"/> applies when the source is a directory.
    /// Implementations must NOT overwrite: if <paramref name="destinationPath"/> already exists, throw <see cref="System.IO.IOException"/>.
    /// An implementation whose transport cannot honour that, because the protocol offers no commit
    /// that fails when the destination already exists, must refuse the copy outright rather than
    /// perform a best-effort one. That refusal is also an <see cref="System.IO.IOException"/>.
    /// </summary>
    Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default);

    /// <summary>
    /// Reads the size and the modification time of one remote file, in whole seconds, so an editor
    /// can tell whether the file changed since it was opened.
    /// </summary>
    /// <returns>The stamp, or <see langword="null"/> only when the file is missing; any other failure throws.</returns>
    /// <remarks>
    /// The default lists the parent folder and matches the entry by name, which is all a transport
    /// without a single-entry query can do. A listing that cannot be made throws; only a missing entry reads as null.
    /// </remarks>
    async Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        int separator = path.LastIndexOf('/');
        string name = path[(separator + 1)..];
        string parent = separator <= 0 ? "/" : path[..separator];

        IReadOnlyList<SftpFileInfo> entries = await ListDirectoryAsync(parent, ct).ConfigureAwait(false);
        foreach (SftpFileInfo entry in entries)
        {
            if (string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                return RemoteFileStamp.From(entry.Size, entry.LastModified);
            }
        }

        return null;
    }

    /// <summary>Disconnects from the remote host.</summary>
    void Disconnect();

    /// <summary>
    /// Disconnects from the remote host without blocking the caller while a transport
    /// operation is active.
    /// </summary>
    Task DisconnectAsync(CancellationToken ct = default)
    {
        return Task.Run(Disconnect, ct);
    }
}

/// <summary>
/// A browser that records its uploads and can be told which file a sent copy stands for, so the
/// record names the file the user edits and not the temporary copy that is read.
/// </summary>
public interface IRemoteCopyUpload
{
    /// <summary>Uploads <paramref name="copyPath"/>, a copy of <paramref name="originalPath"/>.</summary>
    Task UploadCopyAsync(string copyPath, string originalPath, string remotePath, CancellationToken ct = default);
}

/// <summary>The uploads of one batch.</summary>
public interface IRemoteUploadScope
{
    /// <summary>Uploads one file, as the overwrite-aware upload of <see cref="IRemoteBrowser"/> does.</summary>
    Task UploadFileAsync(string localPath, string remotePath, bool overwrite, CancellationToken ct = default);
}

/// <summary>A browser that can replace several files without reading their folder twice per file.</summary>
public interface IRemoteUploadScopeCapability
{
    /// <summary>A scope for one batch, or null when the browser underneath has none.</summary>
    IRemoteUploadScope? OpenUploadScope();
}

/// <summary>The deletions of one batch.</summary>
public interface IRemoteDeleteScope
{
    /// <summary>Deletes one entry, as <see cref="IRemoteBrowser.DeleteAsync"/> does.</summary>
    Task DeleteAsync(string path, CancellationToken ct = default);
}

/// <summary>A browser that can delete several entries without reading their folder once per entry.</summary>
public interface IRemoteDeleteScopeCapability
{
    /// <summary>A scope for one batch, or null when the browser underneath has none.</summary>
    IRemoteDeleteScope? OpenDeleteScope();
}
