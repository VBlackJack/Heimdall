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
using Heimdall.Terminal;

namespace Heimdall.Terminal.Tests;

/// <summary>
/// A pipe session says the remote end has written only when its standard output has: a plink or
/// ssh client prints its banner and sign-in lines on standard error, and the shell on standard
/// output, so the first standard output byte is the signal that the shell was reached.
/// </summary>
public sealed class PipeModeSessionRemoteOutputTests
{
    private const string StdoutMarker = "REMOTE-OUT-STDOUT";
    private const string StderrMarker = "REMOTE-OUT-STDERR";
    private const int ExitCode = 3;

    // Writes one marker on standard error only, then exits.
    private static readonly string StderrOnlyArguments =
        $"/d /c \"echo {StderrMarker} 1>&2& exit {ExitCode}\"";

    // Writes one marker on standard output only, then exits.
    private static readonly string StdoutOnlyArguments =
        $"/d /c \"echo {StdoutMarker}& exit {ExitCode}\"";

    [Fact]
    public async Task HasReceivedRemoteOutput_WhenOnlyStandardErrorProduced_StaysFalse()
    {
        PipeModeSession session = new();
        TaskCompletionSource<bool> firstOutput = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.FirstOutputReceived += () => firstOutput.TrySetResult(true);
        session.ProcessExited += code => exited.TrySetResult(code);

        try
        {
            await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), StderrOnlyArguments);

            await TerminalTestHelpers.AwaitProcessEventAsync(firstOutput.Task, "FirstOutput");
            await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

            Assert.False(session.HasReceivedRemoteOutput);
        }
        finally
        {
            session.Dispose();
        }
    }

    [Fact]
    public async Task HasReceivedRemoteOutput_WhenStandardOutputProduced_BecomesTrue()
    {
        PipeModeSession session = new();
        TaskCompletionSource<bool> delivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StringBuilder output = new();
        object outputLock = new();
        session.DataReceived += data =>
        {
            lock (outputLock)
            {
                output.Append(Encoding.UTF8.GetString(data.Span));
                if (output.ToString().Contains(StdoutMarker, StringComparison.Ordinal))
                {
                    delivered.TrySetResult(true);
                }
            }
        };

        try
        {
            await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), StdoutOnlyArguments);

            await TerminalTestHelpers.AwaitProcessEventAsync(delivered.Task, "StdoutDelivered");

            Assert.True(session.HasReceivedRemoteOutput);
        }
        finally
        {
            session.Dispose();
        }
    }

    [Fact]
    public void HasReceivedRemoteOutput_OnAFreshOrDisposedSession_IsFalseAndDoesNotThrow()
    {
        PipeModeSession session = new();

        Assert.False(session.HasReceivedRemoteOutput);

        session.Dispose();

        bool afterDispose = false;
        Exception? thrown = Record.Exception(() => afterDispose = session.HasReceivedRemoteOutput);
        Assert.Null(thrown);
        Assert.False(afterDispose);
    }
}
