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

using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.Sftp.Tests;

/// <summary>The name of the staged copy: cleaned for Windows, while the remote path still drives the upload.</summary>
public sealed class RemoteFileEditorTempNameTests
{
    [Theory]
    [InlineData("/srv/x:y.txt", "x_y.txt")]
    [InlineData("/srv/CON", "CON_")]
    [InlineData("/srv/aux.c", "aux_.c")]
    [InlineData("/srv/notes.", "notes._")]
    [InlineData("/srv/app/config.txt", "config.txt")]
    public async Task EditFileAsync_StagesTheCopyUnderACleanedName(string remotePath, string expectedName)
    {
        CapturingBrowser browser = new();
        string missingEditor = Path.Combine(Path.GetTempPath(), $"no-such-editor-{Guid.NewGuid():N}.exe");
        using RemoteFileEditor editor = new(browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance, missingEditor);

        await Assert.ThrowsAsync<ExternalEditorLaunchException>(() => editor.EditFileAsync(remotePath));

        Assert.Equal(remotePath, browser.LastRemotePath);
        Assert.NotNull(browser.LastLocalPath);
        Assert.Equal(expectedName, Path.GetFileName(browser.LastLocalPath));
    }

    private class NullBrowser : IRemoteBrowser
    {
        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult("/");

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public virtual Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default) => throw new NotSupportedException();

        public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
            => throw new NotSupportedException();

        public void Disconnect()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class CapturingBrowser : NullBrowser
    {
        public string? LastRemotePath { get; private set; }

        public string? LastLocalPath { get; private set; }

        public override Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        {
            LastRemotePath = remotePath;
            LastLocalPath = localPath;
            File.WriteAllText(localPath, "downloaded");
            return Task.CompletedTask;
        }
    }
}
