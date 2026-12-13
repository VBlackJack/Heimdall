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
using System.Text;
using Heimdall.Core.Discovery;

namespace Heimdall.Core.Tests;

public sealed class UdpProbeEngineSsdpFetchTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);
    private const int FetchTimeoutMs = 2000;
    private const int RequestBufferSize = 1024;
    private const string OtherSenderAddress = "192.0.2.10";
    private const string SampleFriendlyName = "Lab Router";

    [Fact]
    public async Task FetchRootDescAsync_DifferentSender_ReturnsExistingWithoutConnecting()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var existing = new SsdpInfo("InternetGatewayDevice", null, null, null, "Test/1.0");

            var result = await UdpProbeEngine.FetchRootDescAsync(
                $"http://127.0.0.1:{port}/rootDesc.xml",
                IPAddress.Parse(OtherSenderAddress),
                existing,
                FetchTimeoutMs,
                CancellationToken.None).WaitAsync(TestTimeout);

            Assert.Same(existing, result);
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData("https://127.0.0.1:{0}/rootDesc.xml")]
    [InlineData("http://localhost:{0}/rootDesc.xml")]
    [InlineData("/relative/rootDesc.xml")]
    public async Task FetchRootDescAsync_DisallowedSchemeOrNonLiteralHost_ReturnsExistingWithoutConnecting(string urlTemplate)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string locationUrl = string.Format(System.Globalization.CultureInfo.InvariantCulture, urlTemplate, port);
            var existing = new SsdpInfo("InternetGatewayDevice", null, null, null, "Test/1.0");

            var result = await UdpProbeEngine.FetchRootDescAsync(
                locationUrl,
                IPAddress.Loopback,
                existing,
                FetchTimeoutMs,
                CancellationToken.None).WaitAsync(TestTimeout);

            Assert.Same(existing, result);
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task FetchRootDescAsync_MatchingLoopbackSender_ParsesFriendlyName()
    {
        await AssertMatchingSenderParsesFriendlyNameAsync(IPAddress.Loopback);
    }

    [Fact]
    public async Task FetchRootDescAsync_Ipv4MappedSenderMatchesLoopbackLocation_ParsesFriendlyName()
    {
        await AssertMatchingSenderParsesFriendlyNameAsync(IPAddress.Loopback.MapToIPv6());
    }

    private static async Task AssertMatchingSenderParsesFriendlyNameAsync(IPAddress sender)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var existing = new SsdpInfo("InternetGatewayDevice", null, null, null, "Test/1.0");
            Task serverTask = ServeRootDescOnceAsync(listener);

            var result = await UdpProbeEngine.FetchRootDescAsync(
                $"http://127.0.0.1:{port}/rootDesc.xml",
                sender,
                existing,
                FetchTimeoutMs,
                CancellationToken.None).WaitAsync(TestTimeout);

            await serverTask.WaitAsync(TestTimeout);

            Assert.NotNull(result);
            Assert.Equal(SampleFriendlyName, result!.FriendlyName);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task ServeRootDescOnceAsync(TcpListener listener)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync().WaitAsync(TestTimeout);
        using NetworkStream stream = client.GetStream();
        var requestBuffer = new byte[RequestBufferSize];
        _ = await stream.ReadAsync(requestBuffer).AsTask().WaitAsync(TestTimeout);

        string body = $"<?xml version=\"1.0\"?><root><device><friendlyName>{SampleFriendlyName}</friendlyName></device></root>";
        string httpResponse =
            "HTTP/1.0 200 OK\r\n" +
            "Content-Type: text/xml\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n" +
            "\r\n" +
            body;
        byte[] responseBytes = Encoding.UTF8.GetBytes(httpResponse);
        await stream.WriteAsync(responseBytes).AsTask().WaitAsync(TestTimeout);
        await stream.FlushAsync().WaitAsync(TestTimeout);
    }
}
