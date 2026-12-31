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
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>A site that was never read is an error, never a grade.</summary>
public sealed class HttpHeaderFetchFailureTests
{
    private const int CurlTimeoutExit = 28;
    private const int CommandNotFoundExit = 127;
    private const int CurlTlsExit = 60;

    [Fact]
    public async Task DirectFetch_ServerClosesWithoutAReply_Throws()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task server = Task.Run(async () =>
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                var buffer = new byte[1024];
                _ = await client.GetStream().ReadAsync(buffer);
                client.Client.Shutdown(SocketShutdown.Send);
            });

            var failure = await Assert.ThrowsAsync<HttpHeaderFetchException>(
                () => new HttpHeaderService().FetchAsync(new Uri($"http://127.0.0.1:{port}/"), CancellationToken.None));

            Assert.Equal("ToolHttpHeadersErrorNoResponse", failure.MessageKey);
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData(0, "ToolHttpHeadersErrorNoResponse")]
    [InlineData(CurlTimeoutExit, "ToolHttpHeadersErrorTimeout")]
    [InlineData(CommandNotFoundExit, "ToolHttpHeadersErrorCurlMissing")]
    [InlineData(CurlTlsExit, "ToolHttpHeadersErrorCurlFailed")]
    public void GatewayFetch_WithoutAReply_NamesTheFailure(int exitStatus, string expectedKey)
    {
        var failure = Assert.Throws<HttpHeaderFetchException>(
            () => HttpHeaderService.ReadCurlResponse(exitStatus, string.Empty));

        Assert.Equal(expectedKey, failure.MessageKey);
    }

    [Fact]
    public void GatewayFetch_WithAStatusLine_IsParsed()
    {
        HttpResponseInfo response = HttpHeaderService.ReadCurlResponse(0, "HTTP/2 200\r\nX-Frame-Options: DENY");

        Assert.Equal(200, response.StatusCode);
    }

    [Fact]
    public void GatewayCommand_AcceptsAnyCertificate_AsTheDirectRouteDoes()
    {
        string command = HttpHeaderService.BuildCurlCommand(new Uri("https://intranet.example.com/"));

        Assert.StartsWith("curl -skI ", command, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModel_FetchFailure_ShowsTheErrorAndNoGrade()
    {
        var vm = new HttpHeaderAnalyzerViewModel(new FailingService()) { UrlInput = "https://example.com" };

        await vm.CheckCommand.ExecuteAsync(null);

        Assert.False(vm.HasResults);
        Assert.True(vm.ShowError);
        Assert.Equal("ToolHttpHeadersErrorNoResponse", vm.ErrorText);
    }

    [Fact]
    public async Task ViewModel_FailureArrivingAfterCancel_ShowsNoError()
    {
        var service = new LateFailingService();
        var vm = new HttpHeaderAnalyzerViewModel(service) { UrlInput = "https://example.com" };

        Task check = vm.CheckCommand.ExecuteAsync(null);
        vm.CancelCommand.Execute(null);
        service.Reply.SetException(new HttpHeaderFetchException("ToolHttpHeadersErrorTimeout"));
        await check.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(vm.ShowError);
        Assert.Equal(string.Empty, vm.ErrorText);
    }

    [Fact]
    public async Task ViewModel_DroppedSessionAfterCancel_ShowsNoError()
    {
        var service = new LateFailingService();
        var vm = new HttpHeaderAnalyzerViewModel(service) { UrlInput = "https://example.com" };

        Task check = vm.CheckCommand.ExecuteAsync(null);
        vm.CancelCommand.Execute(null);
        service.Reply.SetException(new Renci.SshNet.Common.SshConnectionException("dropped"));
        await check.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(vm.ShowError);
    }

    private sealed class LateFailingService : IHttpHeaderService
    {
        public TaskCompletionSource<HttpResponseInfo> Reply { get; } = new();

        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task<HttpResponseInfo> FetchAsync(Uri uri, CancellationToken ct) => Reply.Task;
    }

    private sealed class FailingService : IHttpHeaderService
    {
        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task<HttpResponseInfo> FetchAsync(Uri uri, CancellationToken ct)
            => Task.FromException<HttpResponseInfo>(
                new HttpHeaderFetchException("ToolHttpHeadersErrorNoResponse"));
    }
}
