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

namespace Heimdall.App.Tests;

/// <summary>
/// A synchronization context that queues every post and runs the queue only when a test asks for
/// it. <c>Progress&lt;T&gt;</c> posts its reports to the context captured at construction, so a
/// test installs this context to decide exactly when those reports run.
/// </summary>
internal sealed class QueuedSynchronizationContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _callbacks = new();

    public override void Post(SendOrPostCallback callback, object? state)
    {
        lock (_callbacks)
        {
            _callbacks.Enqueue((callback, state));
        }
    }

    /// <summary>
    /// Starts an operation whose fakes complete synchronously with this context installed, so its
    /// <c>Progress&lt;T&gt;</c> reports are queued, restores the previous context, waits for the
    /// operation, then runs the queued reports. The caller asserts after the reports have run.
    /// </summary>
    public static async Task RunAndDrainAsync(Func<Task> start)
    {
        QueuedSynchronizationContext context = new();
        SynchronizationContext? original = Current;
        Task operation;
        try
        {
            SetSynchronizationContext(context);
            operation = start();
            if (!operation.IsCompleted)
            {
                throw new InvalidOperationException("The fakes must complete the operation synchronously.");
            }
        }
        finally
        {
            SetSynchronizationContext(original);
        }

        await operation;
        context.RunPostedCallbacks();
    }

    public void RunPostedCallbacks()
    {
        while (TryTake(out (SendOrPostCallback Callback, object? State) callback, fromEnd: false))
        {
            callback.Callback(callback.State);
        }
    }

    /// <summary>Runs the queued callbacks newest first, the order a late report can take.</summary>
    public void DrainReversed()
    {
        while (TryTake(out (SendOrPostCallback Callback, object? State) callback, fromEnd: true))
        {
            callback.Callback(callback.State);
        }
    }

    private bool TryTake(out (SendOrPostCallback Callback, object? State) callback, bool fromEnd)
    {
        lock (_callbacks)
        {
            if (_callbacks.Count == 0)
            {
                callback = default;
                return false;
            }

            if (!fromEnd)
            {
                callback = _callbacks.Dequeue();
                return true;
            }

            (SendOrPostCallback Callback, object? State)[] all = [.. _callbacks];
            _callbacks.Clear();
            for (int index = 0; index < all.Length - 1; index++)
            {
                _callbacks.Enqueue(all[index]);
            }

            callback = all[^1];
            return true;
        }
    }
}
