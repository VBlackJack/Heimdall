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
/// The pipe session keeps the end of its standard error, so the owner can say why a process ended.
/// </summary>
public sealed class PipeModeSessionStandardErrorTailTests
{
    private const string ErrorMarker = "err-x";
    private const string OutputMarker = "out-x";
    private const string LastMarker = "err-last";
    private const int LongLineLength = 99;
    private const int ExitCode = 1;
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ShortDrainTimeout = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan NoWait = TimeSpan.Zero;
    private static readonly TimeSpan ReturnBound = TimeSpan.FromSeconds(20);

    // Both streams in a fixed order, exit code 1: the output line first, the error second.
    private static readonly string OutputThenErrorArguments =
        $"/d /c \">&2 echo {ErrorMarker}& echo {OutputMarker}& exit {ExitCode}\"";

    // The error line, then a wait for one line on stdin, then the output line.
    private static readonly string ErrorWaitOutputArguments =
        $"/d /c \">&2 echo {ErrorMarker}& set /p ignored=& echo {OutputMarker}& exit {ExitCode}\"";

    // The output line, then a wait for one line on stdin, then the error line.
    private static readonly string OutputWaitErrorArguments =
        $"/d /c \"echo {OutputMarker}& set /p ignored=& >&2 echo {ErrorMarker}& exit {ExitCode}\"";

    // The error line, then silence while the process stays alive, so the stream never ends.
    private static readonly string ErrorThenSilenceArguments =
        $"/d /c \">&2 echo {ErrorMarker}& set /p ignored=\"";

    [Fact]
    public async Task TheTail_HoldsStandardError_AndNotStandardOutput()
    {
        using PipeModeSession session = new();
        TaskCompletionSource<int> exited = Track(session);

        await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), OutputThenErrorArguments);
        await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.Contains(tail.Lines, line => line.Trim() == ErrorMarker);
        Assert.DoesNotContain(tail.Lines, line => line.Contains(OutputMarker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TenKilobytesOfErrorThenALastLine_KeepsABoundedTailThatEndsWithTheLastLine()
    {
        using PipeModeSession session = new();
        TaskCompletionSource<int> exited = Track(session);
        string script = "$e=[Console]::OpenStandardError();"
            + "$b=[Text.Encoding]::UTF8.GetBytes(([string]::new('a',99)+[char]10)*105+'err-last'+[char]10);"
            + "$e.Write($b,0,$b.Length);$e.Flush()";

        await session.StartAsync(TerminalTestHelpers.ResolvePowerShellExecutable(), CommandArguments(script));
        await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.Equal(LastMarker, tail.Lines[^1]);
        Assert.True(
            tail.Lines.Sum(line => Encoding.UTF8.GetByteCount(line)) <= PipeModeSession.StandardErrorTailCapacityBytes,
            "The tail holds more than the ring keeps.");
        Assert.True(tail.Lines.Count > 1, "The tail kept nothing before the last line.");

        // The oldest line was cut by the ring, so it is a fragment and must not be reported as a line.
        Assert.All(tail.Lines.Take(tail.Lines.Count - 1), line => Assert.Equal(LongLineLength, line.Length));
    }

    [Fact]
    public async Task ACharacterSplitAcrossTwoWrites_IsDecodedWhole()
    {
        using PipeModeSession session = new();
        TaskCompletionSource<int> exited = Track(session);
        string script = "$e=[Console]::OpenStandardError();"
            + "$a=[byte[]](0x63,0x61,0x66,0xC3);$e.Write($a,0,$a.Length);$e.Flush();"
            + "Start-Sleep -Milliseconds 500;"
            + "$c=[byte[]](0xA9,0x0A);$e.Write($c,0,$c.Length);$e.Flush()";

        await session.StartAsync(TerminalTestHelpers.ResolvePowerShellExecutable(), CommandArguments(script));
        await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        string line = Assert.Single(tail.Lines);
        Assert.Equal("caf\u00e9", line);
        Assert.DoesNotContain('\uFFFD', line);
    }

    [Fact]
    public async Task LinesAreSplitOnCarriageReturnsAndLineFeeds_AndEmptyOnesDropped()
    {
        using PipeModeSession session = new();
        TaskCompletionSource<int> exited = Track(session);
        string script = "$e=[Console]::OpenStandardError();"
            + "$b=[byte[]](0x6F,0x6E,0x65,0x0D,0x74,0x77,0x6F,0x0D,0x74,0x68,0x72,0x65,0x65,0x0D,0x0A,0x0D,0x0A,0x66,0x6F,0x75,0x72,0x0A);"
            + "$e.Write($b,0,$b.Length);$e.Flush()";

        await session.StartAsync(TerminalTestHelpers.ResolvePowerShellExecutable(), CommandArguments(script));
        await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.Equal(["one", "two", "three", "four"], tail.Lines);
    }

    [Fact]
    public async Task AStreamThatNeverEnds_ReturnsWithinTheTimeout_WithWhatWasRead()
    {
        using PipeModeSession session = new();

        await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), ErrorThenSilenceArguments);
        await TerminalTestHelpers.WaitForConditionAsync(
            () => session.ReadStandardErrorTail(NoWait).Lines.Count > 0,
            DrainTimeout,
            "The error line was never read.");

        Task<StandardErrorTail> read = Task.Run(() => session.ReadStandardErrorTail(ShortDrainTimeout));
        Task finished = await Task.WhenAny(read, Task.Delay(ReturnBound));

        Assert.True(ReferenceEquals(finished, read), "The read waited for a stream that has not ended.");
        StandardErrorTail tail = await read;
        Assert.Contains(tail.Lines, line => line.Trim() == ErrorMarker);
    }

    [Fact]
    public async Task ErrorThenOutput_IsFlaggedAsOutputFollowingTheLastError()
    {
        using PipeModeSession session = new();
        TaskCompletionSource<int> exited = Track(session);

        await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), ErrorWaitOutputArguments);
        await TerminalTestHelpers.WaitForConditionAsync(
            () => session.ReadStandardErrorTail(NoWait).Lines.Count > 0,
            DrainTimeout,
            "The error line was never read.");
        session.Write("go\r\n");
        await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.True(tail.OutputFollowedLastError);
        Assert.Contains(tail.Lines, line => line.Trim() == ErrorMarker);
    }

    [Fact]
    public async Task OutputThenError_IsNotFlaggedAsOutputFollowingTheLastError()
    {
        using PipeModeSession session = new();
        TaskCompletionSource<int> exited = Track(session);
        TaskCompletionSource<bool> outputSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StringBuilder output = new();
        object outputLock = new();
        session.DataReceived += data =>
        {
            lock (outputLock)
            {
                output.Append(Encoding.UTF8.GetString(data.Span));
                if (output.ToString().Contains(OutputMarker, StringComparison.Ordinal))
                {
                    outputSeen.TrySetResult(true);
                }
            }
        };

        await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), OutputWaitErrorArguments);
        await TerminalTestHelpers.AwaitProcessEventAsync(outputSeen.Task, "OutputSeen");
        session.Write("go\r\n");
        await TerminalTestHelpers.AwaitProcessEventAsync(exited.Task, "ProcessExited");

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.False(tail.OutputFollowedLastError);
        Assert.Contains(tail.Lines, line => line.Trim() == ErrorMarker);
    }

    [Fact]
    public void ReadingASessionThatNeverStarted_ReturnsAnEmptyTail()
    {
        using PipeModeSession session = new();

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.Empty(tail.Lines);
        Assert.False(tail.OutputFollowedLastError);
    }

    [Fact]
    public async Task ReadingADisposedSession_ReturnsAnEmptyTail_AndDoesNotThrow()
    {
        PipeModeSession session = new();
        await session.StartAsync(TerminalTestHelpers.ResolveExitCodeChildExecutable(), ErrorThenSilenceArguments);
        await TerminalTestHelpers.WaitForConditionAsync(
            () => session.ReadStandardErrorTail(NoWait).Lines.Count > 0,
            DrainTimeout,
            "The error line was never read.");
        session.Dispose();

        StandardErrorTail tail = session.ReadStandardErrorTail(DrainTimeout);

        Assert.Empty(tail.Lines);
        Assert.False(tail.OutputFollowedLastError);
    }

    private static TaskCompletionSource<int> Track(PipeModeSession session)
    {
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ProcessExited += code => exited.TrySetResult(code);
        return exited;
    }

    private static string CommandArguments(string script)
        => "-NoProfile -NonInteractive -Command \"" + script + "\"";
}
