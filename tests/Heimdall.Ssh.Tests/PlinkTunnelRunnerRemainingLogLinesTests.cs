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

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Network;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The exception and launch lines of the plink runner and of its process reaper that used to carry
/// the exception text (a path, a host, a user name) or the gateway host and port. Each test drives
/// the real path with a stand-in process, finds its line in the log file by a fixed marker, and
/// checks that the sentinel is gone while the exception type and HResult remain.
/// </summary>
/// <remarks>
/// The Unix file mode line is only reached on a platform other than Windows and has no test here.
/// </remarks>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class PlinkTunnelRunnerRemainingLogLinesTests : IDisposable
{
    private const string Sentinel = "zqsentinel";
    private const string SentinelGateway = "zqsentinel-gw.test";
    private const int SentinelGatewayPort = 22991;

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"heimdall-plink-remaining-log-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly string _plinkStandIn = Path.Combine(
        Path.GetTempPath(), $"plink-{Guid.NewGuid():N}.exe");

    public PlinkTunnelRunnerRemainingLogLinesTests()
    {
        Directory.CreateDirectory(_logDirectory);
        File.WriteAllText(_plinkStandIn, string.Empty);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            File.Delete(_plinkStandIn);
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp file is not worth failing a test over.
        }
    }

    [Fact]
    public async Task ReaperExitObservationFault_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        using StandInProcess process = new()
        {
            WaitFault = new IOException($"wait failed for {Sentinel}")
        };

        PlinkProcessReaper.Track(process);

        string line = await WaitForLineContainingAsync("Exit observation failed");
        AssertTypeAndHResultOnly(line, "IOException");
    }

    [Fact]
    public async Task ReaperDisposeFault_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        StandInProcess process = new()
        {
            DisposeFault = new InvalidOperationException($"dispose failed for {Sentinel}")
        };

        PlinkProcessReaper.Track(process);

        string line = await WaitForLineContainingAsync("Process disposal failed");
        AssertTypeAndHResultOnly(line, "InvalidOperationException");
    }

    [Fact]
    public void ExitLogOfAProcessThatNeverStarted_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        const int port = 22992;
        using Process neverStarted = new();
        string message = Assert.Throws<InvalidOperationException>(() => _ = neverStarted.Id).Message;

        PlinkTunnelRunner.LogProcessExit(neverStarted, port);

        string line = SingleLineContaining($"exit-log suppressed (port={port})");
        AssertTypeAndHResultOnly(line, "InvalidOperationException");
        Assert.DoesNotContain(message, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExitLogOfAStandInProcessWhoseIdFaults_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        const int port = 22993;
        using PlinkTunnelRunner runner = CreateRunner(
            _ => new StandInProcess { IdFaultDuringExitedEvent = new IOException($"id failed for {Sentinel}") });

        await StartAsync(runner, port, "SHA256:test");

        string line = SingleLineContaining($"exit-log suppressed (port={port})");
        AssertTypeAndHResultOnly(line, "IOException");
    }

    [Fact]
    public async Task StopWhenTheProcessStateIsUnreadable_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        StandInProcess process = new();
        using PlinkTunnelRunner runner = CreateRunner(_ => process);
        PlinkTunnelResult result = await StartAsync(runner, 22994, "SHA256:test");
        Assert.True(result.Success);
        process.HasExitedFault = new InvalidOperationException($"state unreadable for {Sentinel}");

        runner.Stop();

        string line = SingleLineContaining("[PlinkTunnelRunner] Stop:");
        AssertTypeAndHResultOnly(line, "InvalidOperationException");
    }

    [Fact]
    public async Task StopWhenTheKillIsRefused_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        StandInProcess process = new();
        using PlinkTunnelRunner runner = CreateRunner(_ => process);
        PlinkTunnelResult result = await StartAsync(runner, 22995, "SHA256:test");
        Assert.True(result.Success);
        process.HasExitedFault = new Win32Exception(5, $"access denied for {Sentinel}");

        runner.Stop();

        string line = SingleLineContaining("[PlinkTunnelRunner] Stop:");
        AssertTypeAndHResultOnly(line, "Win32Exception");
    }

    [Fact]
    public async Task LaunchWithoutAHostKey_LogsNeitherTheGatewayHostNorItsPort()
    {
        using PlinkTunnelRunner runner = CreateRunner(_ => new StandInProcess());

        await StartAsync(runner, 22996, hostKeyFingerprint: null);

        string line = SingleLineContaining("launching without -hostkey");
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            SentinelGatewayPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            line,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task PasswordFileThatCannotBeDeleted_LogsTheExceptionTypeAndHResult_NotThePathInIt()
    {
        string passwordDirectory = Path.Combine(
            Path.GetTempPath(), $"{Sentinel}-pwdir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(passwordDirectory);
        FileStream? lockHandle = null;
        try
        {
            using PlinkTunnelRunner runner = new(
                new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
                new FixedOwnershipProbe(TcpListenerOwnership.OwnedByExpectedProcess),
                _ =>
                {
                    string file = Assert.Single(Directory.GetFiles(passwordDirectory));
                    lockHandle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                    throw new InvalidOperationException("factory refused");
                },
                () => passwordDirectory);

            PlinkTunnelResult result = await runner.StartAsync(
                _plinkStandIn,
                SentinelGateway, SentinelGatewayPort, "ops", null, "pw-value",
                "remote.test", 22, 22997, "SHA256:test");

            Assert.False(result.Success);
            string line = SingleLineContaining("CleanupPasswordFile:");
            AssertTypeAndHResultOnly(line, "IOException");
            lockHandle?.Dispose();
            lockHandle = null;
        }
        finally
        {
            lockHandle?.Dispose();
            Directory.Delete(passwordDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ReadOnlyPasswordFile_LogsTheExceptionTypeAndHResult_NotThePathInIt()
    {
        string passwordDirectory = Path.Combine(
            Path.GetTempPath(), $"{Sentinel}-pwdir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(passwordDirectory);
        string? readOnlyFile = null;
        try
        {
            using PlinkTunnelRunner runner = new(
                new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
                new FixedOwnershipProbe(TcpListenerOwnership.OwnedByExpectedProcess),
                _ =>
                {
                    readOnlyFile = Assert.Single(Directory.GetFiles(passwordDirectory));
                    File.SetAttributes(readOnlyFile, FileAttributes.ReadOnly);
                    throw new InvalidOperationException("factory refused");
                },
                () => passwordDirectory);

            PlinkTunnelResult result = await runner.StartAsync(
                _plinkStandIn,
                SentinelGateway, SentinelGatewayPort, "ops", null, "pw-value",
                "remote.test", 22, 22998, "SHA256:test");

            Assert.False(result.Success);
            string line = SingleLineContaining("CleanupPasswordFile:");
            AssertTypeAndHResultOnly(line, "UnauthorizedAccessException");
        }
        finally
        {
            if (readOnlyFile is not null)
            {
                File.SetAttributes(readOnlyFile, FileAttributes.Normal);
            }

            Directory.Delete(passwordDirectory, recursive: true);
        }
    }

    private static void AssertTypeAndHResultOnly(string line, string exceptionType)
    {
        Assert.Contains(exceptionType, line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    private PlinkTunnelRunner CreateRunner(Func<ProcessStartInfo, IPlinkProcess> factory) => new(
        new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
        new FixedOwnershipProbe(TcpListenerOwnership.OwnedByExpectedProcess),
        factory);

    private Task<PlinkTunnelResult> StartAsync(PlinkTunnelRunner runner, int localPort, string? hostKeyFingerprint)
        => runner.StartAsync(
            _plinkStandIn,
            SentinelGateway, SentinelGatewayPort, "ops", null, null,
            "remote.test", 22, localPort, hostKeyFingerprint);

    private string SingleLineContaining(string marker)
    {
        FileLogger.Flush();
        string path = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        string[] lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return Assert.Single(lines, line => line.Contains(marker, StringComparison.Ordinal));
    }

    private async Task<string> WaitForLineContainingAsync(string marker)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            FileLogger.Flush();
            foreach (string path in Directory.GetFiles(_logDirectory, "heimdall_*.log"))
            {
                string? found = File.ReadAllText(path)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault(line => line.Contains(marker, StringComparison.Ordinal));
                if (found is not null)
                {
                    return found;
                }
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"No log line contains '{marker}'.");
    }

    private sealed class FixedOwnershipProbe(TcpListenerOwnership ownership) : ITcpListenerOwnershipProbe
    {
        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId) => ownership;
    }

    private sealed class StandInProcess : IPlinkProcess
    {
        private static int _nextProcessId = 50000;
        private readonly int _id = Interlocked.Increment(ref _nextProcessId);
        private readonly StreamReader _standardError = new(new MemoryStream(Encoding.UTF8.GetBytes(string.Empty)));
        private bool _idFaults;

        public event EventHandler? Exited;

        public Exception? WaitFault { get; init; }

        public Exception? DisposeFault { get; init; }

        public Exception? IdFaultDuringExitedEvent { get; init; }

        public Exception? HasExitedFault { get; set; }

        public int Id => _idFaults ? throw IdFaultDuringExitedEvent! : _id;

        public bool HasExited => HasExitedFault is not null ? throw HasExitedFault : false;

        public int ExitCode => 1;

        public StreamReader StandardError => _standardError;

        public bool Start()
        {
            if (IdFaultDuringExitedEvent is not null)
            {
                _idFaults = true;
                try
                {
                    Exited?.Invoke(this, EventArgs.Empty);
                }
                finally
                {
                    _idFaults = false;
                }
            }

            return true;
        }

        public void Kill()
        {
        }

        public bool WaitForExit(int milliseconds) => true;

        public Task WaitForExitAsync(CancellationToken cancellationToken = default)
            => WaitFault is null ? Task.CompletedTask : throw WaitFault;

        public void Dispose()
        {
            _standardError.Dispose();
            if (DisposeFault is not null)
            {
                throw DisposeFault;
            }
        }
    }
}
