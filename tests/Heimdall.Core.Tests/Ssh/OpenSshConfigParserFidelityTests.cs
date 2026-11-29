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
/// Diagnostic origins after Include, jump hosts that inherit the Host * defaults, and the diagnostics
/// that replace what the parser used to drop silently.
/// </summary>
public sealed class OpenSshConfigParserFidelityTests
{
    // ---- Diagnostic origins after Include --------------------------------------------------

    [Fact]
    public void ParseFile_DiagnosticFromAnIncludedFile_NamesItsFileAndItsOwnLine()
    {
        var root = Path.Combine(Path.GetTempPath(), "heimdall-l6-origin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "conf.d"));
        try
        {
            File.WriteAllText(Path.Combine(root, "conf.d", "a.conf"), "Host a\n    HostName 10.0.0.1\n");
            File.WriteAllText(Path.Combine(root, "conf.d", "b.conf"), "# comment\n\nIncludedBogus yes\n");
            File.WriteAllText(Path.Combine(root, "config"), "Include conf.d/*.conf\nRootBogus yes\n");

            var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

            var included = Assert.Single(result.Diagnostics, d => d.Context == "IncludedBogus");
            Assert.Equal(3, included.LineNumber);
            Assert.Equal("b.conf", Path.GetFileName(included.SourceFile));
            var rootDiagnostic = Assert.Single(result.Diagnostics, d => d.Context == "RootBogus");
            Assert.Equal(2, rootDiagnostic.LineNumber);
            Assert.Null(rootDiagnostic.SourceFile);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Parse_FromAString_LeavesTheSourceFileEmpty()
    {
        var result = OpenSshConfigParser.Parse("Bogus yes\n");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(1, diagnostic.LineNumber);
        Assert.Null(diagnostic.SourceFile);
    }

    // ---- Jump hosts ------------------------------------------------------------------------

    [Fact]
    public void Parse_HopWithAnUnsupportedHostNameToken_SkipsEveryHostThatJumpsThroughIt()
    {
        var result = OpenSshConfigParser.Parse(
            """
            Host appone
                HostName appone.example.com
                ProxyJump jump
            Host apptwo
                HostName apptwo.example.com
                ProxyJump good,jump
            Host good
                HostName good.example.com
            Host jump
                HostName %r.example.com
            """);

        // Importing a host without its gateway would dial it directly: it is skipped instead.
        Assert.Equal(["good"], result.Candidates.Select(c => c.Alias).ToArray());
        var skipped = result.Diagnostics
            .Where(d => d.Code == OpenSshDiagnosticCode.HostNameTokenSubstitution && d.Context is "appone" or "apptwo")
            .ToList();
        Assert.Equal(["appone", "apptwo"], skipped.Select(d => d.Context ?? string.Empty).ToArray());
        Assert.All(skipped, d => Assert.Equal(OpenSshDiagnosticLevel.Warning, d.Level));
        Assert.Equal([3, 6], skipped.Select(d => d.LineNumber).ToArray());
        Assert.Contains(
            result.Diagnostics,
            d => d.Code == OpenSshDiagnosticCode.HostNameTokenSubstitution && d.Context == "%r.example.com");
    }

    [Fact]
    public void Parse_HopWithASupportedHostNameToken_StillExpandsIt()
    {
        var result = OpenSshConfigParser.Parse(
            """
            Host app
                HostName app.example.com
                ProxyJump jump
            Host jump
                HostName %h.example.com
            """);

        var hop = Assert.Single(result.Candidates[0].ProxyJumpChain);
        Assert.Equal("jump.example.com", hop.HostName);
    }

    [Fact]
    public void Parse_HopWithoutABlock_InheritsThePortAndUserOfHostStar()
    {
        var result = OpenSshConfigParser.Parse(
            """
            Host app
                HostName app.example.com
                ProxyJump rawjump
            Host *
                Port 2200
                User deploy
            """);

        var hop = Assert.Single(result.Candidates[0].ProxyJumpChain);
        Assert.Equal("rawjump", hop.HostName);
        Assert.Equal(2200, hop.Port);
        Assert.Equal("deploy", hop.User);
    }

    [Fact]
    public void Parse_HopWithABlock_InheritsHostStarOnlyWhereItsOwnBlockIsSilent()
    {
        var result = OpenSshConfigParser.Parse(
            """
            Host app
                HostName app.example.com
                ProxyJump bare,ported,explicit@writtenhop:2300
            Host bare
                HostName bare.example.com
            Host ported
                HostName ported.example.com
                Port 2222
                User own
            Host writtenhop
                HostName written.example.com
                Port 2224
                User blockuser
            Host *
                Port 2200
                User deploy
            """);

        var chain = result.Candidates[0].ProxyJumpChain;
        Assert.Equal(3, chain.Count);
        Assert.Equal((2200, "deploy"), (chain[0].Port, chain[0].User));
        Assert.Equal((2222, "own"), (chain[1].Port, chain[1].User));
        Assert.Equal((2300, "explicit"), (chain[2].Port, chain[2].User));
    }

    [Fact]
    public void Parse_HopWithNoDefaultsAnywhere_UsesPortTwentyTwoAndNoUser()
    {
        var result = OpenSshConfigParser.Parse(
            """
            Host app
                HostName app.example.com
                ProxyJump rawjump
            """);

        var hop = Assert.Single(result.Candidates[0].ProxyJumpChain);
        Assert.Equal(22, hop.Port);
        Assert.Null(hop.User);
    }

    // ---- LocalForward ----------------------------------------------------------------------

    [Theory]
    [InlineData("notaport")]
    [InlineData("8080 db.internal")]
    public void Parse_LocalForwardThatCannotBeImported_IsReported(string value)
    {
        var result = OpenSshConfigParser.Parse($"Host app\n    HostName app.example.com\n    LocalForward {value}\n");

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.LocalForwardNotImported);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal(3, diagnostic.LineNumber);
        Assert.Equal($"app: {value}", diagnostic.Context);
    }

    [Fact]
    public void Parse_LocalForwardThatCanBeImported_IsNotReported()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName app.example.com\n    LocalForward 5432 db.internal:5432\n");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.LocalForwardNotImported);
    }

    // ---- DynamicForward --------------------------------------------------------------------

    [Theory]
    [InlineData("0.0.0.0:1080")]
    [InlineData("*:1080")]
    [InlineData("[::]:1080")]
    [InlineData(":1080")]
    [InlineData("192.168.1.10:1080")]
    public void Parse_DynamicForwardOnANonLoopbackAddress_KeepsThePortAndReportsTheAddress(string value)
    {
        var result = OpenSshConfigParser.Parse($"Host app\n    HostName app.example.com\n    DynamicForward {value}\n");

        Assert.Equal(1080, Assert.Single(result.Candidates).DynamicForwardPort);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.DynamicForwardBindAddressIgnored);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal($"app: {value}", diagnostic.Context);
    }

    [Theory]
    [InlineData("1080")]
    [InlineData("127.0.0.1:1080")]
    [InlineData("localhost:1080")]
    [InlineData("[::1]:1080")]
    public void Parse_DynamicForwardOnLoopbackOrWithoutAddress_IsNotReported(string value)
    {
        var result = OpenSshConfigParser.Parse($"Host app\n    HostName app.example.com\n    DynamicForward {value}\n");

        Assert.Equal(1080, Assert.Single(result.Candidates).DynamicForwardPort);
        Assert.DoesNotContain(
            result.Diagnostics,
            d => d.Code is OpenSshDiagnosticCode.DynamicForwardBindAddressIgnored
                or OpenSshDiagnosticCode.DynamicForwardNotImported
                or OpenSshDiagnosticCode.DynamicForwardExtraIgnored);
    }

    [Fact]
    public void Parse_DynamicForwardWithoutAValidPort_IsReported()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName app.example.com\n    DynamicForward /tmp/socks.sock\n");

        Assert.Null(Assert.Single(result.Candidates).DynamicForwardPort);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.DynamicForwardNotImported);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal("app: /tmp/socks.sock", diagnostic.Context);
    }

    [Fact]
    public void Parse_SecondDynamicForward_IsIgnoredAndReported_FirstWins()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n    HostName app.example.com\n    DynamicForward 1080\n    DynamicForward 1081\n");

        Assert.Equal(1080, Assert.Single(result.Candidates).DynamicForwardPort);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.DynamicForwardExtraIgnored);
        Assert.Equal(OpenSshDiagnosticLevel.Info, diagnostic.Level);
        Assert.Equal(4, diagnostic.LineNumber);
        Assert.Equal("app: 1081", diagnostic.Context);
    }

    // ---- IdentityFile and CertificateFile tokens -------------------------------------------

    [Theory]
    [InlineData("IdentityFile", "%d/.ssh/id_ed25519")]
    [InlineData("IdentityFile", "C:/keys/%u_key")]
    [InlineData("CertificateFile", "%d/.ssh/id-cert.pub")]
    public void Parse_KeyPathWithAnUnexpandedToken_IsReportedAndKeptAsWritten(string directive, string path)
    {
        var result = OpenSshConfigParser.Parse($"Host app\n    HostName app.example.com\n    {directive} {path}\n");

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IdentityFileTokenNotExpanded);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal(3, diagnostic.LineNumber);
        Assert.Equal($"app: {path}", diagnostic.Context);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(path, directive == "IdentityFile" ? candidate.IdentityFile : candidate.CertificateFile);
    }

    [Theory]
    [InlineData("C:/keys/100%%_key")]
    [InlineData("~/.ssh/id_ed25519")]
    [InlineData("C:/keys/plain_key")]
    public void Parse_KeyPathWithoutAToken_IsNotReported(string path)
    {
        var result = OpenSshConfigParser.Parse($"Host app\n    HostName app.example.com\n    IdentityFile {path}\n");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IdentityFileTokenNotExpanded);
    }

    [Fact]
    public void Parse_SecondIdentityFileWithAToken_IsNotReported_BecauseItNeverApplies()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n    HostName app.example.com\n    IdentityFile C:/keys/first\n    IdentityFile %d/second\n");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IdentityFileTokenNotExpanded);
    }
}
