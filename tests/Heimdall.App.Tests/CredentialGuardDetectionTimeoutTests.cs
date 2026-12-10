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

using System.Diagnostics;
using Heimdall.App.Services;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

public sealed class CredentialGuardDetectionTimeoutTests
{
    // The timeout is measured on a fake clock that only moves when a test advances it, so a
    // slow thread pool can never make a detection that answers lose to the timeout.
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan PastShortTimeout = ShortTimeout * 2;
    private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AdvancePollInterval = TimeSpan.FromMilliseconds(1);

    // Drives a call whose detection must time out. WaitAsync creates its timer only when the
    // service reaches the await, which can happen after the detection has started, so one
    // advance may be too early (it fires no timer). The clock is therefore advanced again
    // until the call completes: once the timer exists the next advance fires it. The loop is
    // bounded by TestGuard and the final WaitAsync(TestGuard) fails the test instead of hanging.
    private static async Task<CredentialGuardStatus> CompleteByAdvancingClockAsync(
        Task<CredentialGuardStatus> call,
        FakeTimeProvider clock,
        ManualResetEventSlim detectionStarted)
    {
        Assert.True(detectionStarted.Wait(TestGuard));
        long start = Stopwatch.GetTimestamp();
        while (!call.IsCompleted && Stopwatch.GetElapsedTime(start) < TestGuard)
        {
            clock.Advance(PastShortTimeout);
            await Task.WhenAny(call, Task.Delay(AdvancePollInterval));
        }

        return await call.WaitAsync(TestGuard);
    }

    [Fact]
    public async Task GetStatusAsync_HangingDetectionReturnsIndeterminate()
    {
        using var release = new ManualResetEventSlim(false);
        using var detectionStarted = new ManualResetEventSlim(false);
        FakeTimeProvider clock = new();
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    detectionStarted.Set();
                    release.Wait();
                    return new uint[] { 1 };
                },
                ShortTimeout,
                clock);

            CredentialGuardStatus status = await CompleteByAdvancingClockAsync(
                service.GetStatusAsync(),
                clock,
                detectionStarted);

            Assert.Equal(CredentialGuardState.Indeterminate, status.State);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task GetStatusAsync_TimedOutDetectionIsNotCachedAndNextCallQueriesAgain()
    {
        using var release = new ManualResetEventSlim(false);
        using var firstStarted = new ManualResetEventSlim(false);
        FakeTimeProvider clock = new();
        var callCount = 0;
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    if (Interlocked.Increment(ref callCount) == 1)
                    {
                        firstStarted.Set();
                        release.Wait();
                    }

                    return new uint[] { 1 };
                },
                ShortTimeout,
                clock);

            CredentialGuardStatus first = await CompleteByAdvancingClockAsync(
                service.GetStatusAsync(),
                clock,
                firstStarted);
            CredentialGuardStatus second = await service.GetStatusAsync().WaitAsync(TestGuard);
            CredentialGuardStatus third = await service.GetStatusAsync().WaitAsync(TestGuard);

            Assert.Equal(CredentialGuardState.Indeterminate, first.State);
            Assert.Equal(CredentialGuardState.Active, second.State);
            Assert.Equal(CredentialGuardState.Active, third.State);
            Assert.Equal(2, Volatile.Read(ref callCount));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task GetStatusAsync_AbandonedDetectionDoesNotOverwriteTheCache()
    {
        using var release = new ManualResetEventSlim(false);
        using var abandonedFinished = new ManualResetEventSlim(false);
        using var firstStarted = new ManualResetEventSlim(false);
        FakeTimeProvider clock = new();
        var callCount = 0;
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    if (Interlocked.Increment(ref callCount) == 1)
                    {
                        firstStarted.Set();
                        release.Wait();
                        abandonedFinished.Set();
                        return new uint[] { 1 };
                    }

                    return new uint[] { 2 };
                },
                ShortTimeout,
                clock);

            CredentialGuardStatus first = await CompleteByAdvancingClockAsync(
                service.GetStatusAsync(),
                clock,
                firstStarted);
            CredentialGuardStatus second = await service.GetStatusAsync().WaitAsync(TestGuard);
            release.Set();
            Assert.True(abandonedFinished.Wait(TestGuard));
            CredentialGuardStatus third = await service.GetStatusAsync().WaitAsync(TestGuard);

            Assert.Equal(CredentialGuardState.Indeterminate, first.State);
            Assert.Equal(CredentialGuardState.Inactive, second.State);
            Assert.Equal(CredentialGuardState.Inactive, third.State);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task GetStatusAsync_CallerCancellationDuringDetectionSurfacesAsCancellation()
    {
        using var release = new ManualResetEventSlim(false);
        using var detectionStarted = new ManualResetEventSlim(false);
        using var cts = new CancellationTokenSource();
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    detectionStarted.Set();
                    release.Wait();
                    return new uint[] { 1 };
                },
                LongTimeout,
                new FakeTimeProvider());

            Task<CredentialGuardStatus> pending = service.GetStatusAsync(cts.Token);
            Assert.True(detectionStarted.Wait(TestGuard));
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => pending.WaitAsync(TestGuard));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task GetStatusAsync_FastDefinitiveAnswerIsCached()
    {
        var callCount = 0;
        var service = new CredentialGuardService(
            () =>
            {
                Interlocked.Increment(ref callCount);
                return new uint[] { 1 };
            },
            LongTimeout,
            new FakeTimeProvider());

        CredentialGuardStatus first = await service.GetStatusAsync().WaitAsync(TestGuard);
        CredentialGuardStatus second = await service.GetStatusAsync().WaitAsync(TestGuard);

        Assert.Equal(CredentialGuardState.Active, first.State);
        Assert.Equal(CredentialGuardState.Active, second.State);
        Assert.Equal(1, Volatile.Read(ref callCount));
    }
}
