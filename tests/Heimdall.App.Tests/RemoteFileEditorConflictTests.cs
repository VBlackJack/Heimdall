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
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// What the external editor does when the saved file changed on the server since it was opened:
/// it asks, and each answer does what it says. Driven through registered sessions and a browser
/// that reports the stamp the test sets, since a real server is not needed for the decision.
/// </summary>
public sealed class RemoteFileEditorConflictTests
{
    private const int TestTimeoutMs = 30000;
    private const string RemotePath = "/remote/notes.txt";

    private static readonly RemoteFileStamp Opened = new(Size: 10, MtimeUnixSeconds: 1_000);
    private static readonly RemoteFileStamp ChangedByAnother = new(Size: 10, MtimeUnixSeconds: 2_000);

    [Fact]
    public async Task AnUnchangedFile_IsUploadedWithoutAQuestion()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        await harness.SaveAsync();

        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(1, harness.Browser.UploadCount);
        Assert.Equal([(RemotePath, true)], harness.Uploaded);
    }

    [Fact]
    public async Task AFileSavedTwice_DoesNotTakeItsOwnSaveForAChange()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        await harness.SaveAsync();

        // The server dates a replaced file with its own write time and reports the new size:
        // a stamp that was not read again after the upload would call that a change.
        Assert.Equal(1, harness.Browser.UploadCount);
        harness.AllowAnotherSave();
        await harness.SaveAsync();

        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(2, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task AChangedFile_AsksOnceAndCancelSendsNothing()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Cancel;

        await harness.SaveAsync();

        Assert.Equal(1, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.UploadCount);
        Assert.Empty(harness.Uploaded);
        Assert.Empty(harness.Reloads);
        Assert.Equal(new RemoteEditConflict(RemotePath, IsSudo: false), harness.LastQuestion);
    }

    [Fact]
    public async Task AfterCancel_TheSameCopyIsNotAskedAboutAgainByTheTrailingEvents()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Cancel;
        await harness.SaveAsync();

        // The watcher raises several events for one save, and the debounce timer fires after them.
        await harness.SaveAsync();
        await harness.SaveAsync();

        Assert.Equal(1, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task AfterCancel_ANewSaveOfTheCopy_IsAskedAboutAgain()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Cancel;
        await harness.SaveAsync();

        harness.EditLocalCopy();
        harness.Choice = RemoteEditConflictChoice.Overwrite;
        await harness.SaveAsync();

        Assert.Equal(2, harness.ResolverCalls);
        Assert.Equal(1, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task Overwrite_UploadsOverTheChangeAndRecordsTheNewStamp()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Overwrite;

        await harness.SaveAsync();

        Assert.Equal(1, harness.ResolverCalls);
        Assert.Equal(1, harness.Browser.UploadCount);
        Assert.Equal([(RemotePath, true)], harness.Uploaded);

        // The change was accepted: the next save compares against what the server holds now.
        harness.AllowAnotherSave();
        await harness.SaveAsync();
        Assert.Equal(1, harness.ResolverCalls);
        Assert.Equal(2, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task Reload_SendsNothingAndAsksTheApplicationToReopenTheFile()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Reload;

        await harness.SaveAsync();

        Assert.Equal(0, harness.Browser.UploadCount);
        Assert.Equal([(RemotePath, false)], harness.Reloads);
        Assert.Empty(harness.Uploaded);
    }

    [Fact]
    public async Task AStampThatCannotBeRead_IsNeverAskedAbout_AndNothingIsSent()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.Browser.StatFails = true;
        harness.Choice = RemoteEditConflictChoice.Cancel;

        await harness.SaveAsync();

        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task AFileThatIsGoneFromTheServer_IsAskedAbout()
    {
        using Harness harness = Harness.Create(Opened, remote: null);
        harness.Choice = RemoteEditConflictChoice.Cancel;

        await harness.SaveAsync();

        Assert.Equal(1, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task AStampUnknownAtTheOpen_IsAskedAboutAtTheFirstSave()
    {
        using Harness harness = Harness.Create(opened: null, remote: Opened);
        harness.Choice = RemoteEditConflictChoice.Cancel;

        await harness.SaveAsync();

        Assert.Equal(1, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task WithNoResolver_AChangedFileIsNeverOverwritten()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Editor.ConflictResolver = null;

        await harness.SaveAsync();

        Assert.Equal(0, harness.Browser.UploadCount);
        Assert.Empty(harness.Uploaded);
    }

    [Fact]
    public async Task AResolverThatFails_DoesNotLetTheSaveThrough()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Editor.ConflictResolver = (_, _) => throw new InvalidOperationException("dialog failed");

        await harness.SaveAsync();

        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task ASessionThatRecordsNothing_IsUploadedWithoutLookingForAChange()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Session.Baseline = null;

        await harness.SaveAsync();

        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.StatCount);
        Assert.Equal(1, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task TheStamp_IsReadBeforeTheUpload_AndAgainAfterIt()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        await harness.SaveAsync();

        Assert.Equal(["stat", "upload", "stat"], harness.Browser.Calls);
    }

    [Fact]
    public async Task OpeningAFile_ReadsItsStampBeforeItDownloadsIt()
    {
        StampBrowser browser = new() { Remote = Opened };
        string missingEditor = Path.Combine(Path.GetTempPath(), $"no-such-editor-{Guid.NewGuid():N}.exe");
        using RemoteFileEditor editor = new(browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance, missingEditor);

        await Assert.ThrowsAsync<ExternalEditorLaunchException>(() => editor.EditFileAsync(RemotePath));

        Assert.Equal(["stat", "download"], browser.Calls);
    }

    private sealed class Harness : IDisposable
    {
        private int _resolverCalls;

        private Harness(StampBrowser browser, RemoteFileEditor editor, EditSession session, string directory)
        {
            Browser = browser;
            Editor = editor;
            Session = session;
            Directory = directory;
        }

        public StampBrowser Browser { get; }

        public RemoteFileEditor Editor { get; }

        public EditSession Session { get; }

        public string Directory { get; }

        public RemoteEditConflictChoice Choice { get; set; } = RemoteEditConflictChoice.Cancel;

        public RemoteEditConflict? LastQuestion { get; private set; }

        public int ResolverCalls => Volatile.Read(ref _resolverCalls);

        public List<(string Path, bool Success)> Uploaded { get; } = [];

        public List<(string Path, bool IsSudo)> Reloads { get; } = [];

        public static Harness Create(RemoteFileStamp? opened, RemoteFileStamp? remote)
        {
            string directory = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            string local = Path.Combine(directory, "notes.txt");
            File.WriteAllText(local, "the first local edit, longer than ten bytes");

            StampBrowser browser = new() { Remote = remote, LocalPath = local };
            RemoteFileEditor editor = new(browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance);
            EditSession session = new()
            {
                RemotePath = RemotePath,
                LocalPath = local,
                IsSudo = false,
                Baseline = new RemoteFileBaseline(opened),
                LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1),
            };
            Assert.True(editor.AddSessionForTesting(session));

            Harness harness = new(browser, editor, session, directory);
            editor.ConflictResolver = (conflict, _) =>
            {
                Interlocked.Increment(ref harness._resolverCalls);
                harness.LastQuestion = conflict;
                return Task.FromResult(harness.Choice);
            };
            editor.FileUploaded += (path, success) => harness.Uploaded.Add((path, success));
            editor.ReloadRequested += (path, isSudo) => harness.Reloads.Add((path, isSudo));
            return harness;
        }

        public async Task SaveAsync()
        {
            Editor.TriggerOnFileChangedForTesting(Session);
            Task upload = Session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
            await upload.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));
        }

        /// <summary>Lets the debounce window pass, as two seconds of the editor's own time would.</summary>
        public void AllowAnotherSave()
            => Session.LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1);

        /// <summary>A new save by the user: the staged copy changes.</summary>
        public void EditLocalCopy()
        {
            File.WriteAllText(Session.LocalPath, "the second local edit, which is longer still than the first one");
            File.SetLastWriteTimeUtc(Session.LocalPath, DateTime.UtcNow.AddMinutes(1));
        }

        public void Dispose()
        {
            Editor.Dispose();
            Session.Dispose();
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class StampBrowser : IRemoteBrowser
    {
        private int _uploadCount;
        private int _statCount;

        public RemoteFileStamp? Remote { get; set; }

        public bool StatFails { get; set; }

        public string LocalPath { get; set; } = string.Empty;

        public List<string> Calls { get; } = [];

        public int UploadCount => Volatile.Read(ref _uploadCount);

        public int StatCount => Volatile.Read(ref _statCount);

        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
        {
            Calls.Add("stat");
            Interlocked.Increment(ref _statCount);
            return StatFails
                ? throw new InvalidOperationException("stat failed")
                : Task.FromResult(Remote);
        }

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        {
            Calls.Add("download");
            File.WriteAllText(localPath, "downloaded");
            return Task.CompletedTask;
        }

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        {
            Calls.Add("upload");
            Interlocked.Increment(ref _uploadCount);

            // What a server does with a replaced file: the size follows the content, and the
            // modification time moves to the time of the write.
            Remote = new RemoteFileStamp(new FileInfo(localPath).Length, (Remote?.MtimeUnixSeconds ?? 1_000) + 1);
            return Task.CompletedTask;
        }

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
