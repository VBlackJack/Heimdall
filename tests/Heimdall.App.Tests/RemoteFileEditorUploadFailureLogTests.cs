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
/// What the log holds for an auto-upload that failed: the type of the failure, never its text,
/// which can carry remote content.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class RemoteFileEditorUploadFailureLogTests : IDisposable
{
    private const string Marker = "MARKER-xyz-remote-text";
    private const int TimeoutMs = 30000;

    private readonly string _logDirectory;

    public RemoteFileEditorUploadFailureLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-upload-log-{Guid.NewGuid():N}");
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
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public async Task AFailedAutoUpload_LogsTheExceptionTypeAndNotItsText()
    {
        using RemoteFileEditor editor = new(
            new FailingUploadBrowser(new InvalidOperationException(Marker)),
            new HostKeyStore(),
            RejectingHostKeyVerifier.Instance);
        using EditSession session = new()
        {
            RemotePath = $"/remote/{Guid.NewGuid():N}.txt",
            LocalPath = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"), "file.txt"),
            IsSudo = false,
            LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1)
        };

        editor.TriggerOnFileChangedForTesting(session);
        long deadline = Environment.TickCount64 + TimeoutMs;
        while (session.CurrentUpload is null && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
        }

        Assert.NotNull(session.CurrentUpload);
        await session.CurrentUpload.WaitAsync(TimeSpan.FromMilliseconds(TimeoutMs));

        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        string[] lines = File.ReadAllLines(path)
            .Where(line => line.Contains("auto-upload failed", StringComparison.Ordinal))
            .ToArray();

        string line = Assert.Single(lines);
        Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, line, StringComparison.Ordinal);
    }

    private sealed class FailingUploadBrowser(Exception failure) : IRemoteBrowser
    {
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

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(
            string? path = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) =>
            Task.FromResult(CurrentDirectory);

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DownloadFileAsync(
            string remotePath,
            string localPath,
            CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task UploadFileAsync(
            string localPath,
            string remotePath,
            CancellationToken ct = default) =>
            Task.FromException(failure);

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default) =>
            Task.CompletedTask;

        public void Disconnect()
        {
        }

        public void Dispose()
        {
        }
    }
}
