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

using System.Text;
using Heimdall.App.Services;
using Heimdall.Terminal.Logging;
using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// A stopped recording that holds no event is refused by the store, and the store says so, so the
/// person is told the recording was not kept instead of finding nothing later.
/// </summary>
public sealed class LastCastEmptyRecordingTests
{
    private static AsciinemaCastRecorder Empty()
    {
        var recorder = new AsciinemaCastRecorder(80, 24);
        recorder.Stop();
        return recorder;
    }

    // Mutant: the event not raised on the empty branch (the count stays 0).
    [Fact]
    public void AnEmptyStoppedRecording_RaisesTheDroppedEventAndIsNotKept()
    {
        var store = new LastCastRecordingStore();
        int dropped = 0;
        store.EmptyRecordingDropped += (_, _) => dropped++;

        bool kept = store.Keep(Empty(), "web-01");

        Assert.False(kept);
        Assert.Equal(1, dropped);
        Assert.Null(store.Current);
    }

    // Mutant: the event raised before the IsRecording check (a running recorder reads as dropped).
    [Fact]
    public void ARecordingThatIsStillRunning_RaisesNoDroppedEvent()
    {
        var store = new LastCastRecordingStore();
        int dropped = 0;
        store.EmptyRecordingDropped += (_, _) => dropped++;

        Assert.False(store.Keep(new AsciinemaCastRecorder(80, 24), "web-01"));

        Assert.Equal(0, dropped);
    }

    // Mutant: the event raised for every Keep.
    [Fact]
    public void ARecordingWithEvents_RaisesNoDroppedEvent()
    {
        var store = new LastCastRecordingStore();
        int dropped = 0;
        store.EmptyRecordingDropped += (_, _) => dropped++;
        var recorder = new AsciinemaCastRecorder(80, 24);
        recorder.WriteOutput(Encoding.UTF8.GetBytes("echo hi"));
        recorder.Stop();

        Assert.True(store.Keep(recorder, "web-01"));

        Assert.Equal(0, dropped);
    }

    // The helper OnRecordCastClick asks before it opens an export. Mutant: always true.
    [Fact]
    public void OnlyARecordingWithEvents_IsWorthExporting()
    {
        var withEvents = new AsciinemaCastRecorder(80, 24);
        withEvents.WriteOutput(Encoding.UTF8.GetBytes("echo hi"));
        withEvents.Stop();

        Assert.True(LastCastRecordingStore.HasEventsToExport(withEvents));
        Assert.False(LastCastRecordingStore.HasEventsToExport(Empty()));
    }
}
