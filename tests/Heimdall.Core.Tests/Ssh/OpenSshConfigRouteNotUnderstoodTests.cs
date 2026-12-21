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

/// <summary>A host imported without the jump host its file gives it must be marked as such.</summary>
public sealed class OpenSshConfigRouteNotUnderstoodTests
{
    [Theory]
    [InlineData("ProxyCommand ssh -W %h:%p jump")]
    [InlineData("ProxyJump %h")]
    [InlineData("ProxyJump jump\n  ProxyCommand nc a b")]
    [InlineData("ProxyJump ssh://")]
    [InlineData("ProxyJump web")]
    [InlineData("ProxyJump")]
    public void Parse_RouteThatCannotBeKept_MarksTheHost(string directives)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  {directives}\n");

        Assert.True(Assert.Single(result.Candidates).RouteNotUnderstood);
    }

    [Theory]
    [InlineData("Port 22")]
    [InlineData("ProxyJump none")]
    [InlineData("ProxyCommand none")]
    [InlineData("ProxyJump jump")]
    public void Parse_DirectOrUnderstoodRoute_DoesNotMarkTheHost(string directives)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  {directives}\n");

        Assert.False(Assert.Single(result.Candidates).RouteNotUnderstood);
    }

    [Fact]
    public void Parse_TooManyHops_MarksTheHost()
    {
        string route = string.Join(',', Enumerable.Range(0, OpenSshConfigParser.MaxProxyJumpHops + 1).Select(i => $"j{i}"));

        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  ProxyJump {route}\n");

        Assert.True(Assert.Single(result.Candidates).RouteNotUnderstood);
    }

    [Theory]
    [InlineData("Host *.corp\n  ProxyJump gw\nHost web.corp\n  User ops\n")]
    [InlineData("Host web.corp\n  User ops\nHost *.corp\n  ProxyCommand nc %h %p\n")]
    [InlineData("Host * !bastion\n  ProxyJump bastion\nHost web.corp\n")]
    [InlineData("Host web.c?rp other\n  ProxyJump gw\nHost web.corp\n")]
    [InlineData("Host db *.corp\n  ProxyJump gw\nHost web.corp\n")]
    [InlineData("Host *.corp\n  ProxyJump gw\nHost web.corp\n  ProxyJump other\n")]
    public void Parse_PatternBlockGivingAJumpHost_MarksTheConcreteHost(string config)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(config);

        Assert.True(result.Candidates.Single(c => c.Alias == "web.corp").RouteNotUnderstood);
    }

    [Theory]
    [InlineData("Host *.lab\n  ProxyJump gw\nHost web.corp\n")]
    [InlineData("Host * !web.corp\n  ProxyJump gw\nHost web.corp\n")]
    [InlineData("Host *.corp\n  ProxyJump none\nHost web.corp\n")]
    [InlineData("Host web.corp\n  ProxyJump none\nHost *.corp\n  ProxyJump gw\n")]
    [InlineData("Host web.corp\n  ProxyJump gw\nHost *.corp\n  ProxyJump other\n")]
    [InlineData("Host *.corp\n  User ops\nHost web.corp\n")]
    public void Parse_PatternBlockThatDoesNotDecideTheRoute_DoesNotMarkTheHost(string config)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(config);

        Assert.False(result.Candidates.Single(c => c.Alias == "web.corp").RouteNotUnderstood);
    }

    [Fact]
    public void Parse_JumpHostThatAPatternBlockSendsThroughAnother_IsReportedAsFlattened()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            "Host web\n  ProxyJump gw.corp\nHost *.corp\n  ProxyJump outer\n");

        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened);
    }

    [Theory]
    [InlineData("ProxyJump gw")]
    [InlineData("ProxyCommand nc %h %p")]
    public void Parse_MatchBlockSettingAJumpHost_IsReported(string directive)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\nMatch host web\n  {directive}\n");

        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.MatchBlockRouteIgnored);
    }

    [Theory]
    [InlineData(
        "Host web1\n  HostName 10.0.0.1\nHost web2\n  HostName 10.0.0.2\nHost web1 web2\n  ProxyJump bastion\n",
        "web1,web2")]
    [InlineData("Host web1\n  HostName 10.0.0.1\nHost web1 newhost\n  ProxyJump bastion\n", "web1")]
    public void Parse_LaterHostLineNamingAKnownHost_DoesNotLoseItsJumpHost(string config, string marked)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(config);

        Assert.Equal(
            marked.Split(','),
            result.Candidates.Where(c => c.RouteNotUnderstood).Select(c => c.Alias));
    }

    [Fact]
    public void Parse_HostWhoseFirstBlockHasItsOwnProxyJump_IsNotMarkedByALaterLine()
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            "Host web1\n  ProxyJump gw\nHost web1\n  ProxyJump other\n");

        Assert.False(Assert.Single(result.Candidates).RouteNotUnderstood);
    }

    [Theory]
    [InlineData("ProxyCommand nc %h %p", true)]
    [InlineData("ProxyCommand none", false)]
    public void Parse_JumpHostWithItsOwnProxyCommand_IsReportedAsFlattened(string directive, bool reported)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(
            $"Host web\n  ProxyJump bastion\nHost bastion\n  {directive}\n");

        Assert.Equal(
            reported,
            result.Diagnostics.Any(d => d.Code == OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened
                && d.Context!.StartsWith("web -> bastion -> ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("ProxyCommand")]
    [InlineData("ProxyCommand \"\"")]
    public void Parse_ProxyCommandWithoutAValue_MarksTheHost(string directive)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  {directive}\n");

        Assert.True(Assert.Single(result.Candidates).RouteNotUnderstood);
    }
}
