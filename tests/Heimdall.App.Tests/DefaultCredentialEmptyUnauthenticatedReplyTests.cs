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
using System.Reflection;
using System.Text;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// An unauthenticated reply that is empty or only whitespace says nothing about the port, so it
/// is not kept as the port's answer: the next pair asks the port again, and a real default
/// credential later on the same port is still tested.
/// </summary>
public class DefaultCredentialEmptyUnauthenticatedReplyTests
{
    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    public async Task AnUnauthenticatedRequestClosedWithoutAnAnswer_IsNotKept_SoTheNextPairAsksTheSamePortAgain(string probeReply)
    {
        using var server = new NormalCloseServer(probeReply, closingConnection: 2);
        DefaultCredentialScanner scanner = CredentialScanTestScanner.Create();

        CredTestResultDto first = await scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "admin", CancellationToken.None);
        CredTestResultDto second = await scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "HTTP", "admin", "password", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, first.Status);
        Assert.Equal(CredTestStatus.Default, second.Status);

        // Two credentialed requests and two probes: the empty answer was not kept.
        Assert.Equal(4, server.Connections);
    }

    [Fact]
    public async Task AnEmptyReplyFromAGatewayProbe_IsNotKept_SoTheNextPairSendsASecondProbe()
    {
        // The gateway probe returns the trimmed output of its exchange, empty when nc printed
        // nothing; a live gateway is needed to run it, so the shared confirmation is driven here.
        DefaultCredentialScanner scanner = CredentialScanTestScanner.Create();
        var replies = new Queue<string>(["", "HTTP/1.1 401 Unauthorized"]);
        int probes = 0;
        Func<CancellationToken, Task<string?>> probe = _ =>
        {
            probes++;
            return Task.FromResult<string?>(replies.Dequeue());
        };

        CredCheckResult first = await ConfirmAsync(scanner, probe);
        CredCheckResult second = await ConfirmAsync(scanner, probe);

        Assert.Equal(CredCheckOutcome.NotTested, first.Outcome);
        Assert.Equal(CredCheckNotTestedReason.UnexpectedReply, first.Reason);
        Assert.False(first.StopsPort);
        Assert.Equal(CredCheckOutcome.Accepted, second.Outcome);
        Assert.Equal(2, probes);
    }

    private static Task<CredCheckResult> ConfirmAsync(
        DefaultCredentialScanner scanner,
        Func<CancellationToken, Task<string?>> probe)
    {
        MethodInfo method = typeof(DefaultCredentialScanner).GetMethod(
            "ConfirmAuthenticationRequiredAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Task<CredCheckResult>)method.Invoke(
            scanner,
            [CredentialScanTestScanner.Loopback, 80, CredCheckResult.Accepted, probe, CancellationToken.None])!;
    }

    /// <summary>
    /// A loopback HTTP server: a request with a Basic credential gets 200, one without gets 401,
    /// except on one connection that reads the request and then closes normally (no linger, a FIN)
    /// after writing <c>closingReply</c>, which is no bytes at all when it is empty.
    /// </summary>
    private sealed class NormalCloseServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _run;
        private readonly string _closingReply;
        private readonly int _closingConnection;
        private int _connections;

        public NormalCloseServer(string closingReply, int closingConnection)
        {
            _closingReply = closingReply;
            _closingConnection = closingConnection;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _run = RunAsync();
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

        private async Task RunAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    int number = Interlocked.Increment(ref _connections);
                    _ = Task.Run(() => ServeAsync(client, number));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The listener was stopped.
            }
        }

        private async Task ServeAsync(TcpClient client, int number)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    var buffer = new byte[2048];
                    int read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                    string request = Encoding.ASCII.GetString(buffer, 0, read);
                    string reply;
                    if (number == _closingConnection)
                    {
                        reply = _closingReply;
                    }
                    else if (request.Contains("Authorization: Basic", StringComparison.Ordinal))
                    {
                        reply = "HTTP/1.1 200 OK\r\n\r\n";
                    }
                    else
                    {
                        reply = "HTTP/1.1 401 Unauthorized\r\n\r\n";
                    }

                    if (reply.Length > 0)
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
                {
                    // The test is over, or the client went away.
                }
            }
        }
    }
}
