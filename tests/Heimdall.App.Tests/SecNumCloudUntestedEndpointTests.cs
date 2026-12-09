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
using System.Security.Authentication;
using System.Text;
using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The SecNumCloud audit reports what it could not reach or read as not tested, never as passed.
/// </summary>
/// <remarks>
/// Without a localizer the engine returns the keys, so the assertions name the keys. The network
/// probes are replaced by the engine's test seams, so no check depends on a real connection.
/// </remarks>
public sealed class SecNumCloudUntestedEndpointTests
{
    private const string HostNotReachedKey = "AuditEvidenceHostNotReached";
    private const string EndpointNotReadKey = "AuditEvidenceEndpointNotRead";
    private const string NoTargetReachedKey = "AuditSummaryNoTargetReached";
    private const string NoHostFoundKey = "AuditSummaryNoHostFound";
    private const string NoneReadOneKey = "AuditSummaryNoneReadOne";
    private const string NoneReadKey = "AuditSummaryNoneRead";
    private const string PartlyReadOneKey = "AuditSummaryPartlyReadOne";
    private const string PartlyReadKey = "AuditSummaryPartlyRead";
    private const string Net01PartlyOneKey = "AuditCheckNet01SummaryPartlyOne";

    private const int HttpsPort = 443;
    private const int SshPort = 22;
    private const int SmbPort = 445;
    private const int MySqlPort = 3306;
    private const int ListenerBacklog = 1;
    private const int RequestBufferBytes = 1024;
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);
    private const string ReachedIp = "10.0.0.1";
    private const string OtherReachedIp = "10.0.0.3";
    private const string UnreachedIp = "10.0.0.2";

    // ── D1: unreached targets ─────────────────────────────────────────

    [Fact]
    public async Task Net01_WithOneUnreachedTarget_WarnsAndListsIt()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();
        List<HostScanResult> hosts = [Host(ReachedIp, [Open(MySqlPort, "mysql")]), Unreached(UnreachedIp)];

        await engine.RunNetworkChecksAsync(chapter, hosts, snapshot: null, CancellationToken.None);

        AuditCheck net01 = chapter.Checks[0];
        Assert.Equal(AuditStatus.Warning, net01.Status);
        Assert.Equal(Net01PartlyOneKey, net01.Summary);
        AuditEvidence notReached = Assert.Single(net01.Evidence, e => e.Host == UnreachedIp);
        Assert.Equal(HostNotReachedKey, notReached.Detail);
    }

    [Fact]
    public async Task Net01_WithOneUnreachedTarget_CountsOnlyTheReachedHosts()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        var engine = new SecNumCloudAuditEngine(localizer.GetString, localizer);
        var chapter = engine.BuildNetworkChapter();
        List<HostScanResult> hosts = [Host(ReachedIp, [Open(MySqlPort, "mysql")]), Unreached(UnreachedIp)];

        await engine.RunNetworkChecksAsync(chapter, hosts, snapshot: null, CancellationToken.None);

        Assert.Equal(
            "Inventoried 1 open port across 1 host. 1 target was not reached from this computer: not tested.",
            chapter.Checks[0].Summary);
        Assert.Equal(
            "No answer obtained from this computer on any probed port: not tested",
            chapter.Checks[0].Evidence.Single(e => e.Host == UnreachedIp).Detail);
    }

    [Fact]
    public async Task Net01_WithEveryTargetReached_Passes()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();

        await engine.RunNetworkChecksAsync(
            chapter, [Host(ReachedIp, [Open(MySqlPort, "mysql")])], snapshot: null, CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, chapter.Checks[0].Status);
        Assert.DoesNotContain(chapter.Checks[0].Evidence, e => e.Detail == HostNotReachedKey);
    }

    // ── D2: no reached host ───────────────────────────────────────────

    [Fact]
    public async Task EveryTargetUnreached_SkipsTheNetworkChecksWithTheTargetText()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();

        await engine.RunNetworkChecksAsync(
            chapter, [Unreached(ReachedIp), Unreached(UnreachedIp)], snapshot: null, CancellationToken.None);

        AuditCheck[] skipped = [chapter.Checks[0], chapter.Checks[1], chapter.Checks[3]];
        Assert.All(skipped, check =>
        {
            Assert.Equal(AuditStatus.Skipped, check.Status);
            Assert.Equal(NoTargetReachedKey, check.Summary);
        });
        Assert.Equal(2, chapter.Checks[0].Evidence.Count(e => e.Detail == HostNotReachedKey));
    }

    [Fact]
    public async Task SubnetScanWithNoHost_SkipsTheNetworkChecksWithTheSubnetText()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();

        await engine.RunNetworkChecksAsync(chapter, [], Snapshot(), CancellationToken.None);

        AuditCheck[] skipped = [chapter.Checks[0], chapter.Checks[1], chapter.Checks[3]];
        Assert.All(skipped, check =>
        {
            Assert.Equal(AuditStatus.Skipped, check.Status);
            Assert.Equal(NoHostFoundKey, check.Summary);
        });
    }

    [Fact]
    public async Task Net02AndNet04_IgnoreTheUnreachedTargets()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();
        List<HostScanResult> hosts = [Host(ReachedIp, []), Unreached("10.0.1.1")];

        await engine.RunNetworkChecksAsync(chapter, hosts, snapshot: null, CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, chapter.Checks[1].Status);
        // One reached subnet only: the unreached target must not count as a second segment.
        Assert.Equal(AuditStatus.Warning, chapter.Checks[3].Status);
    }

    [Theory]
    [InlineData(false, NoTargetReachedKey)]
    [InlineData(true, NoHostFoundKey)]
    public void ServiceInventory_WithNoHost_IsSkipped(bool subnetMode, string expectedSummary)
    {
        var engine = new SecNumCloudAuditEngine();
        var check = new AuditCheck { Id = "OPS-04", Name = "inventory", SecNumCloudClause = "12.1" };

        engine.BuildServiceInventory(check, [], subnetMode ? Snapshot() : null);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(expectedSummary, check.Summary);
    }

    // ── D3: NET-03 ────────────────────────────────────────────────────

    [Fact]
    public async Task Net03_WhenTheFetchFails_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine
        {
            HttpHeadersProbe = (_, _, _, _) => throw new IOException("refused"),
        };
        AuditCheck check = NewCheck("NET-03");

        await engine.CheckHttpSecurityHeadersAsync(check, [Host(ReachedIp, [Open(HttpsPort, "https")])], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Equal(EndpointNotReadKey, evidence.Detail);
        Assert.Equal(ReachedIp, evidence.Host);
    }

    [Fact]
    public async Task Net03_WithOneReadAndOneUnread_WarnsWhenNoFinding()
    {
        var engine = new SecNumCloudAuditEngine
        {
            HttpHeadersProbe = (host, _, _, _) => host == ReachedIp
                ? Task.FromResult(AllRequiredHeaders())
                : throw new IOException("refused"),
        };
        AuditCheck check = NewCheck("NET-03");
        List<HostScanResult> hosts =
        [
            Host(ReachedIp, [Open(HttpsPort, "https")]),
            Host(OtherReachedIp, [Open(HttpsPort, "https")]),
        ];

        await engine.CheckHttpSecurityHeadersAsync(check, hosts, CancellationToken.None);

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(PartlyReadOneKey, check.Summary);
    }

    [Fact]
    public async Task FetchHttpHeaders_WithANonHttpReply_Throws()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(ListenerBacklog);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerOnceAsync(listener, "SSH-2.0-not-http\r\n\r\n");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SecNumCloudAuditEngine.FetchHttpHeadersAsync(
                IPAddress.Loopback.ToString(), port, useTls: false, CancellationToken.None, new NeverFiringTimeProvider())
                .WaitAsync(HangGuard));
        await server.WaitAsync(HangGuard);
    }

    [Fact]
    public async Task FetchHttpHeaders_WithAnHttpReply_ReturnsTheHeaders()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(ListenerBacklog);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerOnceAsync(listener, "HTTP/1.1 200 OK\r\nServer: test\r\n\r\n");

        Dictionary<string, string> headers = await SecNumCloudAuditEngine.FetchHttpHeadersAsync(
            IPAddress.Loopback.ToString(), port, useTls: false, CancellationToken.None, new NeverFiringTimeProvider())
            .WaitAsync(HangGuard);

        Assert.Equal("test", headers["Server"]);
        await server.WaitAsync(HangGuard);
    }

    [Fact]
    public async Task FetchHttpHeaders_WithAClosedConnection_Throws()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(ListenerBacklog);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerOnceAsync(listener, string.Empty);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SecNumCloudAuditEngine.FetchHttpHeadersAsync(
                IPAddress.Loopback.ToString(), port, useTls: false, CancellationToken.None, new NeverFiringTimeProvider())
                .WaitAsync(HangGuard));
        await server.WaitAsync(HangGuard);
    }

    // ── D3: CRY-01 and CRY-02 ─────────────────────────────────────────

    [Fact]
    public async Task Cry01_WhenNoProtocolHandshakes_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine { TlsProtocolProbe = (_, _, _, _) => Task.FromResult(false) };
        AuditCheck check = NewCheck("CRY-01");

        await engine.CheckTlsProtocolVersionsAsync(check, [Host(ReachedIp, [Open(HttpsPort, "https")])], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
        Assert.Equal(EndpointNotReadKey, Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry01_WhenOnlyAStrongProtocolHandshakes_IsNotUnread()
    {
        var engine = new SecNumCloudAuditEngine
        {
            TlsProtocolProbe = (_, _, protocol, _) => Task.FromResult(protocol == SslProtocols.Tls13),
        };
        AuditCheck check = NewCheck("CRY-01");

        await engine.CheckTlsProtocolVersionsAsync(check, [Host(ReachedIp, [Open(HttpsPort, "https")])], CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Empty(check.Evidence);
    }

    [Fact]
    public async Task Cry02_ATls13OnlyServer_IsCheckedWithNoFinding()
    {
        var engine = new SecNumCloudAuditEngine
        {
            TlsProtocolProbe = (_, _, protocol, _) => Task.FromResult(protocol == SslProtocols.Tls13),
            CipherProbe = (_, _, _) => Task.FromResult<string?>(null),
        };
        List<HostScanResult> hosts = [Host(ReachedIp, [Open(HttpsPort, "https")])];
        await engine.CheckTlsProtocolVersionsAsync(NewCheck("CRY-01"), hosts, CancellationToken.None);
        AuditCheck check = NewCheck("CRY-02");

        await engine.CheckWeakCiphersAsync(check, hosts, CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Empty(check.Evidence);
    }

    [Fact]
    public async Task Cry02_WithNoCipherAndNoTls13Handshake_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine
        {
            TlsProtocolProbe = (_, _, _, _) => Task.FromResult(false),
            CipherProbe = (_, _, _) => Task.FromResult<string?>(null),
        };
        List<HostScanResult> hosts = [Host(ReachedIp, [Open(HttpsPort, "https")])];
        await engine.CheckTlsProtocolVersionsAsync(NewCheck("CRY-01"), hosts, CancellationToken.None);
        AuditCheck check = NewCheck("CRY-02");

        await engine.CheckWeakCiphersAsync(check, hosts, CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
        Assert.Equal(EndpointNotReadKey, Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry02_ATls12AndTls13ServerWhoseCipherCannotBeRead_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine
        {
            TlsProtocolProbe = (_, _, protocol, _) =>
                Task.FromResult(protocol is SslProtocols.Tls12 or SslProtocols.Tls13),
            CipherProbe = (_, _, _) => Task.FromResult<string?>(null),
        };
        List<HostScanResult> hosts = [Host(ReachedIp, [Open(HttpsPort, "https")])];
        await engine.CheckTlsProtocolVersionsAsync(NewCheck("CRY-01"), hosts, CancellationToken.None);
        AuditCheck check = NewCheck("CRY-02");

        await engine.CheckWeakCiphersAsync(check, hosts, CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
    }

    [Fact]
    public async Task Cry02_WhenTheProtocolCheckDidNotRun_NoCipherIsUnread()
    {
        var engine = new SecNumCloudAuditEngine { CipherProbe = (_, _, _) => Task.FromResult<string?>(null) };
        AuditCheck check = NewCheck("CRY-02");

        await engine.CheckWeakCiphersAsync(check, [Host(ReachedIp, [Open(HttpsPort, "https")])], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
    }

    // ── D3: CRY-04 and ACC-02 ─────────────────────────────────────────

    [Fact]
    public async Task Cry04_WithoutTheServerOffer_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine { SshAlgorithmsProbe = (_, _, _) => Task.FromResult<SshKexInitSnapshot?>(null) };
        AuditCheck check = NewCheck("CRY-04");

        await engine.CheckSshKeyStrengthAsync(check, [Host(ReachedIp, [Open(SshPort, "ssh")])], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
        Assert.Equal(EndpointNotReadKey, Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry04_WithOneReadAndOneUnread_WarnsWhenNoFinding()
    {
        var engine = new SecNumCloudAuditEngine
        {
            SshAlgorithmsProbe = (host, port, _) => Task.FromResult(host == ReachedIp ? Ed25519Only(host, port) : null),
        };
        AuditCheck check = NewCheck("CRY-04");
        List<HostScanResult> hosts =
        [
            Host(ReachedIp, [Open(SshPort, "ssh")]),
            Host(OtherReachedIp, [Open(SshPort, "ssh")]),
        ];

        await engine.CheckSshKeyStrengthAsync(check, hosts, CancellationToken.None);

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(PartlyReadOneKey, check.Summary);
    }

    [Fact]
    public async Task Acc02_WithoutSmbInfo_IsSkippedAsNotRead()
    {
        var engine = new SecNumCloudAuditEngine { SmbProbe = (_, _, _) => Task.FromResult<SmbNegotiateInfo?>(null) };
        AuditCheck check = NewCheck("ACC-02");

        await engine.CheckSmbSigningAsync(check, [Host(ReachedIp, [Open(SmbPort, "smb")])], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(NoneReadOneKey, check.Summary);
        Assert.Equal(EndpointNotReadKey, Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task UnreadEndpoints_ArePluralWorded_WhenSeveral()
    {
        var engine = new SecNumCloudAuditEngine { SmbProbe = (_, _, _) => Task.FromResult<SmbNegotiateInfo?>(null) };
        AuditCheck check = NewCheck("ACC-02");
        List<HostScanResult> hosts =
        [
            Host(ReachedIp, [Open(SmbPort, "smb")]),
            Host(OtherReachedIp, [Open(SmbPort, "smb")]),
        ];

        await engine.CheckSmbSigningAsync(check, hosts, CancellationToken.None);

        Assert.Equal(NoneReadKey, check.Summary);
        Assert.Equal(2, check.Evidence.Count);
    }

    [Fact]
    public async Task PartlyRead_WithSeveralUnread_UsesThePluralKey()
    {
        var engine = new SecNumCloudAuditEngine
        {
            SshAlgorithmsProbe = (host, port, _) => Task.FromResult(host == ReachedIp ? Ed25519Only(host, port) : null),
        };
        AuditCheck check = NewCheck("CRY-04");
        List<HostScanResult> hosts =
        [
            Host(ReachedIp, [Open(SshPort, "ssh")]),
            Host(OtherReachedIp, [Open(SshPort, "ssh")]),
            Host(UnreachedIp, [Open(SshPort, "ssh")]),
        ];

        await engine.CheckSshKeyStrengthAsync(check, hosts, CancellationToken.None);

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal(PartlyReadKey, check.Summary);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static async Task AnswerOnceAsync(TcpListener listener, string reply)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        // Read the whole request before closing: closing on unread bytes sends a reset, which the
        // client would see as a broken connection instead of the reply under test.
        var request = new List<byte>();
        var buffer = new byte[RequestBufferBytes];
        while (!Encoding.ASCII.GetString([.. request]).Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            int read = await stream.ReadAsync(buffer);
            if (read == 0)
            {
                break;
            }

            request.AddRange(buffer.AsSpan(0, read).ToArray());
        }
        if (reply.Length > 0)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
        }
    }

    private static Dictionary<string, string> AllRequiredHeaders() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Strict-Transport-Security"] = "max-age=1",
        ["Content-Security-Policy"] = "default-src 'none'",
        ["X-Frame-Options"] = "DENY",
        ["X-Content-Type-Options"] = "nosniff",
    };

    private static SshKexInitSnapshot? Ed25519Only(string host, int port) =>
        new(host, port, "SSH-2.0-OpenSSH_9.6", [], ["ssh-ed25519"], [], [], [], [], [], []);

    private static AuditCheck NewCheck(string id) => new() { Id = id, Name = id, SecNumCloudClause = "0" };

    private static NetworkScanSnapshot Snapshot() => new(
        "id",
        DateTime.UtcNow,
        new ScanProfile("10.0.0.0/24", ScanDepth.Quick, null, 1, 1, false, false),
        null,
        TimeSpan.Zero,
        [],
        null);

    private static HostScanResult Host(string ip, List<ServiceResult> services) =>
        new(ip, null, true, 1, services, null, []);

    private static HostScanResult Unreached(string ip) =>
        new(ip, null, false, 0, [], null, []);

    private static ServiceResult Open(int port, string name) =>
        new(port, true, name, null, null, 1);

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
