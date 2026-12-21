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

/// <summary>A config file is untrusted input: its shape must not be able to stall or end the process.</summary>
public sealed class OpenSshConfigParserLimitsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Parse_TwentyThousandGlobalBlocks_ReturnsInSecondsWithADiagnostic()
    {
        var text = new StringBuilder();
        for (var i = 0; i < 20_000; i++)
        {
            text.Append("Host *\n DynamicForward 1080\n");
        }

        for (var i = 0; i < 2_000; i++)
        {
            text.Append("Host h").Append(i).Append('\n');
        }

        OpenSshParseResult result = await Task.Run(() => OpenSshConfigParser.Parse(text.ToString())).WaitAsync(Patience);

        Assert.Equal(2_000, result.Candidates.Count);
        Assert.Equal(
            19_999,
            result.Diagnostics.Count(d => d.Code == OpenSshDiagnosticCode.DynamicForwardExtraIgnored));
    }

    [Fact]
    public async Task Parse_ChainOfTenThousandJumpHosts_ReturnsWithoutOverflowingTheStack()
    {
        var text = new StringBuilder();
        for (var i = 0; i < 10_000; i++)
        {
            text.Append("Host a").Append(i).Append("\nProxyJump a").Append(i + 1).Append('\n');
        }

        OpenSshParseResult result = await Task.Run(() => OpenSshConfigParser.Parse(text.ToString())).WaitAsync(Patience);

        Assert.Equal(10_000, result.Candidates.Count);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.ProxyJumpCycle);
    }

    [Fact]
    public async Task Parse_LoopOfTenThousandJumpHosts_ReportsTheCycleOnEveryHost()
    {
        var text = new StringBuilder();
        for (var i = 0; i < 10_000; i++)
        {
            text.Append("Host a").Append(i).Append("\nProxyJump a").Append((i + 1) % 10_000).Append('\n');
        }

        OpenSshParseResult result = await Task.Run(() => OpenSshConfigParser.Parse(text.ToString())).WaitAsync(Patience);

        Assert.Equal(10_000, result.Diagnostics.Count(d => d.Code == OpenSshDiagnosticCode.ProxyJumpCycle));
        Assert.All(result.Candidates, candidate => Assert.Empty(candidate.ProxyJumpChain));
    }

    [Fact]
    public void Parse_HostLeadingIntoALoopItIsNotPartOf_KeepsItsRoute()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            "Host a\nProxyJump b\nHost b\nProxyJump c\nHost c\nProxyJump b\n");

        Assert.Single(result.Candidates.Single(c => c.Alias == "a").ProxyJumpChain);
        Assert.Equal(
            ["b", "c"],
            result.Diagnostics.Where(d => d.Code == OpenSshDiagnosticCode.ProxyJumpCycle).Select(d => d.Context));
    }

    [Fact]
    public void Parse_OneAliasOfASharedBlockJumpingThroughAnother_IsNotACycleForTheFirst()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse("Host a b\nProxyJump b\n");

        Assert.Single(result.Candidates.Single(c => c.Alias == "a").ProxyJumpChain);
        Assert.Empty(result.Candidates.Single(c => c.Alias == "b").ProxyJumpChain);
    }

    [Fact]
    public void Parse_GlobalForwardAfterAHostThatHasOne_IsReportedInFileOrder()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            "Host early\nDynamicForward 1\nHost *\nDynamicForward 2\nHost late\nDynamicForward 3\n");

        Assert.Equal(
            [4, 6],
            result.Diagnostics
                .Where(d => d.Code == OpenSshDiagnosticCode.DynamicForwardExtraIgnored)
                .Select(d => d.LineNumber));
        Assert.Equal([1, 2], result.Candidates.Select(c => c.DynamicForwardPort ?? 0));
    }

    [Fact]
    public void Parse_MoreHostsThanTheLimit_ListsTheFirstOnesAndSaysSo()
    {
        var text = new StringBuilder();
        for (var i = 0; i <= OpenSshConfigParser.MaxImportedHosts; i++)
        {
            text.Append("Host h").Append(i).Append('\n');
        }

        OpenSshParseResult result = OpenSshConfigParser.Parse(text.ToString());

        Assert.Equal(OpenSshConfigParser.MaxImportedHosts, result.Candidates.Count);
        OpenSshImportDiagnostic diagnostic = Assert.Single(
            result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.HostLimitReached);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
    }

    [Theory]
    [InlineData(OpenSshConfigParser.MaxProxyJumpHops, false)]
    [InlineData(OpenSshConfigParser.MaxProxyJumpHops + 1, true)]
    public void Parse_RouteLongerThanTheLimit_IsNotCutButReported(int hops, bool refused)
    {
        string route = string.Join(',', Enumerable.Range(0, hops).Select(i => $"j{i}"));

        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host app\nProxyJump {route}\n");

        Assert.Equal(refused ? 0 : hops, Assert.Single(result.Candidates).ProxyJumpChain.Count);
        Assert.Equal(refused, result.Diagnostics.Any(d => d.Code == OpenSshDiagnosticCode.ProxyJumpLimitReached));
    }

    [Fact]
    public void Parse_MoreLocalForwardsThanTheLimit_ReportsTheHost()
    {
        var text = new StringBuilder("Host app\n");
        for (var i = 0; i <= OpenSshConfigParser.MaxLocalForwardsPerHost; i++)
        {
            text.Append("LocalForward ").Append(1000 + i).Append(" db:5432\n");
        }

        OpenSshParseResult result = OpenSshConfigParser.Parse(text.ToString());

        Assert.Equal(
            OpenSshConfigParser.MaxLocalForwardsPerHost,
            Assert.Single(result.Candidates).LocalForwards.Count);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.LocalForwardLimitReached);
    }

    [Fact]
    public void Parse_HostNameThatExpandsBeyondTheLimit_IsNotImportedAndSaysWhy()
    {
        string hostName = string.Concat(Enumerable.Repeat("%h", 200));

        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host longalias\nHostName {hostName}\n");

        Assert.Empty(result.Candidates);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.HostNameTooLong);
    }

    [Fact]
    public async Task Parse_CancelledWhileRunning_Stops()
    {
        var text = new StringBuilder("Host app\n");
        for (var i = 0; i < 500_000; i++)
        {
            text.Append("Unknown value\n");
        }

        string contents = text.ToString();
        using var cancellation = new CancellationTokenSource();
        Task<OpenSshParseResult> parse = Task.Run(() =>
        {
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(1));
            return OpenSshConfigParser.Parse(contents, cancellation.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parse);
    }

    [Fact]
    public void ParseFile_CancelledToken_Stops()
    {
        string path = Path.Combine(Path.GetTempPath(), $"heimdall-ssh-config-{Guid.NewGuid():N}");
        File.WriteAllText(path, "Host app\n");
        try
        {
            Assert.ThrowsAny<OperationCanceledException>(
                () => OpenSshConfigParser.ParseFile(path, cancellationToken: new CancellationToken(canceled: true)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
