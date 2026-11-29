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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A fish login shell is refused before any command is sent through it, and a probe that gives no
/// clear answer never refuses anything.
/// </summary>
public sealed class LoginShellCheckTests
{
    public static IEnumerable<object[]> Shells => LoginShells.Available().Select(name => new object[] { name });

    [Fact]
    public async Task EnsureSupported_RefusesFishAndRemembersIt()
    {
        var check = new LoginShellCheck();
        int probes = 0;

        Task<int?> Run(string command, CancellationToken ct)
        {
            probes++;
            return Task.FromResult<int?>(LoginShellQuotingProbe.FishExitStatus);
        }

        await Assert.ThrowsAsync<RemoteLoginShellUnsupportedException>(
            () => check.EnsureSupportedAsync(Run, CancellationToken.None));
        await Assert.ThrowsAsync<RemoteLoginShellUnsupportedException>(
            () => check.EnsureSupportedAsync(Run, CancellationToken.None));

        Assert.Equal(1, probes);
    }

    [Fact]
    public async Task EnsureSupported_LetsAPosixShellThroughAndProbesOnce()
    {
        var check = new LoginShellCheck();
        var commands = new List<string>();

        Task<int?> Run(string command, CancellationToken ct)
        {
            commands.Add(command);
            return Task.FromResult<int?>(LoginShellQuotingProbe.PosixExitStatus);
        }

        await check.EnsureSupportedAsync(Run, CancellationToken.None);
        await check.EnsureSupportedAsync(Run, CancellationToken.None);

        Assert.Equal([LoginShellQuotingProbe.Command], commands);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(127)]
    [InlineData(255)]
    public async Task EnsureSupported_NeverRefusesAndNeverRemembersAnUnclearAnswer(int? status)
    {
        var check = new LoginShellCheck();
        int probes = 0;

        Task<int?> Run(string command, CancellationToken ct)
        {
            probes++;
            return Task.FromResult(status);
        }

        await check.EnsureSupportedAsync(Run, CancellationToken.None);
        await check.EnsureSupportedAsync(Run, CancellationToken.None);

        Assert.Equal(2, probes);
    }

    [Fact]
    public async Task Reset_ForgetsTheAnswer()
    {
        var check = new LoginShellCheck();
        int probes = 0;

        Task<int?> Run(string command, CancellationToken ct)
        {
            probes++;
            return Task.FromResult<int?>(LoginShellQuotingProbe.PosixExitStatus);
        }

        await check.EnsureSupportedAsync(Run, CancellationToken.None);
        check.Reset();
        await check.EnsureSupportedAsync(Run, CancellationToken.None);

        Assert.Equal(2, probes);
    }

    [Theory]
    [InlineData(45, LoginShellKind.Posix)]
    [InlineData(44, LoginShellKind.Fish)]
    [InlineData(0, LoginShellKind.Unknown)]
    [InlineData(null, LoginShellKind.Unknown)]
    public void Classify_ReadsOnlyTheTwoDefiniteStatuses(int? status, LoginShellKind expected)
        => Assert.Equal(expected, LoginShellQuotingProbe.Classify(status));

    [Fact]
    public async Task GuardedRunner_UnderFish_NeverSendsTheRealCommand()
    {
        var inner = new ScriptedRunner(LoginShellQuotingProbe.FishExitStatus);
        var guarded = new LoginShellGuardedExecRunner(inner, new LoginShellCheck());

        await Assert.ThrowsAsync<RemoteLoginShellUnsupportedException>(
            () => guarded.ExecuteAsync("echo real", CancellationToken.None));

        Assert.Equal([LoginShellQuotingProbe.Command], inner.Commands);
    }

    [Fact]
    public async Task GuardedRunner_UnderAPosixShell_RunsTheProbeOnceThenEveryCommand()
    {
        var inner = new ScriptedRunner(LoginShellQuotingProbe.PosixExitStatus);
        var guarded = new LoginShellGuardedExecRunner(inner, new LoginShellCheck());

        await guarded.ExecuteAsync("echo one", CancellationToken.None);
        await guarded.ExecuteAsync("echo two", CancellationToken.None);

        Assert.Equal([LoginShellQuotingProbe.Command, "echo one", "echo two"], inner.Commands);
    }

    [Fact]
    public async Task GuardedRunner_WithAnUnclearProbe_StillRunsTheCommandAndAsksAgainNextTime()
    {
        var inner = new ScriptedRunner(1);
        var guarded = new LoginShellGuardedExecRunner(inner, new LoginShellCheck());

        await guarded.ExecuteAsync("echo one", CancellationToken.None);
        await guarded.ExecuteAsync("echo two", CancellationToken.None);

        Assert.Equal(
            [LoginShellQuotingProbe.Command, "echo one", LoginShellQuotingProbe.Command, "echo two"],
            inner.Commands);
    }

    [PosixShellTheory]
    [MemberData(nameof(Shells))]
    public async Task Probe_ExitsWith45UnderThePosixAndCshFamily(string shell)
    {
        using LoginShellTree tree = new();

        // The line goes through a file: the Windows command-line parsing of a test host would
        // otherwise rewrite the doubled backslash before the shell under test ever reads it. The
        // shell then reads the very bytes of the constant, as a login shell reads an exec request.
        tree.Write("probe.sh", LoginShellQuotingProbe.Command);
        string reader = shell == LoginShells.PosixShellName ? shell : shell + " -f";

        ShellRun run = await tree.RunAsync(shell, reader + " ./probe.sh");

        Assert.True(run.ExitCode == LoginShellQuotingProbe.PosixExitStatus, run.Describe());
    }

    private sealed class ScriptedRunner(int probeStatus) : ISftpExecCommandRunner
    {
        public List<string> Commands { get; } = [];

        public Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
        {
            Commands.Add(command);
            int status = command == LoginShellQuotingProbe.Command ? probeStatus : 0;
            return Task.FromResult(new SftpExecResult(status, string.Empty));
        }
    }
}
