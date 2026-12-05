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
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Network;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The error lines the plink runner writes when a tunnel does not come up: they used to repeat the
/// runner's user-facing message, which names the plink path, the bind host and the port, or the
/// last line plink wrote to stderr. The lines are read back from the log file.
/// </summary>
/// <remarks>
/// The stderr drain still logs each plink line as it arrives, so these tests look only at the
/// line each one pins, found by a fixed marker.
/// </remarks>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class PlinkTunnelRunnerFailureLogTests : IDisposable
{
    private const string Sentinel = "zqsentinel";
    private const string SentinelHost = "zqsentinel-remote.test";

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"heimdall-plink-failure-log-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly string _plinkStandIn = Path.Combine(
        Path.GetTempPath(), $"{Sentinel}-plink-{Guid.NewGuid():N}.exe");

    public PlinkTunnelRunnerFailureLogTests()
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
    public async Task ListenerOnEveryInterface_LogsNeitherTheBindHostNorThePort()
    {
        int port = GetAvailableLoopbackPort();

        await StartAsync(TcpListenerOwnership.ListeningBeyondBindAddress, "no cause here", port);

        string line = SingleLineContaining("bound to every interface");
        AssertNoIdentifyingValue(line, port);
        Assert.DoesNotContain("127.0.0.1", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PortNotOpenedByPlink_LogsTheFailureCode_NotThePlinkPathHostOrPort()
    {
        int port = GetAvailableLoopbackPort();

        await StartAsync(TcpListenerOwnership.NothingListening, "no cause here", port);

        string line = SingleLineContaining("did not open its forwarded port");
        Assert.Contains("failure code", line, StringComparison.Ordinal);
        AssertNoIdentifyingValue(line, port);
    }

    [Fact]
    public async Task PlinkExitedEarlyWithACause_LogsTheFailureCode_NotThePlinkStderrLine()
    {
        int port = GetAvailableLoopbackPort();

        PlinkTunnelResult result = await StartAsync(
            TcpListenerOwnership.NothingListening, $"Access denied for {Sentinel}\r\n", port);

        Assert.False(result.Success);
        string line = SingleLineContaining("before opening the tunnel");
        Assert.Contains("failure code", line, StringComparison.Ordinal);
        AssertNoIdentifyingValue(line, port);
    }

    [Fact]
    public async Task StderrDrainFault_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        int port = GetAvailableLoopbackPort();
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
            new FixedOwnershipProbe(TcpListenerOwnership.NothingListening),
            _ => new ExitedPlinkProcess(new StreamReader(new FaultingStream($"read failed for {Sentinel}"))));

        await runner.StartAsync(
            _plinkStandIn,
            "gw.test", 22, "ops", null, null,
            SentinelHost, 22, port, "SHA256:test");

        string line = SingleLineContaining("stderr drain:");
        Assert.Contains("IOException", line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertNoIdentifyingValue(string line, int port)
    {
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($":{port}", line, StringComparison.Ordinal);
        Assert.DoesNotContain($" {port}", line, StringComparison.Ordinal);
    }

    private async Task<PlinkTunnelResult> StartAsync(TcpListenerOwnership ownership, string stderr, int localPort)
    {
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
            new FixedOwnershipProbe(ownership),
            _ => new ExitedPlinkProcess(stderr));

        return await runner.StartAsync(
            _plinkStandIn,
            "gw.test", 22, "ops", null, null,
            SentinelHost, 22, localPort, "SHA256:test");
    }

    private string SingleLineContaining(string marker)
    {
        FileLogger.Flush();
        string path = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        string[] lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return Assert.Single(lines, line => line.Contains(marker, StringComparison.Ordinal));
    }

    private static int GetAvailableLoopbackPort()
    {
        System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class FixedOwnershipProbe(TcpListenerOwnership ownership) : ITcpListenerOwnershipProbe
    {
        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId) => ownership;
    }

    private sealed class FaultingStream(string message) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException(message);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => throw new IOException(message);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ExitedPlinkProcess(StreamReader standardError) : IPlinkProcess
    {
        private static int _nextProcessId = 40000;
        private readonly StreamReader _standardError = standardError;

        public ExitedPlinkProcess(string stderr)
            : this(new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(stderr))))
        {
        }

        public event EventHandler? Exited;

        public int Id { get; } = Interlocked.Increment(ref _nextProcessId);

        public bool HasExited { get; private set; }

        public int ExitCode => 1;

        public StreamReader StandardError => _standardError;

        public bool Start()
        {
            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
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
