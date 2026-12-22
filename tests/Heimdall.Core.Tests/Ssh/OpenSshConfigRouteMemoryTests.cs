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

/// <summary>An inherited ProxyJump must not be held once per host that inherits it.</summary>
public sealed class OpenSshConfigRouteMemoryTests
{
    // Far above what the parse needs, far below one hop list per host.
    private const long AllocationCeiling = 1_500_000_000;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(2_048, 100_000)]
    [InlineData(524_288, 1_300)]
    public async Task Parse_LongInheritedProxyJump_IsNeitherHeldNorReadPerHost(int hops, int hosts)
    {
        var text = new StringBuilder("Host *\n ProxyJump ").AppendJoin(',', Enumerable.Repeat("a", hops)).Append('\n');
        for (var i = 0; i < hosts; i++)
        {
            text.Append("Host h").Append(i).Append('\n');
        }

        string contents = text.ToString();

        (OpenSshParseResult result, long allocated) = await Task.Run(() =>
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            OpenSshParseResult parsed = OpenSshConfigParser.Parse(contents);
            return (parsed, GC.GetAllocatedBytesForCurrentThread() - before);
        }).WaitAsync(Patience);

        Assert.InRange(allocated, 0, AllocationCeiling);
        Assert.Equal(Math.Min(hosts, OpenSshConfigParser.MaxImportedHosts), result.Candidates.Count);
        Assert.All(result.Candidates, candidate => Assert.True(candidate.RouteNotUnderstood));
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.ProxyJumpLimitReached);
    }

    [Fact]
    public async Task Parse_ManyPatternBlocksWithoutAJumpHost_AreNotWalkedForEveryHost()
    {
        var text = new StringBuilder();
        for (var i = 0; i < 200_000; i++)
        {
            text.Append("Host *.lab\n");
        }

        for (var i = 0; i < OpenSshConfigParser.MaxImportedHosts; i++)
        {
            text.Append("Host h").Append(i).Append('\n');
        }

        string contents = text.ToString();

        OpenSshParseResult result = await Task.Run(() => OpenSshConfigParser.Parse(contents)).WaitAsync(Patience);

        Assert.Equal(OpenSshConfigParser.MaxImportedHosts, result.Candidates.Count);
        // Walking the sections would spend the whole matching budget and say so.
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.PatternLimitReached);
    }

    [Fact]
    public async Task Parse_OversizedHostNameOnAJumpHost_IsNotReadForEveryHostThatUsesIt()
    {
        var text = new StringBuilder("Host jump\n HostName ").Append('x', 4_000_000).Append('\n');
        for (var i = 0; i < OpenSshConfigParser.MaxImportedHosts; i++)
        {
            text.Append("Host h").Append(i).Append("\n ProxyJump jump\n");
        }

        string contents = text.ToString();

        OpenSshParseResult result = await Task.Run(() => OpenSshConfigParser.Parse(contents)).WaitAsync(Patience);

        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.HostNameTooLong);
        Assert.Empty(result.Candidates);
    }
}
