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
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// With a gateway selected, the SSH and SNMP checks go through it and never directly: SSH over a
/// loopback forward whose host key pin stays keyed by the real target, SNMP with the gateway's own
/// client. The routing sits in methods that need a live gateway to run, so it is read as statements.
/// </summary>
public class DefaultCredentialScannerGatewayRoutingTests
{
    [Fact]
    public void BuildGatewaySnmpCommand_EscapesTheCommunity_SoItStaysOneArgument()
    {
        string command = DefaultCredentialScanner.BuildGatewaySnmpCommand("10.0.0.5", "-x'$(id)");

        Assert.Equal(
            "snmpget -v2c -c '-x'\\''$(id)' -t 2 -r 0 '10.0.0.5' 1.3.6.1.2.1.1.1.0 >/dev/null 2>&1 && echo 1",
            command);
    }

    [Fact]
    public void BuildGatewaySnmpCommand_EscapesTheHost_SoItStaysOneArgument()
    {
        string command = DefaultCredentialScanner.BuildGatewaySnmpCommand("h'; touch /tmp/x; '", "public");

        Assert.Equal(
            "snmpget -v2c -c 'public' -t 2 -r 0 'h'\\''; touch /tmp/x; '\\''' 1.3.6.1.2.1.1.1.0 >/dev/null 2>&1 && echo 1",
            command);
    }

    [Theory]
    [InlineData("RC=0\n1\n", TunnelQueryOutcome.Accepted)]
    [InlineData("RC=1\n\n", TunnelQueryOutcome.Rejected)]
    [InlineData("RC=127\nsh: snmpget: not found\n", TunnelQueryOutcome.NotRun)]
    [InlineData("RC=126\n\n", TunnelQueryOutcome.NotRun)]
    public void TheSnmpCommandOutput_IsClassifiedAsAcceptedRejectedOrNotRun(string output, TunnelQueryOutcome expected)
    {
        Assert.Equal(expected, DefaultCredentialEngine.ClassifyTunnelQuery(output, "1"));
    }

    [Fact]
    public void TheGatewayOutcomes_MapToDefaultChangedAndNotSupported()
    {
        string method = Flatten(Method("private async Task<CredTestStatus> TestGatewayCommandAsync("));

        SourceStatements.AssertStatementChain(
            method,
            Flatten("string output = await ExecuteTunnelCommandAsync("
                + "DefaultCredentialEngine.BuildTunnelQueryScript(command), "
                + "DefaultCredentialEngine.ConnectTimeoutMs, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            method,
            Flatten("return DefaultCredentialEngine.ClassifyTunnelQuery(output, GatewaySqlExpectedLine) switch"
                + " { TunnelQueryOutcome.Accepted => CredTestStatus.Default,"
                + " TunnelQueryOutcome.Rejected => CredTestStatus.Changed,"
                + " _ => CredTestStatus.NotSupported, };"));
    }

    [Fact]
    public void WithAGateway_SnmpIsRunByTheGatewayClient_AndReturnsBeforeTheDirectCheck()
    {
        string method = Flatten(Method("public async Task<CredTestResultDto> TestCredentialAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "try",
            "if(_tunnelClientisnotnull)",
            Flatten("string? gatewayCommand = service == ? BuildGatewaySnmpCommand(host, user)"
                + " : BuildGatewaySqlCommand(service, host, port, user, pass);"));
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "if(_tunnelClientisnotnull)",
            "if(gatewayCommandisnotnull)",
            Flatten("CredTestStatus gatewayStatus = await TestGatewayCommandAsync(gatewayCommand, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "if(_tunnelClientisnotnull)",
            "if(gatewayCommandisnotnull)",
            "returnnewCredTestResultDto");
    }

    [Fact]
    public void WithAGateway_SshDialsALoopbackForward_OpenedOnTheGatewayClient()
    {
        string method = Flatten(Method("private async Task<CredCheckResult> TestSshAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "try",
            "if(_tunnelClientisnotnull)",
            Flatten("forward = await OpenForwardAsync(host, port, ct).ConfigureAwait(false);"));
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "if(_tunnelClientisnotnull)",
            "connectHost=LoopbackBinding.DefaultHost;");
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "if(_tunnelClientisnotnull)",
            "connectPort=(int)forward.BoundPort;");
        SourceStatements.AssertStatementChain(
            method,
            "try",
            Flatten("var connInfo = new PasswordConnectionInfo(connectHost, connectPort, user, pass)"));
    }

    [Fact]
    public void TheSshHostKeyPin_StaysKeyedByTheRealTarget_NotByTheLoopbackForward()
    {
        string method = Flatten(Method("private async Task<CredCheckResult> TestSshAsync("));

        SourceStatements.AssertStatementChain(method, "try", "_hostKeyPins.Attach(client,host,port);");
    }

    [Fact]
    public void TheSshForward_IsClosedWhateverTheLoginDid()
    {
        string method = Flatten(Method("private async Task<CredCheckResult> TestSshAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "finally",
            "if(forwardisnotnull)",
            "awaitCloseForwardAsync(forward).ConfigureAwait(false);");
    }

    private static string Method(string signature)
        => SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "DefaultCredentialScanner.cs"),
            signature);

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
