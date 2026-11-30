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

using Heimdall.App.Services;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A service the scanner could not reach is not tested: it is an Error row that stops the port,
/// never a rejected credential. A real rejection stays a rejection.
/// </summary>
public class DefaultCredentialScannerConnectFailureTests
{
    private static readonly byte[] PostgresMd5Request =
        [(byte)'R', 0, 0, 0, 12, 0, 0, 0, 5, 1, 2, 3, 4];

    [Theory]
    [InlineData("SSH")]
    [InlineData("HTTP")]
    [InlineData("FTP")]
    [InlineData("Telnet")]
    [InlineData("PostgreSQL")]
    [InlineData("Redis")]
    [InlineData("VNC")]
    public async Task AClosedPort_IsNotTested_AndStopsThePort(string service)
    {
        using var closed = new ClosedLoopbackPort();
        DefaultCredentialScanner scanner = CredentialScanTestScanner.Create();

        CredTestResultDto result = await Test(scanner, closed.Port, service);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.False(result.HostKeyRefused);
        Assert.StartsWith(DefaultCredentialScanner.ConnectFailedDetailKey + "|" + service + "|", result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASshServerThatDropsAfterTheHostKey_IsNotTested_ButDoesNotStopThePort()
    {
        using var server = new FakeSshHostKeyServer();

        CredTestResultDto result = await CredentialScanTestScanner.Create().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "SSH", "root", "root", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.False(result.HostKeyRefused);
        Assert.Equal(server.Fingerprint, result.HostKeyFingerprint);
    }

    [Fact]
    public async Task AFtpLoginThatIsRefused_StaysAChangedCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "220 ready\r\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "331 password please\r\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "530 Login incorrect.\r\n", ct);
        });

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "FTP");

        Assert.Equal(CredTestStatus.Changed, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task ARedisThatAnswersNoAuth_StaysAChangedCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "-NOAUTH Authentication required.\r\n", ct);
        });

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "Redis");

        Assert.Equal(CredTestStatus.Changed, result.Status);
    }

    [Fact]
    public async Task AnHttp401_StaysAChangedCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "HTTP/1.1 401 Unauthorized\r\n\r\n", ct);
        });

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "HTTP");

        Assert.Equal(CredTestStatus.Changed, result.Status);
    }

    [Fact]
    public async Task AnHttp503_IsNotTested_AndDoesNotStopThePort()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await ScriptedTcpServer.WriteAsync(stream, "HTTP/1.1 503 Service Unavailable\r\n\r\n", ct);
        });

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "HTTP");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|HTTP", result.ErrorDetail);
    }

    [Fact]
    public async Task APostgresThatAsksForAPassword_StaysAChangedCredential()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(PostgresMd5Request, ct);
        });

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "PostgreSQL");

        Assert.Equal(CredTestStatus.Changed, result.Status);
    }

    [Fact]
    public async Task ARedisThatClosesWithoutAReply_IsNotTested_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer(ScriptedTcpServer.ReadSomeAsync);

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "Redis");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.UnexpectedReplyDetailKey + "|Redis", result.ErrorDetail);
    }

    [Fact]
    public async Task AnHttpServerThatClosesWithoutAReply_IsNotTested_AndDoesNotStopThePort()
    {
        using var server = new ScriptedTcpServer(ScriptedTcpServer.ReadSomeAsync);

        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), server.Port, "HTTP");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task ARow_ThatCouldNotBeTested_NeverReadsAsSecured_InTheSummary()
    {
        using var closed = new ClosedLoopbackPort();
        CredTestResultDto result = await Test(CredentialScanTestScanner.Create(), closed.Port, "Redis");

        string summary = DefaultCredentialEngine.BuildSummaryText([result]);

        Assert.StartsWith("ToolDefCredNoDefaultsRefused", summary, StringComparison.Ordinal);
        Assert.Contains("ToolDefCredSummaryErrorPortsOne", summary, StringComparison.Ordinal);
    }

    private static Task<CredTestResultDto> Test(DefaultCredentialScanner scanner, int port, string service)
        => scanner.TestCredentialAsync(CredentialScanTestScanner.Loopback, port, service, "root", "root", CancellationToken.None);
}
