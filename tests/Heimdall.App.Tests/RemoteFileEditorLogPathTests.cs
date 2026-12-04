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
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The log lines of a failed, refused or unanswered auto-upload carry the exception type and its
/// HResult, never the remote path, which can hold an account name.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class RemoteFileEditorLogPathTests : IDisposable
{
    private const int TimeoutMs = 30000;

    private static readonly RemoteFileStamp Opened = new(10, 1_000);
    private static readonly RemoteFileStamp Changed = new(10, 2_000);

    private readonly string _logDirectory;

    public RemoteFileEditorLogPathTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-path-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task AFailedAutoUpload_LogsNoRemotePath()
    {
        string marker = Guid.NewGuid().ToString("N");

        string[] lines = await SaveAndReadLogAsync(
            marker,
            new Browser { Remote = Opened, UploadFailure = new IOException("synthetic") },
            resolver: null);

        Assert.Contains(lines, line => line.Contains("auto-upload failed", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARefusedAutoUpload_LogsNoRemotePath()
    {
        string marker = Guid.NewGuid().ToString("N");

        string[] lines = await SaveAndReadLogAsync(
            marker,
            new Browser
            {
                Remote = Opened,
                UploadFailure = new RemoteEditSudoNotAuthorizedException(RemoteEditSudoAuthorization.Declined),
            },
            resolver: null);

        Assert.Contains(lines, line => line.Contains("auto-upload refused", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AConflictQuestionThatFails_LogsNoRemotePath()
    {
        string marker = Guid.NewGuid().ToString("N");

        string[] lines = await SaveAndReadLogAsync(
            marker,
            new Browser { Remote = Changed },
            resolver: (_, _) => throw new InvalidOperationException("dialog failed"));

        Assert.Contains(lines, line => line.Contains("conflict question failed", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains(marker, StringComparison.Ordinal));
    }

    private async Task<string[]> SaveAndReadLogAsync(
        string marker,
        Browser browser,
        Func<RemoteEditConflict, CancellationToken, Task<RemoteEditConflictChoice>>? resolver)
    {
        string directory = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string local = Path.Combine(directory, "file.txt");
        await File.WriteAllTextAsync(local, "a local edit that is longer than ten bytes");
        try
        {
            using RemoteFileEditor editor = new(browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance);
            editor.ConflictResolver = resolver;
            using EditSession session = new()
            {
                RemotePath = $"/remote/{marker}.txt",
                LocalPath = local,
                IsSudo = false,
                Baseline = new RemoteFileBaseline(Opened),
                LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1),
            };

            editor.TriggerOnFileChangedForTesting(session);
            Task upload = session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
            await upload.WaitAsync(TimeSpan.FromMilliseconds(TimeoutMs));

            FileLogger.Flush();
            string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
            return File.ReadAllLines(path);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class Browser : IRemoteBrowser
    {
        public RemoteFileStamp? Remote { get; set; }

        public Exception? UploadFailure { get; set; }

        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
            => Task.FromResult(Remote);

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => UploadFailure is null ? Task.CompletedTask : Task.FromException(UploadFailure);

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult("/");

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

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
}
