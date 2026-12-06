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

using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// A scripted browser that also reports how many entry names its listings refused. It forwards every
/// operation to a <see cref="ScriptedRemoteBrowser"/> and adds the counting capability on top.
/// </summary>
internal sealed class RefusingRemoteBrowser : IRemoteBrowser, IRemoteListingWithRefusals
{
    private readonly Dictionary<string, int> _refused = new(StringComparer.Ordinal);

    public RefusingRemoteBrowser(ScriptedRemoteBrowser inner) => Inner = inner;

    public ScriptedRemoteBrowser Inner { get; }

    public event Action<string>? DirectoryChanged
    {
        add { }
        remove { }
    }

    public event Action<SftpTransferProgress>? TransferProgress
    {
        add { }
        remove { }
    }

    public event Action<RemoteOperationWarning>? OperationWarningRaised
    {
        add { }
        remove { }
    }

    public event Action<string?>? Disconnected
    {
        add { }
        remove { }
    }

    public string CurrentDirectory => Inner.CurrentDirectory;

    public bool IsConnected => Inner.IsConnected;

    /// <summary>Declares how many names the listing of a directory refused.</summary>
    public void SetRefused(string path, int count) => _refused[path] = count;

    public async Task<RemoteListing> ListDirectoryWithRefusalsAsync(string? path = null, CancellationToken ct = default)
    {
        IReadOnlyList<SftpFileInfo> entries = await Inner.ListDirectoryAsync(path, ct).ConfigureAwait(false);
        return new RemoteListing(entries, _refused.GetValueOrDefault(path ?? CurrentDirectory));
    }

    public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
        => Inner.ListDirectoryAsync(path, ct);

    public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Inner.GetCurrentDirectoryAsync(ct);

    public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Inner.ChangeDirectoryAsync(path, ct);

    public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        => Inner.DownloadFileAsync(remotePath, localPath, ct);

    public Task DownloadFileAsync(string remotePath, string localPath, bool overwrite, CancellationToken ct = default)
        => Inner.DownloadFileAsync(remotePath, localPath, overwrite, ct);

    public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        => Inner.UploadFileAsync(localPath, remotePath, ct);

    public Task UploadFileAsync(string localPath, string remotePath, bool overwrite, CancellationToken ct = default)
        => Inner.UploadFileAsync(localPath, remotePath, overwrite, ct);

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Inner.CreateDirectoryAsync(path, ct);

    public Task DeleteAsync(string path, CancellationToken ct = default) => Inner.DeleteAsync(path, ct);

    public Task ChmodAsync(string path, short mode, CancellationToken ct = default) => Inner.ChmodAsync(path, mode, ct);

    public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
        => Inner.RenameAsync(oldPath, newPath, ct);

    public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
        => Inner.CopyAsync(sourcePath, destinationPath, recursive, ct);

    public void Disconnect() => Inner.Disconnect();

    public void Dispose() => Inner.Dispose();
}
