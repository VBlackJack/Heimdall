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
using System.Runtime.Versioning;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// The watcher of released external-editor copies, over a real store, real folders under the
/// editor's temporary root, real file-system events and a fake clock.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ReleasedExternalCopyWatcherTests : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan SlowMachineCeiling = TimeSpan.FromSeconds(30);

    private static readonly ExternalKeeperContext Origin =
        new("profile-watch", "host-watch.example.test", "pane watch");

    private readonly WatchRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task ALaterSave_IsStoredWithItsOriginFromTheSnapshot_AndToldOnceByFileName()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await _rig.SettleBaselineAsync();

        await _rig.SaveAndSettleAsync(path, "first save of the released copy");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal(RecoveredEditReason.ExternalSaveNotSent, entry.Reason);
        Assert.Equal(_rig.ProcessId, entry.ProcessId);
        Assert.Equal(Origin.ProfileId, entry.ProfileId);
        Assert.Equal(Origin.Host, entry.Host);
        Assert.Equal(Origin.PaneTitle, entry.PaneTitle);
        Assert.Equal("/srv/app/a.conf", entry.RemotePath);
        Assert.Equal("a.conf", entry.FileName);
        Assert.Equal("first save of the released copy", _rig.Store.TryReadText(entry.Id));
        Assert.Equal([("a.conf", true)], _rig.Notices());
    }

    [Fact]
    public async Task TwoSaves_ReplaceOneEntry_AndAreToldOnce()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await _rig.SettleBaselineAsync();

        await _rig.SaveAndSettleAsync(path, "first save");
        string firstId = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow)).Id;
        await _rig.SaveAndSettleAsync(path, "second save, longer than the first one");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal(firstId, entry.Id);
        Assert.Equal("second save, longer than the first one", _rig.Store.TryReadText(entry.Id));
        Assert.Equal([("a.conf", true)], _rig.Notices());
    }

    [Fact]
    public async Task AnUntouchedCopy_StoresNothing_WhileATouchedControlIsStored()
    {
        string untouched = _rig.NewCopy("baseline");
        string control = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(untouched, "/srv/app/untouched.conf"), Origin);
        _rig.Watcher.Watch(_rig.Copy(control, "/srv/app/control.conf"), Origin);
        await _rig.SettleBaselineAsync(2);

        _rig.Time.Advance(Debounce);
        await _rig.SaveAndSettleAsync(control, "the control was saved");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("/srv/app/control.conf", entry.RemotePath);
        Assert.Equal([("control.conf", true)], _rig.Notices());
    }

    [Fact]
    public async Task ASaveMadeBeforeTheWatchStarts_IsCaughtByTheFirstCheck()
    {
        string path = _rig.NewCopy("baseline");
        ReleasedExternalCopy copy = _rig.Copy(path);
        _rig.Save(path, "saved between the release and the watch");

        long armed = _rig.Watcher.ArmedCount;
        _rig.Watcher.Watch(copy, Origin);
        await WatchRig.WaitForAsync(() => _rig.Watcher.ArmedCount > armed, "the first check to arm the timer");
        long done = _rig.Watcher.CompletedChecks;
        _rig.Time.Advance(Debounce);
        await WatchRig.WaitForAsync(() => _rig.Watcher.CompletedChecks > done, "the check to end");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("saved between the release and the watch", _rig.Store.TryReadText(entry.Id));
    }

    [Fact]
    public async Task AnUnmarkedFolder_AnOutOfRootFolder_AndAReparseFolder_AreNotWatched()
    {
        string control = _rig.NewCopy("baseline");
        string unmarked = _rig.NewCopy("baseline", mark: false);
        string outside = _rig.NewOutsideCopy("baseline");
        string reparse = _rig.NewJunctionedCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(control, "/srv/app/control.conf"), Origin);
        _rig.Watcher.Watch(_rig.Copy(unmarked, "/srv/app/unmarked.conf"), Origin);
        _rig.Watcher.Watch(_rig.Copy(outside, "/srv/app/outside.conf"), Origin);
        _rig.Watcher.Watch(_rig.Copy(reparse, "/srv/app/reparse.conf"), Origin);
        await _rig.SettleBaselineAsync();
        Assert.Equal(1, _rig.Watcher.WatchCount);

        _rig.Save(unmarked, "saved in an unmarked folder");
        _rig.Save(outside, "saved outside the root");
        _rig.Save(reparse, "saved through a reparse point");
        await _rig.SaveAndSettleAsync(control, "saved in the watched control");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("/srv/app/control.conf", entry.RemotePath);
    }

    [Fact]
    public async Task Dispose_FlushesAPendingSave_ThenNothingMoreIsStored_AndNothingNewIsWatched()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await _rig.SettleBaselineAsync();
        long armed = _rig.Watcher.ArmedCount;
        _rig.Save(path, "saved just before the application closed");
        await WatchRig.WaitForAsync(() => _rig.Watcher.ArmedCount > armed, "the change to be seen");

        _rig.Watcher.Dispose();

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("saved just before the application closed", _rig.Store.TryReadText(entry.Id));
        Assert.Equal(0, _rig.Watcher.WatchCount);

        _rig.Save(path, "saved after the watcher was disposed, and longer");
        _rig.Time.Advance(Debounce);
        _rig.Watcher.Watch(_rig.Copy(_rig.NewCopy("baseline"), "/srv/app/late.conf"), Origin);
        Assert.Equal(0, _rig.Watcher.WatchCount);
        Assert.Equal(
            "saved just before the application closed",
            _rig.Store.TryReadText(Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow)).Id));
    }

    [Fact]
    public async Task DuringShutdown_NothingIsStoredByTheTimer_NothingNewIsWatched_AndTheSignOutFlushKeepsTheSave()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await _rig.SettleBaselineAsync();
        long armed = _rig.Watcher.ArmedCount;
        _rig.ShuttingDown = true;
        _rig.Save(path, "saved while the session was ending");
        await WatchRig.WaitForAsync(() => _rig.Watcher.ArmedCount > armed, "the change to be seen");

        _rig.Time.Advance(Debounce);
        _rig.Watcher.Watch(_rig.Copy(_rig.NewCopy("baseline"), "/srv/app/late.conf"), Origin);

        Assert.Empty(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal(1, _rig.Watcher.WatchCount);

        foreach (Action flush in _rig.Watcher.SnapshotFlushActions())
        {
            flush();
        }

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("saved while the session was ending", _rig.Store.TryReadText(entry.Id));
    }

    [Fact]
    public async Task TwoReleasedCopiesOfTheSameRemoteFile_GiveTwoEntries_AndTwoNotices()
    {
        string first = _rig.NewCopy("baseline");
        string second = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(first), Origin);
        _rig.Watcher.Watch(_rig.Copy(second), Origin);
        await _rig.SettleBaselineAsync(2);

        await _rig.SaveAndSettleAsync(first, "saved in the first copy");
        await _rig.SaveAndSettleAsync(second, "saved in the second copy, which is longer");

        IReadOnlyList<RecoveredEditEntry> entries = _rig.Store.List(DateTimeOffset.UtcNow);
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(entries[0].Id, entries[1].Id);
        Assert.Equal(
            ["saved in the first copy", "saved in the second copy, which is longer"],
            entries.Select(e => _rig.Store.TryReadText(e.Id)!).Order().ToArray());
        Assert.Equal(2, _rig.Notices().Count);
    }

    [Fact]
    public async Task ASaveTooLargeForTheStore_GivesOneNoticeThatSaysItWasNotStored()
    {
        using WatchRig small = new(maxBytes: 16);
        string path = small.NewCopy("tiny");
        small.Watcher.Watch(small.Copy(path), Origin);
        await small.SettleBaselineAsync();

        await small.SaveAndSettleAsync(path, "far more than sixteen bytes of text");
        await small.SaveAndSettleAsync(path, "far more than sixteen bytes of text, and then some");

        Assert.Empty(small.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal([("a.conf", false)], small.Notices());
    }

    [Fact]
    public async Task AFailingKeep_IsTriedAgainThreeTimes_ThenToldOnceAsNotStored()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await _rig.SettleBaselineAsync();
        _rig.BlockTheStore();

        await _rig.SaveAndSettleAsync(path, "saved while the store cannot be written");
        for (int retry = 1; retry <= 3; retry++)
        {
            Assert.Empty(_rig.Notices());
            await _rig.AdvanceAndSettleAsync();
        }

        Assert.Equal([("a.conf", false)], _rig.Notices());
        _rig.Time.Advance(Debounce);
        _rig.Time.Advance(Debounce);
        Assert.Equal([("a.conf", false)], _rig.Notices());
    }

    [Fact]
    public async Task AFailureThatClears_IsRetriedAndStored()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await WaitWithinCeilingAsync(() => _rig.Watcher.CompletedChecks >= 1, "the baseline of the copy to settle");
        _rig.BlockTheStore();

        long armed = _rig.Watcher.ArmedCount;
        _rig.Save(path, "saved while the store cannot be written");
        await WaitWithinCeilingAsync(() => _rig.Watcher.ArmedCount > armed, "the change to be seen");
        await _rig.AdvanceAndSettleAsync();
        Assert.Empty(_rig.Notices());
        _rig.UnblockTheStore();
        await _rig.AdvanceAndSettleAsync();

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("saved while the store cannot be written", _rig.Store.TryReadText(entry.Id));
        Assert.Equal([("a.conf", true)], _rig.Notices());
    }

    /// <summary>
    /// Polls a condition with a ceiling generous enough that a slow machine only takes longer.
    /// </summary>
    private static async Task WaitWithinCeilingAsync(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow + SlowMachineCeiling;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5);
        }

        Assert.True(condition(), "timed out waiting for " + what);
    }

    [Fact]
    public async Task PastTheCap_TheLongestIdleWatchIsEvicted()
    {
        List<string> paths = [];
        for (int i = 0; i <= 64; i++)
        {
            string path = _rig.NewCopy("baseline");
            paths.Add(path);
            _rig.Watcher.Watch(_rig.Copy(path, $"/srv/app/copy{i}.conf"), Origin);
            _rig.Time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(64, _rig.Watcher.WatchCount);

        // Every baseline settled first, the evicted copy's included: one settling late would pass
        // for the check of the save below.
        await _rig.SettleBaselineAsync(paths.Count);

        _rig.Save(paths[0], "saved in the evicted copy");
        await _rig.SaveAndSettleAsync(paths[^1], "saved in the newest copy");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("/srv/app/copy64.conf", entry.RemotePath);
    }

    [Fact]
    public async Task ACopyThatIsGone_RetiresItsWatch()
    {
        string path = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(path), Origin);
        await _rig.SettleBaselineAsync();
        long armed = _rig.Watcher.ArmedCount;

        File.Delete(path);
        await WatchRig.WaitForAsync(() => _rig.Watcher.ArmedCount > armed, "the deletion to be seen");
        _rig.Time.Advance(Debounce);

        await WatchRig.WaitForAsync(() => _rig.Watcher.WatchCount == 0, "the watch to retire");
    }

    [Fact]
    public async Task TheContextIsTakenWhenTheCopyIsReleased_NotWhenTheSaveIsKept()
    {
        ExternalKeeperContext current = Origin;
        ExternalKeptCopyKeeper keeper = new(
            _rig.Store,
            null,
            _rig.ProcessId,
            () => current,
            watcher: _rig.Watcher);
        string path = _rig.NewCopy("baseline");

        keeper.WatchReleased(_rig.Copy(path));
        current = new ExternalKeeperContext("profile-later", "host-later.example.test", "pane later");
        await _rig.SettleBaselineAsync();
        await _rig.SaveAndSettleAsync(path, "saved after the pane moved on");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal(Origin.ProfileId, entry.ProfileId);
        Assert.Equal(Origin.Host, entry.Host);
        Assert.Equal(Origin.PaneTitle, entry.PaneTitle);
    }

    /// <remarks>
    /// The rig settles a save on the saved copy's own counts. With one count for all copies, a late
    /// event of an earlier save of another copy passed for this save's change, the clock moved before
    /// this copy's own event came, and its save was never checked.
    /// </remarks>
    [Fact]
    public async Task AnEventOfOneCopy_DoesNotCountForAnother()
    {
        string first = _rig.NewCopy("first");
        string second = _rig.NewCopy("second");
        _rig.Watcher.Watch(_rig.Copy(first, "/srv/app/first.conf"), Origin);
        _rig.Watcher.Watch(_rig.Copy(second, "/srv/app/second.conf"), Origin);
        await _rig.SettleBaselineAsync(2);
        (long Armed, long Completed) secondBefore = _rig.Watcher.CountsOf(second)!.Value;
        long firstArmed = _rig.Watcher.CountsOf(first)!.Value.Armed;

        _rig.Save(first, "first, saved");
        await WatchRig.WaitForAsync(() => _rig.Watcher.CountsOf(first)!.Value.Armed > firstArmed, "the first copy's change to be seen");
        await _rig.AdvanceAndSettleAsync();

        Assert.Equal(secondBefore, _rig.Watcher.CountsOf(second)!.Value);
    }

    [Fact]
    public async Task AnUnchangedContent_IsNotStored_WhileATouchedControlIs()
    {
        string unchanged = _rig.NewCopy("same content");
        string control = _rig.NewCopy("baseline");
        _rig.Watcher.Watch(_rig.Copy(unchanged, "/srv/app/unchanged.conf"), Origin);
        _rig.Watcher.Watch(_rig.Copy(control, "/srv/app/control.conf"), Origin);
        await _rig.SettleBaselineAsync(2);

        await _rig.SaveAndSettleAsync(unchanged, "same content");
        await _rig.SaveAndSettleAsync(control, "the control was saved");

        RecoveredEditEntry entry = Assert.Single(_rig.Store.List(DateTimeOffset.UtcNow));
        Assert.Equal("/srv/app/control.conf", entry.RemotePath);
        Assert.Equal([("control.conf", true)], _rig.Notices());
    }

    internal sealed class WatchRig : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "heimdall-released-watch-" + Guid.NewGuid().ToString("N"));

        private readonly List<string> _folders = [];
        private readonly List<(string Name, bool Stored)> _notices = [];
        private int _writes;
        private int _settled;

        public WatchRig(long maxBytes = RecoveredEditStore.MaxEntryTextBytes)
        {
            Directory.CreateDirectory(_root);
            Store = new RecoveredEditStore(_root);
            Watcher = new ReleasedExternalCopyWatcher(
                Store,
                ProcessId,
                RecordNotice,
                () => ShuttingDown,
                Time,
                Debounce,
                maxBytes);
        }

        public Guid ProcessId { get; } = Guid.NewGuid();

        public FakeTimeProvider Time { get; } = new();

        public RecoveredEditStore Store { get; }

        public ReleasedExternalCopyWatcher Watcher { get; }

        public bool ShuttingDown { get; set; }

        public static async Task WaitForAsync(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow + SlowMachineCeiling;
            while (!condition() && DateTime.UtcNow < deadline)
            {
                await Task.Delay(5);
            }

            Assert.True(condition(), "timed out waiting for " + what);
        }

        public IReadOnlyList<(string Name, bool Stored)> Notices()
        {
            lock (_notices)
            {
                return [.. _notices];
            }
        }

        public string NewCopy(string content, bool mark = true, string? folderName = null)
        {
            string folder = Path.Combine(EditorTempPaths.Root, folderName ?? Guid.NewGuid().ToString("N"));
            return NewCopyIn(folder, content, mark);
        }

        public string NewOutsideCopy(string content)
            => NewCopyIn(Path.Combine(_root, "outside-" + Guid.NewGuid().ToString("N")), content, mark: true);

        public string NewJunctionedCopy(string content)
        {
            string target = Path.Combine(_root, "junction-target-" + Guid.NewGuid().ToString("N"));
            string path = NewCopyIn(target, content, mark: true);
            string link = Path.Combine(EditorTempPaths.Root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(EditorTempPaths.Root);
            using Process mklink = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                ArgumentList = { "/c", "mklink", "/J", link, target },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            mklink.StandardOutput.ReadToEnd();
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
            _folders.Add(link);
            return Path.Combine(link, Path.GetFileName(path));
        }

        public ReleasedExternalCopy Copy(string path, string remotePath = "/srv/app/a.conf")
        {
            FileInfo info = new(path);
            return new ReleasedExternalCopy(path, remotePath, false, info.Length, info.LastWriteTimeUtc);
        }

        /// <summary>Writes a copy the way an editor save does, so that the stamp always differs.</summary>
        public void Save(string path, string content)
        {
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(Interlocked.Increment(ref _writes)));
        }

        public async Task SettleBaselineAsync(int copies = 1)
        {
            _settled += copies;
            int expected = _settled;
            await WaitForAsync(() => Watcher.CompletedChecks >= expected, "the baseline of the copies to settle");
        }

        /// <summary>
        /// Saves one copy and waits for that copy's own check, on that copy's own counts: with several
        /// copies watched, a late event of an earlier save of another copy must not pass for this one.
        /// </summary>
        public async Task SaveAndSettleAsync(string path, string content)
        {
            long armed = ArmedOf(path);
            Save(path, content);
            await WaitForAsync(() => ArmedOf(path) > armed, "the change to be seen");
            await AdvanceUntilACheckEndsAsync(() => ArmedOf(path), () => CompletedOf(path));
        }

        public Task AdvanceAndSettleAsync()
            => AdvanceUntilACheckEndsAsync(() => Watcher.ArmedCount, () => Watcher.CompletedChecks);

        private long ArmedOf(string path)
            => (Watcher.CountsOf(path) ?? throw new InvalidOperationException("the copy is not watched")).Armed;

        private long CompletedOf(string path)
            => (Watcher.CountsOf(path) ?? throw new InvalidOperationException("the copy is not watched")).Completed;

        /// <summary>
        /// Advances the debounce until a check has ended. One save raises several file events, and
        /// one that lands while the clock is being advanced moves the timer out by one more debounce,
        /// so a single advance may fire nothing. The clock moves again only when such an event was
        /// seen, never just because the check is slow, so no check is ever fired twice. That holds
        /// because the fake clock runs the check on the thread that advances it: a failed keep arms
        /// its retry and counts its check before <c>Advance</c> returns. A check moved off that
        /// thread would let the retry's arm send the clock forward again.
        /// </summary>
        private async Task AdvanceUntilACheckEndsAsync(Func<long> armedCount, Func<long> completedChecks)
        {
            long done = completedChecks();
            DateTime deadline = DateTime.UtcNow + SlowMachineCeiling;
            while (DateTime.UtcNow < deadline)
            {
                long armed = armedCount();
                Time.Advance(Debounce);
                while (completedChecks() <= done && armedCount() == armed && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(5);
                }

                if (completedChecks() > done)
                {
                    return;
                }
            }

            Assert.Fail("timed out waiting for the check to end");
        }

        public void BlockTheStore()
        {
            string directory = ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root);
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            File.WriteAllText(directory, "a file where the store's folder should be");
        }

        public void UnblockTheStore()
            => File.Delete(ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root));

        public void Dispose()
        {
            Watcher.Dispose();
            foreach (string folder in _folders)
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort: a temporary folder.
                }
            }

            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a temporary folder.
            }
        }

        private string NewCopyIn(string folder, string content, bool mark)
        {
            Directory.CreateDirectory(folder);
            _folders.Add(folder);
            string path = Path.Combine(folder, "a.conf");
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-10));
            if (mark)
            {
                Assert.True(EditorTempPaths.TryMarkKept(folder));
            }

            return path;
        }

        private void RecordNotice(string name, bool stored)
        {
            lock (_notices)
            {
                _notices.Add((name, stored));
            }
        }
    }
}
