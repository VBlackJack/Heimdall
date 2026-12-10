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

    /// <summary>
    /// Only turns a hang into a failure. It is far above any stall of a loaded machine, and no
    /// assertion depends on how much of it is used.
    /// </summary>
    private static readonly TimeSpan GenerousBound = TimeSpan.FromSeconds(60);

    /// <summary>
    /// After the others are accounted for, how long a held change still looks for an overlap.
    /// A longer window only makes a missing lock easier to see, it never makes a passing run fail.
    /// </summary>
    private static readonly TimeSpan OverlapWindow = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task ConcurrentProbes_NeverChangeTheForwardListAtTheSameTime()
    {
        using var gatewayLock = new SemaphoreSlim(1, 1);
        var forwards = new List<int>();
        var attachPhase = new ContendedPhase(ConcurrentProbes - 1);
        var detachPhase = new ContendedPhase(ConcurrentProbes);
        var allProbing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int probing = 0;
        int inside = 0;
        int maxInside = 0;

        // The first change of a phase is held until the other probes are accounted for, so a
        // missing lock lets them in while the first change is still running.
        void Mutate(ContendedPhase phase, Action change)
        {
            int now = Interlocked.Increment(ref inside);
            InterlockedMax(ref maxInside, now);
            if (now > 1)
            {
                phase.MarkOverlap();
            }

            phase.HoldIfFirst();
            change();
            Interlocked.Decrement(ref inside);
        }

        var tasks = Enumerable.Range(0, ConcurrentProbes).Select(i => Task.Run(() =>
        {
            Task<int> probeTask = SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
                gatewayLock,
                attach: () => Mutate(attachPhase, () => forwards.Add(i)),
                probe: async () =>
                {
                    if (Interlocked.Increment(ref probing) == ConcurrentProbes)
                    {
                        allProbing.SetResult();
                    }

                    // All probes finish their attach before any detaches, so the detaches contend.
                    await allProbing.Task.ConfigureAwait(false);
                    detachPhase.Account();
                    return i;
                },
                detach: () => Mutate(detachPhase, () => forwards.Remove(i)),
                CancellationToken.None);

            // The probe call came back: it either waits for the lock or already ran its attach.
            attachPhase.Account();
            return probeTask;
        })).ToArray();

        int[] results = await Task.WhenAll(tasks).WaitAsync(GenerousBound);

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

        bool[] results = await Task.WhenAll(tasks).WaitAsync(GenerousBound);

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

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(GenerousBound));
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

    /// <summary>
    /// One phase (all attaches, or all detaches) of the contention test. Its first change waits on a
    /// signal, not on a delay, until the other probes are accounted for.
    /// </summary>
    private sealed class ContendedPhase(int expectedAccounted)
    {
        private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _accounted;
        private int _overlaps;
        private int _firstTaken;

        public void Account()
        {
            if (Interlocked.Increment(ref _accounted) >= expectedAccounted)
            {
                _settled.TrySetResult();
            }
        }

        /// <summary>A change started while another one was running: nothing more to wait for.</summary>
        public void MarkOverlap()
        {
            Interlocked.Increment(ref _overlaps);
            _settled.TrySetResult();
        }

        public void HoldIfFirst()
        {
            if (Interlocked.Exchange(ref _firstTaken, 1) != 0)
            {
                return;
            }

            if (!_settled.Task.Wait(GenerousBound))
            {
                throw new TimeoutException("The other probes never reached the gateway lock.");
            }

            SpinWait.SpinUntil(() => Volatile.Read(ref _overlaps) > 0, OverlapWindow);
        }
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
