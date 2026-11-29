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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The stamp a transport with no single-entry query answers with: the parent folder is listed and
/// the entry is matched by its exact name.
/// </summary>
public sealed class RemoteBrowserFileStampDefaultTests
{
    private static readonly DateTime Listed = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    [Fact]
    public async Task TheEntryOfTheListing_AnswersItsSizeAndTime()
    {
        ListingBrowser browser = new(Entry("notes.txt", "/srv/app/notes.txt", size: 77));
        IRemoteBrowser asInterface = browser;

        RemoteFileStamp? stamp = await asInterface.GetFileStampAsync("/srv/app/notes.txt");

        Assert.Equal(RemoteFileStamp.From(77, Listed), stamp);
        Assert.Equal("/srv/app", browser.ListedPath);
    }

    [Fact]
    public async Task AFileAtTheRoot_ListsTheRoot()
    {
        ListingBrowser browser = new(Entry("top.txt", "/top.txt", size: 1));
        IRemoteBrowser asInterface = browser;

        RemoteFileStamp? stamp = await asInterface.GetFileStampAsync("/top.txt");

        Assert.NotNull(stamp);
        Assert.Equal("/", browser.ListedPath);
    }

    [Fact]
    public async Task AnEntryWithAnotherName_IsNotTheFile()
    {
        ListingBrowser browser = new(
            Entry("notes.txt.bak", "/srv/app/notes.txt.bak", size: 5),
            Entry("Notes.txt", "/srv/app/Notes.txt", size: 6));
        IRemoteBrowser asInterface = browser;

        Assert.Null(await asInterface.GetFileStampAsync("/srv/app/notes.txt"));
    }

    [Fact]
    public async Task AMissingFile_HasNoStamp()
    {
        IRemoteBrowser browser = new ListingBrowser();

        Assert.Null(await browser.GetFileStampAsync("/srv/app/gone.txt"));
    }

    private static SftpFileInfo Entry(string name, string fullPath, long size)
        => new(name, fullPath, RemoteEntryKind.File, size, Listed, "rw-r--r--", "1000", "1000");

    private sealed class ListingBrowser : IRemoteBrowser
    {
        private readonly IReadOnlyList<SftpFileInfo> _entries;

        public ListingBrowser(params SftpFileInfo[] entries)
        {
            _entries = entries;
        }

        public string? ListedPath { get; private set; }

        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
        {
            ListedPath = path;
            return Task.FromResult(_entries);
        }

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult("/");

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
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
}
