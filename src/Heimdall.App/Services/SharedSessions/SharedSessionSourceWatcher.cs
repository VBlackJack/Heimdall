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
using Heimdall.Core.Logging;

namespace Heimdall.App.Services.SharedSessions;

/// <summary>
/// Watches the file of every enabled shared source and reports a source once its file has
/// stayed quiet for the debounce delay.
/// </summary>
/// <remarks>
/// <para>The pattern of the remote file editor: the folder is watched, filtered on the file name,
/// for a change, a creation, a rename and a deletion. Editors and sync clients (OneDrive,
/// SharePoint) save by writing a temporary file and renaming it over the original, or by deleting
/// and recreating it; a watch on the change alone misses those saves.</para>
/// <para>Every event re-arms the source's timer, so a save made of several writes is read once,
/// after the last one.</para>
/// <para>A watch that cannot start or stops working is tried again every
/// <see cref="RewatchInterval"/>: a folder that does not exist yet (a share mounted later, a sync
/// client still downloading), or a watcher the system dropped (a network disconnection, an
/// overflowing buffer), which only reports an error once. Once the watch is back the source is
/// read again, since what changed in the meantime was not seen.</para>
/// <para>Checking a folder and opening its watcher wait out the network timeout on a share that
/// cannot be reached, so neither is done under the gate, and the debounce is not guarded by it:
/// the interface thread applies it, and closing the application disposes the watcher.</para>
/// </remarks>
public sealed class SharedSessionSourceWatcher : IDisposable
{
    /// <summary>
    /// How often a source that is not watched is tried again. Long enough that a share out of
    /// reach for a day costs nothing worth measuring; short enough that a share mounted after the
    /// start is followed within the time a user takes to notice.
    /// </summary>
    internal static readonly TimeSpan RewatchInterval = TimeSpan.FromSeconds(30);

    private readonly Func<string, Task> _onSourceChanged;
    private readonly TimeProvider _timeProvider;
    private readonly bool _watchFileSystem;
    private readonly object _gate = new();
    private readonly Dictionary<string, Watch> _watches = new(StringComparer.Ordinal);
    private long _debounceTicks;
    private bool _disposed;

    /// <param name="onSourceChanged">Called with the source identifier once its file is quiet.</param>
    /// <param name="timeProvider">The clock of the debounce timers.</param>
    /// <param name="watchFileSystem">
    /// False to keep the timers without opening file system watchers; a test then reports events
    /// through <see cref="NotifyChanged"/>.
    /// </param>
    public SharedSessionSourceWatcher(
        Func<string, Task> onSourceChanged,
        TimeProvider? timeProvider = null,
        bool watchFileSystem = true)
    {
        _onSourceChanged = onSourceChanged ?? throw new ArgumentNullException(nameof(onSourceChanged));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _watchFileSystem = watchFileSystem;
    }

    /// <summary>The sources watched now, with the file each one is watched for.</summary>
    public IReadOnlyDictionary<string, string> WatchedPaths => PathsWhere(watching: true);

    /// <summary>The sources not watched yet or any more, tried again every <see cref="RewatchInterval"/>.</summary>
    internal IReadOnlyDictionary<string, string> PendingPaths => PathsWhere(watching: false);

    private Dictionary<string, string> PathsWhere(bool watching)
    {
        lock (_gate)
        {
            return _watches
                .Where(pair => IsWatching(pair.Value) == watching)
                .ToDictionary(pair => pair.Key, pair => pair.Value.Path, StringComparer.Ordinal);
        }
    }

    /// <summary>Whether a watch is live; without file system watchers every watch counts as live.</summary>
    private bool IsWatching(Watch watch) => !_watchFileSystem || watch.FileWatcher is not null;

    /// <summary>
    /// Watches exactly <paramref name="sources"/>: a source no longer listed, or listed with
    /// another file, stops being watched; a new one starts.
    /// </summary>
    /// <param name="sources">The enabled sources and their files, environment variables expanded.</param>
    /// <param name="debounce">How long a file must stay quiet before it is reported.</param>
    public void Update(IReadOnlyDictionary<string, string> sources, TimeSpan debounce)
    {
        ArgumentNullException.ThrowIfNull(sources);

        List<(string SourceId, Watch Watch)> toOpen = [];
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            SetDebounce(debounce);
            foreach (string sourceId in _watches.Keys.ToList())
            {
                if (!sources.TryGetValue(sourceId, out string? path)
                    || !string.Equals(path, _watches[sourceId].Path, StringComparison.OrdinalIgnoreCase))
                {
                    _watches[sourceId].Dispose();
                    _watches.Remove(sourceId);
                }
            }

            foreach ((string sourceId, string path) in sources)
            {
                if (!_watches.ContainsKey(sourceId) && TryCreate(sourceId, path) is { } watch)
                {
                    _watches[sourceId] = watch;
                    if (_watchFileSystem)
                    {
                        watch.Opening = true;
                        toOpen.Add((sourceId, watch));
                    }
                }
            }
        }

        foreach ((string sourceId, Watch watch) in toOpen)
        {
            StartWatching(sourceId, watch, retry: false);
        }
    }

    /// <summary>How long a file must stay quiet before it is reported.</summary>
    internal TimeSpan Debounce => TimeSpan.FromTicks(Interlocked.Read(ref _debounceTicks));

    /// <summary>
    /// Changes how long a file must stay quiet before it is reported, for the changes that come
    /// next; the watches themselves are left as they are.
    /// </summary>
    public void SetDebounce(TimeSpan debounce) => Interlocked.Exchange(ref _debounceTicks, debounce.Ticks);

    /// <summary>
    /// Re-arms the timer of <paramref name="sourceId"/>: the source is reported once nothing else
    /// happened to its file for the debounce delay.
    /// </summary>
    internal void NotifyChanged(string sourceId)
    {
        lock (_gate)
        {
            if (!_disposed && _watches.TryGetValue(sourceId, out Watch? watch))
            {
                watch.Timer.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (Watch watch in _watches.Values)
            {
                watch.Dispose();
            }

            _watches.Clear();
        }
    }

    private Watch? TryCreate(string sourceId, string path)
    {
        string? directory;
        string fileName;
        try
        {
            directory = Path.GetDirectoryName(Path.GetFullPath(path));
            fileName = Path.GetFileName(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            FileLogger.Warn($"Shared sessions: {LogIdentity.Source(sourceId)} is not watched, its path is not usable", ex);
            return null;
        }

        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
        {
            return null;
        }

        ITimer timer = _timeProvider.CreateTimer(
            _ => Report(sourceId),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        ITimer rewatchTimer = _timeProvider.CreateTimer(
            _ => Rewatch(sourceId),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        return new Watch(path, directory, fileName, timer, rewatchTimer);
    }

    /// <summary>
    /// Opens a watcher for <paramref name="watch"/> outside <see cref="_gate"/> and attaches it if
    /// the watch is still the current one; arms the retry when the first attempt fails.
    /// </summary>
    /// <param name="sourceId">The source watched.</param>
    /// <param name="watch">Its watch, marked <see cref="Watch.Opening"/> under the gate.</param>
    /// <param name="retry">Whether this is a periodic retry, whose timer is already armed.</param>
    /// <returns>True when the watcher is attached.</returns>
    private bool StartWatching(string sourceId, Watch watch, bool retry)
    {
        FileSystemWatcher? opened = TryOpenFileWatcher(sourceId, watch, retry);
        lock (_gate)
        {
            watch.Opening = false;
            bool current = !_disposed
                && _watches.TryGetValue(sourceId, out Watch? now)
                && ReferenceEquals(now, watch);

            // An error reported before the watcher was attached: it raises nothing more.
            if (current && opened is not null && !ReferenceEquals(watch.FailedBeforeAttach, opened))
            {
                watch.FileWatcher = opened;
                watch.RewatchTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return true;
            }

            if (current && !retry)
            {
                watch.RewatchTimer.Change(RewatchInterval, RewatchInterval);
            }
        }

        opened?.Dispose();
        return false;
    }

    /// <summary>Opens a file system watcher for <paramref name="watch"/>; null when it cannot be opened now.</summary>
    /// <param name="sourceId">The source watched.</param>
    /// <param name="watch">Its watch.</param>
    /// <param name="retry">Whether this is a periodic retry, which does not log a folder still missing.</param>
    /// <remarks>Never called under <see cref="_gate"/>: it can wait out a network timeout.</remarks>
    private FileSystemWatcher? TryOpenFileWatcher(string sourceId, Watch watch, bool retry)
    {
        if (!Directory.Exists(watch.Directory))
        {
            if (retry)
            {
                return null;
            }

            FileLogger.Info(
                $"Shared sessions: the folder of {LogIdentity.Source(sourceId)} does not exist yet; "
                + $"tried again every {RewatchInterval.TotalSeconds:0} s.");
            return null;
        }

        FileSystemWatcher? fileWatcher = null;
        try
        {
            fileWatcher = new FileSystemWatcher(watch.Directory, watch.FileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            fileWatcher.Changed += (_, _) => NotifyChanged(sourceId);
            fileWatcher.Created += (_, _) => NotifyChanged(sourceId);
            fileWatcher.Renamed += (_, _) => NotifyChanged(sourceId);
            fileWatcher.Deleted += (_, _) => NotifyChanged(sourceId);
            FileSystemWatcher raising = fileWatcher;
            fileWatcher.Error += (_, e) => OnWatchFailed(sourceId, raising, ExceptionLogText.Describe(e.GetException()));
            fileWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            fileWatcher?.Dispose();
            FileLogger.Warn($"Shared sessions: {LogIdentity.Source(sourceId)} could not be watched", ex);
            return null;
        }

        return fileWatcher;
    }

    /// <summary>
    /// Drops a file system watcher the system reported an error on and tries again every
    /// <see cref="RewatchInterval"/>: a watcher that failed raises nothing more, so the source
    /// would otherwise stop following its file without a word.
    /// </summary>
    /// <param name="sourceId">The source whose watch failed.</param>
    /// <param name="failed">The watcher that reported the error; a newer one is left alone.</param>
    /// <param name="reason">What the system said.</param>
    internal void OnWatchFailed(string sourceId, FileSystemWatcher? failed, string reason)
    {
        FileLogger.Warn(
            $"Shared sessions: the watch on {LogIdentity.Source(sourceId)} reported an error ({reason}); "
            + $"tried again every {RewatchInterval.TotalSeconds:0} s.");
        lock (_gate)
        {
            if (_disposed || !_watches.TryGetValue(sourceId, out Watch? watch))
            {
                return;
            }

            if (failed is not null && !ReferenceEquals(watch.FileWatcher, failed))
            {
                watch.FailedBeforeAttach = failed;
                return;
            }

            watch.FileWatcher?.Dispose();
            watch.FileWatcher = null;
            watch.RewatchTimer.Change(RewatchInterval, RewatchInterval);
        }
    }

    /// <summary>
    /// Tries again to watch a source that is not watched; once it is, reads it again, since what
    /// happened to its file in the meantime was not seen.
    /// </summary>
    private void Rewatch(string sourceId)
    {
        Watch? watch;
        lock (_gate)
        {
            // One attempt at a time: on an unreachable share it can outlast the retry interval.
            if (_disposed
                || !_watches.TryGetValue(sourceId, out watch)
                || watch.FileWatcher is not null
                || watch.Opening)
            {
                return;
            }

            watch.Opening = true;
        }

        if (!StartWatching(sourceId, watch, retry: true))
        {
            return;
        }

        FileLogger.Info($"Shared sessions: {LogIdentity.Source(sourceId)} is watched again; it is read again.");
        NotifyChanged(sourceId);
    }

    private void Report(string sourceId)
    {
        lock (_gate)
        {
            if (_disposed || !_watches.ContainsKey(sourceId))
            {
                return;
            }
        }

        _ = ReportAsync(sourceId);
    }

    private async Task ReportAsync(string sourceId)
    {
        try
        {
            await _onSourceChanged(sourceId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Shared sessions: reloading {LogIdentity.Source(sourceId)} after a change failed", ex);
        }
    }

    private sealed class Watch(string path, string directory, string fileName, ITimer timer, ITimer rewatchTimer) : IDisposable
    {
        public string Path { get; } = path;

        public string Directory { get; } = directory;

        public string FileName { get; } = fileName;

        /// <summary>The debounce timer: fires once the file has been quiet long enough.</summary>
        public ITimer Timer { get; } = timer;

        /// <summary>Fires every <see cref="RewatchInterval"/> while <see cref="FileWatcher"/> is null.</summary>
        public ITimer RewatchTimer { get; } = rewatchTimer;

        /// <summary>The live watcher; null while the folder cannot be watched. Changed under the gate.</summary>
        public FileSystemWatcher? FileWatcher { get; set; }

        /// <summary>Whether a watcher is being opened for this watch. Changed under the gate.</summary>
        public bool Opening { get; set; }

        /// <summary>A watcher that reported an error before it was attached. Changed under the gate.</summary>
        public FileSystemWatcher? FailedBeforeAttach { get; set; }

        public void Dispose()
        {
            FileWatcher?.Dispose();
            FileWatcher = null;
            Timer.Dispose();
            RewatchTimer.Dispose();
        }
    }
}
