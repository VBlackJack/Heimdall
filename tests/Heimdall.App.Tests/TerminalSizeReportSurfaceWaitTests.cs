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

using FluentAssertions;
using Heimdall.App.Services;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// The wait for the first terminal size goes on past the configured wait when the surface is
/// loading slowly and nothing else can supply a size.
/// </summary>
/// <remarks>
/// Measured: an SSH session through Plink started at 80x24 when WebView2 started slowly, because
/// the configured wait ended while the surface was still initialising and Plink cannot resize
/// after launch. Every wait here runs on a fake clock; the real-time bound on each awaited task
/// only turns a hang into a failure.
/// </remarks>
public sealed class TerminalSizeReportSurfaceWaitTests
{
    private const int Columns = 200;
    private const int Rows = 50;
    private const int BaseWaitSeconds = 3;
    private const int ExtraSeconds = 10;

    private static readonly TimeSpan BaseWait = TimeSpan.FromSeconds(BaseWaitSeconds);

    /// <summary>Only turns a hang into a failure; never reached when the code is right.</summary>
    private static readonly TimeSpan HangBound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ASlowStartThenASizeIsUsedAndTheLookupSaysHowLongItWaited()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        clock.Advance(TimeSpan.FromSeconds(ExtraSeconds));
        lookup.IsCompleted.Should().BeFalse();
        report.Remember(Columns, Rows);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Size.Should().Be(new TerminalSize(Columns, Rows));
        resolved.Source.Should().Be(TerminalSizeSource.Reported);
        resolved.Waited.Should().Be(TimeSpan.FromSeconds(BaseWaitSeconds + ExtraSeconds));
    }

    [Fact]
    public async Task StartedThenFailedEndsTheExtendedWaitAtOnce()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        report.MarkSurfaceFailed();

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Size.Should().BeNull();
        resolved.Source.Should().Be(TerminalSizeSource.TimedOut);
        resolved.Waited.Should().Be(BaseWait);
    }

    [Fact]
    public async Task AFailureBeforeTheBaseWaitEndsNeverExtendsIt()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        report.MarkSurfaceFailed();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Should().Be(TerminalSizeLookup.TimedOut(BaseWait));
        clock.TimersCreated.Should().Be(1);
    }

    [Fact]
    public async Task ASurfaceThatNeverStartedKeepsTheBaseWaitOnly()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Should().Be(TerminalSizeLookup.TimedOut(BaseWait));
        clock.TimersCreated.Should().Be(1);
    }

    [Fact]
    public async Task AZeroWaitCompletesSynchronouslyEvenWhenTheSurfaceHasStarted()
    {
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();

        Task<TerminalSizeLookup> lookup =
            TerminalSizeReport.ResolveAsync(report, TimeSpan.Zero, CancellationToken.None, timeProvider: new CountingClock());

        lookup.IsCompletedSuccessfully.Should().BeTrue();
        (await lookup).Source.Should().Be(TerminalSizeSource.NotReportedYet);
    }

    [Fact]
    public async Task CancellingDuringTheExtendedWaitPropagates()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        using CancellationTokenSource cancellation = new();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, cancellation.Token);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        cancellation.Cancel();

        Func<Task> awaiting = () => lookup.WaitAsync(HangBound);
        await awaiting.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TheCeilingEndsTheWaitWithoutASize()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        clock.Advance(TerminalSizeReport.SurfaceStartedCeiling - BaseWait);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Should().Be(TerminalSizeLookup.TimedOut(TerminalSizeReport.SurfaceStartedCeiling));
        SshHandlerMissingText(resolved).Should().Contain("within 30000 ms");
    }

    [Fact]
    public void TheCeilingIsThirtySeconds()
    {
        TerminalSizeReport.SurfaceStartedCeiling.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task AWindowHintIsHeldWhileTheSurfaceStartsSoARealSizeThatComesLateWins()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        hints.RememberWindow(new TerminalSize(Columns - 40, Rows));
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        clock.Advance(TimeSpan.FromSeconds(5));
        lookup.IsCompleted.Should().BeFalse("the window hint waits for the second bound");
        report.Remember(Columns, Rows);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.Reported);
        resolved.Size.Should().Be(new TerminalSize(Columns, Rows));
    }

    [Fact]
    public async Task AWindowHintIsUsedWhenTheSecondBoundIsReached()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        hints.RememberWindow(new TerminalSize(Columns - 40, Rows));
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        clock.Advance(TerminalSizeReport.WindowHintHoldCeiling - BaseWait);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.Window);
        resolved.Waited.Should().Be(TerminalSizeReport.WindowHintHoldCeiling);
    }

    [Fact]
    public async Task AWindowHintThatAppearsDuringTheWaitFollowsTheSameBound()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        clock.Advance(TimeSpan.FromSeconds(2));
        hints.RememberWindow(new TerminalSize(Columns - 40, Rows));
        await Task.Yield();
        lookup.IsCompleted.Should().BeFalse("a hint that appears before the bound is still held until it");
        clock.Advance(TerminalSizeReport.WindowHintHoldCeiling - BaseWait - TimeSpan.FromSeconds(2));

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.Window);
        resolved.Waited.Should().Be(TerminalSizeReport.WindowHintHoldCeiling);
    }

    [Fact]
    public async Task AWindowHintThatAppearsAfterTheBoundIsUsedWithinOnePollInterval()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        clock.Advance(TerminalSizeReport.WindowHintHoldCeiling - BaseWait);
        await clock.WaitForTimersAsync(3);
        hints.RememberWindow(new TerminalSize(Columns - 40, Rows));
        clock.Advance(TerminalSizeReport.WindowHintPollInterval);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.Window);
        resolved.Waited.Should().Be(TerminalSizeReport.WindowHintHoldCeiling + TerminalSizeReport.WindowHintPollInterval);
    }

    [Fact]
    public async Task AWindowHintIsUsedAtOnceWhenTheSurfaceNeverStarted()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        TerminalSizeHints hints = new();
        hints.RememberWindow(new TerminalSize(Columns - 40, Rows));
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);

        (await lookup.WaitAsync(HangBound)).Source.Should().Be(TerminalSizeSource.Window);
        clock.TimersCreated.Should().Be(1);
    }

    [Fact]
    public async Task AWindowHintThatAppearedDuringTheWaitIsUsedAtOnceWhenTheSurfaceFails()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        hints.RememberWindow(new TerminalSize(Columns - 40, Rows));
        report.MarkSurfaceFailed();

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.Window);
        resolved.Waited.Should().Be(BaseWait);
    }

    [Fact]
    public async Task APreviousViewHintThatAppearsDuringTheWaitIsReadBeforeGivingUp()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints, sessionKey: "pane");

        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);
        hints.RememberPrevious("pane", new TerminalSize(Columns, Rows));
        report.MarkSurfaceFailed();

        (await lookup.WaitAsync(HangBound)).Source.Should().Be(TerminalSizeSource.PreviousView);
    }

    [Fact]
    public async Task WithoutTheOptInAStartedSurfaceKeepsTheBaseWaitOnly()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, extend: false);

        await clock.AdvanceAfterTimersAsync(1, BaseWait);

        (await lookup.WaitAsync(HangBound)).Should().Be(TerminalSizeLookup.TimedOut(BaseWait));
        clock.TimersCreated.Should().Be(1);
    }

    [Fact]
    public async Task APreviousViewHintIsUsedAtTheBaseExpiryAndNothingWaitsLonger()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        TerminalSizeHints hints = new();
        hints.RememberPrevious("pane", new TerminalSize(Columns, Rows));
        Task<TerminalSizeLookup> lookup = Resolve(report, clock, hints: hints, sessionKey: "pane");

        await clock.AdvanceAfterTimersAsync(1, BaseWait);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.PreviousView);
        clock.TimersCreated.Should().Be(1);
    }

    /// <summary>
    /// Whatever the order in which the expiry and the report are seen, the size is used. Which
    /// branch sees it (the re-read at the expiry, or the first turn of the extension) depends on
    /// thread scheduling and cannot be pinned from outside, so this test claims only the outcome.
    /// </summary>
    [Fact]
    public async Task ASizeThatArrivesAtTheInstantTheBaseWaitExpiresIsUsed()
    {
        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);
        await clock.WaitForTimersAsync(1);

        clock.Advance(BaseWait);
        report.Remember(Columns, Rows);

        TerminalSizeLookup resolved = await lookup.WaitAsync(HangBound);
        resolved.Source.Should().Be(TerminalSizeSource.Reported);
        resolved.Size.Should().Be(new TerminalSize(Columns, Rows));
    }

    [Fact]
    public async Task DisposingTheViewDuringTheWaitEndsItBecauseDisposeMarksTheSurfaceFailed()
    {
        string dispose = SourceStatements.Method(SourceStatements.ViewLogic(), "public void Dispose()");
        dispose.Should().Contain("TerminalSizeReport.MarkSurfaceFailed();");

        CountingClock clock = new();
        TerminalSizeReport report = new();
        report.MarkSurfaceStarted();
        Task<TerminalSizeLookup> lookup = Resolve(report, clock);
        await clock.AdvanceAfterTimersAsync(1, BaseWait);
        await clock.WaitForTimersAsync(2);

        report.MarkSurfaceFailed();

        (await lookup.WaitAsync(HangBound)).Source.Should().Be(TerminalSizeSource.TimedOut);
    }

    [Fact]
    public void EveryPathThatShowsTheTerminalAsUnavailableMarksTheSurfaceFailed()
    {
        string messaging = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSshView.WebViewMessaging.cs");

        SourceStatements.Method(messaging, "private void ShowWebViewUnavailable(string message)")
            .Should().Contain("TerminalSizeReport.MarkSurfaceFailed();");
        SourceStatements.Method(messaging, "private void DisableWebViewPosts()")
            .Should().Contain("TerminalSizeReport.MarkSurfaceFailed();");
    }

    [Fact]
    public void TheViewMarksTheSurfaceStartedWhenItsInitialisationBegins()
    {
        string initialize = SourceStatements.Method(SourceStatements.ViewLogic(), "private async Task InitializeWebView2Async()");

        initialize.Should().Contain("TerminalSizeReport.MarkSurfaceStarted();");
    }

    private static string SshHandlerMissingText(TerminalSizeLookup lookup) =>
        Heimdall.App.Services.Handlers.SshHandler.DescribeMissingSize(lookup);

    private static Task<TerminalSizeLookup> Resolve(
        TerminalSizeReport report,
        CountingClock clock,
        CancellationToken cancellationToken = default,
        TerminalSizeHints? hints = null,
        string? sessionKey = null,
        bool extend = true) =>
        TerminalSizeReport.ResolveAsync(
            report,
            BaseWait,
            cancellationToken,
            hints,
            sessionKey,
            clock,
            extendWhileSurfaceStarts: extend);

    /// <summary>A fake clock that tells a test when the code under test has armed a timer.</summary>
    private sealed class CountingClock : FakeTimeProvider
    {
        private readonly SemaphoreSlim _armed = new(0);
        private int _timersCreated;
        private int _timersAwaited;

        public int TimersCreated => Volatile.Read(ref _timersCreated);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _timersCreated);
            _armed.Release();
            return timer;
        }

        /// <summary>Returns once at least <paramref name="count"/> timers have been armed in all.</summary>
        public async Task WaitForTimersAsync(int count)
        {
            while (_timersAwaited < count)
            {
                if (!await _armed.WaitAsync(HangBound))
                {
                    throw new TimeoutException($"Timer {count} was never armed.");
                }

                _timersAwaited++;
            }
        }

        public async Task AdvanceAfterTimersAsync(int count, TimeSpan by)
        {
            await WaitForTimersAsync(count);
            Advance(by);
        }
    }
}
