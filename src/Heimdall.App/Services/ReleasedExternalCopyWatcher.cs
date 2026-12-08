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
using System.Security.Cryptography;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;

namespace Heimdall.App.Services;

/// <summary>
/// Watches the copies an external editor may still hold open after their session was released, and
/// keeps each later save encrypted in the recovered edits.
/// </summary>
/// <remarks>
/// <para>A released copy stays in its marked temporary folder. While the application runs, a save
/// made in that window is stored in the watcher's own entry for the copy, replaced by the next
/// save, and told once on the main status line. Nothing is ever sent to the server, and a copy
/// released by an earlier run is not covered: its marker holds an identity and no origin.</para>
/// <para>No WPF type is used and no thread is waited on: change events and timer callbacks run on
/// pool threads and never reach the dispatcher or a service. The first comparison happens after the
/// change events are enabled, and a difference only arms the timer: nothing is kept inline. Logs
/// carry status words, counts and an exception type with its HResult; never a path, a file name, a
/// host, a profile or a message.</para>
/// </remarks>
internal sealed class ReleasedExternalCopyWatcher : IDisposable
{
    /// <summary>The most copies watched at once; the longest idle one is dropped past it.</summary>
    internal const int MaxWatches = 64;

    /// <summary>How many times a keep that failed is tried again before the user is told.</summary>
    internal const int MaxRetries = 3;

    /// <summary>
    /// How long a flush keeps starting new entries. One entry can overrun it alone, so this bounds the
    /// number of entries started, not the time of the flush.
    /// </summary>
    private static readonly TimeSpan FlushBudget = TimeSpan.FromSeconds(2);

    private readonly RecoveredEditStore _store;
    private readonly Guid _processId;
    private readonly Action<string, bool> _notify;
    private readonly Func<bool> _isShuttingDown;
    private readonly TimeProvider _time;
    private readonly TimeSpan _debounce;
    private readonly long _maxBytes;
    private readonly object _gate = new();
    private readonly Dictionary<string, WatchState> _watches = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;
    private long _armedCount;
    private long _completedChecks;

    /// <summary>Creates the watcher.</summary>
    /// <param name="store">The encrypted store the saves go to.</param>
    /// <param name="processId">The identifier of this process, so the launch offer leaves out its own entries.</param>
    /// <param name="notify">Tells the user, once per copy, with the file name and whether the save was stored.</param>
    /// <param name="isShuttingDown">Whether the application is shutting down.</param>
    /// <param name="timeProvider">The clock of the debounce and of the flush budget.</param>
    /// <param name="debounce">How long a copy must stay quiet before it is looked at.</param>
    /// <param name="maxBytes">The largest text the store accepts, in UTF-8 bytes.</param>
    public ReleasedExternalCopyWatcher(
        RecoveredEditStore store,
        Guid processId,
        Action<string, bool> notify,
        Func<bool> isShuttingDown,
        TimeProvider timeProvider,
        TimeSpan debounce,
        long maxBytes = RecoveredEditStore.MaxEntryTextBytes)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _processId = processId;
        _notify = notify ?? throw new ArgumentNullException(nameof(notify));
        _isShuttingDown = isShuttingDown ?? throw new ArgumentNullException(nameof(isShuttingDown));
        _time = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _debounce = debounce;
        _maxBytes = maxBytes;
    }

    /// <summary>How many copies are watched now.</summary>
    internal int WatchCount
    {
        get
        {
            lock (_gate)
            {
                return _watches.Count;
            }
        }
    }

    /// <summary>How many times a debounce timer was armed. Read by tests, to know a change was seen.</summary>
    internal long ArmedCount => Interlocked.Read(ref _armedCount);

    /// <summary>
    /// How many checks ran to their end, the settling of a baseline content hash included. Read by
    /// tests, to know a check is over.
    /// </summary>
    internal long CompletedChecks => Interlocked.Read(ref _completedChecks);

    /// <summary>
    /// The armed and completed counts of one watched copy, or null when it is not watched. Read by
    /// tests that watch several copies: an event of one copy's save must not pass for another's.
    /// </summary>
    internal (long Armed, long Completed)? CountsOf(string localPath)
    {
        string path = Path.GetFullPath(localPath);
        lock (_gate)
        {
            return _watches.TryGetValue(path, out WatchState? state)
                ? (Interlocked.Read(ref state.ArmedCount), Interlocked.Read(ref state.CompletedCount))
                : null;
        }
    }

    private bool IsClosed => Volatile.Read(ref _disposed) || _isShuttingDown();

    /// <summary>
    /// Starts watching a released copy. Refuses when the watcher is disposed or the application is
    /// shutting down, and for a folder that is not directly under the editor's temporary root, is
    /// not marked as kept, or is a reparse point. Never throws.
    /// </summary>
    /// <param name="copy">The released copy and its state at release.</param>
    /// <param name="context">Where the copy came from, read once at release.</param>
    internal void Watch(ReleasedExternalCopy copy, ExternalKeeperContext context)
    {
        try
        {
            WatchCore(copy, context);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy could not be watched", ex);
        }
    }

    /// <summary>
    /// One action per watched copy that keeps a save made since its last check, for a caller that
    /// runs them inside a budget of its own. Each action never throws and bypasses the shutdown
    /// refusal, because the flush is what runs when the session ends.
    /// </summary>
    internal IReadOnlyList<Action> SnapshotFlushActions()
    {
        List<Action> actions = [];
        lock (_gate)
        {
            foreach (WatchState state in _watches.Values)
            {
                WatchState captured = state;
                actions.Add(() => RunCheck(captured, flush: true));
            }
        }

        return actions;
    }

    /// <summary>
    /// Keeps what a copy holds that was not kept yet, within a short budget, then stops every watch.
    /// Never waits on a timer callback.
    /// </summary>
    public void Dispose()
    {
        List<WatchState> states;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            states = [.. _watches.Values];
            _watches.Clear();
        }

        int skipped = 0;
        long started = _time.GetTimestamp();
        foreach (WatchState state in states)
        {
            if (_time.GetElapsedTime(started) >= FlushBudget)
            {
                skipped++;
                continue;
            }

            RunCheck(state, flush: true);
        }

        foreach (WatchState state in states)
        {
            Retire(state);
        }

        FileLogger.Info($"Released copy watch disposed: {states.Count} stopped, {skipped} skipped for the time budget");
    }

    private static CopyStamp? ReadStamp(string path)
    {
        try
        {
            FileInfo info = new(path);
            return info.Exists ? new CopyStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static byte[]? TryHash(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SHA256.HashData(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The folder of a copy when it may be watched: directly under the temporary root once both are
    /// resolved to full paths, marked as kept, and neither the folder nor the file a reparse point.
    /// </summary>
    private static string? ResolveWatchFolder(string localPath)
    {
        try
        {
            string file = Path.GetFullPath(localPath);
            string? folder = Path.GetDirectoryName(file);
            string? parent = folder is null ? null : Path.GetDirectoryName(folder);
            if (folder is null || parent is null)
            {
                return null;
            }

            string root = Path.GetFullPath(EditorTempPaths.Root);
            if (!string.Equals(
                    Path.TrimEndingDirectorySeparator(parent),
                    Path.TrimEndingDirectorySeparator(root),
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            return EditorTempPaths.IsMarkedKept(folder) ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private void WatchCore(ReleasedExternalCopy copy, ExternalKeeperContext context)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(context);

        if (IsClosed)
        {
            FileLogger.Info("Released copy not watched: the application is closing");
            return;
        }

        string? folder = ResolveWatchFolder(copy.LocalPath);
        if (folder is null)
        {
            FileLogger.Info("Released copy not watched: its folder is not a marked folder of the editor");
            return;
        }

        string path = Path.GetFullPath(copy.LocalPath);
        WatchState state = new(path, folder, copy.RemotePath, context, new CopyStamp(copy.BaselineLength, copy.BaselineWriteUtc))
        {
            IsSudo = copy.IsSudo,
            LastActivity = _time.GetTimestamp(),
        };

        WatchState? evicted = null;
        lock (_gate)
        {
            if (_disposed || _watches.ContainsKey(path))
            {
                return;
            }

            if (_watches.Count >= MaxWatches)
            {
                evicted = _watches.Values.MinBy(static w => w.LastActivity);
                if (evicted is not null)
                {
                    _ = _watches.Remove(evicted.LocalPath);
                }
            }

            _watches[path] = state;
        }

        if (evicted is not null)
        {
            Retire(evicted);
            FileLogger.Info($"Released copy watch evicted: the longest idle of {MaxWatches}");
        }

        Start(state);
    }

    private void Start(WatchState state)
    {
        try
        {
            // The timer exists before the first event can fire; the events are enabled before the
            // first comparison, so a save made in between is seen by one of the two.
            state.Timer = _time.CreateTimer(_ => OnTimer(state), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            FileSystemWatcher watcher = new(state.Folder)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            };
            watcher.Changed += (_, _) => OnFileEvent(state);
            watcher.Created += (_, _) => OnFileEvent(state);
            watcher.Deleted += (_, _) => OnFileEvent(state);
            watcher.Renamed += (_, _) => OnFileEvent(state);
            watcher.Error += (_, _) => OnWatcherError(state);
            state.Watcher = watcher;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy watch could not start", ex);
            Retire(state);
            return;
        }

        // An eviction or a dispose may have retired the state between its registration and the
        // creation of the timer and the watcher above: Retire then found nothing to dispose.
        bool retiredMeanwhile;
        lock (state.Gate)
        {
            retiredMeanwhile = state.Retired;
        }

        if (retiredMeanwhile)
        {
            state.Watcher?.Dispose();
            state.Timer?.Dispose();
            return;
        }

        CopyStamp? current = ReadStamp(state.LocalPath);
        if (current is null)
        {
            Retire(state);
            FileLogger.Info("Released copy watch retired: the copy is gone");
            return;
        }

        if (current != state.Handled)
        {
            // Saved between the release and the watch: the timer takes it, never this thread.
            Arm(state);
            return;
        }

        FileLogger.Info($"Released copy watch started: {WatchCount} watched");
        _ = Task.Run(() => SettleBaselineHash(state));
    }

    /// <summary>
    /// Reads the content of a copy that is still the one released, so a later save of identical
    /// content is not stored again. The hash is dropped when the copy changed while it was read.
    /// </summary>
    private void SettleBaselineHash(WatchState state)
    {
        try
        {
            byte[]? hash = TryHash(state.LocalPath);
            if (hash is not null && ReadStamp(state.LocalPath) == state.Baseline)
            {
                lock (state.Gate)
                {
                    // Only while nothing was handled since the release: a hash of the released
                    // content recorded after a save was stored would make a later save that
                    // reverts to it look unchanged.
                    if (!state.Retired && state.Hash is null && state.Handled == state.Baseline)
                    {
                        state.Hash = hash;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy baseline could not be read", ex);
        }
        finally
        {
            _ = Interlocked.Increment(ref _completedChecks);
            _ = Interlocked.Increment(ref state.CompletedCount);
        }
    }

    private void OnFileEvent(WatchState state)
    {
        try
        {
            Arm(state);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy event failed", ex);
        }
    }

    private void OnWatcherError(WatchState state)
    {
        try
        {
            if (Directory.Exists(state.Folder))
            {
                Arm(state);
            }
            else
            {
                Retire(state);
                FileLogger.Info("Released copy watch retired: its folder is gone");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy watcher error handling failed", ex);
        }
    }

    private void OnTimer(WatchState state)
    {
        try
        {
            RunCheck(state, flush: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy check failed", ex);
        }
    }

    private void Arm(WatchState state)
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        lock (state.Gate)
        {
            if (state.Retired || state.Timer is null)
            {
                return;
            }

            state.LastActivity = _time.GetTimestamp();
            try
            {
                _ = state.Timer.Change(_debounce, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }

        _ = Interlocked.Increment(ref _armedCount);
        _ = Interlocked.Increment(ref state.ArmedCount);
    }

    private void Retire(WatchState state)
    {
        lock (state.Gate)
        {
            if (state.Retired)
            {
                return;
            }

            state.Retired = true;
        }

        lock (_gate)
        {
            if (_watches.TryGetValue(state.LocalPath, out WatchState? mapped) && ReferenceEquals(mapped, state))
            {
                _ = _watches.Remove(state.LocalPath);
            }
        }

        // Disposed, never awaited: a callback in progress ends on its own and finds the copy retired.
        state.Watcher?.Dispose();
        state.Timer?.Dispose();
    }

    /// <summary>
    /// Keeps the copy when it holds a save that was not kept yet. One run per copy at a time: a run
    /// that finds another in flight arms the timer again instead of waiting for it.
    /// </summary>
    private void RunCheck(WatchState state, bool flush)
    {
        if (!flush && IsClosed)
        {
            return;
        }

        bool busy;
        lock (state.Gate)
        {
            if (state.Retired)
            {
                return;
            }

            busy = state.InFlight;
            state.InFlight = true;
        }

        if (busy)
        {
            if (!flush)
            {
                Arm(state);
            }

            return;
        }

        try
        {
            Check(state, flush);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy check failed", ex);
        }
        finally
        {
            lock (state.Gate)
            {
                state.InFlight = false;
            }

            _ = Interlocked.Increment(ref _completedChecks);
            _ = Interlocked.Increment(ref state.CompletedCount);
        }
    }

    private void Check(WatchState state, bool flush)
    {
        CopyStamp? stamp = ReadStamp(state.LocalPath);
        if (stamp is null)
        {
            Retire(state);
            FileLogger.Info("Released copy watch retired: the copy is gone");
            return;
        }

        if (stamp == state.Handled)
        {
            return;
        }

        byte[]? hash = stamp.Value.Length <= _maxBytes ? TryHash(state.LocalPath) : null;
        byte[]? known = state.Hash;
        if (hash is not null && known is not null && hash.AsSpan().SequenceEqual(known))
        {
            state.Handled = stamp.Value;
            FileLogger.Info("Released copy save unchanged: nothing kept");
            return;
        }

        ExternalKeptCopyStatus status = Keep(state);
        switch (status)
        {
            case ExternalKeptCopyStatus.Stored:
                state.Failures = 0;
                state.Handled = stamp.Value;
                state.Hash = hash;
                Notice(state, stored: true);
                break;
            case ExternalKeptCopyStatus.TooLarge:
                state.Failures = 0;
                state.Handled = stamp.Value;
                Notice(state, stored: false);
                break;
            default:
                state.Failures++;
                FileLogger.Info($"Released copy save not kept: {status}, try {state.Failures}");
                if (state.Failures <= MaxRetries && !flush)
                {
                    Arm(state);
                }
                else
                {
                    state.Failures = 0;
                    state.Handled = stamp.Value;
                    Notice(state, stored: false);
                }

                return;
        }

        // Saved again while this run kept the previous save: the timer takes it.
        CopyStamp? after = ReadStamp(state.LocalPath);
        if (after is not null && after != state.Handled)
        {
            Arm(state);
        }
    }

    private ExternalKeptCopyStatus Keep(WatchState state)
    {
        try
        {
            // A keeper of its own per copy: no identity (the folder is never marked again) and the
            // context taken at release, so the pane that released the copy is never reached.
            ExternalKeeperContext context = state.Context;
            ExternalKeptCopyKeeper keeper = new(_store, null, _processId, () => context, _maxBytes);
            ExternalKeptCopyResult result = keeper.Keep(new ExternalKeptCopyRequest(
                state.LocalPath,
                state.RemotePath,
                state.IsSudo,
                state.EntryId,
                EditorMayStillRun: true,
                ExternalKeepTrigger.Released));
            return result.Status;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy could not be kept", ex);
            return ExternalKeptCopyStatus.Failed;
        }
    }

    private void Notice(WatchState state, bool stored)
    {
        lock (state.Gate)
        {
            if (state.Noticed)
            {
                return;
            }

            state.Noticed = true;
        }

        string name = Path.GetFileName(state.RemotePath);
        if (name.Length == 0)
        {
            name = Path.GetFileName(state.LocalPath);
        }

        try
        {
            _notify(name, stored);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogException("Released copy notice failed", ex);
        }
    }

    private static void LogException(string sentence, Exception ex)
        => FileLogger.Warn($"{sentence} ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");

    private readonly record struct CopyStamp(long Length, DateTime WriteUtc);

    private sealed class WatchState(
        string localPath,
        string folder,
        string remotePath,
        ExternalKeeperContext context,
        CopyStamp baseline)
    {
        public string LocalPath { get; } = localPath;

        public string Folder { get; } = folder;

        public string RemotePath { get; } = remotePath;

        public ExternalKeeperContext Context { get; } = context;

        /// <summary>The entry this copy owns: created by its first save, replaced by the next ones.</summary>
        public string EntryId { get; } = Guid.NewGuid().ToString("N");

        public bool IsSudo { get; init; }

        public object Gate { get; } = new();

        private CopyStamp _handled = baseline;

        /// <summary>The stamp of the copy when it was released, never changed.</summary>
        public CopyStamp Baseline { get; } = baseline;

        /// <summary>The stamp of the last copy dealt with; read and written under the gate, as it is two words wide.</summary>
        public CopyStamp Handled
        {
            get
            {
                lock (Gate)
                {
                    return _handled;
                }
            }

            set
            {
                lock (Gate)
                {
                    _handled = value;
                }
            }
        }

        public byte[]? Hash { get; set; }

        public int Failures { get; set; }

        public bool Noticed { get; set; }

        public bool InFlight { get; set; }

        public bool Retired { get; set; }

        public long LastActivity { get; set; }

        // Fields, not properties: they are counted with Interlocked. Read by tests only.
        public long ArmedCount;

        public long CompletedCount;

        public ITimer? Timer { get; set; }

        public FileSystemWatcher? Watcher { get; set; }
    }
}
