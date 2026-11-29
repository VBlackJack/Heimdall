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

using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <remarks>
/// The sudo fallback of a recursive delete hangs on the PermissionDenied reason, so the reason
/// may only come from a line that rm itself prints and that ends with the permission error.
/// </remarks>
public sealed class SftpRecursiveDeleteStderrClassificationTests
{
    [Theory]
    [InlineData("rm: cannot remove '/srv/tree/x': Permission denied\n")]
    [InlineData("rm: can't remove '/srv/tree/x': Permission denied\n")]
    [InlineData("rm: cannot remove 'a': Permission denied\r\nrm: cannot remove 'b': Permission denied\r\n")]
    [InlineData("rm: cannot remove 'x': Permission denied\r\n")]
    [InlineData("bash: /home/u/.bashrc: some noise\nrm: cannot remove 'x': Permission denied\n")]
    [InlineData("rm: cannot remove 'x': Permission denied\nrm: cannot remove 'd': Directory not empty\n")]
    public async Task RmOwnPermissionLine_IsPermissionDenied(string standardError)
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(1, standardError);

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    // M2: a substring match on the whole stderr accepts a name that contains the phrase.
    // M2c: dropping the suffix test accepts the same line.
    [Fact]
    public async Task EntryNameContainingThePhrase_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "rm: cannot remove 'd/Permission denied': Read-only file system\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    // M2b: dropping the "rm: " prefix test accepts login-shell noise.
    [Fact]
    public async Task LoginShellNoiseNextToARealFailure_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "bash: /home/u/.bashrc: Permission denied\nrm: cannot remove 'd': Directory not empty\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    // M2b: a failing launcher is not rm's own message.
    [Fact]
    public async Task EnvCannotExecuteRm_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            126,
            "env: 'rm': Permission denied\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    // M2d: without trimming the carriage return the line does not end with the error.
    // Asserted through the PermissionDenied theory above; this one pins the lone CRLF line.
    [Fact]
    public async Task CrlfTerminatedRmLine_IsPermissionDenied()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "rm: cannot remove 'x': Permission denied\r\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    // M2e: looking at the first line only misses the real error behind a noise line.
    [Fact]
    public async Task NoiseThenRealPermissionError_IsPermissionDenied()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "warning: something else\nrm: cannot remove 'x': Permission denied\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    // M2f: looking at the last line only misses an error followed by another failure.
    [Fact]
    public async Task PermissionErrorThenAnotherFailure_IsPermissionDenied()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "rm: can't remove 'x': Permission denied\nrm: can't remove 'd': Directory not empty\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    [Fact]
    public async Task EmptyStandardError_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(1, string.Empty);

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    private static async Task<RemoteRecursiveDeleteFailureReason> ClassifyAsync(
        int exitStatus,
        string standardError)
    {
        StubExecCommandRunner runner = new(new SftpExecResult(exitStatus, standardError));
        using SftpBrowser browser = new(runner);

        RemoteRecursiveDeleteException exception =
            await Assert.ThrowsAsync<RemoteRecursiveDeleteException>(
                () => browser.DeleteDirectoryViaExecAsync("/srv/tree", CancellationToken.None));

        return exception.Reason;
    }

    private sealed class StubExecCommandRunner : ISftpExecCommandRunner
    {
        private readonly SftpExecResult _result;

        public StubExecCommandRunner(SftpExecResult result)
        {
            _result = result;
        }

        public Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
            => Task.FromResult(_result);
    }
}
