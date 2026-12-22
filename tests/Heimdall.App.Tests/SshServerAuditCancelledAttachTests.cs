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
/// A cancelled audit never adds its forward to the gateway, even when the lock is handed to it at the
/// moment of the cancel, and its cleanup still runs.
/// </summary>
public sealed class SshServerAuditCancelledAttachTests
{
    // Who wins between the release and the cancel is up to the semaphore: several rounds, not one.
    private const int Rounds = 100;

    private static readonly TimeSpan GenerousBound = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ALockReleasedRightAfterTheCancel_NeverRunsTheAttach()
    {
        int attached = 0;
        int detached = 0;

        for (int round = 0; round < Rounds; round++)
        {
            using var gatewayLock = new SemaphoreSlim(1, 1);
            using var cancellation = new CancellationTokenSource();
            await gatewayLock.WaitAsync();
            Task<bool> pending = SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
                gatewayLock,
                attach: () => Interlocked.Increment(ref attached),
                probe: static () => Task.FromResult(true),
                detach: () => Interlocked.Increment(ref detached),
                cancellation.Token);

            cancellation.Cancel();
            gatewayLock.Release();

            await Record.ExceptionAsync(() => pending.WaitAsync(GenerousBound));
            Assert.Equal(1, gatewayLock.CurrentCount);
        }

        Assert.Equal(0, attached);
        Assert.Equal(Rounds, detached);
    }

    [Fact]
    public async Task ACancelledAuditWithoutALock_NeverRunsTheAttach()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        bool attached = false;
        bool detached = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SshServerAuditViewModel.ProbeThroughSharedForwardAsync(
                gatewayLock: null,
                attach: () => attached = true,
                probe: static () => Task.FromResult(true),
                detach: () => detached = true,
                cancellation.Token));

        Assert.False(attached);
        Assert.True(detached);
    }
}
