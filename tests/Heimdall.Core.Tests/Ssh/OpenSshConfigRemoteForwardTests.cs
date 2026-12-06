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

public sealed class OpenSshConfigRemoteForwardTests
{
    private static OpenSshParseResult ParseForwards(params string[] forwardLines)
    {
        var body = string.Join(Environment.NewLine, forwardLines.Select(line => "    " + line));
        return OpenSshConfigParser.Parse($"Host prod{Environment.NewLine}    HostName prod.example.com{Environment.NewLine}{body}");
    }

    [Fact]
    public void NonLoopbackTarget_IsNotImported_AndWarns()
    {
        var result = ParseForwards("RemoteForward 9000 db.internal:5432");

        var candidate = Assert.Single(result.Candidates);
        Assert.Null(candidate.RemoteForwardBindPort);
        Assert.Null(candidate.RemoteForwardLocalPort);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardNotImported);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal("prod: 9000 db.internal:5432", diagnostic.Context);
    }

    [Fact]
    public void UnixSocketTarget_IsNotImported_AndWarns()
    {
        var result = ParseForwards("RemoteForward 9000 /run/docker.sock");

        Assert.Null(Assert.Single(result.Candidates).RemoteForwardBindPort);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardNotImported);
    }

    [Fact]
    public void UnixSocketListener_IsNotImported_AndWarns()
    {
        var result = ParseForwards("RemoteForward /tmp/a.sock localhost:22");

        Assert.Null(Assert.Single(result.Candidates).RemoteForwardBindPort);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardNotImported);
    }

    [Fact]
    public void DynamicRemoteForward_WithOneToken_IsNotImported_AndWarns()
    {
        var result = ParseForwards("RemoteForward 1080");

        Assert.Null(Assert.Single(result.Candidates).RemoteForwardBindPort);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardNotImported);
    }

    [Theory]
    [InlineData("RemoteForward 9000 localhost")]
    [InlineData("RemoteForward 9000 localhost:abc")]
    [InlineData("RemoteForward 9000 localhost:70000")]
    public void TargetWithoutAValidPort_IsNotImported_AndWarns(string line)
    {
        var result = ParseForwards(line);

        var candidate = Assert.Single(result.Candidates);
        Assert.Null(candidate.RemoteForwardBindPort);
        Assert.Null(candidate.RemoteForwardLocalPort);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardNotImported);
    }

    [Fact]
    public void RejectedFirstLine_LeavesTheFieldFree_ForALaterValidLine()
    {
        var result = ParseForwards("RemoteForward 9000 db.internal:5432", "RemoteForward 9001 localhost:5433");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(9001, candidate.RemoteForwardBindPort);
        Assert.Equal(5433, candidate.RemoteForwardLocalPort);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardNotImported);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardExtraIgnored);
    }

    [Fact]
    public void ValidLineAfterAnImportedOne_IsReportedAsInfo_AndKeepsTheFirst()
    {
        var result = ParseForwards("RemoteForward 9000 localhost:5432", "RemoteForward 9001 localhost:5433");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(9000, candidate.RemoteForwardBindPort);
        Assert.Equal(5432, candidate.RemoteForwardLocalPort);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.RemoteForwardExtraIgnored);
        Assert.Equal(OpenSshDiagnosticLevel.Info, diagnostic.Level);
    }

    [Theory]
    [InlineData("RemoteForward 9000 localhost:5432", 9000, 5432)]
    [InlineData("RemoteForward 9000 LOCALHOST:5432", 9000, 5432)]
    [InlineData("RemoteForward 9000 127.0.0.1:5432", 9000, 5432)]
    [InlineData("RemoteForward 9000 127.0.0.2:5432", 9000, 5432)]
    [InlineData("RemoteForward 0.0.0.0:9000 localhost:5432", 9000, 5432)]
    [InlineData("RemoteForward [::1]:9000 [::1]:5432", 9000, 5432)]
    [InlineData("RemoteForward 9000 5432", 9000, 5432)]
    public void AcceptedForms_AreImported_WithoutDiagnostics(string line, int expectedBind, int expectedLocal)
    {
        var result = ParseForwards(line);

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(expectedBind, candidate.RemoteForwardBindPort);
        Assert.Equal(expectedLocal, candidate.RemoteForwardLocalPort);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is OpenSshDiagnosticCode.RemoteForwardNotImported
            or OpenSshDiagnosticCode.RemoteForwardExtraIgnored);
    }
}
