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
using System.Globalization;
using System.IO;
using System.Text;
using Heimdall.Terminal.Logging;
using Microsoft.Extensions.Logging;
using Timer = System.Threading.Timer;

namespace Heimdall.App.Services;

/// <summary>
/// Writes per-session plain-text transcripts under a fixed root directory. Each active session
/// owns its own <see cref="StreamWriter"/>, streaming UTF-8 decoder, ANSI stripper, and buffer;
/// a single shared timer flushes all of them. Output is decoded and stripped before buffering,
/// files roll over on a size cap, and each file is hardened with a restrictive ACL on first write.
/// </summary>
public sealed class SessionLogService : ISessionLogService
{
    private const string LogFileExtension = ".log";

    /// <summary>
    /// A transcript's own name: "{protocol}_{host}_{yyyyMMdd_HHmmss}", a "_N" disambiguator, a
    /// ".N" continuation. The shared event and operation logs in the same folder never match.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex TranscriptFileName = new(
        @"_\d{8}_\d{6}(?:_\d+)?(?:\.\d+)?\.log$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
            | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Backoff schedule (ms) for transient IO failures; mirrors <c>FileLogger</c>.</summary>
    private static readonly int[] RetryDelaysMs = [10, 50, 200];

    /// <summary>
    /// How much unwritten output a writer keeps, as a multiple of its file size cap, while the
    /// disk refuses it. Past this, output is dropped and the gap is recorded.
    /// </summary>
    private const int PendingBufferFactor = 4;

    /// <summary>Default buffer size (bytes) for session log segment file streams.</summary>
    private const int DefaultStreamBufferSize = 4096;

    private readonly string _rootDirectory;
    private readonly SessionLogOptions _options;
    private readonly ILogger<SessionLogService> _logger;
    private readonly Func<string, string> _localize;
    private readonly Func<string, Stream> _openSegment;
    private readonly ConcurrentDictionary<string, SessionLogWriter> _writers = new(StringComparer.Ordinal);
    private readonly Timer _flushTimer;
    private readonly object _startLock = new();
    private bool _disposed;

    /// <summary>
    /// Creates the service. Nothing is written until <see cref="StartSession"/> is called.
    /// </summary>
    /// <param name="rootDirectory">Directory that receives the log files (created on demand).</param>
    /// <param name="options">Size cap and flush interval. Both values must be strictly positive.</param>
    /// <param name="logger">Diagnostic sink for non-fatal failures (rollover notices, IO errors).</param>
    /// <param name="localize">Resolves i18n keys to format strings for header, footer, and diagnostics.</param>
    public SessionLogService(
        string rootDirectory,
        SessionLogOptions options,
        ILogger<SessionLogService> logger,
        Func<string, string> localize)
        : this(rootDirectory, options, logger, localize, OpenSegmentFile)
    {
    }

    internal SessionLogService(
        string rootDirectory,
        SessionLogOptions options,
        ILogger<SessionLogService> logger,
        Func<string, string> localize,
        Func<string, Stream> openSegment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(localize);
        ArgumentNullException.ThrowIfNull(openSegment);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.FlushIntervalMs);

        _rootDirectory = rootDirectory;
        _options = options;
        _logger = logger;
        _localize = localize;
        _openSegment = openSegment;

        TimeSpan interval = TimeSpan.FromMilliseconds(options.FlushIntervalMs);
        _flushTimer = new Timer(_ => FlushAll(), null, interval, interval);
    }

    private static Stream OpenSegmentFile(string path) =>
        new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, DefaultStreamBufferSize, FileOptions.SequentialScan);

    /// <inheritdoc />
    public string? StartSession(SessionLogContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.SessionKey);

        if (_disposed)
        {
            return null;
        }

        // Serialize starts so file-name disambiguation and writer registration are atomic: two
        // sessions to the same host within the same second must not resolve to the same file.
        lock (_startLock)
        {
            try
            {
                Directory.CreateDirectory(_rootDirectory);

                // Replace any pre-existing writer for this key (restart semantics, e.g. reconnect).
                // Close the previous segment with a proper footer so its transcript is not left
                // header-only - keeping the audit trail symmetric across reconnected sessions.
                if (_writers.TryRemove(context.SessionKey, out SessionLogWriter? existing))
                {
                    existing.Close(BuildFooter(existing.StartedUtc));
                    existing.Dispose();
                }

                string fullPath = ResolveUniquePath(BuildFileName(context));
                string header = BuildHeader(context);

                SessionLogWriter writer = new SessionLogWriter(fullPath, _options.MaxFileBytes, _logger, _localize, _openSegment);

                // Materialize the file with its header now so callers observe a ready transcript.
                if (!writer.Open(header))
                {
                    writer.Dispose();
                    return null;
                }

                _writers[context.SessionKey] = writer;
                return fullPath;
            }
            catch (Exception ex)
            {
                WarnDiagnostic("LogSessionLogWriteError", Core.Logging.LogIdentity.Session(context.SessionKey), Core.Logging.ExceptionLogText.Describe(ex));
                return null;
            }
        }
    }

    // Resolves a collision-free path under the root directory. Disambiguates against both existing
    // files on disk and the paths held by currently active writers, appending "_N" before ".log".
    private string ResolveUniquePath(string fileName)
    {
        string stem = fileName.EndsWith(LogFileExtension, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^LogFileExtension.Length]
            : fileName;

        string candidate = Path.Combine(_rootDirectory, $"{stem}{LogFileExtension}");
        int suffix = 1;
        while (IsPathTaken(candidate))
        {
            candidate = Path.Combine(
                _rootDirectory,
                $"{stem}_{suffix.ToString(CultureInfo.InvariantCulture)}{LogFileExtension}");
            suffix++;
        }

        return candidate;
    }

    private bool IsPathTaken(string candidatePath)
    {
        if (File.Exists(candidatePath))
        {
            return true;
        }

        foreach (SessionLogWriter writer in _writers.Values)
        {
            if (string.Equals(writer.BasePath, candidatePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public void WriteOutput(string sessionKey, ReadOnlySpan<byte> data)
    {
        if (_disposed || string.IsNullOrEmpty(sessionKey) || data.IsEmpty)
        {
            return;
        }

        if (_writers.TryGetValue(sessionKey, out SessionLogWriter? writer))
        {
            writer.Append(data);
        }
    }

    /// <inheritdoc />
    public void StopSession(string sessionKey)
    {
        if (string.IsNullOrEmpty(sessionKey))
        {
            return;
        }

        if (_writers.TryRemove(sessionKey, out SessionLogWriter? writer))
        {
            string footer = BuildFooter(writer.StartedUtc);
            writer.Close(footer);
            writer.Dispose();
        }
    }

    /// <inheritdoc />
    public int PruneExpiredTranscripts(int retentionDays) => PruneExpiredTranscripts(retentionDays, DateTime.UtcNow);

    /// <summary>The prune against a given clock, for tests.</summary>
    internal int PruneExpiredTranscripts(int retentionDays, DateTime nowUtc)
    {
        if (retentionDays <= 0 || _disposed || !Directory.Exists(_rootDirectory))
        {
            return 0;
        }

        DateTime cutoff = nowUtc.AddDays(-retentionDays);
        string[] activeStems = _writers.Values
            .Select(writer => Path.ChangeExtension(writer.BasePath, null))
            .ToArray();

        int deleted = 0;
        try
        {
            // A transcript and its ".N" continuations go together, and only once the newest of them
            // has expired: deleting the first file alone left continuations nothing could claim.
            IEnumerable<IGrouping<string, string>> transcripts = Directory
                .EnumerateFiles(_rootDirectory, "*" + LogFileExtension, SearchOption.TopDirectoryOnly)
                .Where(path => TranscriptFileName.IsMatch(Path.GetFileName(path)))
                .GroupBy(TranscriptStem, StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<string, string> transcript in transcripts)
            {
                string stem = transcript.Key;
                if (activeStems.Any(active => string.Equals(active, stem, StringComparison.OrdinalIgnoreCase))
                    || !IsHeimdallTranscript(stem + LogFileExtension)
                    || transcript.Max(File.GetLastWriteTimeUtc) >= cutoff)
                {
                    continue;
                }

                foreach (string path in transcript)
                {
                    try
                    {
                        File.Delete(path);
                        deleted++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Held or protected: it stays for the next pass.
                        // The folder only: a transcript's file name holds the host.
                        _logger.LogWarning("Session transcript retention could not delete a transcript in {Root}: {Reason}", _rootDirectory, Core.Logging.ExceptionLogText.Describe(ex));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Session transcript retention could not list {Root}: {Reason}", _rootDirectory, Core.Logging.ExceptionLogText.Describe(ex));
        }

        if (deleted > 0)
        {
            _logger.LogInformation(
                "Session transcript retention deleted {Count} transcript(s) older than {Days} day(s).",
                deleted,
                retentionDays);
        }

        return deleted;
    }

    /// <inheritdoc />
    public bool IsSessionActive(string sessionKey)
    {
        return !string.IsNullOrEmpty(sessionKey) && _writers.ContainsKey(sessionKey);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Stop the timer first so no flush races with the final teardown, then drain every writer.
        _flushTimer.Dispose();
        _disposed = true;

        foreach (KeyValuePair<string, SessionLogWriter> entry in _writers.ToArray())
        {
            if (_writers.TryRemove(entry.Key, out SessionLogWriter? writer))
            {
                string footer = BuildFooter(writer.StartedUtc);
                writer.Close(footer);
                writer.Dispose();
            }
        }
    }

    private void FlushAll()
    {
        if (_disposed)
        {
            return;
        }

        foreach (SessionLogWriter writer in _writers.Values)
        {
            writer.Flush();
        }
    }

    /// <summary>A transcript file's path without its extension and without a ".N" continuation.</summary>
    internal static string TranscriptStem(string path)
    {
        string stem = Path.ChangeExtension(path, null);
        int dot = stem.LastIndexOf('.');
        return dot > 0 && stem[(dot + 1)..].All(char.IsAsciiDigit) && dot < stem.Length - 1
            ? stem[..dot]
            : stem;
    }

    /// <summary>
    /// Whether a file was written by this service: its first line is the transcript header.
    /// </summary>
    /// <remarks>
    /// The name pattern alone matches the logs other tools write - PuTTY's default
    /// "&amp;H_&amp;Y&amp;M&amp;D_&amp;T.log" among them - and the folder is the user's choice, so retention
    /// in a shared folder deleted them. A file that cannot be read is not claimed.
    /// </remarks>
    internal static bool IsHeimdallTranscript(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> start = stackalloc byte[HeaderMarker.Length + Utf8Preamble.Length];
            int read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            ReadOnlySpan<byte> head = start[..read];
            if (head.StartsWith(Utf8Preamble))
            {
                head = head[Utf8Preamble.Length..];
            }

            return head.StartsWith(HeaderMarker);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static ReadOnlySpan<byte> Utf8Preamble => [0xEF, 0xBB, 0xBF];

    // Every translation of SessionLogHeader opens with it.
    private static ReadOnlySpan<byte> HeaderMarker => "====="u8;

    private string BuildHeader(SessionLogContext context)
    {
        string template = _localize("SessionLogHeader");
        string body = string.Format(
            CultureInfo.InvariantCulture,
            template,
            FormatTimestamp(context.StartedUtc),
            context.Protocol,
            context.Host,
            context.DisplayTitle);
        return body + Environment.NewLine;
    }

    private string BuildFooter(DateTime startedUtc)
    {
        DateTime stoppedUtc = DateTime.UtcNow;
        TimeSpan duration = stoppedUtc - startedUtc;
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        string template = _localize("SessionLogFooter");
        string body = string.Format(
            CultureInfo.InvariantCulture,
            template,
            FormatTimestamp(stoppedUtc),
            duration.ToString("c", CultureInfo.InvariantCulture));
        return body + Environment.NewLine;
    }

    private void WarnDiagnostic(string key, params object[] arguments)
    {
        string message = string.Format(CultureInfo.InvariantCulture, _localize(key), arguments);
        // Pass the already-formatted text as a value so user-derived braces cannot be mis-parsed
        // as a logging message template.
        _logger.LogWarning("{SessionLogDiagnostic}", message);
    }

    private static string FormatTimestamp(DateTime utc)
    {
        DateTime asUtc = utc.Kind == DateTimeKind.Utc ? utc : utc.ToUniversalTime();
        return asUtc.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private static string BuildFileName(SessionLogContext context)
    {
        string timestamp = (context.StartedUtc.Kind == DateTimeKind.Utc
            ? context.StartedUtc
            : context.StartedUtc.ToUniversalTime())
            .ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

        // The host without its "user@": a file name shows in every directory listing, backup and
        // share, where the ACL on the file itself does not reach. The header inside keeps it.
        string host = GraphicalSessionEventHelpers.StripUserPrefix(context.Host);
        string raw = $"{context.Protocol}_{host}_{timestamp}{LogFileExtension}";
        return Sanitize(raw);
    }

    private static string Sanitize(string fileName)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return string.Concat(fileName.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c));
    }

    /// <summary>
    /// One session's writer: a single output file (with size-based rollover continuations), its own
    /// stateful decoder/stripper, and a buffer.
    /// </summary>
    /// <remarks>
    /// Two locks, so the terminal never waits on the disk. <c>_lock</c> guards the decoder, the
    /// stripper and the closed state, and is all <see cref="Append"/> takes on the terminal's data
    /// path. <c>_ioLock</c> guards the file. One lock held across file I/O and its retry sleeps
    /// used to stall every output chunk behind a slow or dropped network share, and the unwritten
    /// output was kept without limit.
    /// </remarks>
    private sealed class SessionLogWriter : IDisposable
    {
        private readonly object _lock = new();
        private readonly object _ioLock = new();
        private readonly string _basePath;
        private readonly long _maxBytes;
        private readonly ILogger _logger;
        private readonly Func<string, string> _localize;
        private readonly Func<string, Stream> _openSegment;
        private readonly StreamingUtf8Decoder _decoder = new StreamingUtf8Decoder();
        private readonly StreamingAnsiStripper _stripper = new StreamingAnsiStripper();
        private readonly ConcurrentQueue<string> _queue = new();

        // Owned by _ioLock: entries a failed flush could not write.
        private readonly List<string> _uncommitted = [];

        private StreamWriter? _stream;
        private string _currentPath;
        private long _currentBytes;
        private int _rolloverIndex;
        private bool _writeErrorLogged;
        private bool _closed;
        private bool _disposed;

        // Characters buffered and not yet written, and those dropped once the buffer was full.
        private long _pendingChars;
        private long _droppedChars;

        internal SessionLogWriter(
            string basePath,
            long maxBytes,
            ILogger logger,
            Func<string, string> localize,
            Func<string, Stream> openSegment)
        {
            _basePath = basePath;
            _currentPath = basePath;
            _maxBytes = maxBytes;
            _logger = logger;
            _localize = localize;
            _openSegment = openSegment;
            StartedUtc = DateTime.UtcNow;
        }

        internal DateTime StartedUtc { get; }

        /// <summary>The first (pre-rollover) file path; used by the service for collision detection.</summary>
        internal string BasePath => _basePath;

        /// <summary>Opens the first file and writes the header. Returns false if the file cannot be created.</summary>
        internal bool Open(string header)
        {
            lock (_ioLock)
            {
                Enqueue(header);
                FlushLocked();
                return _stream is not null;
            }
        }

        /// <summary>Decodes, strips, and buffers a chunk of raw output bytes. Never throws.</summary>
        internal void Append(ReadOnlySpan<byte> data)
        {
            lock (_lock)
            {
                if (_closed || _disposed)
                {
                    return;
                }

                string decoded = _decoder.DecodeChunk(data);
                string clean = _stripper.Strip(decoded);
                if (clean.Length > 0)
                {
                    Enqueue(clean);
                }
            }
        }

        /// <summary>
        /// Flushes the buffer to disk. Never throws, and never waits: a flush still running from
        /// the previous tick, on a slow disk, is left to finish rather than queued behind.
        /// </summary>
        internal void Flush()
        {
            if (!Monitor.TryEnter(_ioLock))
            {
                return;
            }

            try
            {
                if (_disposed)
                {
                    return;
                }

                FlushLocked();
            }
            finally
            {
                Monitor.Exit(_ioLock);
            }
        }

        /// <summary>
        /// Buffers an entry unless the buffer already holds what the disk could not take. Past
        /// that, output is counted and dropped; a marker records how much once writing resumes.
        /// </summary>
        private void Enqueue(string entry)
        {
            long cap = Math.Max(_maxBytes, 1) * PendingBufferFactor;
            if (Interlocked.Read(ref _pendingChars) + entry.Length > cap)
            {
                Interlocked.Add(ref _droppedChars, entry.Length);
                return;
            }

            _queue.Enqueue(entry);
            Interlocked.Add(ref _pendingChars, entry.Length);
        }

        // Assumes _ioLock is held and the writer closed. The footer is short and is the last entry,
        // so it is queued whatever the buffer holds: refused, it would be lost and reported as
        // dropped output.
        private void QueueFooter(string footer)
        {
            long dropped = Interlocked.Exchange(ref _droppedChars, 0);
            string? marker = dropped > 0 ? DroppedMarker(dropped) : null;
            if (marker is not null)
            {
                _queue.Enqueue(marker);
            }

            _queue.Enqueue(footer);
            Interlocked.Add(ref _pendingChars, footer.Length + (marker?.Length ?? 0));
        }

        private string DroppedMarker(long dropped)
            => Environment.NewLine + string.Format(
                CultureInfo.InvariantCulture,
                _localize("SessionLogOutputDropped"),
                dropped) + Environment.NewLine;

        /// <summary>Flushes any decoder residue, appends the footer (if any), and flushes a last time.</summary>
        internal void Close(string? footer)
        {
            lock (_lock)
            {
                if (_closed)
                {
                    return;
                }

                string residue = _decoder.Flush();
                if (residue.Length > 0)
                {
                    string clean = _stripper.Strip(residue);
                    if (clean.Length > 0)
                    {
                        Enqueue(clean);
                    }
                }

                _closed = true;
            }

            lock (_ioLock)
            {
                if (footer is not null)
                {
                    // Nothing is appended once closed, and no flush runs under this lock: the
                    // marker of what was refused goes before the footer that ends the session.
                    QueueFooter(footer);
                }

                FlushLocked();

                if (_stream is not null)
                {
                    try
                    {
                        _stream.Flush();
                        _stream.Dispose();
                    }
                    catch (IOException)
                    {
                        // Best-effort close; nothing actionable beyond the prior diagnostics.
                    }

                    _stream = null;
                }
            }
        }

        public void Dispose()
        {
            lock (_ioLock)
            {
                if (_disposed)
                {
                    return;
                }

                if (_stream is not null)
                {
                    try
                    {
                        _stream.Flush();
                        _stream.Dispose();
                    }
                    catch (IOException)
                    {
                        // Already torn down or unwritable; ignore.
                    }

                    _stream = null;
                }

                _disposed = true;
            }
        }

        // Assumes _ioLock is held. Drains the buffer to disk with bounded retry on transient IO faults.
        private void FlushLocked()
        {
            long dropped = Interlocked.Exchange(ref _droppedChars, 0);
            if (_uncommitted.Count == 0 && _queue.IsEmpty && dropped == 0)
            {
                return;
            }

            // What an earlier flush could not write goes first, then what arrived since. Every
            // entry of the batch stays counted in _pendingChars until it is committed.
            List<string> batch = [.. _uncommitted];
            _uncommitted.Clear();
            while (_queue.TryDequeue(out string? entry))
            {
                batch.Add(entry);
            }

            // After the text that was kept: the output refused by a full buffer came after it.
            if (dropped > 0)
            {
                string marker = DroppedMarker(dropped);
                batch.Add(marker);
                Interlocked.Add(ref _pendingChars, marker.Length);
            }

            // Delivery is at-least-once: with a real FileStream a retry can repeat lines that reached
            // the file before the failure, which is preferred over losing them.
            int committed = 0;
            for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
            {
                try
                {
                    int written = committed;
                    for (; written < batch.Count; written++)
                    {
                        int rolloverBefore = _rolloverIndex;
                        try
                        {
                            WriteEntry(batch[written]);
                        }
                        finally
                        {
                            if (_rolloverIndex != rolloverBefore)
                            {
                                committed = written;
                            }
                        }
                    }

                    _stream?.Flush();
                    Release(batch, batch.Count);
                    return;
                }
                catch (IOException) when (attempt < RetryDelaysMs.Length)
                {
                    DropBrokenStream();
                    Thread.Sleep(RetryDelaysMs[attempt]);
                }
                catch (Exception ex)
                {
                    // Persistent failure, or one that is not transient: preserve the uncommitted
                    // remainder for the next flush and emit a single diagnostic so the hot path is
                    // never crashed or spammed. The broken handle is dropped so the next flush
                    // reopens the file once the folder is back, instead of retrying a dead handle
                    // for good.
                    Release(batch, committed);
                    _uncommitted.AddRange(batch.Skip(committed));
                    DropBrokenStream();
                    LogWriteErrorOnce(Core.Logging.ExceptionLogText.Describe(ex));
                    return;
                }
            }
        }

        // Assumes _ioLock is held. The first entries of the batch are on disk: stop counting them.
        private void Release(List<string> batch, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Interlocked.Add(ref _pendingChars, -batch[i].Length);
            }
        }

        // Assumes _ioLock is held.
        private void DropBrokenStream()
        {
            StreamWriter? stream = _stream;
            _stream = null;
            if (stream is null)
            {
                return;
            }

            try
            {
                stream.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The handle is already unusable; there is nothing more to release.
            }
        }

        // Assumes _ioLock is held. Writes one entry, rolling the file over first if the cap is reached.
        private void WriteEntry(string text)
        {
            long byteCount = Encoding.UTF8.GetByteCount(text);

            if (_stream is not null && _currentBytes > 0 && _currentBytes + byteCount > _maxBytes)
            {
                RollOver();
            }

            EnsureStream();
            _stream!.Write(text);
            _currentBytes += byteCount;
        }

        // Assumes _ioLock is held. Opens the current file (append, UTF-8), hardening it on first creation.
        private void EnsureStream()
        {
            if (_stream is not null)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(_currentPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (!File.Exists(_currentPath))
            {
                // Create the file closed, then apply the restrictive ACL before any data is written.
                // Mirrors FileLogger: SetAccessControl runs on a handle-free file so it cannot hit a
                // sharing violation against our own still-open StreamWriter.
                RestrictedLogFile.Create(_currentPath);
            }

            Stream segment = _openSegment(_currentPath);
            _stream = new StreamWriter(segment, Encoding.UTF8)
            {
                AutoFlush = false
            };
            _currentBytes = new FileInfo(_currentPath).Length;
        }

        // Assumes _ioLock is held. Closes the current file and switches to the next ".N.log" continuation.
        private void RollOver()
        {
            if (_stream is not null)
            {
                _stream.Flush();
                try
                {
                    _stream.Dispose();
                }
                catch (IOException)
                {
                    // Continue regardless; the continuation file is the recovery path.
                }

                _stream = null;
            }

            _rolloverIndex++;
            string baseWithoutExtension = _basePath.EndsWith(LogFileExtension, StringComparison.OrdinalIgnoreCase)
                ? _basePath[..^LogFileExtension.Length]
                : _basePath;
            _currentPath = $"{baseWithoutExtension}.{_rolloverIndex.ToString(CultureInfo.InvariantCulture)}{LogFileExtension}";
            _currentBytes = 0;

            LogRollover(_currentPath);
        }

        private void LogRollover(string continuationPath)
        {
            string message = string.Format(
                CultureInfo.InvariantCulture,
                _localize("LogSessionLogRollover"),
                Path.GetDirectoryName(continuationPath) ?? string.Empty);
            _logger.LogWarning("{SessionLogDiagnostic}", message);
        }

        private void LogWriteErrorOnce(string detail)
        {
            if (_writeErrorLogged)
            {
                return;
            }

            _writeErrorLogged = true;
            string message = string.Format(
                CultureInfo.InvariantCulture,
                _localize("LogSessionLogWriteError"),
                Path.GetDirectoryName(_currentPath) ?? string.Empty,
                detail);
            _logger.LogWarning("{SessionLogDiagnostic}", message);
        }
    }
}
