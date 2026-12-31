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
}
