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

/// <summary>The slot that keeps the last stopped .cast recording of the app.</summary>
public sealed class LastCastRecordingStoreTests
{
    internal static AsciinemaCastRecorder Stopped(string output = "echo hi")
    {
        var recorder = new AsciinemaCastRecorder(80, 24);
        recorder.WriteOutput(Encoding.UTF8.GetBytes(output));
        recorder.Stop();
        return recorder;
    }

    [Fact]
    public void AStoppedRecordingWithEvents_IsKept()
    {
        var store = new LastCastRecordingStore();
        AsciinemaCastRecorder recorder = Stopped();

        Assert.True(store.Keep(recorder, "web-01"));

        Assert.NotNull(store.Current);
        Assert.Same(recorder, store.Current!.Recorder);
        Assert.Equal("web-01", store.Current.DisplayName);
    }

    [Fact]
    public void ARecordingThatIsStillRunning_IsRejected()
    {
        var store = new LastCastRecordingStore();
        var running = new AsciinemaCastRecorder(80, 24);
        running.WriteOutput(Encoding.UTF8.GetBytes("echo hi"));

        Assert.False(store.Keep(running, "web-01"));
        Assert.Null(store.Current);
    }

    [Fact]
    public void AnEmptyRecording_DoesNotReplaceTheKeptOne()
    {
        var store = new LastCastRecordingStore();
        AsciinemaCastRecorder first = Stopped();
        store.Keep(first, "first");

        var empty = new AsciinemaCastRecorder(80, 24);
        empty.Stop();

        Assert.False(store.Keep(empty, "second"));
        Assert.Same(first, store.Current!.Recorder);
    }

    [Fact]
    public void ASecondStoppedRecording_ReplacesTheFirst()
    {
        var store = new LastCastRecordingStore();
        store.Keep(Stopped("one"), "first");
        AsciinemaCastRecorder second = Stopped("two");

        Assert.True(store.Keep(second, "second"));

        Assert.Same(second, store.Current!.Recorder);
        Assert.Equal("second", store.Current.DisplayName);
    }

    [Fact]
    public void TryClear_OfAnotherInstance_KeepsTheCurrentOne()
    {
        var store = new LastCastRecordingStore();
        store.Keep(Stopped("one"), "first");
        KeptCastRecording stale = store.Current!;
        store.Keep(Stopped("two"), "second");
        KeptCastRecording current = store.Current!;

        Assert.False(store.TryClear(stale));
        Assert.Same(current, store.Current);

        Assert.True(store.TryClear(current));
        Assert.Null(store.Current);
    }

    [Fact]
    public void Changed_IsRaisedWhenARecordingIsKeptAndWhenItIsCleared_NotWhenRejected()
    {
        var store = new LastCastRecordingStore();
        int raised = 0;
        store.Changed += (_, _) => raised++;

        store.Keep(new AsciinemaCastRecorder(80, 24), "running");
        Assert.Equal(0, raised);

        store.Keep(Stopped(), "kept");
        Assert.Equal(1, raised);

        store.TryClear(store.Current!);
        Assert.Equal(2, raised);
    }
}
