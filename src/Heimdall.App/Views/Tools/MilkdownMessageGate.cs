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

namespace Heimdall.App.Views.Tools;

/// <summary>
/// The host side of the Markdown editor's change protocol: which content the editor was last
/// given, and the flush requests still waiting for their answer.
/// </summary>
/// <remarks>
/// <para>Each content the host sends carries a new revision, and the editor echoes it in every
/// change. A change that names another revision was made in a note the host has since replaced,
/// so it is dropped: saved, it would land in the note open now.</para>
/// <para>A flush asks the editor for its live document. The editor answers with a change that
/// carries the request id; messages from the editor arrive in order, so any earlier change has
/// been handled when the answer comes. Used on the UI thread only.</para>
/// </remarks>
internal sealed class MilkdownMessageGate
{
    private readonly Dictionary<long, TaskCompletionSource<bool>> _flushes = [];
    private long _revision;
    private long _lastRequestId;

    /// <summary>The revision of the content the editor was last given.</summary>
    public long CurrentRevision => _revision;

    /// <summary>Starts a new content and returns its revision.</summary>
    public long NextRevision() => ++_revision;

    /// <summary>
    /// Whether a change belongs to the content loaded now. A change without a revision was not
    /// made under any content the host sent, and is not taken either.
    /// </summary>
    /// <param name="revision">The revision the change names.</param>
    public bool IsCurrent(long? revision) => _revision > 0 && revision == _revision;

    /// <summary>Registers a flush request; the task ends true when the editor answers it.</summary>
    public (long RequestId, Task<bool> Answered) BeginFlush()
    {
        long requestId = ++_lastRequestId;
        TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _flushes[requestId] = answer;
        return (requestId, answer.Task);
    }

    /// <summary>Ends the flush named by an editor answer; an unknown or missing id does nothing.</summary>
    /// <param name="requestId">The request id the editor echoed, if any.</param>
    /// <returns>True when a waiting flush was ended.</returns>
    public bool CompleteFlush(long? requestId)
    {
        if (requestId is not { } id || !_flushes.Remove(id, out TaskCompletionSource<bool>? answer))
        {
            return false;
        }

        answer.TrySetResult(true);
        return true;
    }

    /// <summary>Gives up a flush that was not answered in time.</summary>
    /// <param name="requestId">The request to give up.</param>
    public void Abandon(long requestId)
    {
        if (_flushes.Remove(requestId, out TaskCompletionSource<bool>? answer))
        {
            answer.TrySetResult(false);
        }
    }

    /// <summary>Ends every waiting flush unanswered (the editor is going away).</summary>
    public void AbandonAll()
    {
        foreach (TaskCompletionSource<bool> answer in _flushes.Values)
        {
            answer.TrySetResult(false);
        }

        _flushes.Clear();
    }
}
