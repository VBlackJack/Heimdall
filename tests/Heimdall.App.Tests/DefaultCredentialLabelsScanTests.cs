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
using System.Net;
using System.Net.Sockets;
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A label never claims more than was tested: a server that asks for a password the scanner does
/// not send is not a refusal, an HTTP port that answers without authentication is not an accepted
/// credential, a closed SNMP port is not tested, and a running scan is not yet a verdict.
/// </summary>
public class DefaultCredentialLabelsScanTests
{
    private const int PostgresAuthenticationLength = 8;
    private static readonly TimeSpan PollLimit = TimeSpan.FromSeconds(20);

    /// <summary>A scanner whose details print the key and the arguments each text takes.</summary>
    private static DefaultCredentialScanner NewScanner(SshGatewayDto? gateway = null)
        => new(gateway, hostKeyTrust: null, localize: key =>
            key is DefaultCredentialScanner.PasswordNotSentDetailKey
                ? key + "|{0}"
                : key + "|{0}|{1}")
        {
            VncExchangeTimeoutMs = CredentialScanTestScanner.VncExchangeTimeoutMs,
        };

    private static Task<CredTestResultDto> Test(DefaultCredentialScanner scanner, int port, string service)
        => scanner.TestCredentialAsync(CredentialScanTestScanner.Loopback, port, service, "root", "root", CancellationToken.None);

    // ── PostgreSQL ──────────────────────────────────────────────────

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    public async Task APostgresThatAsksForAPassword_IsNotTested_NeverAChangedCredential(int code)
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            byte[] request = [(byte)'R', 0, 0, 0, PostgresAuthenticationLength, 0, 0, 0, (byte)code];
            await stream.WriteAsync(request, ct);
        });

        CredTestResultDto result = await Test(NewScanner(), server.Port, "PostgreSQL");

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|PostgreSQL", result.ErrorDetail);
    }

    // ── VNC ─────────────────────────────────────────────────────────

    [Fact]
    public async Task AVncServerThatRequiresAuthentication_IsNotTested_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "RFB 003.008\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(new byte[] { 1, 2 }, ct);
        });

        CredTestResultDto result = await Test(NewScanner(), server.Port, "VNC");

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|VNC", result.ErrorDetail);
    }

    [Fact]
    public async Task AVncServerThatRequiresAuthentication_IsAskedOnce_WholeScanThrough()
    {
        using var server = new CountingTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "RFB 003.008\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(new byte[] { 1, 2 }, ct);
        });
        var vm = NewViewModel(DefaultPorts.Vnc, "VNC", server.Port, NewScanner());

        await vm.ScanCommand.ExecuteAsync(null);

        CredTestResultDto row = Assert.Single(vm.ScanResults);
        Assert.Equal(CredTestStatus.NotSupported, row.Status);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|VNC", row.ErrorDetail);
        Assert.Equal(1, server.Connections);
    }

    // ── HTTP ────────────────────────────────────────────────────────

    [Fact]
    public async Task AnHttpServerThatAnswers200ToEverything_IsNotTested_AndStopsThePort()
    {
        using var server = new CountingTcpServer(AnswerHttp(request => "HTTP/1.1 200 OK"));

        CredTestResultDto result = await Test(NewScanner(), server.Port, "HTTP");

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(
            DefaultCredentialScanner.NoAuthenticationRequiredDetailKey + "|HTTP|" + server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            result.ErrorDetail);
    }

    [Fact]
    public async Task AnHttpServerThatAnswers200ToEverything_GivesOneRow_WholeScanThrough()
    {
        using var server = new CountingTcpServer(AnswerHttp(request => "HTTP/1.1 200 OK"));
        var vm = NewViewModel(DefaultPorts.HttpStd, "HTTP", server.Port, NewScanner());

        await vm.ScanCommand.ExecuteAsync(null);

        CredTestResultDto row = Assert.Single(vm.ScanResults);
        Assert.Equal(CredTestStatus.NotSupported, row.Status);
        Assert.NotEqual(CredTestStatus.Default, row.Status);
        Assert.StartsWith(DefaultCredentialScanner.NoAuthenticationRequiredDetailKey, row.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnHttpServerThatAsksForAuthentication_AndAcceptsTheRightBasicHeader_IsStillADefaultCredential()
    {
        // admin:admin is "YWRtaW46YWRtaW4=": the probe must not hide a real finding.
        using var server = new CountingTcpServer(AnswerHttp(request =>
            request.Contains("Authorization: Basic YWRtaW46YWRtaW4=", StringComparison.Ordinal)
                ? "HTTP/1.1 200 OK"
                : "HTTP/1.1 401 Unauthorized"));

        CredTestResultDto result = await CredentialScanTestScanner.Create().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);

        Assert.Equal(CredTestStatus.Default, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task TheUnauthenticatedAnswer_IsKeptPerPort_ForTheScannersLife()
    {
        using var server = new CountingTcpServer(AnswerHttp(request =>
            request.Contains("Authorization: Basic", StringComparison.Ordinal)
                ? "HTTP/1.1 200 OK"
                : "HTTP/1.1 401 Unauthorized"));
        DefaultCredentialScanner scanner = CredentialScanTestScanner.Create();

        CredTestResultDto first = await scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);
        CredTestResultDto second = await scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "password", CancellationToken.None);

        Assert.Equal(CredTestStatus.Default, first.Status);
        Assert.Equal(CredTestStatus.Default, second.Status);

        // Two credentialed requests and one probe: the second pair does not ask the port again.
        Assert.Equal(3, server.Connections);
    }

    // ── SNMP ────────────────────────────────────────────────────────

    [Fact]
    public async Task AClosedUdpPort_IsSkippedByTheSnmpAutoDetect()
    {
        // A bound socket that is then closed leaves a loopback UDP port that answers with an ICMP unreachable.
        int closedPort;
        using (var bound = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            closedPort = ((IPEndPoint)bound.Client.LocalEndPoint!).Port;
        }

        bool open = await DefaultCredentialScanner.ProbeSnmpPortAsync(CredentialScanTestScanner.Loopback, closedPort, CancellationToken.None);

        Assert.False(open);
    }

    [Fact]
    public async Task AUdpPortThatAnswers_IsTestedByTheSnmpAutoDetect()
    {
        using var agent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)agent.Client.LocalEndPoint!).Port;
        using var stop = new CancellationTokenSource();
        Task answering = Task.Run(async () =>
        {
            UdpReceiveResult received = await agent.ReceiveAsync(stop.Token);
            await agent.SendAsync(received.Buffer, received.RemoteEndPoint, stop.Token);
        });

        bool open = await DefaultCredentialScanner.ProbeSnmpPortAsync(CredentialScanTestScanner.Loopback, port, CancellationToken.None);
        await stop.CancelAsync();

        Assert.True(open);
        await answering;
    }

    [Fact]
    public async Task AUdpPortThatStaysSilent_IsTestedByTheSnmpAutoDetect()
    {
        // Silence is what an agent that ignores an unknown community looks like: the community checks decide.
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;

        bool open = await DefaultCredentialScanner.ProbeSnmpPortAsync(CredentialScanTestScanner.Loopback, port, CancellationToken.None);

        Assert.True(open);
    }

    [Fact]
    public async Task ThroughAGateway_TheSnmpPortIsNeverProbed_AndIsAlwaysTested()
    {
        // The gateway points at a closed port: any attempt to reach it would fail.
        using var closed = new ClosedLoopbackPort();
        var gateway = new SshGatewayDto { Name = "gw", Host = CredentialScanTestScanner.Loopback, Port = closed.Port, User = "me" };
        using var scanner = new GatewayScannerLease(NewScanner(gateway));

        bool open = await scanner.Scanner.ProbePortAsync("10.0.0.1", DefaultPorts.Snmp, CancellationToken.None);

        Assert.True(open);
    }

    // ── Summary while a scan runs ───────────────────────────────────

    [Fact]
    public async Task WhileAScanRuns_TheSummaryNeverSaysTheServicesAppearSecured_ThenItDoes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var scanner = new GatedScanner(async (port, service, user, pass, ct) =>
        {
            if (Interlocked.Increment(ref calls) > 1)
            {
                await gate.Task.WaitAsync(ct);
            }

            return new CredTestResultDto { Service = service, Port = port, Username = user, Password = pass, Status = CredTestStatus.Changed };
        });
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = false;

        Task scan = vm.ScanCommand.ExecuteAsync(null);
        DateTime limit = DateTime.UtcNow + PollLimit;
        while (vm.SummaryText.Length == 0 && DateTime.UtcNow < limit)
        {
            await Task.Delay(10);
        }

        string interim = vm.SummaryText;
        gate.SetResult();
        await scan;

        Assert.NotEmpty(interim);
        Assert.NotEqual("ToolDefCredNoDefaults", interim);
        Assert.Equal("ToolDefCredNoDefaultsYet", interim);
        Assert.Equal("ToolDefCredNoDefaults", vm.SummaryText);
    }

    [Fact]
    public async Task AScanThatIsStopped_NeverSaysTheServicesAppearSecured()
    {
        var calls = 0;
        var scanner = new GatedScanner(async (port, service, user, pass, ct) =>
        {
            if (Interlocked.Increment(ref calls) > 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new CredTestResultDto { Service = service, Port = port, Username = user, Password = pass, Status = CredTestStatus.Changed };
        });
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = false;

        Task scan = vm.ScanCommand.ExecuteAsync(null);
        DateTime limit = DateTime.UtcNow + PollLimit;
        while (vm.SummaryText.Length == 0 && DateTime.UtcNow < limit)
        {
            await Task.Delay(10);
        }

        vm.CancelCommand.Execute(null);
        await scan;

        Assert.NotEqual("ToolDefCredNoDefaults", vm.SummaryText);
        Assert.Equal("ToolDefCredNoDefaultsYet", vm.SummaryText);
    }

    // ── Helpers ─────────────────────────────────────────────────────

    /// <summary>
    /// A view model whose only detected service is <paramref name="service"/> on the catalogue
    /// <paramref name="cataloguePort"/>, which the real scanner reaches on <paramref name="realPort"/>.
    /// </summary>
    private static DefaultCredentialViewModel NewViewModel(int cataloguePort, string service, int realPort, DefaultCredentialScanner real)
    {
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(new RedirectingScanner(cataloguePort, service, realPort, real));
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = CredentialScanTestScanner.Loopback;
        vm.AutoDetect = true;
        return vm;
    }

    /// <summary>A server script that answers every request with the status line the chooser returns for it.</summary>
    private static Func<NetworkStream, CancellationToken, Task> AnswerHttp(Func<string, string> statusFor)
        => async (stream, ct) =>
        {
            var buffer = new byte[2048];
            int read = await stream.ReadAsync(buffer, ct);
            string request = Encoding.ASCII.GetString(buffer, 0, read);
            await ScriptedTcpServer.WriteAsync(stream, statusFor(request) + "\r\n\r\n", ct);
        };

    /// <summary>A loopback server that accepts every client in turn, runs a script on each, and counts them.</summary>
    private sealed class CountingTcpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _run;
        private int _connections;

        public CountingTcpServer(Func<NetworkStream, CancellationToken, Task> script)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _run = RunAsync(script);
        }

        public int Port { get; }

        public int Connections => Volatile.Read(ref _connections);

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                _run.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // The loop ends with the listener.
            }

            _cts.Dispose();
        }

        private async Task RunAsync(Func<NetworkStream, CancellationToken, Task> script)
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _connections);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            try
                            {
                                await script(client.GetStream(), _cts.Token).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
                            {
                                // The test is over, or the client went away.
                            }
                        }
                    });
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The listener was stopped.
            }
        }
    }

    /// <summary>Reports one catalogue port as open and sends its checks to a loopback server's real port.</summary>
    private sealed class RedirectingScanner(int cataloguePort, string service, int realPort, DefaultCredentialScanner real) : ICredentialScanner
    {
        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct) => Task.FromResult(port == cataloguePort);

        public async Task<CredTestResultDto> TestCredentialAsync(string host, int port, string svc, string user, string pass, CancellationToken ct)
        {
            CredTestResultDto result = await real.TestCredentialAsync(host, realPort, svc, user, pass, ct);
            return new CredTestResultDto
            {
                Service = service,
                Port = cataloguePort,
                Username = result.Username,
                Password = result.Password,
                Status = result.Status,
                ErrorDetail = result.ErrorDetail,
                ConnectionFailed = result.ConnectionFailed,
            };
        }

        public void Cleanup() => real.Cleanup();
    }

    private sealed class GatedScanner(Func<int, string, string, string, CancellationToken, Task<CredTestResultDto>> test) : ICredentialScanner
    {
        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct) => Task.FromResult(true);

        public Task<CredTestResultDto> TestCredentialAsync(string host, int port, string service, string user, string pass, CancellationToken ct)
            => test(port, service, user, pass, ct);

        public void Cleanup()
        {
        }
    }

    /// <summary>Cleans a gateway scanner up at the end of a test.</summary>
    private sealed class GatewayScannerLease(DefaultCredentialScanner scanner) : IDisposable
    {
        public DefaultCredentialScanner Scanner { get; } = scanner;

        public void Dispose() => Scanner.Cleanup();
    }
}
