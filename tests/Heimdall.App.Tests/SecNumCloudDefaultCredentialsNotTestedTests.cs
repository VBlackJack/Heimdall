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
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// ACC-01 never passes a service it could not test: an unreachable, refused or silent service
/// is reported as not tested (Warning), never as a credential that was checked and refused.
/// </summary>
/// <remarks>
/// The audit runs end to end against loopback listeners. Each listener answers the discovery
/// probe (so the service is found open), then either stops listening (every later connection is
/// refused) or answers like a web server. No credential is ever sent to a real service.
/// </remarks>
public sealed class SecNumCloudDefaultCredentialsNotTestedTests
{
    private const int SshPort = 22;
    private const int PlainHttpPort = 8080;
    private const int TlsHttpPort = 9443;
    private const string Loopback = "127.0.0.1";
    private const string ConnectFailedEvidence = "credentials not tested, the connection could not be made";

    private const string FailOne = "1 service accepts default credentials.";
    private const string NotTestedOne =
        "1 service could not be tested (unreachable or no usable answer): no credential was checked there.";

    [Fact]
    public async Task AnUnreachableSshPort_IsAWarning_NotAPass()
    {
        using var ssh = LoopbackService.AnswerTheProbeThenStop(SshPort);

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {SshPort}: {ConnectFailedEvidence}", evidence.Detail);
    }

    [Fact]
    public async Task AnUnreachableHttpPort_IsAWarning_NotAPass()
    {
        using var http = LoopbackService.AnswerTheProbeThenStop(PlainHttpPort);

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {PlainHttpPort}: {ConnectFailedEvidence}", evidence.Detail);
    }

    [Fact]
    public async Task OneRefusedService_BesideOneThatWasNotTested_IsAWarning()
    {
        using var refusing = LoopbackService.AnswerLikeAWebServer(PlainHttpPort, "401 Unauthorized");
        using var unreachable = LoopbackService.AnswerTheProbeThenStop(TlsHttpPort);

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {TlsHttpPort}: {ConnectFailedEvidence}", evidence.Detail);
    }

    [Fact]
    public async Task AnAcceptedService_IsAFail_AndNamesTheServiceThatWasNotTested()
    {
        using var accepting = LoopbackService.AnswerLikeAWebServer(PlainHttpPort, "200 OK");
        using var unreachable = LoopbackService.AnswerTheProbeThenStop(TlsHttpPort);

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Fail, check.Status);
        Assert.Equal($"{FailOne} {NotTestedOne}", check.Summary);
        Assert.Contains(check.Evidence, e => e.Detail.Contains($"Port {PlainHttpPort}: HTTP Basic Auth succeeded", StringComparison.Ordinal));
        Assert.Contains(check.Evidence, e => e.Detail == $"Port {TlsHttpPort}: {ConnectFailedEvidence}");
    }

    [Fact]
    public async Task ASshFailureBeforeAnyCredential_StopsThePairLoopOfThatPort()
    {
        using var ssh = LoopbackService.CountAndCloseEveryConnection(SshPort);

        AuditCheck check = await RunAcc01Async();

        // One connection for the discovery probe, one for the first credential pair: the other
        // pairs would fail the same way and are not attempted.
        Assert.Equal(2, ssh.Connections);
        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Single(check.Evidence);
    }

    [Fact]
    public async Task TheEvidence_NeverCarriesTheFailureText()
    {
        using var ssh = LoopbackService.AnswerTheProbeThenStop(SshPort);
        using var http = LoopbackService.AnswerTheProbeThenStop(PlainHttpPort);

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(2, check.Evidence.Count);
        foreach (AuditEvidence evidence in check.Evidence)
        {
            Assert.EndsWith(ConnectFailedEvidence, evidence.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Refused", evidence.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SocketException", evidence.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(Loopback, evidence.Detail, StringComparison.Ordinal);
        }
    }

    private static async Task<AuditCheck> RunAcc01Async()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var engine = new SecNumCloudAuditEngine(localizer.GetString, localizer);
        var scope = new AuditScope([Loopback], Subnet: null, GatewayId: null);
        var options = new AuditOptions(
            AuditDepth.Standard,
            CheckNetwork: false,
            CheckCrypto: false,
            CheckAccess: true,
            CheckOperations: false);

        AuditReport report = await engine.RunAuditAsync(scope, options, CancellationToken.None);

        return report.Chapters.Single().Checks[0];
    }

    /// <summary>A loopback listener with the behaviour of one of the services the audit finds.</summary>
    private sealed class LoopbackService : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly bool _stopAfterTheProbe;
        private readonly string? _status;
        private int _connections;

        private LoopbackService(int port, bool stopAfterTheProbe, string? status)
        {
            _stopAfterTheProbe = stopAfterTheProbe;
            _status = status;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        /// <summary>How many connections the listener accepted, the discovery probe included.</summary>
        public int Connections => Volatile.Read(ref _connections);

        /// <summary>Found open by discovery, then refusing every connection.</summary>
        public static LoopbackService AnswerTheProbeThenStop(int port) => new(port, stopAfterTheProbe: true, status: null);

        /// <summary>Found open by discovery, then answering each request with the given status.</summary>
        public static LoopbackService AnswerLikeAWebServer(int port, string status) => new(port, stopAfterTheProbe: false, status);

        /// <summary>Accepting and closing at once, counting each connection.</summary>
        public static LoopbackService CountAndCloseEveryConnection(int port) => new(port, stopAfterTheProbe: false, status: null);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _stop.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception)
                {
                    return;
                }

                int number = Interlocked.Increment(ref _connections);
                using (client)
                {
                    // The first connection is the discovery probe: it only has to find the port open.
                    if (number > 1 && _status is not null)
                    {
                        await AnswerAsync(client);
                    }
                }

                if (_stopAfterTheProbe && number == 1)
                {
                    _listener.Stop();
                    return;
                }
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            try
            {
                var buffer = new byte[1024];
                NetworkStream stream = client.GetStream();
                _ = await stream.ReadAsync(buffer, _stop.Token);
                byte[] reply = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {_status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(reply, _stop.Token);
            }
            catch (Exception)
            {
                // The audit closed first; nothing to answer.
            }
        }
    }
}
