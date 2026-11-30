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

using Heimdall.App.ViewModels;
using Heimdall.Core.Models;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// A sudo question that is never answered does not hold the gate once its caller gives up.
/// </summary>
public sealed class SftpSudoFallbackGateCancellationTests
{
    private const string SomePath = "/srv/data/file.txt";
    private static readonly TimeSpan s_backstop = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ACancelledCaller_LeavesTheUnansweredQuestionAndThrows()
    {
        TaskCompletionSource<bool> neverAnswered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SftpSudoFallbackGate gate = CreateGate(_ => neverAnswered.Task);
        using CancellationTokenSource cancel = new();

        Task<SftpSudoDecision> pending = gate.DecideAsync(Request(), NewScope(), cancel.Token);
        cancel.Cancel();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pending.WaitAsync(s_backstop));
    }

    [Fact]
    public async Task AfterACancelledQuestion_TheNextQuestionIsAsked()
    {
        TaskCompletionSource<bool> neverAnswered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        SftpSudoFallbackGate gate = CreateGate(_ =>
            Interlocked.Increment(ref asked) == 1 ? neverAnswered.Task : Task.FromResult(true));
        using CancellationTokenSource cancel = new();

        Task<SftpSudoDecision> first = gate.DecideAsync(Request(), NewScope(), cancel.Token);
        cancel.Cancel();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(s_backstop));

        SftpSudoDecision second = await gate
            .DecideAsync(Request(), NewScope(), CancellationToken.None)
            .WaitAsync(s_backstop);

        Assert.Equal(SftpSudoDecision.AllowedAfterQuestion, second);
        Assert.Equal(2, Volatile.Read(ref asked));
    }

    private static SftpSudoFallbackGate CreateGate(Func<SftpSudoQuestion, Task<bool>> ask)
    {
        SftpSudoFallbackGate gate = new(ask);
        gate.SetModeProvider(() => SftpSudoFallbackMode.Ask);
        return gate;
    }

    private static SftpSudoRequest Request() => new(SftpRootActKind.Rename, SomePath);

    private static SftpSudoConsentScope NewScope() => new(SftpRootActKind.Rename);
}
