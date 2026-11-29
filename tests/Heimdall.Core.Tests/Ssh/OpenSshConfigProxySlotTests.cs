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

/// <summary>
/// ProxyJump and ProxyCommand share one first-match slot in OpenSSH, and "none" takes the slot without
/// being a value.
/// </summary>
public sealed class OpenSshConfigProxySlotTests
{
    [Fact]
    public void Parse_SpecificProxyJumpThenHostStarProxyCommand_KeepsTheJumpChain()
    {
        var result = OpenSshConfigParser.Parse(
            "Host db\n  HostName 10.0.0.5\n  ProxyJump gw\nHost gw\n  HostName 10.0.0.1\nHost *\n  ProxyCommand nc %h %p\n");

        var db = result.Candidates.Single(candidate => candidate.Alias == "db");
        Assert.Equal("gw", Assert.Single(db.ProxyJumpChain).Host);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => diagnostic.Code == OpenSshDiagnosticCode.ProxyJumpMixedWithProxyCommand);
    }

    [Fact]
    public void Parse_ProxyJumpAndProxyCommandInOneBlock_IsStillReportedAsMixed()
    {
        var result = OpenSshConfigParser.Parse(
            "Host db\n  HostName 10.0.0.5\n  ProxyJump gw\n  ProxyCommand nc %h %p\n");

        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == OpenSshDiagnosticCode.ProxyJumpMixedWithProxyCommand);
    }

    [Fact]
    public void Parse_JumpHostWithoutABlock_UsesTheGlobalHostName()
    {
        var result = OpenSshConfigParser.Parse(
            "Host *\n  HostName %h.corp\nHost db\n  ProxyJump rawjump\n");

        var db = result.Candidates.Single(candidate => candidate.Alias == "db");
        var hop = Assert.Single(db.ProxyJumpChain);
        Assert.Equal("rawjump", hop.Host);
        Assert.Equal("rawjump.corp", hop.HostName);
    }

    [Fact]
    public void Parse_ProxyCommandNoneOverridingHostStar_IsADirectConnectionWithoutADiagnostic()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n  HostName 10.0.0.1\n  ProxyCommand none\nHost *\n  ProxyCommand nc %h %p\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Empty(candidate.ProxyJumpChain);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => diagnostic.Code == OpenSshDiagnosticCode.ProxyCommandUnsupported);
    }

    [Fact]
    public void Parse_RemoteCommandNone_IsNoStartupCommand()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n  HostName 10.0.0.1\n  RemoteCommand none\nHost *\n  RemoteCommand uptime\n");

        Assert.Null(Assert.Single(result.Candidates).RemoteCommand);
    }
}
