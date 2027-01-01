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
/// Sends the input of one SSH terminal in order on a background task, so the caller never waits.
/// </summary>
/// <remarks>
/// SSH.NET holds a write until the server opens its channel window, up to the connection timeout.
/// </remarks>
internal sealed class SshInputQueue
{
    /// <summary>Input allowed to wait for the server; what does not fit is refused whole.</summary>
    internal const int MaxPendingBytes = 4 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Action? _sendLost;
    private Queue<Entry> _pending = new();
    private int _pendingBytes;
    private bool _draining;

    /// <param name="sendLost">
    /// Raised on the background task, once for each send that was lost.
    /// </param>
    public SshInputQueue(Action? sendLost = null) => _sendLost = sendLost;

    /// <summary>Whether something is being sent or waiting to be sent.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _draining;
            }
        }
    }

    /// <summary>
    /// Queues one send. <paramref name="send"/> returns <see langword="false"/> when its input was
    /// lost, which also drops the input queued behind it: input that followed text the server
    /// never got must not run without it.
    /// </summary>
    /// <param name="send">The send to run.</param>
    /// <param name="byteCount">What the send holds against the bound.</param>
    /// <param name="keptOnLoss">
    /// For a send that is not input, such as a window size, which still applies after a loss.
    /// </param>
    /// <returns><see langword="false"/> when the queue is too full to take it.</returns>
    public bool TryPost(Func<bool> send, int byteCount, bool keptOnLoss = false)
    {
        ArgumentNullException.ThrowIfNull(send);

        lock (_gate)
        {
            if (byteCount > MaxPendingBytes - _pendingBytes)
            {
                return false;
            }

            _pending.Enqueue(new Entry(send, byteCount, keptOnLoss));
            _pendingBytes += byteCount;
            if (!_draining)
            {
                _draining = true;
                _ = Task.Run(Drain);
            }

            return true;
        }
    }

    /// <summary>Drops what is still waiting. A send already started is not interrupted.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            DropPending(static _ => false);
        }
    }

    private void DropPending(Func<Entry, bool> keep)
    {
        Queue<Entry> kept = new();
        while (_pending.TryDequeue(out Entry entry))
        {
            if (keep(entry))
            {
                kept.Enqueue(entry);
            }
            else
            {
                _pendingBytes -= entry.Bytes;
            }
        }

        _pending = kept;
    }

    private void Drain()
    {
        while (true)
        {
            Entry next;
            lock (_gate)
            {
                if (!_pending.TryDequeue(out next))
                {
                    _draining = false;
                    return;
                }
            }

            bool delivered = false;
            try
            {
                delivered = next.Send();
            }
            catch (Exception ex)
            {
                // Nothing above this task can catch it.
                Core.Logging.FileLogger.Error(
                    $"EmbeddedSSH input send failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            }

            lock (_gate)
            {
                _pendingBytes -= next.Bytes;
                if (!delivered)
                {
                    DropPending(static entry => entry.KeptOnLoss);
                }
            }

            if (!delivered)
            {
                _sendLost?.Invoke();
            }
        }
    }

    private readonly record struct Entry(Func<bool> Send, int Bytes, bool KeptOnLoss);
}
