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

using System.Diagnostics;
using System.IO;
using System.Reflection;
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// An edit session that was given up neither asks, retries nor sends; a stamp that could not be
/// read is a failed attempt to retry, not a change to ask about; and a re-open that leaves the old
/// editor window open says so once.
/// </summary>
public sealed class RemoteFileEditorReleasedSessionTests
{
    private const int TestTimeoutMs = 30000;
    private const string RemotePath = "/remote/notes.txt";

    private static readonly RemoteFileStamp Opened = new(Size: 10, MtimeUnixSeconds: 1_000);
    private static readonly RemoteFileStamp ChangedByAnother = new(Size: 10, MtimeUnixSeconds: 2_000);

    [Fact]
    public async Task AStampReadThatFails_IsRetriedNotAskedAbout()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);
        harness.Browser.StatFails = true;
        harness.EditLocalCopy();

        await harness.SaveAsync();

        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.UploadCount);
        Assert.Equal([(RemotePath, false)], harness.Uploaded);
        Assert.True(harness.Session.IsRetryArmed, "the save is tried again, not dropped");
        Assert.True(harness.Session.HasUnsentSave(), "the copy of the save that did not go is kept");
        Assert.True(harness.Editor.HasUnsentSaves);
    }

    [Theory]
    [InlineData(RemoteEditConflictChoice.Overwrite)]
    [InlineData(RemoteEditConflictChoice.Reload)]
    public async Task AResolverStillOpenWhenTheSessionDrains_NothingIsSentWhateverTheAnswer(RemoteEditConflictChoice answer)
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<RemoteEditConflictChoice> dialog = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // A dialog that ignores its token, as the one on screen did.
        harness.Editor.ConflictResolver = (_, _) =>
        {
            asked.TrySetResult();
            return dialog.Task;
        };
        harness.Editor.TriggerOnFileChangedForTesting(harness.Session);
        Task upload = harness.Session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
        await asked.Task.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

        // Released only: the token of the save is not cancelled, so what stops the answer is the flag.
        harness.Session.MarkReleased();
        dialog.SetResult(answer);
        await upload.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

        Assert.Equal(0, harness.Browser.UploadCount);
        Assert.Empty(harness.Reloads);
        Assert.DoesNotContain((RemotePath, true), harness.Uploaded);
    }

    [Fact]
    public void ADrainedSession_NeverAsksAgain()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Session.MarkReleased();

        harness.Editor.TriggerOnFileChangedForTesting(harness.Session);

        Assert.Null(harness.Session.CurrentUpload);
        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.StatCount);
        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task AReleasedSession_ReachedByTheAsyncPath_KeepsItsRetryFlagAndDoesNothing()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Session.IsRetryArmed = true;
        harness.Session.MarkReleased();
        MethodInfo method = typeof(RemoteFileEditor).GetMethod(
            "OnFileChangedAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("OnFileChangedAsync moved.");

        await (Task)method.Invoke(harness.Editor, [harness.Session, CancellationToken.None])!;

        Assert.True(harness.Session.IsRetryArmed, "a released session keeps what it knew about its unsent save");
        Assert.Equal(0, harness.ResolverCalls);
        Assert.Equal(0, harness.Browser.StatCount);
        Assert.Equal(0, harness.Browser.UploadCount);
    }

    [Fact]
    public async Task AQuestionForAReleasedSession_IsAnsweredCancelWithoutAskingAnyone()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        harness.Session.MarkReleased();

        Assert.Equal(RemoteEditConflictChoice.Cancel, await harness.AskAsync(CancellationToken.None));

        Assert.Equal(0, harness.ResolverCalls);
    }

    [Fact]
    public async Task AQuestionWithACancelledToken_IsAnsweredCancelWithoutAskingAnyone()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        Assert.Equal(RemoteEditConflictChoice.Cancel, await harness.AskAsync(cancelled.Token));

        Assert.Equal(0, harness.ResolverCalls);
    }

    [Fact]
    public async Task ArmDebounceTimer_OnAReleasedSession_DoesNotArm()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        // The session is given up while its upload runs, and the upload then fails: the failure
        // path would arm the retry timer for a copy that was handed back to its editor.
        harness.Browser.OnUpload = () =>
        {
            harness.Session.MarkReleased();
            throw new IOException("synthetic upload failure");
        };

        await harness.SaveAsync();

        Assert.False(harness.Session.IsRetryArmed);
        Assert.Equal(0, harness.ResolverCalls);
    }

    [Fact]
    public void APause_IsNotARelease()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        harness.Session.Pause();
        harness.Session.Resume();

        Assert.False(harness.Session.IsReleased);
    }

    [Fact]
    public void DrainingASession_ReleasesIt()
    {
        using Harness harness = Harness.Create(Opened, remote: Opened);

        RemoteFileEditor.DrainSession(harness.Session);

        Assert.True(harness.Session.IsReleased);
    }

    [Fact]
    public void ASudoStatThatFailedForAnotherReason_IsNotAChangeToAskAbout_AndMayBeRetried()
    {
        PrivilegedCommandResult failed = new(1, string.Empty, "stat: cannot statx '/srv/x': Input/output error");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => RemoteFileEditor.ParseSudoStatBeforeWrite(failed));

        Assert.IsNotType<PrivilegedWriteFailedException>(error);
        Assert.False(RemoteFileEditor.IsDeterministicRefusal(error));
        Assert.DoesNotContain("Input/output", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <remarks>
    /// Each retry of a stat that sudo refused is one more failed sudo login, and a lockout policy
    /// counts them: the refusal is named like the write names it, and the debounce timer stops.
    /// </remarks>
    [Theory]
    [InlineData(1, "Sorry, try again.\nsudo: 1 incorrect password attempt", PrivilegedWriteFailureKind.PasswordRejected)]
    [InlineData(1, "alice is not in the sudoers file.  This incident will be reported.", PrivilegedWriteFailureKind.NotPermitted)]
    [InlineData(127, "sh: 1: sudo: not found", PrivilegedWriteFailureKind.SudoMissing)]
    [InlineData(1, "sudo: a password is required", PrivilegedWriteFailureKind.PasswordUnavailable)]
    public void ASudoStatThatSudoRefused_IsNamedAndNeverRetried(
        int exitStatus,
        string standardError,
        PrivilegedWriteFailureKind expected)
    {
        PrivilegedCommandResult refused = new(exitStatus, string.Empty, standardError);

        PrivilegedWriteFailedException error = Assert.Throws<PrivilegedWriteFailedException>(
            () => RemoteFileEditor.ParseSudoStatBeforeWrite(refused));

        Assert.Equal(expected, error.Kind);
        Assert.True(RemoteFileEditor.IsDeterministicRefusal(error), "a deterministic refusal is not retried by the timer");
        Assert.DoesNotContain("alice", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice", error.RemoteError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AReleasedSessionWhoseQuestionEnds_RaisesNoUploadResult()
    {
        using Harness harness = Harness.Create(Opened, remote: ChangedByAnother);
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<RemoteEditConflictChoice> dialog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Editor.ConflictResolver = (_, _) =>
        {
            asked.TrySetResult();
            return dialog.Task;
        };
        harness.Editor.TriggerOnFileChangedForTesting(harness.Session);
        Task upload = harness.Session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
        await asked.Task.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

        harness.Session.MarkReleased();
        dialog.SetResult(RemoteEditConflictChoice.Overwrite);
        await upload.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

        Assert.Empty(harness.Uploaded);
        Assert.False(harness.Session.IsRetryArmed);
    }

    [Fact]
    public void ASudoStatThatReportsAMissingFile_HasNoStamp()
    {
        PrivilegedCommandResult missing = new(1, string.Empty, "stat: cannot statx '/srv/x': No such file or directory");

        Assert.Null(RemoteFileEditor.ParseSudoStatBeforeWrite(missing));
    }

    [Fact]
    public void ASudoStatThatSucceeded_ReadsItsStamp()
    {
        Assert.Equal(
            new RemoteFileStamp(10, 1_000),
            RemoteFileEditor.ParseSudoStatBeforeWrite(new PrivilegedCommandResult(0, "10 1000\n", string.Empty)));
        Assert.Null(RemoteFileEditor.ParseSudoStatBeforeWrite(new PrivilegedCommandResult(0, "garbage", string.Empty)));
    }

    [Fact]
    public async Task AReopenThatLeavesTheOldEditorRunning_SaysSoWithTheFileNameOnly()
    {
        StampBrowser browser = new() { Remote = Opened };
        using RemoteFileEditor editor = CreateReopenEditor(browser);
        List<string> notices = [];
        editor.PreviousCopyStillOpen += notices.Add;
        string oldDirectory = CreateStagedDirectory(out string oldCopy);
        using Process standIn = StartLongRunningProcess();
        int standInId = standIn.Id;
        EditSession old = new()
        {
            RemotePath = RemotePath,
            LocalPath = oldCopy,
            EditorProcess = standIn,
        };
        old.LastSentLocalCopy = old.ReadLocalCopyStamp();
        Assert.True(editor.AddSessionForTesting(old));
        try
        {
            await editor.EditFileAsync(RemotePath).WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

            Assert.Equal(["notes.txt"], notices);
            Assert.True(old.IsReleased, "the replaced session is given up");
        }
        finally
        {
            DisposeReopenEditor(editor, standInId, oldDirectory);
        }
    }

    [Fact]
    public async Task AReopenWhoseOldEditorHasExited_SaysNothing()
    {
        StampBrowser browser = new() { Remote = Opened };
        using RemoteFileEditor editor = CreateReopenEditor(browser);
        List<string> notices = [];
        editor.PreviousCopyStillOpen += notices.Add;
        string oldDirectory = CreateStagedDirectory(out string oldCopy);
        Process standIn = StartLongRunningProcess();
        int standInId = standIn.Id;
        standIn.Kill(entireProcessTree: true);
        standIn.WaitForExit();
        EditSession old = new()
        {
            RemotePath = RemotePath,
            LocalPath = oldCopy,
            EditorProcess = standIn,
        };
        old.LastSentLocalCopy = old.ReadLocalCopyStamp();
        Assert.True(editor.AddSessionForTesting(old));
        try
        {
            await editor.EditFileAsync(RemotePath).WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

            Assert.Empty(notices);
        }
        finally
        {
            DisposeReopenEditor(editor, standInId, oldDirectory);
        }
    }

    [Fact]
    public async Task ANormalOpen_SaysNothing()
    {
        StampBrowser browser = new() { Remote = Opened };
        using RemoteFileEditor editor = CreateReopenEditor(browser);
        List<string> notices = [];
        editor.PreviousCopyStillOpen += notices.Add;
        try
        {
            await editor.EditFileAsync(RemotePath).WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));

            Assert.Empty(notices);
        }
        finally
        {
            DisposeReopenEditor(editor, 0, null);
        }
    }

    private static RemoteFileEditor CreateReopenEditor(IRemoteBrowser browser)
        => new(
            browser,
            new HostKeyStore(),
            RejectingHostKeyVerifier.Instance,
            Path.Combine(Environment.SystemDirectory, "hostname.exe"));

    private static string CreateStagedDirectory(out string copy)
    {
        string directory = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        copy = Path.Combine(directory, "notes.txt");
        File.WriteAllText(copy, "the staged copy of the first open");
        return directory;
    }

    private static Process StartLongRunningProcess()
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/c ping -n 60 127.0.0.1 > nul",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        return Process.Start(startInfo) ?? throw new InvalidOperationException("the stand-in editor did not start");
    }

    /// <summary>Closes the editor's sessions, then stops only the stand-in process this test started, by its id.</summary>
    private static void DisposeReopenEditor(RemoteFileEditor editor, int standInId, string? oldDirectory)
    {
        foreach (string path in editor.GetActiveEdits())
        {
            string? current = editor.ActiveSessionsForTesting.TryGetValue(path, out EditSession? session)
                ? Path.GetDirectoryName(session.LocalPath)
                : null;
            editor.CloseEdit(path);
            DeleteQuietly(current);
        }

        if (standInId != 0)
        {
            try
            {
                using Process own = Process.GetProcessById(standInId);
                own.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // Already gone.
            }
        }

        DeleteQuietly(oldDirectory);
    }

    private static void DeleteQuietly(string? directory)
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
            session.LastSentLocalCopy = session.ReadLocalCopyStamp();
            Assert.True(editor.AddSessionForTesting(session));

            Harness harness = new(browser, editor, session, directory);
            editor.ConflictResolver = (_, _) =>
            {
                Interlocked.Increment(ref harness._resolverCalls);
                return Task.FromResult(RemoteEditConflictChoice.Cancel);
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

        /// <summary>Puts the conflict question for the session through the editor's own path.</summary>
        public async Task<RemoteEditConflictChoice> AskAsync(CancellationToken ct)
        {
            MethodInfo method = typeof(RemoteFileEditor).GetMethod(
                "ResolveConflictAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("ResolveConflictAsync moved.");
            return await (Task<RemoteEditConflictChoice>)method.Invoke(Editor, [Session, ct])!;
        }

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

        public Action? OnUpload { get; set; }

        public string LocalPath { get; set; } = string.Empty;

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
            Interlocked.Increment(ref _statCount);
            return StatFails
                ? throw new InvalidOperationException("stat failed")
                : Task.FromResult(Remote);
        }

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        {
            File.WriteAllText(localPath, "downloaded");
            return Task.CompletedTask;
        }

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _uploadCount);
            OnUpload?.Invoke();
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
