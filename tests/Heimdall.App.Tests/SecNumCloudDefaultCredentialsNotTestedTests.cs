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
using Xunit.Abstractions;

namespace Heimdall.App.Tests;

/// <summary>Runs the loopback-port tests of the ACC-01 check one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SecNumCloudLoopbackPortsCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "SecNumCloud loopback ports";
}

/// <summary>
/// ACC-01 never passes a service it could not test: an unreachable, refused or silent service
/// is reported as not tested (Warning), never as a credential that was checked and refused.
/// </summary>
/// <remarks>
/// The audit runs end to end against listeners on a loopback address that nothing else uses
/// (127.0.0.2). Each listener answers the discovery probe (so the service is found open), then
/// either stops listening (every later connection is refused) or answers like a web server. A
/// test returns early, with an output line naming the port, when a port of the audit already
/// answers on that address or cannot be bound. No credential is ever sent to a real service.
/// </remarks>
[Collection(SecNumCloudLoopbackPortsCollection.Name)]
public sealed class SecNumCloudDefaultCredentialsNotTestedTests
{
    private const int SshPort = 22;
    private const int PlainHttpPort = 8080;
    private const int TlsHttpPort = 9443;
    private const string Target = "127.0.0.2";
    private const int ProbeTimeoutMs = 500;
    private const string ConnectFailedEvidence = "credentials not tested, the connection could not be made";

    private const string FailOne = "1 service accepts default credentials.";
    private const string NotTestedOne =
        "1 service could not be tested (unreachable or no usable answer): no credential was checked there.";

    private static readonly int[] AuditedPorts = [SshPort, 80, 443, PlainHttpPort, 8443, TlsHttpPort];

    private readonly ITestOutputHelper _output;

    public SecNumCloudDefaultCredentialsNotTestedTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task AnUnreachableSshPort_IsAWarning_NotAPass()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? ssh = Start(SshPort, LoopbackService.AnswerTheProbeThenStop);
        if (ssh is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {SshPort}: {ConnectFailedEvidence}", evidence.Detail);
    }

    [Fact]
    public async Task AnUnreachableHttpPort_IsAWarning_NotAPass()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? http = Start(PlainHttpPort, LoopbackService.AnswerTheProbeThenStop);
        if (http is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {PlainHttpPort}: {ConnectFailedEvidence}", evidence.Detail);
    }

    [Fact]
    public async Task OneRefusedService_BesideOneThatWasNotTested_IsAWarning()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? refusing = Start(PlainHttpPort, p => LoopbackService.AnswerLikeAWebServer(p, "401 Unauthorized"));
        if (refusing is null) return;
        using LoopbackService? unreachable = Start(TlsHttpPort, LoopbackService.AnswerTheProbeThenStop);
        if (unreachable is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {TlsHttpPort}: {ConnectFailedEvidence}", evidence.Detail);
    }

    [Fact]
    public async Task AnAcceptedService_IsAFail_AndNamesTheServiceThatWasNotTested()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? accepting = Start(PlainHttpPort, LoopbackService.AnswerLikeABasicAuthServer);
        if (accepting is null) return;
        using LoopbackService? unreachable = Start(TlsHttpPort, LoopbackService.AnswerTheProbeThenStop);
        if (unreachable is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Fail, check.Status);
        Assert.Equal($"{FailOne} {NotTestedOne}", check.Summary);
        Assert.Contains(check.Evidence, e => e.Detail.Contains($"Port {PlainHttpPort}: HTTP Basic Auth succeeded", StringComparison.Ordinal));
        Assert.Contains(check.Evidence, e => e.Detail == $"Port {TlsHttpPort}: {ConnectFailedEvidence}");
    }

    [Fact]
    public async Task ASshFailureBeforeAnyCredential_StopsThePairLoopOfThatPort()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? ssh = Start(SshPort, LoopbackService.CountAndCloseEveryConnection);
        if (ssh is null) return;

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
        if (!TargetIsFree()) return;
        using LoopbackService? ssh = Start(SshPort, LoopbackService.AnswerTheProbeThenStop);
        if (ssh is null) return;
        using LoopbackService? http = Start(PlainHttpPort, LoopbackService.AnswerTheProbeThenStop);
        if (http is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(2, check.Evidence.Count);
        foreach (AuditEvidence evidence in check.Evidence)
        {
            Assert.EndsWith(ConnectFailedEvidence, evidence.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Refused", evidence.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SocketException", evidence.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(Target, evidence.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AReplyThatIsNotHttp_IsAWarning_NotAPass()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? web = Start(PlainHttpPort, p => LoopbackService.AnswerWithText(p, "SSH-2.0-OpenSSH_9.0\r\n"));
        if (web is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {PlainHttpPort}: credentials not tested, the service did not answer as expected", evidence.Detail);
    }

    [Fact]
    public async Task AnEmptyHttpReply_IsAWarning_NotAPass()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? web = Start(PlainHttpPort, LoopbackService.ReadTheRequestThenCloseSilently);
        if (web is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(NotTestedOne, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        // The HTTP check is the Default Credential Scanner's: a close without a reply says nothing
        // about the credential, worded as a reply that is not the service's.
        Assert.Equal($"Port {PlainHttpPort}: credentials not tested, the service did not answer as expected", evidence.Detail);
    }

    [Fact]
    public async Task AnOpenPage_IsNotADefaultCredential()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? web = Start(PlainHttpPort, p => LoopbackService.AnswerLikeAWebServer(p, "200 OK"));
        if (web is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal("No service asks for a credential: 1 web port answers without authentication.", check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal($"Port {PlainHttpPort}: credentials not tested, the service does not require authentication", evidence.Detail);
    }

    [Fact]
    public async Task AServiceThatRefusesTheCredential_IsAPass()
    {
        if (!TargetIsFree()) return;
        using LoopbackService? web = Start(PlainHttpPort, p => LoopbackService.AnswerLikeAWebServer(p, "401 Unauthorized"));
        if (web is null) return;

        AuditCheck check = await RunAcc01Async();

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Equal("No default credentials accepted across 1 service.", check.Summary);
        Assert.Empty(check.Evidence);
    }

    /// <summary>
    /// False, after saying why in the test output, when a port of the audit already answers on
    /// the target address: the audit would test a service that is not the test's.
    /// </summary>
    private bool TargetIsFree()
    {
        foreach (int port in AuditedPorts)
        {
            try
            {
                using var probe = new TcpClient();
                if (probe.ConnectAsync(Target, port).Wait(ProbeTimeoutMs) && probe.Connected)
                {
                    _output.WriteLine($"Skipped: port {port} already answers on {Target}.");
                    return false;
                }
            }
            catch (Exception)
            {
                // Refused or unreachable: the port is free.
            }
        }

        return true;
    }

    /// <summary>The listener, or null after saying in the test output which port could not be bound.</summary>
    private LoopbackService? Start(int port, Func<int, LoopbackService> create)
    {
        try
        {
            return create(port);
        }
        catch (SocketException ex)
        {
            _output.WriteLine($"Skipped: port {port} cannot be bound on {Target} ({ex.SocketErrorCode}).");
            return null;
        }
    }

    private static async Task<AuditCheck> RunAcc01Async()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var engine = new SecNumCloudAuditEngine(localizer.GetString, localizer);
        var scope = new AuditScope([Target], Subnet: null, GatewayId: null);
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
        private readonly Func<string, string>? _replyTo;
        private int _connections;

        private LoopbackService(int port, bool stopAfterTheProbe, string? reply)
            : this(port, stopAfterTheProbe, reply is null ? null : _ => reply)
        {
        }

        private LoopbackService(int port, bool stopAfterTheProbe, Func<string, string>? replyTo)
        {
            _stopAfterTheProbe = stopAfterTheProbe;
            _replyTo = replyTo;
            _listener = new TcpListener(IPAddress.Parse(Target), port);
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        /// <summary>How many connections the listener accepted, the discovery probe included.</summary>
        public int Connections => Volatile.Read(ref _connections);

        /// <summary>Found open by discovery, then refusing every connection.</summary>
        public static LoopbackService AnswerTheProbeThenStop(int port) => new(port, stopAfterTheProbe: true, reply: null);

        /// <summary>Found open by discovery, then answering each request with the given status.</summary>
        public static LoopbackService AnswerLikeAWebServer(int port, string status) =>
            AnswerWithText(port, $"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        /// <summary>
        /// Found open by discovery, then answering 401 to a request without an Authorization header
        /// and 200 to one with it, like a page behind HTTP Basic authentication.
        /// </summary>
        public static LoopbackService AnswerLikeABasicAuthServer(int port) => new(
            port,
            stopAfterTheProbe: false,
            replyTo: request => request.Contains("Authorization: Basic ", StringComparison.Ordinal)
                ? "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : "HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        /// <summary>Found open by discovery, then answering each request with the given text as is.</summary>
        public static LoopbackService AnswerWithText(int port, string text) => new(port, stopAfterTheProbe: false, text);

        /// <summary>Found open by discovery, then reading each request and closing without a reply.</summary>
        public static LoopbackService ReadTheRequestThenCloseSilently(int port) => new(port, stopAfterTheProbe: false, reply: string.Empty);

        /// <summary>Accepting and closing at once, counting each connection.</summary>
        public static LoopbackService CountAndCloseEveryConnection(int port) => new(port, stopAfterTheProbe: false, reply: null);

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
                    if (number > 1 && _replyTo is not null)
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
                int read = await stream.ReadAsync(buffer, _stop.Token);
                string reply = _replyTo!(Encoding.ASCII.GetString(buffer, 0, read));
                if (reply.Length > 0)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), _stop.Token);
                }
            }
            catch (Exception)
            {
                // The audit closed first; nothing to answer.
            }
        }
    }
}
