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
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>A tool that could not ask must reach the evaluator as such, on both routes.</summary>
public sealed class DnsSecurityToolRefusalTests
{
    [Theory]
    [InlineData("DNSKEY")]
    [InlineData("RRSIG")]
    public async Task LocalQuery_TypeNslookupCannotAsk_ReadsAsNotTested(string recordType)
    {
        // The real producer: nslookup.exe prints its refusal on stderr and still writes stdout.
        string answer = await DnsSecurityService.QueryDnsLocalAsync(recordType, "localhost", CancellationToken.None);

        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal("ToolDnsSecDnssecNotTested", result.DetailKey);
    }

    [Theory]
    [InlineData(127, "sh: 1: nslookup: introuvable")]
    [InlineData(127, "bash: nslookup : commande introuvable")]
    [InlineData(126, "bash: /usr/bin/nslookup: Permission non accordee")]
    public void TunnelAnswer_NoToolOnTheGateway_ReadsAsNotTested(int exitStatus, string output)
    {
        string answer = DnsSecurityService.ReadTunnelAnswer(127, exitStatus, output);

        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal("ToolDnsSecDnssecNotTested", result.DetailKey);
    }

    [Fact]
    public void TunnelAnswer_DigAskedAndNslookupIsMissing_ReadsAsNoRecord()
    {
        string answer = DnsSecurityService.ReadTunnelAnswer(0, 127, "bash: nslookup: command not found");

        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal("ToolDnsSecDnssecMissing", result.DetailKey);
    }

    // dig +short prints nothing on SERVFAIL: the status line is what tells it from "no record".
    [Theory]
    [InlineData("DNSKEY")]
    [InlineData("RRSIG")]
    public void TunnelDigCommand_DnssecType_AsksForTheStatus(string recordType)
    {
        string command = DnsSecurityService.CreateDigTunnelCommand(recordType, "example.com");

        Assert.Contains("+noall +comments +answer", command, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SERVFAIL")]
    [InlineData("REFUSED")]
    public void TunnelDigAnswer_FailedStatus_IsNotReportedAsMissing(string status)
    {
        string answer = DnsSecurityService.ReadDigAnswer(DigHeader(status));

        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", result.DetailKey);
    }

    [Theory]
    [InlineData("NOERROR")]
    [InlineData("NXDOMAIN")]
    public void TunnelDigAnswer_NoRecord_IsEmptySoNslookupIsAsked(string status)
    {
        Assert.Empty(DnsSecurityService.ReadDigAnswer(DigHeader(status)));
    }

    [Fact]
    public void TunnelDigAnswer_Record_IsKeptWithoutTheCommentLines()
    {
        const string record = "example.com.\t3600\tIN\tDNSKEY\t257 3 13 mdsswUyr3DPW132mOi8V9xESWE8jTo0d";

        string answer = DnsSecurityService.ReadDigAnswer(
            $"{DigHeader("NOERROR")}\n\n;; ANSWER SECTION:\n{record}");

        Assert.Equal(record, answer);
    }

    private const string Dnskey = "example.com.\t3600\tIN\tDNSKEY\t257 3 13 mdsswUyr3DPW132mOi8V9xESWE8jTo0d";
    private const string BusyBoxRefusal = "nslookup: invalid query type \"DNSKEY\"";
    private const string NslookupNoAnswer = "*** Can't find example.com: No answer";

    // A ~/.digrc on the gateway account survives +noall: +short hides the status line and
    // +multiline splits the key over several lines.
    [Theory]
    [InlineData("DNSKEY")]
    [InlineData("RRSIG")]
    public void TunnelDigCommand_DnssecType_UndoesTheAccountDigOptions(string recordType)
    {
        string command = DnsSecurityService.CreateDigTunnelCommand(recordType, "example.com");

        Assert.Contains(" +noqr +noshort +nomultiline +recurse +noall +comments +answer ", command, StringComparison.Ordinal);
    }

    [Fact]
    public void Tunnel_DigHasTheRecord_NslookupIsNotAsked()
    {
        var gateway = new ScriptedGateway($"{DigHeader("NOERROR")}\n{Dnskey}", 0, NslookupNoAnswer, 1);

        Assert.Equal("ToolDnsSecDnssecPresent", gateway.CheckDnskey());
        Assert.Equal(["dig"], gateway.Asked);
    }

    [Theory]
    [InlineData("NOERROR", BusyBoxRefusal, 1)]
    [InlineData("NXDOMAIN", BusyBoxRefusal, 1)]
    [InlineData("NOERROR", "bash: nslookup: command not found", 127)]
    [InlineData("NOERROR", ";; connection timed out; no servers could be reached", 1)]
    public void Tunnel_DigSaysThereIsNone_IsReportedAsMissing(string status, string nslookup, int exitStatus)
    {
        var gateway = new ScriptedGateway(DigHeader(status), 0, nslookup, exitStatus);

        Assert.Equal("ToolDnsSecDnssecMissing", gateway.CheckDnskey());
        Assert.Equal(["dig", "nslookup"], gateway.Asked);
    }

    [Theory]
    [InlineData("SERVFAIL")]
    [InlineData("NOERROR")]
    public void Tunnel_NslookupSeesTheRecordDigDidNot_IsReportedAsPresent(string status)
    {
        var gateway = new ScriptedGateway(
            DigHeader(status), 0, "example.com\trdata_48 = 257 3 13 mdsswUyr3DPW132mOi8V9xESWE8jTo0d", 0);

        Assert.Equal("ToolDnsSecDnssecPresent", gateway.CheckDnskey());
    }

    // nslookup goes on to the next resolver where dig stops at the first SERVFAIL.
    [Theory]
    [InlineData(NslookupNoAnswer)]
    [InlineData("** server can't find example.com: NXDOMAIN")]
    [InlineData(";; communications error to 192.0.2.1#53: timed out\n" + NslookupNoAnswer)]
    public void Tunnel_DigFailedAndNslookupSaysThereIsNone_IsReportedAsMissing(string nslookup)
    {
        var gateway = new ScriptedGateway(DigHeader("SERVFAIL"), 0, nslookup, 1);

        Assert.Equal("ToolDnsSecDnssecMissing", gateway.CheckDnskey());
        Assert.Equal(["dig", "nslookup"], gateway.Asked);
    }

    [Theory]
    [InlineData(BusyBoxRefusal, 1)]
    [InlineData("bash: nslookup: command not found", 127)]
    [InlineData("** server can't find example.com: SERVFAIL", 1)]
    [InlineData("nslookup: write to '192.0.2.1': Connection refused", 1)]
    [InlineData(NslookupAliasOnly + "\n** server can't find example.com: SERVFAIL", 1)]
    public void Tunnel_DigFailedAndNslookupTellsNothing_KeepsNoAnswer(string nslookup, int exitStatus)
    {
        var gateway = new ScriptedGateway(DigHeader("SERVFAIL"), 0, nslookup, exitStatus);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", gateway.CheckDnskey());
        Assert.Equal(["dig", "nslookup"], gateway.Asked);
    }

    [Fact]
    public void Tunnel_DigFailedAndNslookupTimesOut_KeepsNoAnswer()
    {
        var gateway = new ScriptedGateway(DigHeader("SERVFAIL"), 0, null, null);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", gateway.CheckDnskey());
    }

    [Fact]
    public void Tunnel_NoDigOnTheGateway_ReadsNslookup()
    {
        var gateway = new ScriptedGateway(string.Empty, 127, BusyBoxRefusal, 1);

        Assert.Equal("ToolDnsSecDnssecNotTested", gateway.CheckDnskey());
        Assert.Equal(["dig", "nslookup"], gateway.Asked);
    }

    // A server that does not recurse and is not authoritative knows nothing of the zone.
    [Theory]
    [InlineData("qr rd", "ToolDnsSecDnssecNoAnswer")]
    [InlineData("qr aa rd", "ToolDnsSecDnssecMissing")]
    [InlineData("qr rd", "ToolDnsSecDnssecNoAnswer", NslookupNoAnswer)]
    public void Tunnel_NoRecordWithoutRecursion_CountsOnlyWhenAuthoritative(
        string flags, string expected, string nslookup = BusyBoxRefusal)
    {
        string dig =
            ";; Got answer:\n;; ->>HEADER<<- opcode: QUERY, status: NOERROR, id: 4242\n" +
            $";; flags: {flags}; QUERY: 1, ANSWER: 0, AUTHORITY: 1, ADDITIONAL: 1\n" +
            ";; WARNING: recursion requested but not available";
        var gateway = new ScriptedGateway(dig, 0, nslookup, 1);

        Assert.Equal(expected, gateway.CheckDnskey());
    }

    // BIND nslookup prints no ": No answer" line for an alias whose target has no such record.
    private const string NslookupAliasOnly =
        "Server:\t\t192.0.2.53\nAddress:\t192.0.2.53#53\n\n" +
        "Non-authoritative answer:\nwww.example.com\tcanonical name = example.com.\n";

    [Theory]
    [InlineData(null, 127)]
    [InlineData("SERVFAIL", 0)]
    public void Tunnel_NslookupShowsAnAliasOnly_IsReportedAsMissing(string? digStatus, int digExit)
    {
        string dig = digStatus is null ? string.Empty : DigHeader(digStatus);
        var gateway = new ScriptedGateway(dig, digExit, NslookupAliasOnly, 0);

        Assert.Equal("ToolDnsSecDnssecMissing", gateway.CheckDnskey());
        Assert.Equal(["dig", "nslookup"], gateway.Asked);
    }

    private const string NologinText = "This account is currently not available.";

    // None of these comes from a server that said there is no record.
    [Theory]
    [InlineData("** server can't find example.com: NOTIMP")]
    [InlineData("** server can't find example.com: FORMERR")]
    [InlineData("")]
    public void Tunnel_NoDigAndNslookupFailsInOtherWords_IsNotChecked(string nslookup)
    {
        var gateway = new ScriptedGateway(string.Empty, 1, nslookup, 1);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", gateway.CheckDnskey());
    }

    [Theory]
    [InlineData(NslookupNoAnswer)]
    [InlineData("** server can't find example.com: NXDOMAIN")]
    [InlineData(";; communications error to 192.0.2.1#53: timed out\n" + NslookupNoAnswer)]
    public void Tunnel_NoDigAndNslookupSaysThereIsNone_IsReportedAsMissing(string nslookup)
    {
        var gateway = new ScriptedGateway(string.Empty, 127, nslookup, 1);

        Assert.Equal("ToolDnsSecDnssecMissing", gateway.CheckDnskey());
    }

    [Theory]
    [InlineData(NologinText, NologinText)]
    [InlineData(";; Got bad packet: bad label type", "nslookup: write to '192.0.2.1': Connection refused")]
    public void Tunnel_DigOutputInUnknownWords_IsNotChecked(string dig, string nslookup)
    {
        var gateway = new ScriptedGateway(dig, 1, nslookup, 1);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", gateway.CheckDnskey());
    }

    // A shell start-up file prints a line, dig is absent and BusyBox refuses the type.
    [Fact]
    public void Tunnel_ShellLineInPlaceOfDigAndNslookupRefuses_ReadsAsNotTested()
    {
        var gateway = new ScriptedGateway("Welcome to jump", 127, "Welcome to jump\n" + BusyBoxRefusal, 1);

        Assert.Equal("ToolDnsSecDnssecNotTested", gateway.CheckDnskey());
    }

    [Theory]
    [InlineData("example.com\trdata_48 = 257 3 13 mdsswUyr3DPW132mOi8V9xESWE8jTo0d", "ToolDnsSecDnssecPresent")]
    [InlineData("", "ToolDnsSecDnssecNoAnswer")]
    [InlineData(null, "ToolDnsSecDnssecNoAnswer")]
    public void Tunnel_DigTimesOut_NslookupIsAsked(string? nslookup, string expected)
    {
        var gateway = new ScriptedGateway(null, null, nslookup, 1);

        Assert.Equal(expected, gateway.CheckDnskey());
        Assert.Equal(["dig", "nslookup"], gateway.Asked);
    }

    [Fact]
    public void Tunnel_NoDigAndNslookupTimesOut_IsNotChecked()
    {
        var gateway = new ScriptedGateway(string.Empty, 127, null, null);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", gateway.CheckDnskey());
    }

    [Fact]
    public async Task Tunnel_RrsigQueryDroppedAfterDnskeySaidNone_IsReportedAsMissing()
    {
        var service = new DnsSecurityService(
            new SshGatewayDto { Name = "gw", Host = "jump", Port = 22 },
            localQuery: (_, _, _) => Task.FromResult(string.Empty),
            tunnelQuery: (_, type, domain, _) => Task.FromResult(
                DnsSecurityService.QueryTunnelRecord(type, domain, _ => type == "RRSIG"
                    ? throw new SshOperationTimeoutException()
                    : (DigHeader("NOERROR"), 0))));

        IReadOnlyList<DnsCheckResult> results = await service.RunAllChecksAsync("example.com", CancellationToken.None);

        Assert.Equal(
            "ToolDnsSecDnssecMissing",
            results.Single(result => result.Kind == DnsCheckKind.Dnssec).DetailKey);
    }

    /// <summary>Answers each gateway command; a null output stands for a timeout.</summary>
    private sealed class ScriptedGateway(string? digOutput, int? digExit, string? nslookupOutput, int? nslookupExit)
    {
        public List<string> Asked { get; } = [];

        public string CheckDnskey()
        {
            string answer = DnsSecurityService.QueryTunnelRecord("DNSKEY", "example.com", command =>
            {
                string tool = command.Split(' ')[0];
                Asked.Add(tool);
                return tool == "dig"
                    ? (digOutput ?? throw new SshOperationTimeoutException(), digExit)
                    : (nslookupOutput ?? throw new SshOperationTimeoutException(), nslookupExit);
            });

            return DnsSecurityEvaluationEngine.EvaluateDnssec(answer, null).DetailKey;
        }
    }

    private static string DigHeader(string status) =>
        $";; Got answer:\n;; ->>HEADER<<- opcode: QUERY, status: {status}, id: 4242\n" +
        ";; flags: qr rd ra; QUERY: 1, ANSWER: 0, AUTHORITY: 0, ADDITIONAL: 1";
}
