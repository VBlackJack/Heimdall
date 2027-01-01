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

namespace Heimdall.App.Services;

/// <summary>
/// The clipboard writes a remote program asks for (OSC 52). A server can ask without end, and a
/// clipboard write blocks the UI thread while another program holds the clipboard: at most one a
/// second is made, the latest text winning, and only while <c>mayWrite</c> still says so at the
/// time of the write. Used on the UI thread.
/// </summary>
internal sealed class Osc52ClipboardWriter : IDisposable
{
    internal static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(1);

    private readonly Func<bool> _mayWrite;
    private readonly Action<string> _write;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _scheduled;
    private string? _pending;
    private long? _lastWrite;
    private bool _disposed;

    internal Osc52ClipboardWriter(
        Func<bool> mayWrite,
        Action<string> write,
        TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(mayWrite);
        ArgumentNullException.ThrowIfNull(write);
        _mayWrite = mayWrite;
        _write = write;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The deferred write in hand, completed when there is none.</summary>
    internal Task Deferred { get; private set; } = Task.CompletedTask;

    internal void Request(string text)
    {
        if (_disposed || !_mayWrite())
        {
            return;
        }

        if (_scheduled is not null)
        {
            _pending = text;
            return;
        }

        TimeSpan wait = _lastWrite is { } last
            ? MinimumInterval - _timeProvider.GetElapsedTime(last)
            : TimeSpan.Zero;
        if (wait <= TimeSpan.Zero)
        {
            Write(text);
            return;
        }

        _pending = text;
        _scheduled = new CancellationTokenSource();
        Deferred = WriteLaterAsync(wait, _scheduled);
    }

    /// <summary>Drops the deferred write: the user's own copy must not be overwritten by it.</summary>
    internal void Cancel()
    {
        _pending = null;
        _scheduled?.Cancel();
        _scheduled?.Dispose();
        _scheduled = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }

    // No ConfigureAwait(false): the clipboard is written on the caller's UI thread.
    private async Task WriteLaterAsync(TimeSpan wait, CancellationTokenSource scheduled)
    {
        try
        {
            await _delay(wait, scheduled.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(scheduled, _scheduled))
        {
            return;
        }

        string? text = _pending;
        _pending = null;
        _scheduled = null;
        scheduled.Dispose();

        if (text is not null && !_disposed && _mayWrite())
        {
            Write(text);
        }
    }

    private void Write(string text)
    {
        _lastWrite = _timeProvider.GetTimestamp();
        try
        {
            _write(text);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSSH osc52-write failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }
}
