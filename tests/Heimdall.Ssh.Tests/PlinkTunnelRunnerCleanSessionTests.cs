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

using System.IO;
using Heimdall.Core.Network;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A Plink tunnel never forwards an agent or X11, always binds an explicit loopback address, loads
/// the clean session first, and is refused at once when its listener answers on every interface.
/// </summary>
public sealed class PlinkTunnelRunnerCleanSessionTests
{
    private const string CleanSessionName = "HeimdallPtySize-p1-t1-clean";

    private static List<string> Build(string? puttySessionName = null)
    {
        using PlinkTunnelRunner runner = new();
        return runner.BuildArguments(
            "gateway.example.com", 22, "admin", null, null,
            "target.internal", 3389, 13389,
            puttySessionName: puttySessionName);
    }

    [Fact]
    public void BuildArguments_NeverForwardsAnAgent()
    {
        Assert.Contains("-a", Build());
    }

    [Fact]
    public void BuildArguments_NeverForwardsX11()
    {
        Assert.Contains("-x", Build());
    }

    [Fact]
    public void BuildArguments_DefaultHost_StillCarriesTheExplicitBind()
    {
        List<string> args = Build();

        int index = args.IndexOf("-L");
        Assert.Equal("127.0.0.1:13389:target.internal:3389", args[index + 1]);
    }

    [Fact]
    public void BuildArguments_NamedSession_IsLoadedFirst()
    {
        List<string> args = Build(CleanSessionName);

        Assert.Equal("-load", args[0]);
        Assert.Equal(CleanSessionName, args[1]);
    }

    [Fact]
    public void BuildArguments_NoSession_PassesNoLoad()
    {
        Assert.DoesNotContain("-load", Build());
    }

    [Fact]
    public async Task StartAsync_ListenerBeyondTheBindAddress_StopsAtOnceAndIsNotHealthy()
    {
        string plinkStandIn = Path.GetTempFileName();
        CountingProbe probe = new(TcpListenerOwnership.ListeningBeyondBindAddress);
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1, KillGracePeriodMs: 100),
            probe,
            _ => new RunningPlinkProcess());

        try
        {
            PlinkTunnelResult result = await runner.StartAsync(
                plinkStandIn,
                "gw.test", 22, "ops", null, "s3cret",
                "remote", 22, 13389, "SHA256:test");

            Assert.False(result.Success);
            Assert.Equal(SshFailureCode.TunnelPortOwnershipIndeterminate, result.FailureCode);
            Assert.Equal(1, probe.Calls);
        }
        finally
        {
            File.Delete(plinkStandIn);
        }
    }

    [Fact]
    public async Task StartAsync_CleanSessionRequiredButMissing_RefusesWithoutLaunchingPlink()
    {
        string plinkStandIn = Path.GetTempFileName();
        bool launched = false;
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1, KillGracePeriodMs: 100),
            new CountingProbe(TcpListenerOwnership.NothingListening),
            _ =>
            {
                launched = true;
                return new RunningPlinkProcess();
            });

        try
        {
            PlinkTunnelResult result = await runner.StartAsync(
                plinkStandIn,
                "gw.test", 22, "ops", null, null,
                "remote", 22, 13389, "SHA256:test",
                requireCleanSession: true);

            Assert.False(result.Success);
            Assert.False(launched);
            Assert.Equal(TunnelMessageKeys.MessageKeyPlinkCleanSessionUnavailable, result.MessageKey);
        }
        finally
        {
            File.Delete(plinkStandIn);
        }
    }

    [Fact]
    public async Task StartAsync_CleanSessionRequiredAndGiven_LaunchesPlink()
    {
        string plinkStandIn = Path.GetTempFileName();
        bool launched = false;
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1, KillGracePeriodMs: 100),
            new CountingProbe(TcpListenerOwnership.ListeningBeyondBindAddress),
            _ =>
            {
                launched = true;
                return new RunningPlinkProcess();
            });

        try
        {
            await runner.StartAsync(
                plinkStandIn,
                "gw.test", 22, "ops", null, null,
                "remote", 22, 13389, "SHA256:test",
                puttySessionName: CleanSessionName,
                requireCleanSession: true);

            Assert.True(launched);
        }
        finally
        {
            File.Delete(plinkStandIn);
        }
    }

    private sealed class CountingProbe(TcpListenerOwnership ownership) : ITcpListenerOwnershipProbe
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId)
        {
            Interlocked.Increment(ref _calls);
            return ownership;
        }
    }

    private sealed class RunningPlinkProcess : IPlinkProcess
    {
        private static int _nextProcessId = 30000;
        private readonly StreamReader _standardError = new(new MemoryStream([]));

        public event EventHandler? Exited;

        public int Id { get; } = Interlocked.Increment(ref _nextProcessId);

        public bool HasExited { get; private set; }

        public int ExitCode => 0;

        public StreamReader StandardError => _standardError;

        public bool Start() => true;

        public void Kill()
        {
            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
        }

        public bool WaitForExit(int milliseconds) => true;

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() => _standardError.Dispose();
    }
}
