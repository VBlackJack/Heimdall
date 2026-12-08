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
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests.Security;

/// <summary>
/// The hand-built ClientHello asks for a version or a suite whatever this computer's TLS stack allows,
/// and the first answer is read as accepted, refused, closed or unread.
/// </summary>
public sealed class TlsHelloProbeTests
{
    private const byte Handshake = 22;
    private const byte Alert = 21;
    private const ushort Rc4Sha = 0x0005;
    private const ushort AesSha = 0x002F;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void BuildClientHello_ForTls10_OffersThatVersionAndTheSuites()
    {
        byte[] hello = TlsHelloProbe.BuildClientHello(TlsHelloProbe.Tls10, [Rc4Sha, AesSha]);

        Assert.Equal(Handshake, hello[0]);
        Assert.Equal((int)TlsHelloProbe.Tls10, ReadUInt16(hello, 1));
        Assert.Equal(hello.Length - 5, ReadUInt16(hello, 3));
        Assert.Equal(1, hello[5]); // ClientHello
        Assert.Equal((int)TlsHelloProbe.Tls10, ReadUInt16(hello, 9));

        int suitesOffset = 9 + 2 + 32 + 1;
        int suitesLength = ReadUInt16(hello, suitesOffset);
        Assert.Equal(6, suitesLength); // the two suites and the renegotiation SCSV
        Assert.Equal(Rc4Sha, ReadUInt16(hello, suitesOffset + 2));
        Assert.Equal(AesSha, ReadUInt16(hello, suitesOffset + 4));
        Assert.Equal(0x00FF, ReadUInt16(hello, suitesOffset + 6));
    }

    [Fact]
    public void BuildClientHello_ForSsl30_HasNoExtension()
    {
        byte[] hello = TlsHelloProbe.BuildClientHello(TlsHelloProbe.Ssl30, [AesSha]);

        Assert.Equal((int)TlsHelloProbe.Ssl30, ReadUInt16(hello, 1));
        int suitesOffset = 9 + 2 + 32 + 1;
        int afterSuites = suitesOffset + 2 + ReadUInt16(hello, suitesOffset);
        // compression length and the null method end the hello
        Assert.Equal(afterSuites + 2, hello.Length);
    }

    [Fact]
    public void BuildClientHello_SendsAServerNameOnlyForADnsName()
    {
        byte[] withName = TlsHelloProbe.BuildClientHello(TlsHelloProbe.Tls12, [AesSha], "example.test");
        byte[] withoutName = TlsHelloProbe.BuildClientHello(TlsHelloProbe.Tls12, [AesSha]);

        Assert.True(Contains(withName, "example.test"u8.ToArray()));
        Assert.Equal(withName.Length - withoutName.Length, 9 + "example.test".Length);
    }

    [Fact]
    public void BuildClientHello_WithoutSuites_Throws()
    {
        Assert.Throws<ArgumentException>(() => TlsHelloProbe.BuildClientHello(TlsHelloProbe.Tls12, []));
    }

    [Fact]
    public void ParseServerReply_WithNoByte_IsClosed()
    {
        Assert.Equal(TlsHelloVerdict.Closed, TlsHelloProbe.ParseServerReply([], TlsHelloProbe.Tls10).Verdict);
    }

    [Fact]
    public void ParseServerReply_WithAnAlert_IsRefused()
    {
        byte[] alert = [Alert, 0x03, 0x01, 0x00, 0x02, 0x02, 0x46];

        Assert.Equal(TlsHelloVerdict.Refused, TlsHelloProbe.ParseServerReply(alert, TlsHelloProbe.Tls10).Verdict);
    }

    [Fact]
    public void ParseServerReply_WithAServerHelloForTheVersion_IsAcceptedWithItsSuite()
    {
        TlsHelloResult result = TlsHelloProbe.ParseServerReply(ServerHello(TlsHelloProbe.Tls10, Rc4Sha), TlsHelloProbe.Tls10);

        Assert.Equal(TlsHelloVerdict.Accepted, result.Verdict);
        Assert.Equal(TlsHelloProbe.Tls10, result.ServerVersion!.Value);
        Assert.Equal(Rc4Sha, result.CipherSuite!.Value);
    }

    [Fact]
    public void ParseServerReply_WithAnotherVersion_IsRefusedButNamesTheSuite()
    {
        TlsHelloResult result = TlsHelloProbe.ParseServerReply(ServerHello(TlsHelloProbe.Tls10, Rc4Sha), TlsHelloProbe.Tls12);

        Assert.Equal(TlsHelloVerdict.Refused, result.Verdict);
        Assert.Equal(TlsHelloProbe.Tls10, result.ServerVersion!.Value);
        Assert.Equal(Rc4Sha, result.CipherSuite!.Value);
    }

    [Fact]
    public void ParseServerReply_WithBytesThatAreNotTls_IsUnread()
    {
        byte[] http = "HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray();

        Assert.Equal(TlsHelloVerdict.Unread, TlsHelloProbe.ParseServerReply(http, TlsHelloProbe.Tls10).Verdict);
    }

    [Fact]
    public void ParseServerReply_WithATruncatedServerHello_IsUnread()
    {
        byte[] truncated = ServerHello(TlsHelloProbe.Tls10, Rc4Sha)[..20];

        Assert.Equal(TlsHelloVerdict.Unread, TlsHelloProbe.ParseServerReply(truncated, TlsHelloProbe.Tls10).Verdict);
    }

    [Fact]
    public async Task ProbeAsync_AgainstAServerThatAnswersAServerHello_IsAccepted()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerAsync(listener, ServerHello(TlsHelloProbe.Tls11, AesSha));

        TlsHelloResult result = await TlsHelloProbe.ProbeAsync(
            "127.0.0.1", port, TlsHelloProbe.Tls11, TlsHelloProbe.VersionProbeSuites, ProbeTimeout, CancellationToken.None);
        await server;

        Assert.Equal(TlsHelloVerdict.Accepted, result.Verdict);
        Assert.Equal(AesSha, result.CipherSuite!.Value);
    }

    [Fact]
    public async Task ProbeAsync_AgainstAServerThatClosesWithoutAByte_IsClosed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerAsync(listener, []);

        TlsHelloResult result = await TlsHelloProbe.ProbeAsync(
            "127.0.0.1", port, TlsHelloProbe.Tls10, TlsHelloProbe.VersionProbeSuites, ProbeTimeout, CancellationToken.None);
        await server;

        Assert.Equal(TlsHelloVerdict.Closed, result.Verdict);
    }

    [Fact]
    public async Task ProbeAsync_WhenNothingListens_IsUnread()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        TlsHelloResult result = await TlsHelloProbe.ProbeAsync(
            "127.0.0.1", port, TlsHelloProbe.Tls10, TlsHelloProbe.VersionProbeSuites, ProbeTimeout, CancellationToken.None);

        Assert.Equal(TlsHelloVerdict.Unread, result.Verdict);
    }

    [Fact]
    public void WeakSuites_AreAllNamedAfterAWeakFamily()
    {
        string[] families = ["RC4", "3DES", "DES_CBC", "DES40", "NULL", "EXPORT", "anon"];

        Assert.All(TlsHelloProbe.WeakSuites.Values, name =>
            Assert.Contains(families, family => name.Contains(family, StringComparison.Ordinal)));
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static async Task AnswerAsync(TcpListener listener, byte[] reply)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();

        // Read the record header and the whole ClientHello before answering, so the close is clean.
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

    private static byte[] ServerHello(ushort version, ushort suite)
    {
        var body = new List<byte>();
        body.Add((byte)(version >> 8));
        body.Add((byte)version);
        body.AddRange(new byte[32]); // random
        body.Add(0); // no session id
        body.Add((byte)(suite >> 8));
        body.Add((byte)suite);
        body.Add(0); // null compression

        var handshake = new List<byte> { 2, 0, (byte)(body.Count >> 8), (byte)body.Count };
        handshake.AddRange(body);

        var record = new List<byte> { Handshake, 0x03, 0x01, (byte)(handshake.Count >> 8), (byte)handshake.Count };
        record.AddRange(handshake);
        return [.. record];
    }

    private static int ReadUInt16(byte[] data, int offset) => (data[offset] << 8) | data[offset + 1];

    private static bool Contains(byte[] data, byte[] pattern) =>
        data.AsSpan().IndexOf(pattern) >= 0;
}
