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
/// Binds the cancellation of a question to the dialogs its own caller opened. A caller opens a
/// scope with a token before it asks; every dialog opened while that scope is current (the scope
/// flows with the logical call, across awaits and the dispatcher) is registered under it, and
/// cancelling the token closes those dialogs and no others: not another caller's, not one opened
/// with no scope.
/// </summary>
internal sealed class ChoiceCancellation
{
    private readonly AsyncLocal<Scope?> _current = new();

    /// <summary>Whether the scope current for this call was already cancelled: nothing may be shown under it.</summary>
    public bool IsCurrentCancelled => _current.Value is { IsCancelled: true };

    /// <summary>Opens a scope for the current call; disposing it restores the scope that was current.</summary>
    public IDisposable Begin(CancellationToken ct)
    {
        Scope scope = new(this, _current.Value);
        _current.Value = scope;
        scope.Attach(ct);
        return scope;
    }

    /// <summary>
    /// Registers a dialog that is about to be shown under the current scope, with the action that
    /// closes it. Without a scope nothing can cancel it, and the returned handle does nothing.
    /// </summary>
    /// <returns>A handle to dispose when the dialog has closed.</returns>
    public IDisposable Opened(Action close)
    {
        ArgumentNullException.ThrowIfNull(close);
        Scope? scope = _current.Value;
        return scope is null ? EmptyHandle.Instance : scope.Add(close);
    }

    private sealed class Scope(ChoiceCancellation owner, Scope? previous) : IDisposable
    {
        private readonly object _gate = new();
        private readonly List<Action> _open = [];
        private CancellationTokenRegistration _registration;
        private bool _cancelled;

        public bool IsCancelled
        {
            get
            {
                lock (_gate)
                {
                    return _cancelled;
                }
            }
        }

        public void Attach(CancellationToken ct) => _registration = ct.Register(Cancel);

        public IDisposable Add(Action close)
        {
            bool closeNow;
            lock (_gate)
            {
                closeNow = _cancelled;
                if (!closeNow)
                {
                    _open.Add(close);
                }
            }

            if (closeNow)
            {
                close();
                return EmptyHandle.Instance;
            }

            return new Handle(this, close);
        }

        public void Dispose()
        {
            _registration.Dispose();
            owner._current.Value = previous;
        }

        private void Cancel()
        {
            Action[] toClose;
            lock (_gate)
            {
                _cancelled = true;
                toClose = [.. _open];
                _open.Clear();
            }

            foreach (Action close in toClose)
            {
                close();
            }
        }

        private void Remove(Action close)
        {
            lock (_gate)
            {
                _ = _open.Remove(close);
            }
        }

        private sealed class Handle(Scope scope, Action close) : IDisposable
        {
            public void Dispose() => scope.Remove(close);
        }
    }

    private sealed class EmptyHandle : IDisposable
    {
        public static readonly EmptyHandle Instance = new();

        public void Dispose()
        {
        }
    }
}
