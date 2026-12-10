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

public sealed class RemoteFileEditorTaskTrackingTests
{
    private const int TestTimeoutMs = 30000;

    /// <summary>
    /// How long a close or a dispose is watched for returning while its upload is still running.
    /// It only gives a close that does not wait the time to show it; a close that waits never
    /// comes near it, so a longer window cannot make a passing run fail.
    /// </summary>
    private static readonly TimeSpan EarlyReturnWindow = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task OnFileChanged_Tracks_CurrentUpload_OnSession()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var browser = new FakeRemoteBrowser((_, _, _) => gate.Task);
        using var editor = CreateEditor(browser);
        using var session = CreateSession();

        editor.TriggerOnFileChangedForTesting(session);

        await WaitUntilAsync(() => browser.UploadCallCount == 1 && session.CurrentUpload is not null);
        Assert.NotNull(session.CurrentUpload);
        Assert.False(session.CurrentUpload!.IsCompleted);

        gate.SetResult();
        await WaitForTaskAsync(session.CurrentUpload);

        Assert.True(session.CurrentUpload.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task CloseEdit_Cancels_InFlightUpload()
    {
        var browser = new FakeRemoteBrowser((_, _, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        using var editor = CreateEditor(browser);
        var session = CreateSession();
        var uploadToken = session.UploadCts.Token;
        Assert.True(editor.AddSessionForTesting(session));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => browser.UploadCallCount == 1 && session.CurrentUpload is not null);

        Task upload = session.CurrentUpload!;

        editor.CloseEdit(session.RemotePath);

        // The drain waits for the upload for at most two seconds, which a stalled machine can
        // outlast: what is certain on return is the cancellation and the removal, and the upload
        // is then awaited under a bound that only turns a hang into a failure.
        Assert.True(uploadToken.IsCancellationRequested);
        Assert.DoesNotContain(session.RemotePath, editor.ActiveSessionsForTesting.Keys);
        await WaitForTaskAsync(upload);
        Assert.True(upload.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task CloseEdit_ReturnsOnlyOnceTheUploadHasEnded()
    {
        await AssertReturnsOnlyOnceTheUploadHasEndedAsync(
            static (editor, session) => editor.CloseEdit(session.RemotePath));
    }

    [Fact]
    public async Task Dispose_ReturnsOnlyOnceTheUploadsHaveEnded()
    {
        await AssertReturnsOnlyOnceTheUploadHasEndedAsync(static (editor, _) => editor.Dispose());
    }

    [Fact]
    public async Task Dispose_Cancels_All_InFlightUploads()
    {
        var browser = new FakeRemoteBrowser((_, _, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        var editor = CreateEditor(browser);
        var first = CreateSession("/remote/first.txt");
        var second = CreateSession("/remote/second.txt");
        var firstToken = first.UploadCts.Token;
        var secondToken = second.UploadCts.Token;
        Assert.True(editor.AddSessionForTesting(first));
        Assert.True(editor.AddSessionForTesting(second));

        editor.TriggerOnFileChangedForTesting(first);
        editor.TriggerOnFileChangedForTesting(second);
        await WaitUntilAsync(() =>
            browser.UploadCallCount == 2
            && first.CurrentUpload is not null
            && second.CurrentUpload is not null);

        Task firstUpload = first.CurrentUpload!;
        Task secondUpload = second.CurrentUpload!;

        editor.Dispose();

        // Dispose drains each upload for at most two seconds, which a stalled machine can
        // outlast: the cancellation and the empty registry are certain on return, the end of
        // both uploads is awaited under a bound that only turns a hang into a failure.
        Assert.True(firstToken.IsCancellationRequested);
        Assert.True(secondToken.IsCancellationRequested);
        Assert.Empty(editor.ActiveSessionsForTesting);
        await WaitForTaskAsync(firstUpload);
        await WaitForTaskAsync(secondUpload);
        Assert.True(firstUpload.IsCompletedSuccessfully);
        Assert.True(secondUpload.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task OnFileChangedAsync_HostKeyRejected_RaisesEvent_DoesNotRethrow()
    {
        var browser = new FakeRemoteBrowser((_, _, _) =>
            throw new HostKeyRejectedException(
                "gw.example.com",
                22,
                "ssh-ed25519",
                "SHA256:BBB",
                "SHA256:AAA"));
        using var editor = CreateEditor(browser);
        using var session = CreateSession();
        HostKeyRotationEvent? rotation = null;
        var uploadEvents = new List<(string RemotePath, bool Success)>();
        editor.HostKeyRotatedDuringUpload += e => rotation = e;
        editor.FileUploaded += (path, success) => uploadEvents.Add((path, success));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => session.CurrentUpload is not null);
        await WaitForTaskAsync(session.CurrentUpload!);

        Assert.True(session.CurrentUpload!.IsCompletedSuccessfully);
        Assert.NotNull(rotation);
        Assert.Equal(session.RemotePath, rotation!.RemotePath);
        Assert.Equal("SHA256:BBB", rotation.PresentedFingerprint);
        Assert.Equal("SHA256:AAA", rotation.StoredFingerprint);
        Assert.Equal("gw.example.com", rotation.Host);
        Assert.Equal(22, rotation.Port);
        var uploadEvent = Assert.Single(uploadEvents);
        Assert.Equal(session.RemotePath, uploadEvent.RemotePath);
        Assert.False(uploadEvent.Success);
    }

    [Fact]
    public async Task OnFileChangedAsync_Cancellation_RaisesFileUploadedFalse()
    {
        var browser = new FakeRemoteBrowser((_, _, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        using var editor = CreateEditor(browser);
        using var session = CreateSession();
        var uploadEvents = new List<(string RemotePath, bool Success)>();
        editor.FileUploaded += (path, success) => uploadEvents.Add((path, success));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => browser.UploadCallCount == 1 && session.CurrentUpload is not null);

        session.UploadCts.Cancel();
        await WaitForTaskAsync(session.CurrentUpload!);

        Assert.True(session.CurrentUpload!.IsCompletedSuccessfully);
        var uploadEvent = Assert.Single(uploadEvents);
        Assert.Equal(session.RemotePath, uploadEvent.RemotePath);
        Assert.False(uploadEvent.Success);
    }

    [Fact]
    public async Task OnFileChangedAsync_FailedUpload_RearmsDebounceAndRetries()
    {
        var previousInterval = RemoteFileEditor.UploadDebounceInterval;
        RemoteFileEditor.UploadDebounceInterval = TimeSpan.FromMilliseconds(50);

        try
        {
            var attempts = 0;
            var browser = new FakeRemoteBrowser((_, _, _) =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    return Task.FromException(new IOException("Transient upload failure."));
                }

                return Task.CompletedTask;
            });
            using var editor = CreateEditor(browser);
            using var session = CreateSession();
            var initialLastUploadTime = session.LastUploadTime;
            DateTime? lastUploadTimeAfterFailure = null;
            var uploadEvents = new List<(string RemotePath, bool Success)>();
            editor.FileUploaded += (path, success) =>
            {
                uploadEvents.Add((path, success));
                if (!success)
                {
                    lastUploadTimeAfterFailure = session.LastUploadTime;
                }
            };
            session.DebounceTimer = new System.Threading.Timer(
                _ => editor.TriggerOnFileChangedForTesting(session),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);

            editor.TriggerOnFileChangedForTesting(session);

            await WaitUntilAsync(() => browser.UploadCallCount == 2 && uploadEvents.Count == 2);

            Assert.Equal(2, attempts);
            Assert.Equal(initialLastUploadTime, lastUploadTimeAfterFailure);
            Assert.Equal(session.RemotePath, uploadEvents[0].RemotePath);
            Assert.False(uploadEvents[0].Success);
            Assert.Equal(session.RemotePath, uploadEvents[1].RemotePath);
            Assert.True(uploadEvents[1].Success);
            Assert.True(session.LastUploadTime > initialLastUploadTime);
        }
        finally
        {
            RemoteFileEditor.UploadDebounceInterval = previousInterval;
        }
    }

    /// <summary>
    /// Refusals another attempt cannot change: the replacement's metadata cannot be reproduced
    /// (including a group the account is not a member of, which the server refuses as permission
    /// denied), or the destination is not a regular file.
    /// </summary>
    public static TheoryData<Exception> DeterministicRefusals => new()
    {
        new SftpMetadataPreservationException(SftpMetadataPreflightVerdict.AclPresent, "/remote/file.txt"),
        new RemoteUploadTargetUnsupportedException("/remote/file.txt", RemoteEntryKind.SymbolicLink),
        new Renci.SshNet.Common.SftpPermissionDeniedException("Permission denied"),
    };

    /// <remarks>
    /// Every failure used to re-arm the debounce timer, so a refusal that no retry can change was
    /// re-attempted every two seconds for as long as the file stayed open, each attempt opening a
    /// metadata probe channel and each one reporting the same generic failure again. The flag is
    /// read after the attempt has completed, so the verdict is not a matter of timing.
    /// </remarks>
    [Theory]
    [MemberData(nameof(DeterministicRefusals))]
    public async Task OnFileChangedAsync_DeterministicRefusal_IsReportedOnceAndNotRetried(Exception refusal)
    {
        var browser = new FakeRemoteBrowser((_, _, _) => Task.FromException(refusal));
        using var editor = CreateEditor(browser);
        using var session = CreateSession();
        var refusals = new List<(string RemotePath, Exception Refusal)>();
        var uploadEvents = new List<(string RemotePath, bool Success)>();
        editor.FileUploadRefused += (path, ex) => refusals.Add((path, ex));
        editor.FileUploaded += (path, success) => uploadEvents.Add((path, success));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => session.CurrentUpload is not null);
        await WaitForTaskAsync(session.CurrentUpload!);

        Assert.False(session.IsRetryArmed, "a refusal no retry can change must not re-arm the timer");
        var reported = Assert.Single(refusals);
        Assert.Equal(session.RemotePath, reported.RemotePath);
        Assert.Same(refusal, reported.Refusal);
        Assert.Empty(uploadEvents);
    }

    // The positive control: a transient failure still re-arms, so the flag above is not simply
    // never set.
    [Fact]
    public async Task OnFileChangedAsync_TransientFailure_ArmsTheRetry()
    {
        var browser = new FakeRemoteBrowser((_, _, _) => Task.FromException(new IOException("Connection reset.")));
        using var editor = CreateEditor(browser);
        using var session = CreateSession();
        var refusals = new List<Exception>();
        editor.FileUploadRefused += (_, ex) => refusals.Add(ex);

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => session.CurrentUpload is not null);
        await WaitForTaskAsync(session.CurrentUpload!);

        Assert.True(session.IsRetryArmed);
        Assert.Empty(refusals);
    }

    [Fact]
    public async Task OnFileChangedAsync_SuccessfulUpload_AdvancesLastUploadTime()
    {
        var browser = new FakeRemoteBrowser();
        using var editor = CreateEditor(browser);
        using var session = CreateSession();
        var initialLastUploadTime = session.LastUploadTime;

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => session.CurrentUpload is not null);
        await WaitForTaskAsync(session.CurrentUpload!);

        Assert.Equal(1, browser.UploadCallCount);
        Assert.True(session.LastUploadTime > initialLastUploadTime);
    }

    [Fact]
    public async Task OnFileChangedAsync_Cancellation_DoesNotRetry()
    {
        var previousInterval = RemoteFileEditor.UploadDebounceInterval;
        RemoteFileEditor.UploadDebounceInterval = TimeSpan.FromMilliseconds(50);

        try
        {
            var browser = new FakeRemoteBrowser((_, _, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
            using var editor = CreateEditor(browser);
            using var session = CreateSession();
            session.DebounceTimer = new System.Threading.Timer(
                _ => editor.TriggerOnFileChangedForTesting(session),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);

            editor.TriggerOnFileChangedForTesting(session);
            await WaitUntilAsync(() => browser.UploadCallCount == 1 && session.CurrentUpload is not null);

            session.UploadCts.Cancel();
            await WaitForTaskAsync(session.CurrentUpload!);
            await Task.Delay(RemoteFileEditor.UploadDebounceInterval * 3);

            Assert.Equal(1, browser.UploadCallCount);
        }
        finally
        {
            RemoteFileEditor.UploadDebounceInterval = previousInterval;
        }
    }

    [Fact]
    public async Task OnFileChangedAsync_HostKeyRejected_DoesNotRetry()
    {
        var previousInterval = RemoteFileEditor.UploadDebounceInterval;
        RemoteFileEditor.UploadDebounceInterval = TimeSpan.FromMilliseconds(50);

        try
        {
            var browser = new FakeRemoteBrowser((_, _, _) =>
                throw new HostKeyRejectedException(
                    "gw.example.com",
                    22,
                    "ssh-ed25519",
                    "SHA256:BBB",
                    "SHA256:AAA"));
            using var editor = CreateEditor(browser);
            using var session = CreateSession();
            session.DebounceTimer = new System.Threading.Timer(
                _ => editor.TriggerOnFileChangedForTesting(session),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);

            editor.TriggerOnFileChangedForTesting(session);
            await WaitUntilAsync(() => session.CurrentUpload is not null);
            await WaitForTaskAsync(session.CurrentUpload!);
            await Task.Delay(RemoteFileEditor.UploadDebounceInterval * 3);

            Assert.Equal(1, browser.UploadCallCount);
        }
        finally
        {
            RemoteFileEditor.UploadDebounceInterval = previousInterval;
        }
    }

    [Fact]
    public async Task OnFileChangedAsync_NonSudoSave_DoesNotRaiseSudoSaveCompleted()
    {
        // A non-sudo save goes through the decorated browser (logged there); it must NOT raise the
        // sudo signal, so the App layer never double-logs it.
        var browser = new FakeRemoteBrowser();
        using var editor = CreateEditor(browser);
        using var session = CreateSession();
        var sudoSignals = new List<RemoteEditorSudoSaveCompleted>();
        var uploadEvents = new List<(string RemotePath, bool Success)>();
        editor.SudoSaveCompleted += e => sudoSignals.Add(e);
        editor.FileUploaded += (path, success) => uploadEvents.Add((path, success));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => session.CurrentUpload is not null);
        await WaitForTaskAsync(session.CurrentUpload!);

        Assert.Equal(1, browser.UploadCallCount);
        Assert.Single(uploadEvents);
        Assert.Empty(sudoSignals);
    }

    [Fact]
    public void EditSession_Dispose_DisposesUploadCts()
    {
        var session = CreateSession();

        session.Dispose();

        Assert.Throws<ObjectDisposedException>(() => session.UploadCts.Cancel());
    }

    [Fact]
    public async Task CloseEdit_AfterUploadCompletes_DoesNotThrow()
    {
        var browser = new FakeRemoteBrowser();
        using var editor = CreateEditor(browser);
        var session = CreateSession();
        Assert.True(editor.AddSessionForTesting(session));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => session.CurrentUpload is not null);
        await WaitForTaskAsync(session.CurrentUpload!);

        var ex = Record.Exception(() => editor.CloseEdit(session.RemotePath));

        Assert.Null(ex);
        Assert.DoesNotContain(session.RemotePath, editor.ActiveSessionsForTesting.Keys);
    }

    [Fact]
    public async Task OnFileChanged_DroppedByDebounce_IsUploadedByTrailingEdge()
    {
        var previousInterval = RemoteFileEditor.UploadDebounceInterval;
        RemoteFileEditor.UploadDebounceInterval = TimeSpan.FromMilliseconds(50);

        try
        {
            var browser = new FakeRemoteBrowser();
            using var editor = CreateEditor(browser);
            using var session = CreateSession();
            session.LastUploadTime = DateTime.UtcNow;
            session.DebounceTimer = new System.Threading.Timer(
                _ => editor.TriggerOnFileChangedForTesting(session),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);

            editor.TriggerOnFileChangedForTesting(session);

            await WaitUntilAsync(() => browser.UploadCallCount == 1, timeoutMs: TestTimeoutMs);
        }
        finally
        {
            RemoteFileEditor.UploadDebounceInterval = previousInterval;
        }
    }

    [Fact]
    public async Task OnFileChanged_DroppedWhileUploadInFlight_DoesNotReplaceCurrentUpload()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var browser = new FakeRemoteBrowser((_, _, _) => gate.Task);
        using var editor = CreateEditor(browser);
        using var session = CreateSession();

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => browser.UploadCallCount == 1 && session.CurrentUpload is not null);
        var inFlightUpload = session.CurrentUpload!;
        Assert.False(inFlightUpload.IsCompleted);

        editor.TriggerOnFileChangedForTesting(session);

        Assert.Same(inFlightUpload, session.CurrentUpload);

        gate.SetResult();
        await WaitForTaskAsync(inFlightUpload);
    }

    /// <summary>
    /// A close that does not wait for the upload returns while it is still running; one that waits
    /// cannot return before the test lets the upload end, which it does only on an explicit signal.
    /// </summary>
    /// <remarks>
    /// The upload ends when the test says so, after the close has cancelled it and been watched for
    /// <see cref="EarlyReturnWindow"/>. No assertion can fail because a run was slow: the close is
    /// held by the upload, and only a close that returns on its own is caught.
    /// </remarks>
    private static async Task AssertReturnsOnlyOnceTheUploadHasEndedAsync(
        Action<RemoteFileEditor, EditSession> close)
    {
        var upload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelObserved = new ManualResetEventSlim(false);
        var browser = new FakeRemoteBrowser((_, _, ct) =>
        {
            ct.Register(cancelObserved.Set);
            return upload.Task;
        });
        using var editor = CreateEditor(browser);
        var session = CreateSession();
        Assert.True(editor.AddSessionForTesting(session));

        editor.TriggerOnFileChangedForTesting(session);
        await WaitUntilAsync(() => browser.UploadCallCount == 1 && session.CurrentUpload is not null);
        Task uploadTask = session.CurrentUpload!;

        int closed = 0;
        Exception? closeFailure = null;
        var closer = new Thread(() =>
        {
            try
            {
                close(editor, session);
            }
            catch (Exception ex)
            {
                // Reported by an assertion below: an exception on a raw thread would end the
                // test host.
                closeFailure = ex;
            }
            finally
            {
                Volatile.Write(ref closed, 1);
            }
        })
        {
            IsBackground = true,
            Name = "close-under-test",
        };
        closer.Start();

        bool returnedEarly;
        try
        {
            Assert.True(cancelObserved.Wait(TestTimeoutMs), "the close never cancelled the upload");
            SpinWait.SpinUntil(() => Volatile.Read(ref closed) == 1, EarlyReturnWindow);
            returnedEarly = Volatile.Read(ref closed) == 1;
        }
        finally
        {
            upload.TrySetResult();
        }

        Assert.True(closer.Join(TestTimeoutMs), "the close never returned once the upload had ended");

        Assert.True(closeFailure is null, $"the close threw: {closeFailure}");
        Assert.False(returnedEarly, "the close returned while its upload was still running");

        // The upload's continuation needs a pool thread, and the drain's own wait is bounded, so
        // the end of the upload is awaited here under the generous bound.
        await WaitForTaskAsync(uploadTask);
        Assert.True(uploadTask.IsCompletedSuccessfully);
    }

    private static RemoteFileEditor CreateEditor(FakeRemoteBrowser browser)
    {
        return new RemoteFileEditor(
            browser,
            new HostKeyStore(),
            RejectingHostKeyVerifier.Instance);
    }

    private static EditSession CreateSession(string? remotePath = null)
    {
        var resolvedRemotePath = remotePath ?? $"/remote/{Guid.NewGuid():N}.txt";
        return new EditSession
        {
            RemotePath = resolvedRemotePath,
            LocalPath = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"), "file.txt"),
            IsSudo = false,
            LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1)
        };
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = TestTimeoutMs)
    {
        var timeoutAt = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < timeoutAt)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(predicate(), "Condition was not met before timeout.");
    }

    private static async Task WaitForTaskAsync(Task task, int timeoutMs = TestTimeoutMs)
    {
        // Await the task directly rather than racing it against a timer: a race
        // conflates "did not complete" with "was not scheduled", and reports the
        // latter as the former.
        await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
    }

    private sealed class FakeRemoteBrowser : IRemoteBrowser
    {
        private readonly Func<string, string, CancellationToken, Task> _uploadFileAsync;
        private int _uploadCallCount;

        public FakeRemoteBrowser(Func<string, string, CancellationToken, Task>? uploadFileAsync = null)
        {
            _uploadFileAsync = uploadFileAsync ?? ((_, _, _) => Task.CompletedTask);
        }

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

        public int UploadCallCount => Volatile.Read(ref _uploadCallCount);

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
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _uploadCallCount);
            return _uploadFileAsync(localPath, remotePath, ct);
        }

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
