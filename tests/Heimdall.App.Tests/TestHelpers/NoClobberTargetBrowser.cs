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
/// A destination browser that accepts every exclusive publication and records it. It lists nothing, so
/// a paste into it always finds an empty destination to name against.
/// </summary>
internal sealed class NoClobberTargetBrowser : IRemoteBrowser, IRemoteNoClobberCapability, IRemoteNoClobberPublisher
{
    /// <summary>Remote paths of the files published, in order.</summary>
    public List<string> PublishedFiles { get; } = [];

    /// <summary>Remote paths of the directories reserved, in order.</summary>
    public List<string> ReservedDirectories { get; } = [];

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

    public string CurrentDirectory => "/";

    public bool IsConnected => true;

    public IRemoteNoClobberPublisher? NoClobberPublisher => this;

    public Task PublishFileIfAbsentAsync(string localPath, string remotePath, CancellationToken ct = default)
    {
        PublishedFiles.Add(remotePath);
        return Task.CompletedTask;
    }

    public Task CreateDirectoryExclusiveAsync(string remotePath, CancellationToken ct = default)
    {
        ReservedDirectories.Add(remotePath);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

    public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult(CurrentDirectory);

    public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

    public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

    public Task ChmodAsync(string path, short mode, CancellationToken ct = default) => Task.CompletedTask;

    public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default) => Task.CompletedTask;

    public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
        => Task.CompletedTask;

    public void Disconnect()
    {
    }

    public void Dispose()
    {
    }
}
