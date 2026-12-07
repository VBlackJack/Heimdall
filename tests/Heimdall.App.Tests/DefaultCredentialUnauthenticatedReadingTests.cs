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
/// An HTTP success to a credential is a default credential only when the same port refuses a
/// request that carries none (401, 403, 407); any other answer says nothing and the row is not
/// tested. A VNC server whose security types offer neither "None" nor VNC authentication asks for
/// an authentication the scanner cannot answer: not tested, the password is never sent.
/// </summary>
public class DefaultCredentialUnauthenticatedReadingTests
{
    private static readonly byte[] Rfb38Banner = Encoding.ASCII.GetBytes("RFB 003.008\n");
    private static readonly byte[] Rfb33Banner = Encoding.ASCII.GetBytes("RFB 003.003\n");

    public static TheoryData<byte[], byte[]> VncTypesTheCheckCannotAnswer => new()
    {
        { Rfb38Banner, new byte[] { 1, 18 } },
        { Rfb38Banner, new byte[] { 1, 19 } },
        { Rfb33Banner, new byte[] { 0, 0, 0, 30 } },
    };

    // Far past the product's 5 s: the fake VNC server answers from a pool thread, and a busy test
    // host once held it back until the limit fired, which read as an error, not as the server's answer.
    private const int TestVncExchangeTimeoutMs = 60000;

    private static DefaultCredentialScanner NewScanner()
        => new(gateway: null, hostKeyTrust: null, localize: key =>
            key is DefaultCredentialScanner.PasswordNotSentDetailKey
                or DefaultCredentialScanner.UnexpectedReplyDetailKey
                ? key + "|{0}"
                : key + "|{0}|{1}")
        {
            VncExchangeTimeoutMs = TestVncExchangeTimeoutMs,
        };

    // ── HTTP ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("HTTP/1.1 401 Unauthorized")]
    [InlineData("HTTP/1.1 403 Forbidden")]
    [InlineData("HTTP/1.1 407 Proxy Authentication Required")]
    public async Task AnHttpPortThatRefusesARequestWithNoCredential_KeepsTheSuccessAsADefaultCredential(string unauthenticatedReply)
    {
        using var server = new LoopbackServer(HttpScript(unauthenticatedReply));

        CredTestResultDto result = await NewScanner().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);

        Assert.Equal(CredTestStatus.Default, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Theory]
    [InlineData("HTTP/1.1 302 Found\r\nLocation: /login")]
    [InlineData("HTTP/1.1 404 Not Found")]
    [InlineData("HTTP/1.1 500 Internal Server Error")]
    [InlineData("")]
    [InlineData("SSH-2.0-OpenSSH_9.6")]
    public async Task AnHttpPortThatDoesNotRefuseARequestWithNoCredential_IsNotTested_NeverADefaultCredential(string unauthenticatedReply)
    {
        using var server = new LoopbackServer(HttpScript(unauthenticatedReply));

        CredTestResultDto result = await NewScanner().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);

        Assert.NotEqual(CredTestStatus.Default, result.Status);
        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|HTTP", result.ErrorDetail);
    }

    [Fact]
    public async Task AnHttpPortWhoseUnauthenticatedRequestCouldNotBeMade_IsNotTested_NeverADefaultCredential()
    {
        // The credentialed request is answered 200; the next connection (the probe) is reset.
        using var server = new LoopbackServer(HttpScript("HTTP/1.1 401 Unauthorized"), resetConnection: n => n == 2);

        CredTestResultDto result = await NewScanner().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);

        Assert.NotEqual(CredTestStatus.Default, result.Status);
        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|HTTP", result.ErrorDetail);
    }

    [Fact]
    public async Task AFailedUnauthenticatedRequest_IsNotKept_SoTheNextPairAsksTheSamePortAgain()
    {
        using var server = new LoopbackServer(HttpScript("HTTP/1.1 401 Unauthorized"), resetConnection: n => n == 2);
        DefaultCredentialScanner scanner = NewScanner();

        CredTestResultDto first = await scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);
        CredTestResultDto second = await scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "password", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, first.Status);
        Assert.Equal(CredTestStatus.Default, second.Status);

        // Two credentialed requests and two probes: the failed probe was not kept.
        Assert.Equal(4, server.Connections);
    }

    // ── VNC ─────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(VncTypesTheCheckCannotAnswer))]
    public async Task AVncServerThatOffersNeitherNoneNorVncAuthentication_IsNotTested_AndStopsThePort(byte[] banner, byte[] types)
    {
        using var server = new LoopbackServer(VncScript(banner, types));

        CredTestResultDto result = await NewScanner().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "VNC", "root", "root", CancellationToken.None);

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|VNC", result.ErrorDetail);
    }

    [Theory]
    [MemberData(nameof(VncTypesTheCheckCannotAnswer))]
    public async Task AVncServerThatOffersNeitherNoneNorVncAuthentication_IsAskedOnce_WholeScanThrough(byte[] banner, byte[] types)
    {
        using var server = new LoopbackServer(VncScript(banner, types));
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(new RedirectingScanner(DefaultPorts.Vnc, "VNC", server.Port, NewScanner()));
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = CredentialScanTestScanner.Loopback;
        vm.AutoDetect = true;

        await vm.ScanCommand.ExecuteAsync(null);

        CredTestResultDto row = Assert.Single(vm.ScanResults);
        Assert.Equal(CredTestStatus.NotSupported, row.Status);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|VNC", row.ErrorDetail);
        Assert.Equal(1, server.Connections);
    }

    // ── Helpers ─────────────────────────────────────────────────────

    /// <summary>Answers 200 to a request that carries a Basic credential, and the given status line to one that does not.</summary>
    private static Func<NetworkStream, CancellationToken, Task> HttpScript(string unauthenticatedReply)
        => async (stream, ct) =>
        {
            var buffer = new byte[2048];
            int read = await stream.ReadAsync(buffer, ct);
            string request = Encoding.ASCII.GetString(buffer, 0, read);
            if (request.Contains("Authorization: Basic", StringComparison.Ordinal))
            {
                await ScriptedTcpServer.WriteAsync(stream, "HTTP/1.1 200 OK\r\n\r\n", ct);
            }
            else if (unauthenticatedReply.Length > 0)
            {
                await ScriptedTcpServer.WriteAsync(stream, unauthenticatedReply + "\r\n\r\n", ct);
            }
        };

    private static Func<NetworkStream, CancellationToken, Task> VncScript(byte[] banner, byte[] types)
        => async (stream, ct) =>
        {
            await stream.WriteAsync(banner, ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(types, ct);
        };

    /// <summary>A loopback server that accepts every client in turn, runs a script on each, and counts them.</summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _run;
        private int _connections;

        private readonly Func<int, bool>? _resetConnection;

        public LoopbackServer(Func<NetworkStream, CancellationToken, Task> script, Func<int, bool>? resetConnection = null)
        {
            _resetConnection = resetConnection;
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
                    int number = Interlocked.Increment(ref _connections);
                    if (_resetConnection?.Invoke(number) == true)
                    {
                        // A zero linger makes the close an RST: the client's read fails.
                        client.LingerState = new LingerOption(true, 0);
                        client.Dispose();
                        continue;
                    }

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
}
