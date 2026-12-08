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

using System.Net;
using System.Net.Sockets;
using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// CRY-02 offers only weak suites in a hand-built ClientHello and lists each one the server accepts,
/// so a server that accepts RC4 is found even when this computer would never offer RC4 itself.
/// </summary>
public sealed class SecNumCloudWeakCipherProbeTests
{
    private const ushort Rc4Sha = 0x0005;
    private const ushort TripleDesSha = 0x000A;
    private const int HttpsPort = 443;
    private const string ReachedIp = "10.0.0.1";

    [Fact]
    public async Task CipherProbe_ListsEveryWeakSuiteTheServerAccepts()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerInTurnAsync(listener, [ServerHello(Rc4Sha), ServerHello(TripleDesSha), Alert()]);
        var engine = new SecNumCloudAuditEngine();

        string? accepted = await engine.CipherProbe("127.0.0.1", port, CancellationToken.None);
        await server;

        Assert.Equal("TLS_RSA_WITH_RC4_128_SHA, TLS_RSA_WITH_3DES_EDE_CBC_SHA", accepted);
    }

    [Fact]
    public async Task CipherProbe_WhenTheServerRefusesTheWeakOffer_ReturnsEmpty()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerInTurnAsync(listener, [Alert()]);
        var engine = new SecNumCloudAuditEngine();

        string? accepted = await engine.CipherProbe("127.0.0.1", port, CancellationToken.None);
        await server;

        Assert.Equal(string.Empty, accepted);
    }

    [Fact]
    public async Task CipherProbe_WhenTheServerClosesAndWasNeverSeenSpeakingTls_IsUnread()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerInTurnAsync(listener, [[]]);
        var engine = new SecNumCloudAuditEngine();

        string? accepted = await engine.CipherProbe("127.0.0.1", port, CancellationToken.None);
        await server;

        Assert.Null(accepted);
    }

    [Fact]
    public async Task Cry02_WithAnAcceptedWeakSuite_FailsAndNamesIt()
    {
        var engine = new SecNumCloudAuditEngine
        {
            CipherProbe = (_, _, _) => Task.FromResult<string?>("TLS_RSA_WITH_RC4_128_SHA"),
        };
        var check = new AuditCheck { Id = "CRY-02", Name = "CRY-02", SecNumCloudClause = "0" };

        await engine.CheckWeakCiphersAsync(check, [Host(ReachedIp, HttpsPort)], CancellationToken.None);

        Assert.Equal(AuditStatus.Fail, check.Status);
        Assert.Equal("AuditEvidenceWeakCipher", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry02_WhenEveryWeakSuiteIsRefused_Passes()
    {
        var engine = new SecNumCloudAuditEngine { CipherProbe = (_, _, _) => Task.FromResult<string?>(string.Empty) };
        var check = new AuditCheck { Id = "CRY-02", Name = "CRY-02", SecNumCloudClause = "0" };

        await engine.CheckWeakCiphersAsync(check, [Host(ReachedIp, HttpsPort)], CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Empty(check.Evidence);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static async Task AnswerInTurnAsync(TcpListener listener, byte[][] replies)
    {
        foreach (byte[] reply in replies)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            var header = new byte[5];
            await stream.ReadExactlyAsync(header);
            var body = new byte[(header[3] << 8) | header[4]];
            await stream.ReadExactlyAsync(body);
            if (reply.Length > 0)
            {
                await stream.WriteAsync(reply);
            }

            client.Client.Shutdown(SocketShutdown.Send);
        }
    }

    private static byte[] Alert() => [21, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28];

    private static byte[] ServerHello(ushort suite)
    {
        var body = new List<byte> { 0x03, 0x03 };
        body.AddRange(new byte[32]);
        body.Add(0);
        body.Add((byte)(suite >> 8));
        body.Add((byte)suite);
        body.Add(0);

        var handshake = new List<byte> { 2, 0, (byte)(body.Count >> 8), (byte)body.Count };
        handshake.AddRange(body);
        var record = new List<byte> { 22, 0x03, 0x03, (byte)(handshake.Count >> 8), (byte)handshake.Count };
        record.AddRange(handshake);
        return [.. record];
    }

    private static HostScanResult Host(string ip, int port) =>
        new(ip, null, true, 1, [new ServiceResult(port, true, "https", null, null, 1)], null, []);
}
