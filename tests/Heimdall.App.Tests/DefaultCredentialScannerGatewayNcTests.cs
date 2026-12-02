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

using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The HTTP, FTP, Telnet and Redis checks through a gateway run nc there and read its exit status
/// first. The commands are pure strings; the wiring sits in methods that need a live gateway to
/// run, so it is read as statements.
/// </summary>
public class DefaultCredentialScannerGatewayNcTests
{
    [Fact]
    public void TheHttpCommand_SendsOneRequest_ReadsTheFirstLine_AndExitsWithNcsStatus()
    {
        string command = DefaultCredentialScanner.BuildGatewayHttpCommand("10.0.0.5", 80, "dTpw");

        Assert.Equal(
            "exec 3>&1; nrc=$( { { echo -e \"GET / HTTP/1.0\\r\\nHost: 10.0.0.5\\r\\nAuthorization: Basic dTpw\\r\\n\\r\\n\""
                + " | nc -w 5 '10.0.0.5' 80 2>/dev/null; echo $? >&4; } | head -1 >&3; } 4>&1 ); exit ${nrc:-1}",
            command);
    }

    [Fact]
    public void TheHttpCommandWithoutACredential_CarriesNoAuthorizationHeader()
    {
        string command = DefaultCredentialScanner.BuildGatewayHttpCommand("10.0.0.5", 80, null);

        Assert.Equal(
            "exec 3>&1; nrc=$( { { echo -e \"GET / HTTP/1.0\\r\\nHost: 10.0.0.5\\r\\n\\r\\n\""
                + " | nc -w 5 '10.0.0.5' 80 2>/dev/null; echo $? >&4; } | head -1 >&3; } 4>&1 ); exit ${nrc:-1}",
            command);
    }

    [Fact]
    public void TheTelnetCommand_ReadsTheReplyAsAHexDump_AndExitsWithNcsStatus()
    {
        string command = DefaultCredentialScanner.BuildGatewayTelnetCommand("10.0.0.5", 23, "root", "pw");

        Assert.Equal(
            "exec 3>&1; nrc=$( { { echo -e \"root\\npw\\n\" | nc -w 5 '10.0.0.5' 23 2>/dev/null; echo $? >&4; }"
                + " | od -An -tx1 -v >&3; } 4>&1 ); exit ${nrc:-1}",
            command);
    }

    [Fact]
    public void TheFtpCommand_PipesTheWholeLoginToNc_WithNothingAfterIt()
    {
        string command = DefaultCredentialScanner.BuildGatewayFtpCommand("10.0.0.5", 21, "root", "pw");

        Assert.Equal(
            "echo -e \"USER root\\r\\nPASS pw\\r\\nQUIT\\r\\n\" | nc -w 5 '10.0.0.5' 21 2>/dev/null",
            command);
    }

    [Fact]
    public void TheRedisCommand_SendsAPingAndNoCredential()
    {
        string command = DefaultCredentialScanner.BuildGatewayRedisCommand("10.0.0.5", 6379);

        Assert.Equal("echo PING | nc -w 5 '10.0.0.5' 6379 2>/dev/null", command);
    }

    [Fact]
    public void TheCredentialAndTheHost_StayOneArgumentEach()
    {
        string telnet = DefaultCredentialScanner.BuildGatewayTelnetCommand("h'; id; '", 23, "a\"b", "c$d");

        Assert.Equal(
            "exec 3>&1; nrc=$( { { echo -e \"a\\\"b\\nc\\$d\\n\" | nc -w 5 'h'\\''; id; '\\''' 23 2>/dev/null; echo $? >&4; }"
                + " | od -An -tx1 -v >&3; } 4>&1 ); exit ${nrc:-1}",
            telnet);
    }

    [Theory]
    [InlineData(443)]
    [InlineData(8443)]
    public async Task HttpsThroughAGateway_IsNotSupported_AndSaysWhy_WithoutReachingTheGateway(int port)
    {
        // The gateway port is closed: a check that tried to use it would end as an error row.
        using var closed = new ClosedLoopbackPort();
        var gateway = new SshGatewayDto { Host = CredentialScanTestScanner.Loopback, Port = closed.Port };
        var scanner = CredentialScanTestScanner.Create(gateway);

        CredTestResultDto result = await scanner.TestCredentialAsync(
            "10.0.0.5", port, "HTTP", "admin", "admin", CancellationToken.None);

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(
            DefaultCredentialScanner.GatewayTlsUnsupportedDetailKey + "|HTTP|" + port,
            result.ErrorDetail);
    }

    [Fact]
    public async Task HttpOnAPlainPortThroughAGateway_IsRunThroughIt()
    {
        using var closed = new ClosedLoopbackPort();
        var gateway = new SshGatewayDto { Host = CredentialScanTestScanner.Loopback, Port = closed.Port };
        var scanner = CredentialScanTestScanner.Create(gateway);

        CredTestResultDto result = await scanner.TestCredentialAsync(
            "10.0.0.5", 80, "HTTP", "admin", "admin", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.StartsWith(DefaultCredentialScanner.CheckFailedDetailKey + "|HTTP|", result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingNc_IsDescribedAsAGatewayToolThatIsMissing()
    {
        var scanner = new DefaultCredentialScanner(gateway: null, hostKeyTrust: null, localize: key => key + "|{0}");
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange("RC=127\n\n"),
            static _ => CredCheckResult.Accepted,
            connectFailureStopsPort: false);

        Assert.Equal(
            DefaultCredentialScanner.GatewayToolMissingDetailKey + "|HTTP",
            scanner.NotTestedDetail("HTTP", verdict));
    }

    [Fact]
    public void ALateGatewayCommand_SaysHowLongItWasGiven_NotTheDirectConnectTimeout()
    {
        var scanner = new DefaultCredentialScanner(
            gateway: null, hostKeyTrust: null, localize: key => key + "|{0}|{1}");
        CredCheckResult late = DefaultCredentialEngine.ClassifyTunnelExchange(
            TunnelExchange.TimedOut,
            static _ => CredCheckResult.Accepted,
            connectFailureStopsPort: false);
        CredCheckResult direct = CredCheckResult.NotTested(CredCheckNotTestedReason.TimedOut, null, stopsPort: true);

        Assert.Equal(DefaultCredentialScanner.TimedOutDetailKey + "|HTTP|8", scanner.NotTestedDetail("HTTP", late));
        Assert.Equal(DefaultCredentialScanner.TimedOutDetailKey + "|FTP|5", scanner.NotTestedDetail("FTP", direct));
    }

    [Fact]
    public void EveryNcCheckIsRunInsideTheTryOfTheCheck_SoAGatewayFailureIsReportedWithoutItsMessage()
    {
        string method = Flatten(Method("public async Task<CredTestResultDto> TestCredentialAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "try",
            Flatten("CredCheckResult? check = _tunnelClient is not null"
                + " && DefaultCredentialEngine.IsGatewayNcService(service)"
                + " ? await TestGatewayNcAsync(host, port, service, user, pass, ct).ConfigureAwait(false) : null;"));
    }

    [Fact]
    public void TheGatewayExchange_IsGivenNcsWaitPlusTheGrace_AndALateCommandIsNotAFailureOfTheChannel()
    {
        string method = Flatten(Method("private async Task<TunnelExchange> RunGatewayExchangeAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "try",
            Flatten("var output = await ExecuteTunnelCommandAsync("
                + "DefaultCredentialEngine.BuildTunnelExchangeScript(command), "
                + "DefaultCredentialEngine.GatewayExchangeTimeoutMs, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "returnDefaultCredentialEngine.ParseTunnelExchange(output);");
        SourceStatements.AssertStatementChain(
            method,
            Flatten("catch (Renci.SshNet.Common.SshOperationTimeoutException) when (!ct.IsCancellationRequested)"),
            "returnTunnelExchange.TimedOut;");
    }

    [Fact]
    public void OnlyRedisStopsThePortWhenNcCannotConnect()
    {
        SourceStatements.AssertStatementChain(
            Flatten(Method("private async Task<CredCheckResult> TestGatewayRedisAsync(")),
            Flatten("return await RunGatewayCheckAsync(BuildGatewayRedisCommand(host, port),"
                + " static output => string.IsNullOrWhiteSpace(output) ? EmptyReply(beforeCredential: false)"
                + " : DefaultCredentialEngine.ClassifyRedisReply(output, stopsPort: false),"
                + " connectFailureStopsPort: true, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            Flatten(Method("private async Task<CredCheckResult> TestGatewayFtpAsync(")),
            Flatten("return await RunGatewayCheckAsync(BuildGatewayFtpCommand(host, port, user, pass),"
                + " static output => string.IsNullOrWhiteSpace(output) ? EmptyReply(beforeCredential: false)"
                + " : DefaultCredentialEngine.ClassifyFtpTranscript(output, greetingStopsPort: false),"
                + " connectFailureStopsPort: false, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            Flatten(Method("private async Task<CredCheckResult> TestGatewayTelnetAsync(")),
            Flatten("return await RunGatewayCheckAsync(BuildGatewayTelnetCommand(host, port, user, pass),"
                + " static output => string.IsNullOrWhiteSpace(output) ? EmptyReply(beforeCredential: false)"
                + " : DefaultCredentialEngine.ClassifyTelnetHexDump(output),"
                + " connectFailureStopsPort: false, ct).ConfigureAwait(false);"));
    }

    [Fact]
    public void TheHttpGatewayCheck_AsksOnceWithoutACredential_AfterAnAcceptedOne()
    {
        string method = Flatten(Method("private async Task<CredCheckResult> TestGatewayHttpAsync("));

        SourceStatements.AssertStatementChain(
            method,
            Flatten("var verdict = await RunGatewayCheckAsync(BuildGatewayHttpCommand(host, port, credentials),"
                + " static output => DefaultCredentialEngine.ClassifyHttpReply(output.Trim()),"
                + " connectFailureStopsPort: false, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            method,
            "returnawaitConfirmAuthenticationRequiredAsync(",
            Flatten("var exchange = await RunGatewayExchangeAsync("
                + "BuildGatewayHttpCommand(host, port, credentials: null), probeCt).ConfigureAwait(false);"));
    }

    private static string Method(string signature)
        => SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "DefaultCredentialScanner.cs"),
            signature);

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
