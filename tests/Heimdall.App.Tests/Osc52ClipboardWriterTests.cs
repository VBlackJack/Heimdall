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

using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>A clock that moves only when told to.</summary>
internal sealed class TimeProviderStub : TimeProvider
{
    private long _ticks = TimeSpan.TicksPerDay;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public void Advance(TimeSpan by) => _ticks += by.Ticks;
}

/// <summary>A remote program asks for clipboard writes as often as it likes.</summary>
public sealed class Osc52ClipboardWriterTests
{
    private readonly List<string> _written = [];
    private readonly TimeProviderStub _clock = new();
    private readonly List<TimeSpan> _waits = [];
    private TaskCompletionSource _wait = new();
    private bool _mayWrite = true;

    [Fact]
    public async Task ABurst_IsWrittenOnce_ThenOnceMoreWithTheLatest()
    {
        using Osc52ClipboardWriter writer = Create();

        writer.Request("first");
        _clock.Advance(TimeSpan.FromMilliseconds(400));
        writer.Request("second");
        writer.Request("third");
        Assert.Equal(["first"], _written);

        await Elapse(writer);

        Assert.Equal(["first", "third"], _written);
        Assert.Equal([TimeSpan.FromMilliseconds(600)], _waits);
    }

    [Fact]
    public async Task ARequestAfterTheInterval_IsWrittenAtOnce()
    {
        using Osc52ClipboardWriter writer = Create();

        writer.Request("first");
        _clock.Advance(Osc52ClipboardWriter.MinimumInterval);
        writer.Request("second");

        Assert.Equal(["first", "second"], _written);
        await writer.Deferred;
    }

    // The option was turned off, or the workspace locked.
    [Fact]
    public async Task ARefusal_AppliesToTheDeferredWriteToo()
    {
        using Osc52ClipboardWriter writer = Create();

        writer.Request("first");
        writer.Request("second");
        _mayWrite = false;
        await Elapse(writer);
        writer.Request("third");

        Assert.Equal(["first"], _written);
    }

    [Fact]
    public async Task TheUsersOwnCopy_DropsTheDeferredWrite()
    {
        using Osc52ClipboardWriter writer = Create();

        writer.Request("first");
        writer.Request("second");
        writer.Cancel();
        await writer.Deferred;

        Assert.Equal(["first"], _written);
    }

    [Fact]
    public async Task ADisposedWriter_WritesNothingMore()
    {
        Osc52ClipboardWriter writer = Create();

        writer.Request("first");
        writer.Request("second");
        writer.Dispose();
        await writer.Deferred;
        writer.Request("third");

        Assert.Equal(["first"], _written);
    }

    private Osc52ClipboardWriter Create() => new(
        () => _mayWrite,
        _written.Add,
        _clock,
        (wait, token) =>
        {
            _waits.Add(wait);
            _wait = new TaskCompletionSource();
            token.Register(() => _wait.TrySetCanceled(token));
            return _wait.Task;
        });

    private async Task Elapse(Osc52ClipboardWriter writer)
    {
        _wait.TrySetResult();
        await writer.Deferred.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
