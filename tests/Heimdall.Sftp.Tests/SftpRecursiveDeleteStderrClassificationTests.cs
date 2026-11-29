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
    [InlineData("rm: traversal failed: d: Permission denied\n")]
    [InlineData("rm: fts_read failed: Permission denied\n")]
    [InlineData("rm: can't stat 'x': Permission denied\n")]
    [InlineData("rm: can't open 'x': Permission denied\n")]
    public async Task RmOwnPermissionLine_IsPermissionDenied(string standardError)
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(1, standardError);

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    // A name that contains the phrase must not count: the line has to end with it.
    [Fact]
    public async Task EntryNameContainingThePhrase_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "rm: cannot remove 'd/Permission denied': Read-only file system\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    // Login-shell noise that ends with the phrase must not count: the line has to start with "rm: ".
    [Fact]
    public async Task LoginShellNoiseNextToARealFailure_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "bash: /home/u/.bashrc: Permission denied\nrm: cannot remove 'd': Directory not empty\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    // A failing launcher is not rm's own message.
    [Fact]
    public async Task EnvCannotExecuteRm_IsCommandFailed()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            126,
            "env: 'rm': Permission denied\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.CommandFailed, reason);
    }

    // A carriage return before the line break must not hide the line ending.
    // Asserted through the PermissionDenied theory above; this one pins the lone CRLF line.
    [Fact]
    public async Task CrlfTerminatedRmLine_IsPermissionDenied()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "rm: cannot remove 'x': Permission denied\r\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    // The real error behind a noise line must still be found.
    [Fact]
    public async Task NoiseThenRealPermissionError_IsPermissionDenied()
    {
        RemoteRecursiveDeleteFailureReason reason = await ClassifyAsync(
            1,
            "warning: something else\nrm: cannot remove 'x': Permission denied\n");

        Assert.Equal(RemoteRecursiveDeleteFailureReason.PermissionDenied, reason);
    }

    // An error followed by another failure must still be found.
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
