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

using Heimdall.Terminal.Logging;

namespace Heimdall.App.Services;

/// <summary>A stopped recording kept for a later export, with the name its file is based on.</summary>
/// <param name="Recorder">The stopped recorder; it holds the unmasked events in memory.</param>
/// <param name="DisplayName">Session display name used to name the exported file; never logged.</param>
public sealed record KeptCastRecording(AsciinemaCastRecorder Recorder, string DisplayName);

/// <summary>
/// Holds the most recent stopped .cast recording of the whole app, in memory only. A recording that
/// ends because its session disconnected or its tab closed lands here instead of being lost, and
/// the "Export the last recording" action reads it back. The events can contain secrets typed with
/// echo, so nothing here is ever written to disk or logged.
/// </summary>
public sealed class LastCastRecordingStore
{
    private KeptCastRecording? _current;

    /// <summary>The app-wide slot.</summary>
    public static LastCastRecordingStore Shared { get; } = new();

    /// <summary>Raised when the kept recording is replaced or cleared; may be raised on any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised when a stopped recording without any event is refused, so the person is told it was not
    /// kept instead of finding the previous recording (or none) later; may be raised on any thread.
    /// </summary>
    public event EventHandler? EmptyRecordingDropped;

    /// <summary>The kept recording, or null when there is none.</summary>
    public KeptCastRecording? Current => Volatile.Read(ref _current);

    /// <summary>
    /// Keeps <paramref name="recorder"/> as the last recording, replacing the previous one. Refuses
    /// a recorder that is still recording and a recording without any event, so neither can evict
    /// a usable recording.
    /// </summary>
    /// <returns>True when the recording was kept.</returns>
    public bool Keep(AsciinemaCastRecorder recorder, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        if (recorder.IsRecording)
        {
            return false;
        }

        if (!HasEventsToExport(recorder))
        {
            EmptyRecordingDropped?.Invoke(this, EventArgs.Empty);
            return false;
        }

        Interlocked.Exchange(ref _current, new KeptCastRecording(recorder, displayName ?? string.Empty));
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// True when <paramref name="recorder"/> holds at least one event, so an export or a keep has
    /// something to work on. A recording with none is neither kept nor exported.
    /// </summary>
    public static bool HasEventsToExport(AsciinemaCastRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        return recorder.EventCount > 0;
    }

    /// <summary>Clears the slot only if it still holds <paramref name="expected"/>.</summary>
    /// <returns>True when the slot was cleared.</returns>
    public bool TryClear(KeptCastRecording expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _current, null, expected), expected))
        {
            return false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
