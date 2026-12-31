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

/// <summary>A DNS answer passes DNSSEC or MX only when it holds a record of that shape.</summary>
public sealed class DnsRecordShapeTests
{
    private const string NoRecordAnswer =
        "Server:  resolver.example.net\r\nAddress:  192.0.2.53\r\n\r\n" +
        "example.com\r\n" +
        "\tprimary name server = ns.example.com\r\n" +
        "\tresponsible mail addr = hostmaster.example.com\r\n" +
        "\tserial  = 2026010101\r\n";

    [Fact]
    public void Dnssec_AnswerWithoutARecord_Fails()
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(NoRecordAnswer, NoRecordAnswer);

        Assert.Equal(DnsCheckStatus.Fail, result.Status);
        Assert.Equal("ToolDnsSecDnssecMissing", result.DetailKey);
    }

    [Theory]
    [InlineData("unknown query type: DNSKEY\r\nName:    example.com\r\nAddresses:  192.0.2.10")]
    [InlineData("bash: nslookup: command not found")]
    [InlineData("nslookup: invalid query type \"DNSKEY\"")]
    [InlineData("BusyBox v1.31.1 multi-call binary.\n\nUsage: nslookup [HOST] [SERVER]")]
    [InlineData("nslookup: unrecognized option: type=DNSKEY")]
    [InlineData("nslookup: invalid option -- 't'")]
    public void Dnssec_ToolThatCannotAsk_IsNotTested_NeitherPassNorMissing(string answer)
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal(DnsCheckStatus.Warn, result.Status);
        Assert.Equal("ToolDnsSecDnssecNotTested", result.DetailKey);
    }

    [Theory]
    [InlineData("example.com\trdata_48 = 257 3 13 mdsswUyr3DPW132mOi8V9xESWE8jTo0dxCjjnopKl+GqJxpVXckHAeF+")]
    [InlineData("256 3 8 AwEAAbGfaDkEHH7sbL9T0tyFJAGJI8O+")]
    public void Dnssec_DnskeyShape_Passes(string answer)
    {
        Assert.Equal(DnsCheckStatus.Pass, DnsSecurityEvaluationEngine.EvaluateDnssec(answer, null).Status);
    }

    [Fact]
    public void Mx_AnswerHoldingOnlyTheDomainName_Fails()
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateMx(NoRecordAnswer);

        Assert.Equal(DnsCheckStatus.Fail, result.Status);
    }

    [Fact]
    public void Mx_WindowsNslookupLine_Passes()
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateMx(
            "example.com\tMX preference = 10, mail exchanger = mail.example.com");

        Assert.Equal(DnsCheckStatus.Pass, result.Status);
        Assert.Equal("mail.example.com", result.DetailArgs[0]);
    }

    // The words both tools use when the resolver did not answer.
    [Theory]
    [InlineData("Server:\t\t127.0.0.53\nAddress:\t127.0.0.53#53\n\n** server can't find example.com: SERVFAIL")]
    [InlineData("Server:\t\t10.0.0.53\nAddress:\t10.0.0.53#53\n\n** server can't find example.com: REFUSED")]
    [InlineData(";; connection timed out; no servers could be reached")]
    [InlineData(";; communications error to 10.0.0.53#53: timed out")]
    public void Dnssec_ResolverDidNotAnswer_IsNotReportedAsMissing(string answer)
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal(DnsCheckStatus.Warn, result.Status);
        Assert.Equal("ToolDnsSecDnssecNoAnswer", result.DetailKey);
    }

    // A dig output kept whole was not answered, whatever status its header names.
    [Theory]
    [InlineData(";; Got answer:\n;; ->>HEADER<<- opcode: QUERY, status: NOTIMP, id: 4242")]
    [InlineData(";; Got answer:\n;; ->>HEADER<<- opcode: QUERY, status: FORMERR, id: 4242")]
    [InlineData(";; Connection to 192.0.2.1#53(192.0.2.1) for example.com failed: connection refused.")]
    public void Dnssec_DigKeptWholeOutput_IsNotReportedAsMissing(string answer)
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal("ToolDnsSecDnssecNoAnswer", result.DetailKey);
    }

    // The DNSKEY answer decides: the RRSIG fallback failing alone does not undo it.
    [Fact]
    public void Dnssec_DnskeyAnsweredAndRrsigRefused_IsReportedAsMissing()
    {
        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(
            "*** Can't find example.com: No answer",
            "*** resolver.example.net can't find example.com: REFUSED");

        Assert.Equal("ToolDnsSecDnssecMissing", result.DetailKey);
    }

    [Fact]
    public void Dnssec_NameThatDoesNotExist_StaysMissing()
    {
        const string answer =
            "Server:\t\t10.0.0.53\nAddress:\t10.0.0.53#53\n\n** server can't find refused.example: NXDOMAIN";

        DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDnssec(answer, answer);

        Assert.Equal("ToolDnsSecDnssecMissing", result.DetailKey);
    }
}
