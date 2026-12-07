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

using Heimdall.App.ViewModels.Tools;

namespace Heimdall.App.Tests;

/// <summary>
/// A fleet audit probes up to four servers at once through one shared gateway connection.
/// SSH.NET keeps that connection's forwarded ports in a plain list, so adding and removing a
/// forward must be serialized by the gateway lock, while the probes themselves still overlap.
/// </summary>
public sealed class SshServerAuditSharedGatewayTests
{
    private const int ConcurrentProbes = 4;
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ConcurrentProbes_NeverChangeTheForwardListAtTheSameTime()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);
        var forwards = new List<int>();
        int inside = 0;
        int maxInside = 0;

        void Mutate(Action change)
        {
            int now = Interlocked.Increment(ref inside);
            InterlockedMax(ref maxInside, now);
            Thread.Sleep(20);
            change();
            Interlocked.Decrement(ref inside);
        }

        var tasks = Enumerable.Range(0, ConcurrentProbes).Select(i => Task.Run(() =>
            SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
                gatewayLock,
                attach: () => Mutate(() => forwards.Add(i)),
                probe: async () =>
                {
                    await Task.Delay(10).ConfigureAwait(false);
                    return i;
                },
                detach: () => Mutate(() => forwards.Remove(i)),
                CancellationToken.None))).ToArray();

        int[] results = await Task.WhenAll(tasks).WaitAsync(TestTimeout);

        Assert.Equal(1, maxInside);
        Assert.Empty(forwards);
        Assert.Equal(Enumerable.Range(0, ConcurrentProbes), results.Order());
    }

    [Fact]
    public async Task ConcurrentProbes_RunInParallelOutsideTheLock()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;

        var tasks = Enumerable.Range(0, ConcurrentProbes).Select(_ =>
            SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
                gatewayLock,
                attach: static () => { },
                probe: async () =>
                {
                    if (Interlocked.Increment(ref started) == ConcurrentProbes)
                    {
                        allStarted.SetResult();
                    }

                    // Every probe waits for all the others: this only ends if none holds the lock.
                    await allStarted.Task.ConfigureAwait(false);
                    return true;
                },
                detach: static () => { },
                CancellationToken.None)).ToArray();

        bool[] results = await Task.WhenAll(tasks).WaitAsync(TestTimeout);

        Assert.All(results, Assert.True);
    }

    [Fact]
    public async Task FailedProbe_StillDetachesAndReleasesTheLock()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);
        bool detached = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SshServerAuditViewModel.ProbeThroughSharedForwardAsync<bool>(
                gatewayLock,
                attach: static () => { },
                probe: static () => throw new InvalidOperationException("probe failed"),
                detach: () => detached = true,
                CancellationToken.None));

        Assert.True(detached);
        Assert.Equal(1, gatewayLock.CurrentCount);
    }

    [Fact]
    public async Task FailedAttach_StillDetachesAndReleasesTheLock()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);
        bool detached = false;
        bool probed = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
                gatewayLock,
                attach: static () => throw new InvalidOperationException("forward refused"),
                probe: () =>
                {
                    probed = true;
                    return Task.FromResult(true);
                },
                detach: () => detached = true,
                CancellationToken.None));

        Assert.False(probed);
        Assert.True(detached);
        Assert.Equal(1, gatewayLock.CurrentCount);
    }

    [Fact]
    public async Task FailedDetach_DoesNotHideTheProbeResult()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);

        int result = await SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
            gatewayLock,
            attach: static () => { },
            probe: static () => Task.FromResult(42),
            detach: static () => throw new ObjectDisposedException("client"),
            CancellationToken.None);

        Assert.Equal(42, result);
        Assert.Equal(1, gatewayLock.CurrentCount);
    }

    [Fact]
    public async Task CancelledWhileWaitingForTheLock_StillDetachesOnceTheLockIsFree()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);
        using var cts = new CancellationTokenSource();
        bool detached = false;

        await gatewayLock.WaitAsync();
        Task<bool> pending = SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
            gatewayLock,
            attach: static () => { },
            probe: static () => Task.FromResult(true),
            detach: () => detached = true,
            cts.Token);

        await cts.CancelAsync();
        Assert.False(detached);
        gatewayLock.Release();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TestTimeout));
        Assert.True(detached);
        Assert.Equal(1, gatewayLock.CurrentCount);
    }

    [Fact]
    public async Task NoLock_RunsAttachProbeDetachInOrder()
    {
        var steps = new List<string>();

        string result = await SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
            gatewayLock: null,
            attach: () => steps.Add("attach"),
            probe: () =>
            {
                steps.Add("probe");
                return Task.FromResult("ok");
            },
            detach: () => steps.Add("detach"),
            CancellationToken.None);

        Assert.Equal("ok", result);
        Assert.Equal(new[] { "attach", "probe", "detach" }, steps);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current = Volatile.Read(ref target);
        while (value > current)
        {
            int seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }
}
