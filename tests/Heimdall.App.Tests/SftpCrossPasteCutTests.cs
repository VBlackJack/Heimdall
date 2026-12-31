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
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;
using Heimdall.Sftp.Tests;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// A cut from a real SFTP browser to another server removes from the source only what was copied,
/// as it was copied, and never through a recursive delete.
/// </summary>
public sealed class SftpCrossPasteCutTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Cut_KeepsAFileThatArrivedDuringTheCopy_AndItsFolder()
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard, LocalizationManager localizer) =
            await ArrangeAsync(server, () => server.AddFile("/src/proj/late.txt"), SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.Empty(server.Commands);
        Assert.True(server.Exists("/src/proj/late.txt"));
        Assert.True(server.Exists("/src/proj"));
        Assert.False(server.Exists("/src/proj/a.log"));
        Assert.False(server.Exists("/src/proj/sub"));
        Assert.Equal(localizer["SftpCutSourceFolderNotRemoved"], viewModel.StatusText);
        Assert.NotNull(clipboard.Current);
    }

    [Theory]
    [InlineData(12, 0)]
    [InlineData(3, 60)]
    public async Task Cut_KeepsAFileThatChangedDuringTheCopy(long size, int secondsLater)
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, _, LocalizationManager localizer) = await ArrangeAsync(
            server,
            () => server.AddFile("/src/proj/a.log", size, DateTime.UnixEpoch.AddSeconds(secondsLater)),
            SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.True(server.Exists("/src/proj/a.log"));
        Assert.False(server.Exists("/src/proj/sub"));
        Assert.Equal(localizer["SftpCutSourceFolderNotRemoved"], viewModel.StatusText);
    }

    [Fact]
    public async Task Cut_KeepsASingleFileThatGrewDuringTheCopy()
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, _, LocalizationManager localizer) = await ArrangeAsync(
            server,
            () => server.AddFile("/src/proj/a.log", 12),
            SftpTestKit.File("/src/proj/a.log", 3));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.True(server.Exists("/src/proj/a.log"));
        Assert.Equal(localizer["SftpCutSourceNotDeleted"], viewModel.StatusText);
    }

    [Fact]
    public async Task Cut_OfAQuietTree_RemovesItWholeWithoutARecursiveDelete()
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard, LocalizationManager localizer) =
            await ArrangeAsync(server, () => { }, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.Empty(server.Commands);
        Assert.False(server.Exists("/src/proj"));
        Assert.Null(clipboard.Current);
        Assert.Equal(localizer["SftpStatusPasteComplete"], viewModel.StatusText);
    }

    [Fact]
    public async Task Cut_OfAFileThatChangedSinceItWasListed_StillMovesIt()
    {
        using ScriptedSftpTree server = Project();
        // Written to after the pane listed it with three bytes, and before the paste.
        server.AddFile("/src/proj/a.log", 12, DateTime.UnixEpoch.AddSeconds(60));
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard, LocalizationManager localizer) =
            await ArrangeAsync(server, () => { }, SftpTestKit.File("/src/proj/a.log", 3));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.False(server.Exists("/src/proj/a.log"));
        Assert.Null(clipboard.Current);
        Assert.Equal(localizer["SftpStatusPasteComplete"], viewModel.StatusText);
    }

    [Fact]
    public async Task Cut_OfAFolder_SaysThatTheSourceIsBeingRemoved()
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, _, LocalizationManager localizer) =
            await ArrangeAsync(server, () => { }, SftpTestKit.Directory("/src/proj"));
        string? shown = null;
        server.Removed = _ => shown ??= viewModel.TransferStatusText;

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.Equal(localizer.Format("SftpStatusRemovingCutSource", "proj"), shown);
    }

    [Fact]
    public async Task Cut_CancelledWhileTheSourceIsBeingRemoved_SaysThatTheCopyIsComplete()
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard, LocalizationManager localizer) =
            await ArrangeAsync(server, () => { }, SftpTestKit.Directory("/src/proj"));
        server.Removed = _ => viewModel.CancelTransferCommand.Execute(null);

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.False(server.Exists("/src/proj/a.log"));
        Assert.True(server.Exists("/src/proj/sub/b.txt"));
        Assert.Equal(localizer.Format("SftpCutSourceRemovalInterrupted", "proj"), viewModel.StatusText);
        Assert.NotNull(clipboard.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cut_LosingTheSessionWhileTheSourceIsBeingRemoved_SaysThatTheCopyIsComplete(bool timedOut)
    {
        using ScriptedSftpTree server = Project();
        (EmbeddedSftpViewModel viewModel, _, LocalizationManager localizer) =
            await ArrangeAsync(server, () => { }, SftpTestKit.Directory("/src/proj"));
        int removed = 0;
        server.Removed = _ => removed++;
        server.RemovalFailure = _ => removed == 0
            ? null
            : timedOut ? new SshOperationTimeoutException("late") : new SshConnectionException("lost");

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.Equal(1, removed);
        Assert.Equal(localizer.Format("SftpCutSourceRemovalInterrupted", "proj"), viewModel.StatusText);
    }

    private static ScriptedSftpTree Project()
    {
        ScriptedSftpTree server = new();
        server.AddDirectory("/src");
        server.AddDirectory("/src/proj");
        server.AddFile("/src/proj/a.log", 3);
        server.AddDirectory("/src/proj/sub");
        server.AddFile("/src/proj/sub/b.txt", 3);
        return server;
    }

    private static async Task<(EmbeddedSftpViewModel, RemoteClipboardService, LocalizationManager)> ArrangeAsync(
        ScriptedSftpTree server,
        Action onFirstDownload,
        SftpFileInfo cut)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        // The decorator the panes wrap their browser in, so that the removal is asked through it.
        LoggingRemoteBrowser source = new(
            new DownloadingBrowser(server.Browser, onFirstDownload),
            new DiscardingLog(),
            () => true,
            "SFTP",
            "host.invalid");
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = RefusedNamesCrossPasteTests.Arrange(
            new NoClobberTargetBrowser(), source, SftpClipboardMode.Cut, localizer,
            RefusedNamesCrossPasteTests.SourceEndpoint, cut);
        return (viewModel, clipboard, localizer);
    }

    private sealed class DiscardingLog : ISessionOperationLog
    {
        public void LogOperation(SessionOperationRecord record)
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// The real SFTP browser with downloads answered here, since the scripted session moves no bytes.
    /// </summary>
    private sealed class DownloadingBrowser(SftpBrowser inner, Action onFirstDownload)
        : IRemoteBrowser, IRemoteCopiedTreeDeleteCapability
    {
        private bool _downloaded;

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

        public IRemoteCopiedTreeDeleter? CopiedTreeDeleter
            => ((object)inner as IRemoteCopiedTreeDeleteCapability)?.CopiedTreeDeleter;

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => inner.ListDirectoryAsync(path, ct);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult("/");

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public async Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        {
            await File.WriteAllBytesAsync(localPath, [1, 2, 3], ct);
            if (!_downloaded)
            {
                _downloaded = true;
                onFirstDownload();
            }
        }

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
            => throw new NotSupportedException();

        public void Disconnect()
        {
        }

        public void Dispose()
        {
        }
    }
}
