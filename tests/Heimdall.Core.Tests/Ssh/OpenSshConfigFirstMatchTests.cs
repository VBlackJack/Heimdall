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
/// OpenSSH keeps the first value obtained for a keyword across every matching Host block in file order
/// (a <c>Host *</c> block counts at its position), and the lines before the first Host apply to every host.
/// A jump host whose own ProxyJump is set is flattened with a warning.
/// </summary>
public sealed class OpenSshConfigFirstMatchTests
{
    [Fact]
    public void Parse_SpecificBlockBeforeHostStar_SpecificValueWins()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n  User alice\n  Port 2200\nHost *\n  User bob\n  Port 2300\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("alice", candidate.User);
        Assert.Equal(2200, candidate.Port);
    }

    [Fact]
    public void Parse_HostStarBeforeSpecificBlock_HostStarValueWins()
    {
        var result = OpenSshConfigParser.Parse(
            "Host *\n  User bob\n  Port 2300\nHost app\n  User alice\n  Port 2200\n  HostName 10.0.0.1\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("bob", candidate.User);
        Assert.Equal(2300, candidate.Port);
        Assert.Equal("10.0.0.1", candidate.HostName);
    }

    [Fact]
    public void Parse_DirectivesBeforeTheFirstHost_ApplyToEveryHost()
    {
        var result = OpenSshConfigParser.Parse(
            "User carol\nPort 2022\nHost app\n  User alice\n  HostName 10.0.0.1\nHost db\n  HostName 10.0.0.2\n");

        var app = result.Candidates.Single(candidate => candidate.Alias == "app");
        var db = result.Candidates.Single(candidate => candidate.Alias == "db");
        Assert.Equal("carol", app.User);
        Assert.Equal("carol", db.User);
        Assert.Equal(2022, app.Port);
        Assert.Equal(2022, db.Port);
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => diagnostic.Code == OpenSshDiagnosticCode.UnknownDirectiveIgnored);
    }

    [Fact]
    public void Parse_LinesAfterAnIncludeScopeReset_ApplyGloballyAndRankByPosition()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n  HostName 10.0.0.1\n  Port 2200\n"
            + OpenSshConfigParser.IncludeScopeResetMarker
            + "\nUser carol\nPort 2300\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("carol", candidate.User);
        Assert.Equal(2200, candidate.Port);
    }

    [Fact]
    public void Parse_LocalForwardsAccumulateAcrossSections()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n  LocalForward 8080 localhost:80\nHost *\n  LocalForward 8443 localhost:443\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(["8080 localhost:80", "8443 localhost:443"], candidate.LocalForwards);
    }

    [Fact]
    public void Parse_NestedJumpHost_IsFlattenedWithAWarning()
    {
        var result = OpenSshConfigParser.Parse(
            "Host target\n  HostName 10.0.0.9\n  ProxyJump bastion\nHost bastion\n  HostName 10.0.0.2\n  ProxyJump outer\n");

        var candidate = result.Candidates.Single(c => c.Alias == "target");
        Assert.Equal("bastion", Assert.Single(candidate.ProxyJumpChain).Host);
        var warning = Assert.Single(
            result.Diagnostics,
            diagnostic => diagnostic.Code == OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, warning.Level);
        Assert.Equal(3, warning.LineNumber);
        Assert.Equal("target -> bastion -> outer", warning.Context);
    }

    [Fact]
    public void Parse_JumpHostWithoutItsOwnProxyJump_RaisesNoNestedWarning()
    {
        var result = OpenSshConfigParser.Parse(
            "Host target\n  HostName 10.0.0.9\n  ProxyJump bastion\nHost bastion\n  HostName 10.0.0.2\n  ProxyJump none\n");

        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => diagnostic.Code == OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened);
    }
}
