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

public sealed class CredentialGuardDetectionTimeoutTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task GetStatusAsync_HangingDetectionReturnsIndeterminate()
    {
        using var release = new ManualResetEventSlim(false);
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    release.Wait();
                    return new uint[] { 1 };
                },
                ShortTimeout);

            CredentialGuardStatus status = await service.GetStatusAsync().WaitAsync(TestGuard);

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
        var callCount = 0;
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    if (Interlocked.Increment(ref callCount) == 1)
                    {
                        release.Wait();
                    }

                    return new uint[] { 1 };
                },
                ShortTimeout);

            CredentialGuardStatus first = await service.GetStatusAsync().WaitAsync(TestGuard);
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
        var callCount = 0;
        try
        {
            var service = new CredentialGuardService(
                () =>
                {
                    if (Interlocked.Increment(ref callCount) == 1)
                    {
                        release.Wait();
                        abandonedFinished.Set();
                        return new uint[] { 1 };
                    }

                    return new uint[] { 2 };
                },
                ShortTimeout);

            CredentialGuardStatus first = await service.GetStatusAsync().WaitAsync(TestGuard);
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
                LongTimeout);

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
            LongTimeout);

        CredentialGuardStatus first = await service.GetStatusAsync().WaitAsync(TestGuard);
        CredentialGuardStatus second = await service.GetStatusAsync().WaitAsync(TestGuard);

        Assert.Equal(CredentialGuardState.Active, first.State);
        Assert.Equal(CredentialGuardState.Active, second.State);
        Assert.Equal(1, Volatile.Read(ref callCount));
    }
}
