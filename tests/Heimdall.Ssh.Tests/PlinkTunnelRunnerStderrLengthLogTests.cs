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
/// The plink stderr lines are untrusted text: the log records that a line arrived and how long it
/// was, never the line itself.
/// </summary>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class PlinkTunnelRunnerStderrLengthLogTests : IDisposable
{
    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"heimdall-plink-length-log-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public PlinkTunnelRunnerStderrLengthLogTests()
    {
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public async Task StartAsync_StderrLine_IsLoggedAsALengthOnly()
    {
        string plinkStandIn = Path.GetTempFileName();
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
            new NothingListeningProbe(),
            _ => new ExitedPlinkProcess("Access denied\r\n"));

        try
        {
            await runner.StartAsync(
                plinkStandIn,
                "gw.test", 22, "ops", null, null,
                "remote.test", 22, GetAvailableLoopbackPort(), "SHA256:test");

            FileLogger.Flush();
            string log = File.ReadAllText(Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log")));
            string logged = Assert.Single(
                log.Split(Environment.NewLine),
                l => l.Contains("Plink stderr line received (port ", StringComparison.Ordinal));

            Assert.EndsWith(", 13 chars)", logged, StringComparison.Ordinal);
            Assert.DoesNotContain("Access denied", log, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(plinkStandIn);
        }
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

    private sealed class NothingListeningProbe : ITcpListenerOwnershipProbe
    {
        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId) =>
            TcpListenerOwnership.NothingListening;
    }

    private sealed class ExitedPlinkProcess(string stderr) : IPlinkProcess
    {
        private static int _nextProcessId = 30000;
        private readonly StreamReader _standardError = new(new MemoryStream(Encoding.UTF8.GetBytes(stderr)));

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
