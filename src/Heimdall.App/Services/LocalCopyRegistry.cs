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
/// The local copies running anywhere in the application. A copy outlives the tab that started it,
/// so the exit asks here rather than the open views.
/// </summary>
public sealed class LocalCopyRegistry
{
    private readonly object _gate = new();
    private readonly HashSet<LocalCopyOperation> _running = [];

    /// <summary>The registry the application's panes and its exit share.</summary>
    public static LocalCopyRegistry Shared { get; } = new();

    internal bool HasRunning
    {
        get
        {
            lock (_gate)
            {
                return _running.Count > 0;
            }
        }
    }

    /// <summary>Records a copy as running until the returned operation is disposed.</summary>
    internal LocalCopyOperation Begin()
    {
        LocalCopyOperation operation = new(this);
        lock (_gate)
        {
            _running.Add(operation);
        }

        return operation;
    }

    /// <summary>
    /// Cancels every running copy because the application exits; the task ends when each has cleaned
    /// up after itself.
    /// </summary>
    internal Task CancelAllAsync()
    {
        LocalCopyOperation[] running;
        lock (_gate)
        {
            running = [.. _running];
        }

        foreach (LocalCopyOperation operation in running)
        {
            operation.CancelForExit();
        }

        return Task.WhenAll(running.Select(operation => operation.Completion));
    }

    internal void End(LocalCopyOperation operation)
    {
        lock (_gate)
        {
            _running.Remove(operation);
        }
    }
}

/// <summary>One running copy: its cancellation, and the moment it is over.</summary>
internal sealed class LocalCopyOperation : IDisposable
{
    private readonly LocalCopyRegistry _registry;

    // No timer and no linked token: there is nothing to release, and a late Cancel stays harmless.
    private readonly CancellationTokenSource _source = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LocalCopyOperation(LocalCopyRegistry registry) => _registry = registry;

    public CancellationToken Token => _source.Token;

    public Task Completion => _completion.Task;

    /// <summary>Whether the exit stopped this copy, which then has nothing left to show.</summary>
    public bool CancelledByExit { get; private set; }

    public void Cancel() => _source.Cancel();

    public void CancelForExit()
    {
        CancelledByExit = true;
        Cancel();
    }

    public void Dispose()
    {
        _registry.End(this);
        _completion.TrySetResult();
    }
}
