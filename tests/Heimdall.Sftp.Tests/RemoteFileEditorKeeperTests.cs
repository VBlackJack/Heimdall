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

using System.Collections.Concurrent;
using System.Diagnostics;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The keeper hook of the external editor: a copy that must outlive its session is marked, then
/// stored, then removed, in that order, and a copy whose editor may still run is never removed.
/// </summary>
public sealed class RemoteFileEditorKeeperTests
{
    private const string RemotePath = "/srv/app/keeper.txt";
    private const string OtherRemotePath = "/srv/app/other.txt";

    private static readonly string FakeIdentity = new('c', 64);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnsentCloseWithNoEditorLeft_MarksThenStoresThenRemovesThePlaintext(bool isSudo)
    {
        using Rig rig = new();
        EditSession session = rig.AddSession(RemotePath, unsent: true, isSudo: isSudo);
        string directory = Path.GetDirectoryName(session.LocalPath)!;
        List<string> kept = [];
        rig.Editor.UnsentSaveKept += kept.Add;

        rig.Editor.CloseEdit(RemotePath);

        KeepCall call = Assert.Single(rig.Keeper.Calls);
        Assert.True(call.FileExistedAtKeep, "the copy is stored before it is removed");
        Assert.Equal(FakeIdentity, call.IdentityAtKeep);
        Assert.Equal(isSudo, call.Request.IsSudo);
        Assert.Equal(ExternalKeepTrigger.Released, call.Request.Trigger);
        Assert.False(call.Request.EditorMayStillRun);
        Assert.Null(call.Request.ReplaceEntryId);
        Assert.False(File.Exists(session.LocalPath), "a stored copy is not left in plaintext");
        Assert.False(Directory.Exists(directory), "its marker and its folder go with it");
        Assert.Equal(["keeper.txt"], kept);
    }

    [Theory]
    [InlineData(ExternalKeptCopyStatus.TooLarge)]
    [InlineData(ExternalKeptCopyStatus.Failed)]
    [InlineData(null)]
    public void AKeepThatIsNotStored_LeavesTheMarkedPlaintext_AndTheCloseDoesNotThrow(ExternalKeptCopyStatus? status)
    {
        using Rig rig = new();
        rig.Keeper.Behavior = status is { } fixedStatus
            ? _ => new ExternalKeptCopyResult(fixedStatus, null)
            : _ => throw new InvalidOperationException("the store broke");
        EditSession session = rig.AddSession(RemotePath, unsent: true);
        string directory = Path.GetDirectoryName(session.LocalPath)!;
        List<string> kept = [];
        rig.Editor.UnsentSaveKept += kept.Add;

        rig.Editor.CloseEdit(RemotePath);

        Assert.True(File.Exists(session.LocalPath), "nothing stored: the plaintext is the only copy");
        Assert.True(EditorTempPaths.IsMarkedKept(directory));
        Assert.Equal(["keeper.txt"], kept);
    }

    [Fact]
    public void AnUnsentCloseWhoseEditorMayStillRun_StoresButKeepsThePlaintextAndItsMarker()
    {
        using Rig rig = new();
        EditSession session = rig.AddSession(RemotePath, unsent: true);
        session.EditorMayOutliveProcess = true;
        string directory = Path.GetDirectoryName(session.LocalPath)!;

        rig.Editor.CloseEdit(RemotePath);

        KeepCall call = Assert.Single(rig.Keeper.Calls);
        Assert.True(call.Request.EditorMayStillRun);
        Assert.True(File.Exists(session.LocalPath), "the editor may save again: its file stays");
        Assert.Equal(FakeIdentity, EditorTempPaths.TryReadIdentity(directory));
    }

    [WindowsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACleanCloseWhoseEditorMayStillRun_MarksTheCopyWithItsIdentity_AndStoresNothing(bool liveProcess)
    {
        using Rig rig = new();
        EditSession session = rig.AddSession(RemotePath, unsent: false);
        List<string> kept = [];
        rig.Editor.UnsentSaveKept += kept.Add;
        string directory = Path.GetDirectoryName(session.LocalPath)!;
        int? pid = null;
        if (liveProcess)
        {
            Process process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "ping.exe"),
                ArgumentList = { "-n", "30", "127.0.0.1" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            pid = process.Id;
            session.EditorProcess = process;
        }
        else
        {
            session.EditorMayOutliveProcess = true;
        }

        try
        {
            rig.Editor.CloseEdit(RemotePath);

            Assert.True(File.Exists(session.LocalPath), "a later save in the open editor must find its file");
            Assert.Equal(FakeIdentity, EditorTempPaths.TryReadIdentity(directory));
            Assert.Empty(rig.Keeper.Calls);
            Assert.Empty(kept);
        }
        finally
        {
            StopByPid(pid);
        }
    }

    [WindowsFact]
    public async Task AReopenSwap_MarksTheOldCopyOfAHandOffEditor_EvenWithNothingUnsent()
    {
        string launcherDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-keeper-launcher-{Guid.NewGuid():N}");
        Directory.CreateDirectory(launcherDirectory);
        string launcher = Path.Combine(launcherDirectory, "code.cmd");
        await File.WriteAllTextAsync(launcher, "@exit /b 0\r\n");
        using Rig rig = new(editorPath: launcher);
        string? oldCopy = null;
        string? newCopy = null;
        try
        {
            await rig.Editor.EditFileAsync(RemotePath);
            EditSession old = rig.Editor.ActiveSessionsForTesting[RemotePath];
            oldCopy = old.LocalPath;
            Assert.True(old.EditorMayOutliveProcess, "a hand-off launcher is flagged by its successful launch");
            string oldDirectory = Path.GetDirectoryName(oldCopy)!;

            await rig.Editor.EditFileAsync(RemotePath);

            newCopy = rig.Editor.ActiveSessionsForTesting[RemotePath].LocalPath;
            Assert.True(File.Exists(oldCopy), "the old editor may still hold the old copy");
            Assert.Equal(FakeIdentity, EditorTempPaths.TryReadIdentity(oldDirectory));
        }
        finally
        {
            rig.Editor.CloseEdit(RemotePath);
            DeleteDirectoryOf(oldCopy);
            DeleteDirectoryOf(newCopy);
            DeleteQuietly(launcherDirectory);
        }
    }

    [Fact]
    public void TwoKeepsOfTheSameFile_PassTheFirstEntryAsTheReplacement_AndOtherFilesGetNone()
    {
        using Rig rig = new();
        rig.AddSession(RemotePath, unsent: true);
        rig.Editor.CloseEdit(RemotePath);
        rig.AddSession(RemotePath, unsent: true);
        rig.Editor.CloseEdit(RemotePath);
        rig.AddSession(OtherRemotePath, unsent: true);
        rig.Editor.CloseEdit(OtherRemotePath);

        Assert.Equal(3, rig.Keeper.Calls.Count);
        string firstId = rig.Keeper.IssuedIds[0];
        Assert.Null(rig.Keeper.Calls[0].Request.ReplaceEntryId);
        Assert.Equal(firstId, rig.Keeper.Calls[1].Request.ReplaceEntryId);
        Assert.Null(rig.Keeper.Calls[2].Request.ReplaceEntryId);
    }

    [WindowsFact]
    public async Task PreserveUnsentNow_StoresOnlyTheUnsentCopy_EndsNothing_AndLinksTheLaterKeep()
    {
        using Rig rig = new();
        string? unsentCopy = null;
        string? cleanCopy = null;
        try
        {
            await rig.Editor.EditFileAsync(RemotePath);
            await rig.Editor.EditFileAsync(OtherRemotePath);
            EditSession unsent = rig.Editor.ActiveSessionsForTesting[RemotePath];
            EditSession clean = rig.Editor.ActiveSessionsForTesting[OtherRemotePath];
            unsent.EditorProcess?.WaitForExit(5000);
            clean.EditorProcess?.WaitForExit(5000);
            unsent.Pause();
            clean.Pause();
            unsentCopy = unsent.LocalPath;
            cleanCopy = clean.LocalPath;
            await File.WriteAllTextAsync(unsentCopy, "saved and not sent, longer than the download");
            File.SetLastWriteTimeUtc(unsentCopy, DateTime.UtcNow.AddMinutes(1));

            int stored = rig.Editor.PreserveUnsentNow();

            Assert.Equal(1, stored);
            KeepCall call = Assert.Single(rig.Keeper.Calls);
            Assert.Equal(RemotePath, call.Request.RemotePath);
            Assert.Equal(ExternalKeepTrigger.SessionEnding, call.Request.Trigger);
            Assert.True(File.Exists(unsentCopy), "preserving deletes nothing");
            Assert.False(unsent.IsReleased);
            Assert.NotNull(unsent.Watcher);
            Assert.Contains(RemotePath, rig.Editor.GetActiveEdits());
            Assert.Contains(OtherRemotePath, rig.Editor.GetActiveEdits());
            Assert.Equal(FakeIdentity, EditorTempPaths.TryReadIdentity(Path.GetDirectoryName(unsentCopy)));
            Assert.False(EditorTempPaths.IsMarkedKept(Path.GetDirectoryName(cleanCopy)!));

            rig.Editor.CloseEdit(RemotePath);

            Assert.Equal(2, rig.Keeper.Calls.Count);
            Assert.Equal(rig.Keeper.IssuedIds[0], rig.Keeper.Calls[1].Request.ReplaceEntryId);
        }
        finally
        {
            rig.Editor.CloseEdit(RemotePath);
            rig.Editor.CloseEdit(OtherRemotePath);
            DeleteDirectoryOf(unsentCopy);
            DeleteDirectoryOf(cleanCopy);
        }
    }

    [Fact]
    public void TheKeeperRunsOutsideTheRegistryLock()
    {
        using Rig rig = new();
        bool registryFreeDuringKeep = false;
        rig.Keeper.Behavior = request =>
        {
            registryFreeDuringKeep = Task.Run(() => rig.Editor.CloseEdit("/srv/app/none")).Wait(TimeSpan.FromSeconds(2));
            return rig.Keeper.Stored();
        };
        rig.AddSession(RemotePath, unsent: true);

        rig.Editor.CloseEdit(RemotePath);

        Assert.True(registryFreeDuringKeep, "an encrypting keeper must not stall every other open and close");
    }

    [Fact]
    public async Task PreserveUnsentNow_AndACloseOfTheSameSession_NeverKeepAtTheSameTime()
    {
        using Rig rig = new();
        int running = 0;
        int overlap = 0;
        using ManualResetEventSlim firstKeepEntered = new(false);
        using ManualResetEventSlim releaseFirstKeep = new(false);
        int calls = 0;
        rig.Keeper.Behavior = _ =>
        {
            int now = Interlocked.Increment(ref running);
            if (now > 1)
            {
                Interlocked.Exchange(ref overlap, now);
            }

            if (Interlocked.Increment(ref calls) == 1)
            {
                firstKeepEntered.Set();
                releaseFirstKeep.Wait(TimeSpan.FromSeconds(10));
            }
            else
            {
                Thread.Sleep(50);
            }

            Interlocked.Decrement(ref running);
            return rig.Keeper.Stored();
        };
        rig.AddSession(RemotePath, unsent: true);

        Task preserve = Task.Run(() => rig.Editor.PreserveUnsentNow());
        Assert.True(firstKeepEntered.Wait(TimeSpan.FromSeconds(10)));
        Task close = Task.Run(() => rig.Editor.CloseEdit(RemotePath));
        await Task.Delay(400);
        releaseFirstKeep.Set();
        await Task.WhenAll(preserve, close).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, overlap);
        Assert.Equal(2, rig.Keeper.Calls.Count);
        Assert.Equal(ExternalKeepTrigger.SessionEnding, rig.Keeper.Calls[0].Request.Trigger);
        Assert.Equal(ExternalKeepTrigger.Released, rig.Keeper.Calls[1].Request.Trigger);
    }

    [WindowsTheory]
    [InlineData("NOTEPAD.EXE", true)]
    [InlineData("C:\\Windows\\System32\\notepad.exe", true)]
    [InlineData("notepad++.exe", true)]
    [InlineData("code.cmd", true)]
    [InlineData("x.BAT", true)]
    [InlineData("code.exe", true)]
    [InlineData("code-insiders.exe", true)]
    [InlineData("subl.exe", true)]
    [InlineData("hostname.exe", false)]
    [InlineData("ping.exe", false)]
    [InlineData("", false)]
    public void IsHandOffLauncher_NamesTheEditorsThatOutliveTheirProcess(string path, bool expected)
    {
        Assert.Equal(expected, RemoteFileEditor.IsHandOffLauncher(path));
    }

    private static void StopByPid(int? pid)
    {
        if (pid is not { } id)
        {
            return;
        }

        try
        {
            using Process process = Process.GetProcessById(id);
            process.Kill();
            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    private static void DeleteDirectoryOf(string? localPath)
        => DeleteQuietly(localPath is null ? null : Path.GetDirectoryName(localPath));

    private static void DeleteQuietly(string? directory)
    {
        try
        {
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary directory left behind is harmless.
        }
    }

    internal sealed record KeepCall(ExternalKeptCopyRequest Request, bool FileExistedAtKeep, string? IdentityAtKeep);

    internal sealed class FakeKeeper : IExternalKeptCopyKeeper
    {
        private int _counter;
        private readonly object _lock = new();

        public List<KeepCall> Calls { get; } = [];

        public List<string> IssuedIds { get; } = [];

        public List<ReleasedExternalCopy> Watched { get; } = [];

        public Func<ExternalKeptCopyRequest, ExternalKeptCopyResult>? Behavior { get; set; }

        public string? ComputeIdentity(string remotePath) => FakeIdentity;

        public ExternalKeptCopyResult Stored()
        {
            string id = Interlocked.Increment(ref _counter).ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
            lock (_lock)
            {
                IssuedIds.Add(id);
            }

            return new ExternalKeptCopyResult(ExternalKeptCopyStatus.Stored, id);
        }

        public void WatchReleased(ReleasedExternalCopy copy)
        {
            lock (_lock)
            {
                Watched.Add(copy);
            }
        }

        public ExternalKeptCopyResult Keep(ExternalKeptCopyRequest request)
        {
            KeepCall call = new(
                request,
                File.Exists(request.LocalPath),
                EditorTempPaths.TryReadIdentity(Path.GetDirectoryName(request.LocalPath)));
            lock (_lock)
            {
                Calls.Add(call);
            }

            return Behavior is { } behavior ? behavior(request) : Stored();
        }
    }

    internal sealed class Rig : IDisposable
    {
        private readonly List<string> _directories = [];

        public Rig(string? editorPath = null)
        {
            Keeper = new FakeKeeper();
            Editor = new RemoteFileEditor(
                new KeeperBrowser(),
                new HostKeyStore(),
                RejectingHostKeyVerifier.Instance,
                editorPath ?? Path.Combine(Environment.SystemDirectory, "hostname.exe"))
            {
                KeptCopyKeeper = Keeper,
            };
        }

        public FakeKeeper Keeper { get; }

        public RemoteFileEditor Editor { get; }

        public EditSession AddSession(string remotePath, bool unsent, bool isSudo = false)
        {
            string directory = Path.Combine(EditorTempPaths.Root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            _directories.Add(directory);
            string path = Path.Combine(directory, Path.GetFileName(remotePath));
            File.WriteAllText(path, "staged");
            EditSession session = new() { RemotePath = remotePath, LocalPath = path, IsSudo = isSudo };
            session.LastSentLocalCopy = session.ReadLocalCopyStamp();
            if (unsent)
            {
                File.WriteAllText(path, "saved in the editor and never sent, longer than the download");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            }

            Assert.True(Editor.AddSessionForTesting(session));
            return session;
        }

        public void Dispose()
        {
            Editor.Dispose();
            foreach (string directory in _directories)
            {
                DeleteQuietly(directory);
            }
        }
    }

    internal sealed class KeeperBrowser : IRemoteBrowser
    {
        private int _downloads;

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

        public Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
            => Task.FromResult<RemoteFileStamp?>(new RemoteFileStamp(1, 1));

        public async Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
        {
            int number = Interlocked.Increment(ref _downloads);
            await File.WriteAllTextAsync(localPath, $"v{number}", ct);
        }

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => Task.CompletedTask;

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

/// <summary>
/// The global <see cref="FileLogger"/> is re-pointed here, so these tests run alone, in the
/// collection that already serializes the other class that does.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class RemoteFileEditorKeeperLogTests : IDisposable
{
    private const string LeakMarker = "LEAKMARKER-alice";
    private const string SecretMessage = "SECRETMESSAGE-bob";

    private readonly string _logDirectory;

    public RemoteFileEditorKeeperLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-keeper-log-{Guid.NewGuid():N}");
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary directory left behind is harmless.
        }
    }

    [WindowsFact]
    public void ACleanupThatCannotDeleteALockedCopy_LogsTheTypeAndTheHResultOnly()
    {
        using RemoteFileEditorKeeperTests.Rig rig = new();
        string remotePath = $"/srv/{LeakMarker}.txt";
        EditSession session = rig.AddSession(remotePath, unsent: false);

        string message;
        using (FileStream hold = new(session.LocalPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            message = Assert.ThrowsAny<IOException>(() => File.Delete(session.LocalPath)).Message;
            rig.Editor.CloseEdit(remotePath);
        }

        string text = ReadLog();
        Assert.Contains("temp cleanup failed", text, StringComparison.Ordinal);
        Assert.Contains("IOException", text, StringComparison.Ordinal);
        Assert.DoesNotContain(LeakMarker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(message, text, StringComparison.Ordinal);
    }

    [WindowsFact]
    public async Task AnUploadTaskThatFaults_LogsTheTypeAndTheHResultOnly()
    {
        using RemoteFileEditorKeeperTests.Rig rig = new();
        string remotePath = $"/srv/{LeakMarker}/faulted.txt";
        string? copy = null;
        try
        {
            await rig.Editor.EditFileAsync(remotePath);
            EditSession session = rig.Editor.ActiveSessionsForTesting[remotePath];
            copy = session.LocalPath;
            session.LastUploadTime = DateTime.MinValue;
            rig.Editor.FileUploaded += (_, _) => throw new InvalidOperationException(SecretMessage);

            rig.Editor.TriggerOnFileChangedForTesting(session);

            string text = string.Empty;
            for (int attempt = 0; attempt < 50 && !text.Contains("faulted unexpectedly", StringComparison.Ordinal); attempt++)
            {
                await Task.Delay(100);
                text = ReadLog();
            }

            Assert.Contains("faulted unexpectedly", text, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException", text, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretMessage, text, StringComparison.Ordinal);
            Assert.DoesNotContain(LeakMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            rig.Editor.CloseEdit(remotePath);
            if (copy is not null && Path.GetDirectoryName(copy) is { } directory && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string[] files = Directory.Exists(_logDirectory)
            ? Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").ToArray()
            : [];
        if (files.Length == 0)
        {
            return string.Empty;
        }

        using FileStream stream = new(files[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
