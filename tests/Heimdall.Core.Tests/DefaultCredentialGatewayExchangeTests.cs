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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// The gateway checks that run nc (HTTP, FTP, Telnet, Redis) are read from nc's exit status first:
/// a missing nc, a connection that was not made and a command that is late are never a refusal.
/// </summary>
public class DefaultCredentialGatewayExchangeTests
{
    [Fact]
    public void TheExchangeScript_KeepsStandardErrorApart_AndPrintsTheExitStatusFirst()
    {
        string script = DefaultCredentialEngine.BuildTunnelExchangeScript("client --flag");

        Assert.Equal(
            "rc=0; out=$( client --flag ) || rc=$?; printf 'RC=%s\\n%s\\n' \"$rc\" \"$out\"",
            script);
    }

    [Theory]
    [InlineData("RC=0\nHTTP/1.0 401 Unauthorized\n", TunnelExchangeKind.Completed, 0, "HTTP/1.0 401 Unauthorized\n")]
    [InlineData("RC=0\n\n", TunnelExchangeKind.Completed, 0, "\n")]
    [InlineData("RC=1\nHTTP/1.0 200 OK\n", TunnelExchangeKind.Completed, 1, "HTTP/1.0 200 OK\n")]
    [InlineData("RC=141\nHTTP/1.0 401 Unauthorized\n", TunnelExchangeKind.Completed, 141, "HTTP/1.0 401 Unauthorized\n")]
    [InlineData("RC=141\n\n", TunnelExchangeKind.ConnectFailed, 141, "")]
    [InlineData("RC=1\n\n", TunnelExchangeKind.ConnectFailed, 1, "")]
    [InlineData("RC=2\n", TunnelExchangeKind.ConnectFailed, 2, "")]
    [InlineData("RC=127\n\n", TunnelExchangeKind.ToolMissing, 127, "")]
    [InlineData("RC=126\nsh: nc: Permission denied\n", TunnelExchangeKind.ToolMissing, 126, "")]
    [InlineData("\n RC=0\n+PONG\r\n", TunnelExchangeKind.Completed, 0, "+PONG\r\n")]
    [InlineData("", TunnelExchangeKind.Malformed, 0, "")]
    [InlineData("HTTP/1.0 200 OK\n", TunnelExchangeKind.Malformed, 0, "")]
    [InlineData("RC=\n", TunnelExchangeKind.Malformed, 0, "")]
    [InlineData("RC=x\n", TunnelExchangeKind.Malformed, 0, "")]
    [InlineData("RC=-1\n", TunnelExchangeKind.Malformed, 0, "")]
    public void TheExchangeOutput_IsReadFromItsExitStatusFirst(
        string scriptOutput,
        TunnelExchangeKind kind,
        int status,
        string output)
    {
        TunnelExchange exchange = DefaultCredentialEngine.ParseTunnelExchange(scriptOutput);

        Assert.Equal(new TunnelExchange(kind, status, output), exchange);
    }

    [Fact]
    public void ANullOutput_IsMalformed()
    {
        Assert.Equal(TunnelExchangeKind.Malformed, DefaultCredentialEngine.ParseTunnelExchange(null).Kind);
    }

    [Theory]
    [InlineData("RC=0\nHTTP/1.0 200 OK\n", CredCheckOutcome.Accepted)]
    [InlineData("RC=0\nHTTP/1.0 401 Unauthorized\n", CredCheckOutcome.Rejected)]
    [InlineData("RC=0\nHTTP/1.0 503 Service Unavailable\n", CredCheckOutcome.NotTested)]
    [InlineData("RC=0\n\n", CredCheckOutcome.NotTested)]
    [InlineData("RC=1\n\n", CredCheckOutcome.NotTested)]
    [InlineData("RC=127\n\n", CredCheckOutcome.NotTested)]
    public void AnHttpExchange_IsReadOnlyWhenNcCompleted(string scriptOutput, CredCheckOutcome expected)
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange(scriptOutput),
            static output => DefaultCredentialEngine.ClassifyHttpReply(output.Trim()),
            connectFailureStopsPort: false);

        Assert.Equal(expected, verdict.Outcome);
    }

    [Theory]
    [InlineData("RC=0\n+PONG\r\n", CredCheckOutcome.Accepted)]
    [InlineData("RC=0\n-NOAUTH Authentication required.\r\n", CredCheckOutcome.Rejected)]
    [InlineData("RC=0\n-ERR unknown command\r\n", CredCheckOutcome.NotTested)]
    public void ARedisExchange_IsReadByTheRedisCheck_OnceNcCompleted(string scriptOutput, CredCheckOutcome expected)
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange(scriptOutput),
            static output => DefaultCredentialEngine.ClassifyRedisReply(output, stopsPort: false),
            connectFailureStopsPort: true);

        Assert.Equal(expected, verdict.Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AConnectionNcCouldNotMake_StopsThePortOnlyWhenTheCheckAsksFor(bool connectFailureStopsPort)
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange("RC=1\n\n"),
            static _ => CredCheckResult.Accepted,
            connectFailureStopsPort);

        Assert.Equal(CredCheckOutcome.NotTested, verdict.Outcome);
        Assert.Equal(CredCheckNotTestedReason.ConnectFailed, verdict.Reason);
        Assert.Equal("nc exit 1", verdict.Cause);
        Assert.Equal(connectFailureStopsPort, verdict.StopsPort);
    }

    [Theory]
    [InlineData("RC=0\n ff fd 00 ff fd 23\n")]
    [InlineData("RC=0\n ff fd 18 ff fd 20 ff fd 23 ff fd 27\n")]
    public void ATelnetNegotiationDump_WithItsNulBytesKept_IsNotALoginPrompt(string scriptOutput)
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange(scriptOutput),
            static output => DefaultCredentialEngine.ClassifyTelnetHexDump(output),
            connectFailureStopsPort: false);

        Assert.Equal(CredCheckOutcome.NotTested, verdict.Outcome);
    }

    [Fact]
    public void AMissingNc_IsNotTested_StopsThePort_AndIsNotSupportedOnThisRoute()
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange("RC=127\n\n"),
            static _ => CredCheckResult.Accepted,
            connectFailureStopsPort: true);

        Assert.Equal(CredCheckOutcome.NotTested, verdict.Outcome);
        Assert.Equal(CredCheckNotTestedReason.GatewayToolMissing, verdict.Reason);
        Assert.True(verdict.StopsPort);
        Assert.Equal(CredTestStatus.NotSupported, DefaultCredentialEngine.ToTestStatus(verdict));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALateCommand_IsNotTestedAsTimedOut_AndNeverStopsThePort(bool connectFailureStopsPort)
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            TunnelExchange.TimedOut,
            static _ => CredCheckResult.Accepted,
            connectFailureStopsPort);

        Assert.Equal(CredCheckOutcome.NotTested, verdict.Outcome);
        Assert.Equal(CredCheckNotTestedReason.TimedOut, verdict.Reason);
        Assert.Equal("8", verdict.Cause);
        Assert.False(verdict.StopsPort);
    }

    [Fact]
    public void AnOutputWithoutTheExitStatusLine_IsAnUnexpectedReply_NeverARefusal()
    {
        CredCheckResult verdict = DefaultCredentialEngine.ClassifyTunnelExchange(
            DefaultCredentialEngine.ParseTunnelExchange("HTTP/1.0 401 Unauthorized\n"),
            static _ => CredCheckResult.Rejected,
            connectFailureStopsPort: true);

        Assert.Equal(CredCheckNotTestedReason.UnexpectedReply, verdict.Reason);
        Assert.False(verdict.StopsPort);
    }

    [Fact]
    public void TheCommandTimeout_IsNcsWaitPlusThreeSeconds()
    {
        Assert.Equal(5, DefaultCredentialEngine.GatewayNcWaitSeconds);
        Assert.Equal(8000, DefaultCredentialEngine.GatewayExchangeTimeoutMs);
    }

    [Theory]
    [InlineData("HTTP", 443, true)]
    [InlineData("HTTP", 8443, true)]
    [InlineData("HTTP", 80, false)]
    [InlineData("HTTP", 8080, false)]
    [InlineData("FTP", 443, false)]
    [InlineData("Redis", 8443, false)]
    [InlineData("VNC", 5900, true)]
    [InlineData("MySQL", 3306, false)]
    public void ThroughAGateway_HttpOnATlsPortIsNotSupported(string service, int port, bool expected)
    {
        Assert.Equal(expected, DefaultCredentialEngine.IsGatewayCheckUnsupported(service, port));
    }

    [Theory]
    [InlineData("HTTP", true)]
    [InlineData("FTP", true)]
    [InlineData("Telnet", true)]
    [InlineData("Redis", true)]
    [InlineData("SSH", false)]
    [InlineData("SNMP", false)]
    [InlineData("PostgreSQL", false)]
    [InlineData("MySQL", false)]
    public void OnlyHttpFtpTelnetAndRedisAreRunByTheGatewaysNc(string service, bool expected)
    {
        Assert.Equal(expected, DefaultCredentialEngine.IsGatewayNcService(service));
    }

    [Fact]
    public void ANotSupportedRowThatSaysWhy_ShowsItsOwnDetail_OtherwiseTheGenericOne()
    {
        var withDetail = new CredTestResultDto
        {
            Service = "HTTP",
            Port = 443,
            Username = "u",
            Password = "p",
            Status = CredTestStatus.NotSupported,
            ErrorDetail = "specific",
        };
        var withoutDetail = new CredTestResultDto
        {
            Service = "HTTP",
            Port = 80,
            Username = "u",
            Password = "p",
            Status = CredTestStatus.NotSupported,
        };
        var changed = new CredTestResultDto
        {
            Service = "HTTP",
            Port = 80,
            Username = "u",
            Password = "p",
            Status = CredTestStatus.Changed,
            ErrorDetail = "ignored",
        };

        Assert.Equal("specific", DefaultCredentialEngine.ResultDetail(withDetail));
        Assert.Equal(
            DefaultCredentialEngine.StatusToDetail(CredTestStatus.NotSupported, "HTTP"),
            DefaultCredentialEngine.ResultDetail(withoutDetail));
        Assert.Equal(
            DefaultCredentialEngine.StatusToDetail(CredTestStatus.Changed, "HTTP"),
            DefaultCredentialEngine.ResultDetail(changed));
    }
}
