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
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Ssh;

/// <summary>A file under the size limit must not cost far more than its size.</summary>
public sealed class OpenSshConfigParserBoundsTests
{
    private const long AllocationCeiling = 700_000_000;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Parse_HugeInheritedValue_IsRefusedWithAWarning()
    {
        var text = new StringBuilder("Host *\n User ").Append('u', 1_000_000).Append("\n ProxyJump a,b\n");
        AppendHosts(text, 10_000);

        OpenSshParseResult result = await ParseWithinBoundsAsync(text.ToString());

        // Not Assert.All: a failure would print the value once per host.
        Assert.True(result.Candidates.All(candidate =>
            candidate.User is null && candidate.ProxyJumpChain.All(hop => hop.User is null)));
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.DirectiveValueTooLong);
    }

    [Theory]
    [InlineData("LocalForward")]
    [InlineData("IdentityFile")]
    [InlineData("SetEnv")]
    public void Parse_OversizedDirectiveValue_IsNotImported(string directive)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            $"Host web\n {directive} {new string('1', 1_100)}\n");

        OpenSshImportCandidate web = Assert.Single(result.Candidates);
        Assert.Empty(web.LocalForwards);
        Assert.Null(web.IdentityFile);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.DirectiveValueTooLong);
    }

    [Fact]
    public void Parse_OversizedProxyCommand_StillLeavesTheHostMarked()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            $"Host web\n ProxyCommand {new string('x', 1_100)}\n");

        Assert.True(Assert.Single(result.Candidates).RouteNotUnderstood);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.DirectiveValueTooLong);
    }

    [Fact]
    public void Parse_HostNameOver255Characters_IsSkipped()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n HostName {new string('h', 256)}\n");

        Assert.Empty(result.Candidates);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.HostNameTooLong);
    }

    [Fact]
    public async Task Parse_HostsThatAreSkipped_CountTowardTheHostLimit()
    {
        string hops = string.Join(',', Enumerable.Range(0, 30).Select(i => "h" + i));
        var text = new StringBuilder("Host *\n ProxyJump ").Append(hops).Append(",bad\nHost bad\n HostName %x\n");
        AppendHosts(text, 209_000);

        OpenSshParseResult result = await ParseWithinBoundsAsync(text.ToString());

        // The cap, the line saying so, and the host limit itself.
        Assert.InRange(result.Diagnostics.Count, 1, 1_002);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.HostLimitReached);
    }

    [Fact]
    public async Task Parse_ManySkippedHostsSharingLocalForwards_DoNotCopyThemOncePerHost()
    {
        var text = new StringBuilder("Host *\n");
        for (var i = 0; i < 256; i++)
        {
            text.Append(" LocalForward ").Append(2_000 + i).Append(" localhost:80\n");
        }

        AppendHosts(text, 209_000);

        OpenSshParseResult result = await ParseWithinBoundsAsync(text.ToString());

        Assert.Equal(256, result.Candidates[0].LocalForwards.Count);
    }

    [Fact]
    public void Parse_ManyDiagnostics_AreCappedAndSayTheRestIsLeftOut()
    {
        var text = new StringBuilder("Host web\n");
        for (var i = 0; i < 5_000; i++)
        {
            text.Append(" Unknown").Append(i).Append(" x\n");
        }

        text.Append("Match all\n");

        OpenSshParseResult result = OpenSshConfigParser.Parse(text.ToString());

        Assert.InRange(result.Diagnostics.Count, 1, 1_001);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.MatchBlockIgnored);
        Assert.Equal(OpenSshDiagnosticCode.DiagnosticLimitReached, result.Diagnostics[^1].Code);
    }

    [Fact]
    public async Task Parse_CostlyPatterns_StopAtTheWorkBudgetAndMarkTheHosts()
    {
        var text = new StringBuilder("Host");
        for (var i = 0; i < 200; i++)
        {
            text.Append(" *").Append('a', 100).Append('b');
        }

        text.Append("\n ProxyJump gw\n");
        for (var i = 0; i < 10_000; i++)
        {
            text.Append("Host ").Append('a', 200).Append(i).Append('\n');
        }

        string contents = text.ToString();

        OpenSshParseResult result = await Task.Run(() => OpenSshConfigParser.Parse(contents)).WaitAsync(Patience);

        Assert.Equal(10_000, result.Candidates.Count);
        Assert.True(result.Candidates[^1].RouteNotUnderstood);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.PatternLimitReached);
    }

    [Fact]
    public void Parse_JumpHostAfterTheFirstOne_IsNotSaidToBeFlattened()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            "Host web\n ProxyJump a,b\nHost b\n ProxyJump c\n");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened);
    }

    [Fact]
    public void Parse_OrdinaryLargeFile_HitsNoLimit()
    {
        var text = new StringBuilder("Host *\n ServerAliveInterval 60\nHost *.corp\n ProxyJump gw\nHost gw\n HostName 10.0.0.1\n");
        for (var i = 0; i < 2_000; i++)
        {
            text.Append("Host web").Append(i).Append("\n HostName web").Append(i)
                .Append(".lab\n User admin\n LocalForward 8080 localhost:80\n");
        }

        OpenSshParseResult result = OpenSshConfigParser.Parse(text.ToString());

        Assert.Equal(2_001, result.Candidates.Count);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.RouteNotUnderstood);
        Assert.DoesNotContain(
            result.Diagnostics,
            d => d.Code is OpenSshDiagnosticCode.DirectiveValueTooLong
                or OpenSshDiagnosticCode.DiagnosticLimitReached
                or OpenSshDiagnosticCode.PatternLimitReached
                or OpenSshDiagnosticCode.HostLimitReached);
    }

    private static void AppendHosts(StringBuilder text, int count)
    {
        for (var i = 0; i < count; i++)
        {
            text.Append("Host n").Append(i).Append('\n');
        }
    }

    private static async Task<OpenSshParseResult> ParseWithinBoundsAsync(string contents)
    {
        (OpenSshParseResult result, long allocated) = await Task.Run(() =>
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            OpenSshParseResult parsed = OpenSshConfigParser.Parse(contents);
            return (parsed, GC.GetAllocatedBytesForCurrentThread() - before);
        }).WaitAsync(Patience);

        Assert.InRange(allocated, 0, AllocationCeiling);
        return result;
    }
}
