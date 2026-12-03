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

using System.Text;
using Heimdall.App.Services;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// What a real exchange with a loopback server says about a credential: a reply that is not the
/// service's, an error that is not about the login, or negotiation bytes alone are never a refusal.
/// </summary>
public class DefaultCredentialScannerReplyClassificationTests
{
    private static readonly byte[] TelnetNegotiationOnly = [255, 253, 36];

    [Fact]
    public async Task AnFtpWithAMultiLineGreeting_ThatRefusesTheLogin_IsAChangedCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "220-Welcome\r\n", ct);
            await Task.Delay(200, ct);
            await ScriptedTcpServer.WriteAsync(stream, " second line of the banner\r\n220 ready\r\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "331 password please\r\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "530 Login incorrect.\r\n", ct);
        });

        CredTestResultDto result = await Test(server.Port, "FTP");

        Assert.Equal(CredTestStatus.Changed, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task AnFtpThatLogsInOnTheUserName_IsADefaultCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "220 ready\r\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "230 Anonymous access granted.\r\n", ct);
        });

        CredTestResultDto result = await Test(server.Port, "FTP");

        Assert.Equal(CredTestStatus.Default, result.Status);
    }

    [Fact]
    public async Task AnFtpThatGreetsWith421_IsNotTested_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer((stream, ct) =>
            ScriptedTcpServer.WriteAsync(stream, "421 Service not available, closing control connection.\r\n", ct));

        CredTestResultDto result = await Test(server.Port, "FTP");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|FTP", result.ErrorDetail);
    }

    [Fact]
    public async Task AnFtpReplyThatOutgrowsItsCap_IsNotTested_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            // A first line that opens a multi-line reply, then more than the cap and no final line.
            await ScriptedTcpServer.WriteAsync(stream, "220-" + new string('x', 6000) + "\r\n", ct);
            await Task.Delay(Timeout.Infinite, ct);
        });

        CredTestResultDto result = await Test(server.Port, "FTP");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|FTP", result.ErrorDetail);
    }

    [Fact]
    public async Task ARedisThatIsLoading_IsNotTested_NeverAChangedCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "-LOADING Redis is loading the dataset in memory\r\n", ct);
        });

        CredTestResultDto result = await Test(server.Port, "Redis");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|Redis", result.ErrorDetail);
    }

    [Fact]
    public async Task ARedisThatAnswersPong_IsADefaultCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "+PONG\r\n", ct);
        });

        CredTestResultDto result = await Test(server.Port, "Redis");

        Assert.Equal(CredTestStatus.Default, result.Status);
    }

    [Theory]
    [InlineData(5, CredTestStatus.NotSupported)]
    [InlineData(10, CredTestStatus.NotSupported)]
    [InlineData(0, CredTestStatus.Default)]
    public async Task APostgresAuthenticationRequest_IsClassifiedByItsCode(int code, CredTestStatus expected)
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(Authentication(code), ct);
        });

        CredTestResultDto result = await Test(server.Port, "PostgreSQL");

        Assert.Equal(expected, result.Status);
    }

    [Theory]
    [InlineData("28P01", CredTestStatus.Changed)]
    [InlineData("3D000", CredTestStatus.Error)]
    public async Task APostgresError_IsARefusalOnlyWhenItIsAboutTheLogin(string sqlState, CredTestStatus expected)
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(ErrorResponse(sqlState), ct);
        });

        CredTestResultDto result = await Test(server.Port, "PostgreSQL");

        Assert.Equal(expected, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task ATelnetThatAnswersWithNegotiationOnly_IsNotTested()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await stream.WriteAsync(TelnetNegotiationOnly, ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(TelnetNegotiationOnly, ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(TelnetNegotiationOnly, ct);
        });

        CredTestResultDto result = await Test(server.Port, "Telnet");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|Telnet", result.ErrorDetail);
    }

    [Fact]
    public async Task ATelnetThatShowsAPromptAfterTheNegotiation_IsADefaultCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await stream.WriteAsync(TelnetNegotiationOnly, ct);
            await ScriptedTcpServer.WriteAsync(stream, "login: ", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "Password: ", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            byte[] prompt = [.. TelnetNegotiationOnly, .. Encoding.ASCII.GetBytes("root@host:~# ")];
            await stream.WriteAsync(prompt, ct);
        });

        CredTestResultDto result = await Test(server.Port, "Telnet");

        Assert.Equal(CredTestStatus.Default, result.Status);
    }

    [Fact]
    public async Task AVncPortThatSendsNoBanner_IsNotTested_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer((stream, ct) =>
            ScriptedTcpServer.WriteAsync(stream, "HTTP/1.1 400 Bad Request\r\n\r\n", ct));

        CredTestResultDto result = await Test(server.Port, "VNC");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|VNC", result.ErrorDetail);
    }

    [Fact]
    public async Task AVncServerThatOffersNoSecurityType_IsNotTested()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "RFB 003.008\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            byte[] refusal = [0, 0, 0, 0, 7, .. Encoding.ASCII.GetBytes("refused")];
            await stream.WriteAsync(refusal, ct);
        });

        CredTestResultDto result = await Test(server.Port, "VNC");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|VNC", result.ErrorDetail);
    }

    private static Task<CredTestResultDto> Test(int port, string service)
        => CredentialScanTestScanner.Create().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, port, service, "root", "root", CancellationToken.None);

    private static byte[] Authentication(int code)
        => [(byte)'R', 0, 0, 0, 8, 0, 0, 0, (byte)code];

    private static byte[] ErrorResponse(string sqlState)
    {
        byte[] fields =
        [
            (byte)'S', .. Encoding.ASCII.GetBytes("FATAL"), 0,
            (byte)'C', .. Encoding.ASCII.GetBytes(sqlState), 0,
            0,
        ];
        int length = 4 + fields.Length;
        return [(byte)'E', (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length, .. fields];
    }
}
