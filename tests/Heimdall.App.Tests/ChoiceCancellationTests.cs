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

/// <summary>
/// Cancelling a question closes the dialogs that question opened and no others. The dialogs are
/// stood in for by close counters: showing a real one needs a desktop.
/// </summary>
public sealed class ChoiceCancellationTests
{
    [Fact]
    public async Task CancellingScopeA_ClosesItsDialog_AndLeavesAnotherScopesDialogAndAnUnscopedOneOpen()
    {
        ChoiceCancellation choices = new();
        Dialog unscoped = new();
        using IDisposable unscopedHandle = choices.Opened(unscoped.Close);
        using CancellationTokenSource cancelA = new();
        Dialog a = new();
        Dialog b = new();

        // B belongs to another logical call, started before A's scope exists.
        using ManualResetEventSlim bOpen = new();
        using ManualResetEventSlim finish = new();
        Task other = Task.Run(() =>
        {
            using CancellationTokenSource cancelB = new();
            using IDisposable scopeB = choices.Begin(cancelB.Token);
            using IDisposable handleB = choices.Opened(b.Close);
            bOpen.Set();
            finish.Wait(TimeSpan.FromSeconds(10));
        });
        Assert.True(bOpen.Wait(TimeSpan.FromSeconds(10)));

        using IDisposable scopeA = choices.Begin(cancelA.Token);
        using IDisposable handleA = choices.Opened(a.Close);
        cancelA.Cancel();

        Assert.Equal(1, a.Closed);
        Assert.Equal(0, b.Closed);
        Assert.Equal(0, unscoped.Closed);
        finish.Set();
        await other.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ANestedScope_IsCancelledAlone_AndTheOuterOneAfterItEnds()
    {
        ChoiceCancellation choices = new();
        using CancellationTokenSource cancelOuter = new();
        using CancellationTokenSource cancelInner = new();
        Dialog outer = new();
        Dialog inner = new();
        Dialog afterInner = new();

        using IDisposable outerScope = choices.Begin(cancelOuter.Token);
        using IDisposable outerHandle = choices.Opened(outer.Close);
        using (choices.Begin(cancelInner.Token))
        {
            using IDisposable innerHandle = choices.Opened(inner.Close);
            cancelInner.Cancel();
            Assert.Equal(1, inner.Closed);
            Assert.Equal(0, outer.Closed);
        }

        // The inner scope ended: the outer one is current again.
        using IDisposable afterHandle = choices.Opened(afterInner.Close);
        cancelOuter.Cancel();

        Assert.Equal(1, outer.Closed);
        Assert.Equal(1, afterInner.Closed);
        Assert.Equal(1, inner.Closed);
    }

    [Fact]
    public async Task TheScope_FollowsTheCallAcrossAnAwait()
    {
        ChoiceCancellation choices = new();
        using CancellationTokenSource cancel = new();
        Dialog dialog = new();

        using IDisposable scope = choices.Begin(cancel.Token);
        await Task.Run(() => Thread.Yield());
        using IDisposable handle = choices.Opened(dialog.Close);
        cancel.Cancel();

        Assert.Equal(1, dialog.Closed);
    }

    [Fact]
    public void ADialogThatClosedByItself_IsNotClosedAgainByALaterCancel()
    {
        ChoiceCancellation choices = new();
        using CancellationTokenSource cancel = new();
        Dialog dialog = new();

        using IDisposable scope = choices.Begin(cancel.Token);
        IDisposable handle = choices.Opened(dialog.Close);
        handle.Dispose();
        cancel.Cancel();

        Assert.Equal(0, dialog.Closed);
    }

    [Fact]
    public void ADialogOpenedUnderAScopeAlreadyCancelled_IsClosedAtOnce_AndTheScopeSaysSo()
    {
        ChoiceCancellation choices = new();
        using CancellationTokenSource cancel = new();
        Dialog dialog = new();

        using IDisposable scope = choices.Begin(cancel.Token);
        cancel.Cancel();
        Assert.True(choices.IsCurrentCancelled);
        using IDisposable handle = choices.Opened(dialog.Close);

        Assert.Equal(1, dialog.Closed);
    }

    [Fact]
    public void WithNoScope_NothingIsCancelled()
    {
        ChoiceCancellation choices = new();

        Assert.False(choices.IsCurrentCancelled);
    }

    private sealed class Dialog
    {
        private int _closed;

        public int Closed => Volatile.Read(ref _closed);

        public void Close() => Interlocked.Increment(ref _closed);
    }
}
