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

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Network;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A tunnel started with the password pipe on hands the password to the process it started, once,
/// through a named pipe, and never writes it to a file or to the command line.
/// </summary>
public sealed class PlinkTunnelRunnerPasswordPipeTests
{
    private const string Password = "p\u00e4ss w\u00f6rd:1";
    private const string PipeNamespace = @"\\.\pipe\";
    private const string PipeArgumentPattern = @"^\\\\\.\\pipe\\heimdall-pw-[0-9a-f]{32}$";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task WithThePipeOn_TheArgumentAfterPwfileIsAPipePathAndNoFileOrArgumentCarriesThePassword()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId + 1_000_000);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        PlinkTunnelResult result = await StartAsync(runner, usePasswordPipe: true);

        Assert.True(result.Success);
        string pipeArgument = PwfileArgument(source.Captured.Single());
        Assert.Matches(new Regex(PipeArgumentPattern), pipeArgument);
        Assert.Empty(passwordFiles.EnumeratePasswordFiles());
        Assert.DoesNotContain(source.Captured.Single().ArgumentList, argument => argument.Contains(Password, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheStartedProcessReadsExactlyThePasswordBytes()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        GatedProbe probe = new();
        using PlinkTunnelRunner runner = CreateRunner(probe, source, passwordFiles);

        Task<PlinkTunnelResult> start = Task.Run(() => StartAsync(runner, usePasswordPipe: true));
        string name = await NameOfTheCreatedPipeAsync(source);
        byte[] read = await ReadAllAsync(name);
        probe.Open();
        PlinkTunnelResult result = await start.WaitAsync(Patience);

        Assert.True(result.Success);
        Assert.Equal(Encoding.UTF8.GetBytes(Password), read);
    }

    [Fact]
    public async Task AProcessWithAnotherIdThanTheStartedOneReadsNothing()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId + 1_000_000);
        GatedProbe probe = new();
        using PlinkTunnelRunner runner = CreateRunner(probe, source, passwordFiles);

        Task<PlinkTunnelResult> start = Task.Run(() => StartAsync(runner, usePasswordPipe: true));
        string name = await NameOfTheCreatedPipeAsync(source);
        byte[] read = await ReadAllAsync(name);
        probe.Open();
        await start.WaitAsync(Patience);

        Assert.Empty(read);
    }

    [Fact]
    public async Task AStartFailureLeavesNoPipe()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId)
        {
            StartException = new InvalidOperationException("simulated start failure")
        };
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        PlinkTunnelResult result = await StartAsync(runner, usePasswordPipe: true);

        Assert.False(result.Success);
        await AssertPipeGoneAsync(PipeName(source.Captured.Single()));
    }

    [Theory]
    [InlineData("io")]
    [InlineData("access")]
    [InlineData("state")]
    public async Task APipeThatCannotBeCreatedFailsTheStartWithItsKeyAndWritesNoFile(string failure)
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        Exception refusal = failure switch
        {
            "io" => new IOException("pipe name taken"),
            "access" => new UnauthorizedAccessException("access denied"),
            _ => new InvalidOperationException("no user SID"),
        };
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(1, 100),
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess),
            source.Create,
            () => passwordFiles.Path)
        {
            PasswordPipeFactory = _ => throw refusal,
        };

        PlinkTunnelResult result = await StartAsync(runner, usePasswordPipe: true);

        Assert.False(result.Success);
        Assert.Equal(TunnelMessageKeys.MessageKeyPlinkLaunchPreparationFailed, result.MessageKey);
        Assert.Empty(source.Captured);
        Assert.Empty(passwordFiles.EnumeratePasswordFiles());
    }

    [Fact]
    public async Task ACancellationLeavesNoPipe()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.NothingListening), source, passwordFiles);
        using CancellationTokenSource cancellation = new();

        Task<PlinkTunnelResult> start = StartAsync(runner, usePasswordPipe: true, cancellation.Token);
        await source.Created.Task.WaitAsync(Patience);
        cancellation.Cancel();
        PlinkTunnelResult result = await start.WaitAsync(Patience);

        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        await AssertPipeGoneAsync(PipeName(source.Captured.Single()));
    }

    [Fact]
    public async Task ASuccessfulStartLeavesNoPipeOnceThePortIsBound()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        PlinkTunnelResult result = await StartAsync(runner, usePasswordPipe: true);

        Assert.True(result.Success);
        await AssertPipeGoneAsync(PipeName(source.Captured.Single()));
    }

    [Fact]
    public async Task ARefusedCleanSessionLeavesNoPipeAndNoFile()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        HashSet<string> before = ListPasswordPipes();

        PlinkTunnelResult result = await runner.StartAsync(
            GetCommandProcessorPath(),
            "gw.test", 22, "user", null, Password,
            "remote", 22, GetAvailableLoopbackPort(), "SHA256:test",
            puttySessionName: null,
            requireCleanSession: true,
            usePasswordPipe: true);

        Assert.False(result.Success);
        Assert.Equal(TunnelMessageKeys.MessageKeyPlinkCleanSessionUnavailable, result.MessageKey);
        Assert.Empty(source.Captured);
        Assert.Empty(passwordFiles.EnumeratePasswordFiles());
        await AssertNoPasswordPipeLeftSinceAsync(before);
    }

    [Fact]
    public async Task StoppingAfterAStartLeavesNoPipe()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);
        await StartAsync(runner, usePasswordPipe: true);

        runner.Stop();

        await AssertPipeGoneAsync(PipeName(source.Captured.Single()));
    }

    [Fact]
    public async Task TwoStartsOnOneRunnerUseTwoDifferentPipes()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        await StartAsync(runner, usePasswordPipe: true);
        runner.Stop();
        await StartAsync(runner, usePasswordPipe: true);

        Assert.Equal(2, source.Captured.Count);
        Assert.NotEqual(PipeName(source.Captured[0]), PipeName(source.Captured[1]));
    }

    [Fact]
    public async Task AnInvalidUsernameKeepsItsKeyAndStartsNothing()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        HashSet<string> before = ListPasswordPipes();

        PlinkTunnelResult result = await runner.StartAsync(
            GetCommandProcessorPath(),
            "gw.test", 22, "bad user", null, Password,
            "remote", 22, GetAvailableLoopbackPort(), "SHA256:test",
            usePasswordPipe: true);

        Assert.False(result.Success);
        Assert.Equal(TunnelMessageKeys.MessageKeyPlinkInvalidUsername, result.MessageKey);
        Assert.Empty(source.Captured);
        Assert.Empty(passwordFiles.EnumeratePasswordFiles());
        await AssertNoPasswordPipeLeftSinceAsync(before);
    }

    [Fact]
    public async Task WithThePipeOff_ThePasswordStaysInTheFileArgument()
    {
        using PasswordFileDirectory passwordFiles = new();
        FakeProcessSource source = new(Environment.ProcessId);
        string? fileContent = null;
        source.OnStart = () => fileContent = File.ReadAllText(passwordFiles.EnumeratePasswordFiles().Single());
        using PlinkTunnelRunner runner = CreateRunner(
            new FixedProbe(TcpListenerOwnership.OwnedByExpectedProcess), source, passwordFiles);

        PlinkTunnelResult result = await StartAsync(runner, usePasswordPipe: false);

        Assert.True(result.Success);
        string fileArgument = PwfileArgument(source.Captured.Single());
        Assert.StartsWith(passwordFiles.Path, fileArgument, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PlinkPasswordFileNaming.Prefix, fileArgument, StringComparison.Ordinal);
        Assert.Equal(Password, fileContent);
    }

    private static Task<PlinkTunnelResult> StartAsync(
        PlinkTunnelRunner runner,
        bool usePasswordPipe,
        CancellationToken cancellationToken = default)
    {
        return runner.StartAsync(
            GetCommandProcessorPath(),
            "gw.test", 22, "user", null, Password,
            "remote", 22, GetAvailableLoopbackPort(), "SHA256:test",
            cancellationToken,
            usePasswordPipe: usePasswordPipe);
    }

    private static PlinkTunnelRunner CreateRunner(
        ITcpListenerOwnershipProbe probe,
        FakeProcessSource source,
        PasswordFileDirectory passwordFiles)
    {
        return new PlinkTunnelRunner(
            new PlinkTunnelRunnerOptions(1, 100),
            probe,
            source.Create,
            () => passwordFiles.Path);
    }

    /// <summary>The argument that follows <c>-pwfile</c> on the captured command line.</summary>
    private static string PwfileArgument(ProcessStartInfo startInfo)
    {
        List<string> arguments = [.. startInfo.ArgumentList];
        int index = arguments.IndexOf("-pwfile");
        Assert.True(index >= 0 && index + 1 < arguments.Count, "No -pwfile argument was passed.");
        return arguments[index + 1];
    }

    private static string PipeName(ProcessStartInfo startInfo)
    {
        string argument = PwfileArgument(startInfo);
        Assert.StartsWith(PipeNamespace, argument, StringComparison.Ordinal);
        return argument[PipeNamespace.Length..];
    }

    private static async Task<string> NameOfTheCreatedPipeAsync(FakeProcessSource source)
    {
        await source.Created.Task.WaitAsync(Patience);
        return PipeName(source.Captured.Single());
    }

    private static async Task<byte[]> ReadAllAsync(string name)
    {
        return await Task.Run(() =>
        {
            using NamedPipeClientStream client = new(".", name, PipeDirection.In);
            client.Connect((int)Patience.TotalMilliseconds);
            using MemoryStream buffer = new();
            try
            {
                client.CopyTo(buffer);
            }
            catch (IOException)
            {
                // A pipe the server closes without a write ends the read; what was received is
                // what counts, and it is nothing.
            }

            return buffer.ToArray();
        }).WaitAsync(Patience);
    }

    /// <summary>
    /// Never connects: a successful connect would occupy the single instance. The pipe namespace
    /// is listed instead, with a bounded poll because the close can land on a background thread.
    /// </summary>
    private static async Task AssertPipeGoneAsync(string name)
    {
        DateTime deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline)
        {
            if (!Directory.GetFiles(PipeNamespace).Any(path => path.EndsWith(name, StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The pipe stayed open.");
    }

    private static HashSet<string> ListPasswordPipes()
    {
        return [.. Directory.GetFiles(PipeNamespace)
            .Select(path => Path.GetFileName(path))
            .Where(name => name.StartsWith(PlinkPasswordPipe.NamePrefix, StringComparison.Ordinal))];
    }

    /// <summary>
    /// No password pipe that was not there before the start is left open. Other tests of the run
    /// create and close their own pipes, so the poll waits for a moment with none new rather than
    /// for a single listing.
    /// </summary>
    private static async Task AssertNoPasswordPipeLeftSinceAsync(HashSet<string> before)
    {
        DateTime deadline = DateTime.UtcNow + Patience;
        List<string> added = [];
        while (DateTime.UtcNow < deadline)
        {
            added = [.. ListPasswordPipes().Except(before)];
            if (added.Count == 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"{added.Count} password pipe(s) stayed open.");
    }

    private static int GetAvailableLoopbackPort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string GetCommandProcessorPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "cmd.exe");
    }

    private sealed class PasswordFileDirectory : IDisposable
    {
        public PasswordFileDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"heimdall-pwpipe-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public IEnumerable<string> EnumeratePasswordFiles() =>
            Directory.EnumerateFiles(Path, PlinkPasswordFileNaming.SearchPattern);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // A directory that cannot be removed is not a failure of the test that used it.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class FixedProbe(TcpListenerOwnership ownership) : ITcpListenerOwnershipProbe
    {
        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId) => ownership;
    }

    /// <summary>Holds the port check until the test has read the pipe.</summary>
    private sealed class GatedProbe : ITcpListenerOwnershipProbe
    {
        private readonly ManualResetEventSlim _gate = new(false);

        public void Open() => _gate.Set();

        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId)
        {
            _gate.Wait(TimeSpan.FromSeconds(30));
            return TcpListenerOwnership.OwnedByExpectedProcess;
        }
    }

    /// <summary>Hands out fake processes and keeps the start info each one was created from.</summary>
    private sealed class FakeProcessSource(int processId)
    {
        public List<ProcessStartInfo> Captured { get; } = [];

        public TaskCompletionSource Created { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? StartException { get; init; }

        public Action? OnStart { get; set; }

        public IPlinkProcess Create(ProcessStartInfo startInfo)
        {
            Captured.Add(startInfo);
            Created.TrySetResult();
            return new FakeProcess(processId, StartException, () => OnStart?.Invoke());
        }
    }

    private sealed class FakeProcess(int id, Exception? startException, Action onStart) : IPlinkProcess
    {
        private readonly StreamReader _standardError = new(new MemoryStream([]));

        public event EventHandler? Exited
        {
            add { }
            remove { }
        }

        public int Id { get; } = id;

        public bool HasExited => false;

        public int ExitCode => 0;

        public StreamReader StandardError => _standardError;

        public bool Start()
        {
            onStart();
            if (startException is not null)
            {
                throw startException;
            }

            return true;
        }

        public void Kill()
        {
        }

        public bool WaitForExit(int milliseconds) => true;

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() => _standardError.Dispose();
    }
}
