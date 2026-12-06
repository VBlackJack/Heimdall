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
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Logging;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// A downloaded file is dated with the modification time the server listed for it, not with the
/// time of the download; a listed time that is unknown, before 1970 or in the future is not used.
/// </summary>
public sealed class EmbeddedSftpDownloadServerTimeTests
{
    private static readonly DateTime Noon = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan ClockSlack = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task AFileInAFolderDownload_TakesTheListedTime()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        ScriptedRemoteBrowser browser = new();
        browser.AddDirectory("/srv/d", SftpTestKit.File("/srv/d/a.bin") with { LastModified = Noon });
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser);

        await viewModel.DownloadFilesAsync([SftpTestKit.Directory("/srv/d")], scratch.Path);

        Assert.Equal(Noon, File.GetLastWriteTimeUtc(Path.Combine(scratch.Path, "d", "a.bin")));
    }

    [Fact]
    public async Task ATopLevelFile_TakesTheListedTime()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        ScriptedRemoteBrowser browser = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser);

        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.bin") with { LastModified = Noon }], scratch.Path);

        Assert.Equal(Noon, File.GetLastWriteTimeUtc(Path.Combine(scratch.Path, "a.bin")));
    }

    [Fact]
    public async Task AnUnspecifiedListedTime_IsReadAsUtc()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        ScriptedRemoteBrowser browser = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser);
        DateTime unspecified = DateTime.SpecifyKind(Noon, DateTimeKind.Unspecified);

        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.bin") with { LastModified = unspecified }], scratch.Path);

        Assert.Equal(Noon, File.GetLastWriteTimeUtc(Path.Combine(scratch.Path, "a.bin")));
    }

    [Fact]
    public async Task AFutureListedTime_LeavesTheTimeOfTheDownload()
    {
        DateTime future = DateTime.UtcNow.AddDays(1);

        await AssertKeepsTheDownloadTimeAsync(future);
    }

    [Theory]
    [InlineData("1969-12-31T23:59:59Z")]
    [InlineData("1970-01-01T00:00:00Z")]
    public async Task AnUnknownOrPre1970ListedTime_LeavesTheTimeOfTheDownload(string listed)
    {
        DateTime value = DateTime.Parse(
            listed,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal);

        await AssertKeepsTheDownloadTimeAsync(value);
    }

    [Fact]
    public async Task ASkippedFile_KeepsItsLocalTime()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string existing = Path.Combine(scratch.Path, "a.bin");
        await File.WriteAllBytesAsync(existing, new byte[3]);
        File.SetLastWriteTimeUtc(existing, Noon.AddDays(-5));
        ScriptedRemoteBrowser browser = new();
        ScriptedConflictPresenter presenter = new(dialog => new FileConflictDialogResult(
            [.. dialog.Rows.Select(row => new FileConflictDecision(row.ItemIndex, FileConflictResolutionChoice.Skip))]));
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, presenter);

        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.bin") with { LastModified = Noon }], scratch.Path);

        Assert.Equal(1, presenter.CallCount);
        Assert.Empty(browser.Downloads);
        Assert.Equal(Noon.AddDays(-5), File.GetLastWriteTimeUtc(existing));
    }

    private static async Task AssertKeepsTheDownloadTimeAsync(DateTime listed)
    {
        using SftpTestKit.ScratchFolder scratch = new();
        ScriptedRemoteBrowser browser = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser);
        DateTime before = DateTime.UtcNow;

        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.bin") with { LastModified = listed }], scratch.Path);

        DateTime after = DateTime.UtcNow;
        DateTime written = File.GetLastWriteTimeUtc(Path.Combine(scratch.Path, "a.bin"));
        Assert.InRange(written, before - ClockSlack, after + ClockSlack);
    }
}

/// <summary>
/// When the server time cannot be kept the download still succeeds, and the log holds one line with
/// the type and the HResult, never a path, a file name or the text of the failure.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class EmbeddedSftpDownloadServerTimeFailureLogTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _logDirectory;

    public EmbeddedSftpDownloadServerTimeFailureLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-mtime-log-{Guid.NewGuid():N}");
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
    public async Task AFileThatVanishesBeforeItIsDated_CompletesTheJobAndLogsOneLineWithoutAPath()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        const string remotePath = "/srv/secret-folder/vanishing-name.bin";
        ScriptedRemoteBrowser inner = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(new VanishingFileBrowser(inner));

        await viewModel.DownloadFilesAsync([SftpTestKit.File(remotePath) with { LastModified = Noon }], scratch.Path);

        // A completed job leaves the list; a failed one stays for a retry.
        Assert.Single(inner.Downloads);
        Assert.Empty(viewModel.TransferJobs);
        Assert.False(viewModel.IsErrorStatus);
        FileLogger.Flush();
        string logFile = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        string[] lines = File.ReadAllLines(logFile);
        string line = Assert.Single(lines, l => l.Contains("[SftpDownload]", StringComparison.Ordinal));
        Assert.Contains(nameof(FileNotFoundException), line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        foreach (string any in lines)
        {
            Assert.DoesNotContain("secret-folder", any, StringComparison.Ordinal);
            Assert.DoesNotContain("vanishing-name", any, StringComparison.Ordinal);
            Assert.DoesNotContain(scratch.Path, any, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Wraps the scripted browser and deletes each file right after it is downloaded.</summary>
    private sealed class VanishingFileBrowser(ScriptedRemoteBrowser inner) : IRemoteBrowser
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

        public string CurrentDirectory => inner.CurrentDirectory;

        public bool IsConnected => inner.IsConnected;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => inner.ListDirectoryAsync(path, ct);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default)
            => inner.GetCurrentDirectoryAsync(ct);

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default)
            => inner.ChangeDirectoryAsync(path, ct);

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => DownloadFileAsync(remotePath, localPath, overwrite: true, ct);

        public async Task DownloadFileAsync(string remotePath, string localPath, bool overwrite, CancellationToken ct = default)
        {
            await inner.DownloadFileAsync(remotePath, localPath, overwrite, ct);
            File.Delete(localPath);
        }

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => inner.UploadFileAsync(localPath, remotePath, ct);

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
            => inner.CreateDirectoryAsync(path, ct);

        public Task DeleteAsync(string path, CancellationToken ct = default)
            => inner.DeleteAsync(path, ct);

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default)
            => inner.ChmodAsync(path, mode, ct);

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
            => inner.RenameAsync(oldPath, newPath, ct);

        public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
            => inner.CopyAsync(sourcePath, destinationPath, recursive, ct);

        public void Disconnect() => inner.Disconnect();

        public void Dispose()
        {
        }
    }
}
