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

using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Ssh;

/// <summary>Plain names on a group line are not patterns, and an equal jump host is not a conflict.</summary>
public sealed class OpenSshConfigGroupLineTests
{
    [Fact]
    public void Parse_GroupLineNamingManyHosts_DoesNotMarkTheHostsItLeavesOut()
    {
        string[] names = Enumerable.Range(0, 400).Select(i => "web" + i).ToArray();
        string config = string.Concat(names.Select(n => $"Host {n}\n HostName {n}.lab\n"))
            + "Host github.com\n User git\n"
            + $"Host {string.Join(' ', names)}\n ProxyJump bastion\n";

        OpenSshParseResult result = OpenSshConfigParser.Parse(config);

        Assert.False(result.Candidates.Single(c => c.Alias == "github.com").RouteNotUnderstood);
        Assert.True(result.Candidates.Single(c => c.Alias == "web399").RouteNotUnderstood);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.PatternLimitReached);
    }

    [Theory]
    [InlineData("gw", false)]
    [InlineData("other", true)]
    public void Parse_PatternAndHostNamingAJumpHost_MarkOnlyWhenTheyDiffer(string own, bool marked)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            $"Host *.corp\n ProxyJump gw\nHost web.corp\n ProxyJump {own}\n");

        Assert.Equal(marked, Assert.Single(result.Candidates).RouteNotUnderstood);
    }
}
