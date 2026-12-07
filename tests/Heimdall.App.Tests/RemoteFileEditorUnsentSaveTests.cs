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
using System.Security.AccessControl;
using System.Security.Principal;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// What ends up on disk when an external-editor session closes while the last save of its file had
/// not reached the server: the staged copy is kept and marked, the application is told with the
/// file name only, and a copy that was sent, or answered for, is deleted as before.
/// </summary>
public sealed class RemoteFileEditorUnsentSaveTests
{
    private const int TestTimeoutMs = 30000;
    private const string RemotePath = "/remote/notes.txt";
    private const string FileName = "notes.txt";

    // How long the upload keeps running after the drain cancels it: well inside the drain's 2 s wait.
    private static readonly TimeSpan UploadTailAfterCancel = TimeSpan.FromMilliseconds(100);

    private static readonly RemoteFileStamp Opened = new(Size: 10, MtimeUnixSeconds: 1_000);
    private static readonly RemoteFileStamp ChangedByAnother = new(Size: 10, MtimeUnixSeconds: 2_000);

    /// <remarks>
    /// The stamp is recorded by the real open, not by a test: a copy that was only opened is not
    /// unsent, and the same copy once the user saved it again is.
    /// </remarks>
    [Fact]
    public async Task OpeningAFile_RecordsTheDownloadedCopy_SoOnlyALaterSaveIsUnsent()
    {
        StampBrowser browser = new() { Remote = Opened };
        string standInEditor = Path.Combine(Environment.SystemDirectory, "ping.exe");
        using RemoteFileEditor editor = new(browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance, standInEditor);
        string? directory = null;
        try
        {
            await editor.EditFileAsync(RemotePath);
            EditSession session = editor.ActiveSessionsForTesting[RemotePath];
            directory = Path.GetDirectoryName(session.LocalPath);

            Assert.Equal(session.ReadLocalCopyStamp(), session.LastSentLocalCopy);
            Assert.False(editor.HasUnsentSaves, "a copy that was only opened has nothing to lose");

            File.WriteAllText(session.LocalPath, "a save the server never got, longer than the download");
            File.SetLastWriteTimeUtc(session.LocalPath, DateTime.UtcNow.AddMinutes(1));

            Assert.True(editor.HasUnsentSaves);
            editor.CloseEdit(RemotePath);
            Assert.True(File.Exists(session.LocalPath), "the last save is kept, whatever the launcher did");
        }
        finally
        {
            DeleteDirectoryQuietly(directory);
        }
    }

    [Fact]
    public void ACopyThatWasOnlyOpened_IsDeletedAtClose_AndNothingIsReported()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        Assert.False(harness.Editor.HasUnsentSaves);
        harness.Editor.CloseEdit(RemotePath);

        Assert.False(File.Exists(harness.Session.LocalPath));
        Assert.Empty(harness.Kept);
    }

    [Fact]
    public void AnUnsentClose_KeepsTheCopy_MarksItForTheSweeper_AndSaysTheFileNameOnly()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.EditLocalCopy();

        // The marker exists before the keep, so rewriting it leaves the directory entry alone: only
        // the keep's own write time can make the age count from now.
        File.WriteAllBytes(Path.Combine(harness.Directory, EditorTempPaths.KeptMarkerFileName), []);
        Directory.SetLastWriteTimeUtc(harness.Directory, DateTime.UtcNow.AddDays(-3));

        harness.Editor.CloseEdit(RemotePath);

        Assert.True(File.Exists(harness.Session.LocalPath), "the copy of an unsent save is not deleted");
        Assert.True(EditorTempPaths.IsMarkedKept(harness.Directory), "the sweeper recognises a kept copy by its marker");
        Assert.True(
            DateTime.UtcNow - Directory.GetLastWriteTimeUtc(harness.Directory) < TimeSpan.FromMinutes(5),
            "the age of a kept copy counts from the keep");
        Assert.Equal([FileName], harness.Kept);
    }

    [Fact]
    public async Task ARefusedSave_IsUnsent_SoTheCopyIsKeptAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.Browser.UploadFailure = new SudoMetadataNotPreservedException();
        harness.EditLocalCopy();

        await harness.SaveAsync();

        Assert.True(harness.Editor.HasUnsentSaves);
        harness.Editor.CloseEdit(RemotePath);
        Assert.True(File.Exists(harness.Session.LocalPath));
        Assert.Equal([FileName], harness.Kept);
    }

    [Fact]
    public async Task ARejectedHostKey_IsUnsent_SoTheCopyIsKeptAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.Browser.UploadFailure = new HostKeyRejectedException(
            "host.example", 22, "ssh-ed25519", "SHA256:presented", "SHA256:stored");
        harness.EditLocalCopy();

        await harness.SaveAsync();

        harness.Editor.CloseEdit(RemotePath);
        Assert.True(File.Exists(harness.Session.LocalPath));
        Assert.Equal([FileName], harness.Kept);
    }

    [Fact]
    public async Task ACancelledConflict_IsUnsent_SoTheCopyIsKeptAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Cancel;
        harness.EditLocalCopy();

        await harness.SaveAsync();

        Assert.Equal(0, harness.Browser.UploadCount);
        harness.Editor.CloseEdit(RemotePath);
        Assert.True(File.Exists(harness.Session.LocalPath));
        Assert.Equal([FileName], harness.Kept);
    }

    [Fact]
    public async Task ATransportFailureWaitingOnItsRetry_IsUnsentEvenWhenTheCopyIsUnchanged()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.Browser.UploadFailure = new IOException("connection lost");

        await harness.SaveAsync();

        Assert.True(harness.Session.IsRetryArmed);
        harness.Editor.CloseEdit(RemotePath);
        Assert.True(File.Exists(harness.Session.LocalPath));
        Assert.Equal([FileName], harness.Kept);
    }

    [Fact]
    public async Task AReload_AnswersForTheCopy_SoNothingIsKeptAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Choice = RemoteEditConflictChoice.Reload;
        harness.EditLocalCopy();

        await harness.SaveAsync();

        Assert.False(harness.Editor.HasUnsentSaves);
        harness.Editor.CloseEdit(RemotePath);
        Assert.False(File.Exists(harness.Session.LocalPath));
        Assert.Empty(harness.Kept);
    }

    [Fact]
    public async Task ASentSave_IsNotUnsent_SoTheCopyIsDeletedAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.EditLocalCopy();

        await harness.SaveAsync();

        Assert.Equal(1, harness.Browser.UploadCount);
        Assert.False(harness.Editor.HasUnsentSaves);
        harness.Editor.CloseEdit(RemotePath);
        Assert.False(File.Exists(harness.Session.LocalPath));
        Assert.Empty(harness.Kept);
    }

    /// <remarks>
    /// A drain that gives up while the upload is still running (a conflict question left open, or a
    /// write that ignores cancellation) leaves a save nobody knows the fate of: kept.
    /// </remarks>
    [Fact]
    public void ADrainThatTimesOut_IsUnsent_SoTheCopyIsKeptAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.Session.TrackUploadIfReplaceable(new TaskCompletionSource().Task);

        harness.Editor.CloseEdit(RemotePath);

        Assert.True(File.Exists(harness.Session.LocalPath));
        Assert.Equal([FileName], harness.Kept);
    }

    /// <remarks>
    /// The upload finishes only once the drain has cancelled it, on a thread of its own: a
    /// <c>Task.Delay</c> needs a pool worker to complete, and on a busy test host none came within
    /// the drain's wait, so the test saw a timed-out drain instead of a finished upload.
    /// </remarks>
    [Fact]
    public void AnUploadThatFinishesDuringTheDrain_IsNotUnsent_SoTheCopyIsDeleted()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        TaskCompletionSource upload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Session.UploadCts.Token.Register(() => new Thread(() =>
        {
            Thread.Sleep(UploadTailAfterCancel);
            upload.TrySetResult();
        })
        { IsBackground = true }.Start());
        harness.Session.TrackUploadIfReplaceable(upload.Task);

        harness.Editor.CloseEdit(RemotePath);

        Assert.False(File.Exists(harness.Session.LocalPath));
        Assert.Empty(harness.Kept);
    }

    [Fact]
    public void ASudoSession_KeepsItsUnsentCopyToo()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened, isSudo: true);
        harness.EditLocalCopy();

        harness.Editor.CloseEdit(RemotePath);

        Assert.True(File.Exists(harness.Session.LocalPath));
        Assert.Equal([FileName], harness.Kept);
    }

    [Fact]
    public void ACopyTheUserDeleted_IsNotUnsent_AndNothingIsReported()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        File.Delete(harness.Session.LocalPath);

        Assert.False(harness.Editor.HasUnsentSaves);
        harness.Editor.CloseEdit(RemotePath);

        Assert.Empty(harness.Kept);
    }

    /// <remarks>
    /// FileInfo.Exists answers false for a copy it cannot read, so a check that starts there takes an
    /// unreadable copy for a deleted one and lets the close forget a save. Listing the folder and
    /// reading the copy's attributes are denied to the current user (an access control entry, as a scanner or a policy would leave)
    /// to go through the real check.
    /// </remarks>
    [Fact]
    public void ACopyThatCannotBeRead_IsStillUnsent_SoItIsKeptAtClose()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        DirectoryInfo folder = new(harness.Directory);
        SecurityIdentifier self = WindowsIdentity.GetCurrent().User!;
        FileSystemAccessRule deny = new(self, FileSystemRights.ListDirectory, AccessControlType.Deny);
        DirectorySecurity security = folder.GetAccessControl();
        security.AddAccessRule(deny);
        folder.SetAccessControl(security);
        FileInfo copy = new(harness.Session.LocalPath);
        FileSystemAccessRule denyFile = new(self, FileSystemRights.ReadAttributes, AccessControlType.Deny);
        FileSecurity fileSecurity = copy.GetAccessControl();
        fileSecurity.AddAccessRule(denyFile);
        copy.SetAccessControl(fileSecurity);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.GetAttributes(harness.Session.LocalPath));

            Assert.True(harness.Session.HasUnsentSave(), "an unreadable copy is not a deleted one");
            Assert.True(harness.Editor.HasUnsentSaves);
            harness.Editor.CloseEdit(RemotePath);

            Assert.Equal([FileName], harness.Kept);
        }
        finally
        {
            FileSecurity fileRestored = copy.GetAccessControl();
            _ = fileRestored.RemoveAccessRule(denyFile);
            copy.SetAccessControl(fileRestored);
            DirectorySecurity restored = folder.GetAccessControl();
            _ = restored.RemoveAccessRule(deny);
            folder.SetAccessControl(restored);
        }

        Assert.True(File.Exists(harness.Session.LocalPath));
    }

    [Theory]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(UnauthorizedAccessException), true)]
    [InlineData(typeof(FileNotFoundException), false)]
    [InlineData(typeof(DirectoryNotFoundException), false)]
    [InlineData(typeof(InvalidOperationException), false)]
    public void AnUnreadableCopy_IsNotAMissingOne(Type failure, bool unreadable)
    {
        Exception exception = (Exception)Activator.CreateInstance(failure)!;

        Assert.Equal(unreadable, EditSession.IsUnreadableCopyFailure(exception));
    }

    private static void DeleteDirectoryQuietly(string? directory)
    {
        try
        {
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed class Harness : IDisposable
    {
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

        public List<string> Kept { get; } = [];

        public static Harness Create(RemoteFileStamp? opened, RemoteFileStamp? remote, bool isSudo = false)
        {
            string directory = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            string local = Path.Combine(directory, FileName);
            File.WriteAllText(local, "downloaded");

            StampBrowser browser = new() { Remote = remote, LocalPath = local };
            RemoteFileEditor editor = new(browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance);
            EditSession session = new()
            {
                RemotePath = RemotePath,
                LocalPath = local,
                IsSudo = isSudo,
                Baseline = new RemoteFileBaseline(opened),
                LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1),
            };

            // As the real open leaves it: the copy that was downloaded is the one the server has.
            session.LastSentLocalCopy = session.ReadLocalCopyStamp();
            Assert.True(editor.AddSessionForTesting(session));

            Harness harness = new(browser, editor, session, directory);
            editor.ConflictResolver = (_, _) => Task.FromResult(harness.Choice);
            editor.UnsentSaveKept += harness.Kept.Add;
            return harness;
        }

        public async Task SaveAsync()
        {
            Editor.TriggerOnFileChangedForTesting(Session);
            Task upload = Session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
            await upload.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));
        }

        /// <summary>A new save by the user: the staged copy changes.</summary>
        public void EditLocalCopy()
        {
            File.WriteAllText(Session.LocalPath, "the second local edit, which is longer than the download");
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

        public RemoteFileStamp? Remote { get; set; }

        public Exception? UploadFailure { get; set; }

        public string LocalPath { get; set; } = string.Empty;

        public int UploadCount => Volatile.Read(ref _uploadCount);

        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
            => Task.FromResult(Remote);

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        {
            File.WriteAllText(localPath, "downloaded");
            return Task.CompletedTask;
        }

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        {
            if (UploadFailure is { } failure)
            {
                throw failure;
            }

            Interlocked.Increment(ref _uploadCount);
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
