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
/// ssh_config(5) allows "optional whitespace and exactly one '='" between a keyword and its value.
/// </summary>
public sealed class OpenSshConfigParserEqualsSyntaxTests
{
    [Fact]
    public void Parse_KeywordEqualsValue_IsUnderstood()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName=10.0.0.1\n    User=alice\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("10.0.0.1", candidate.HostName);
        Assert.Equal("alice", candidate.User);
    }

    [Fact]
    public void Parse_KeywordSpaceEqualsSpaceValue_IsUnderstood()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName = 10.0.0.1\n");

        Assert.Equal("10.0.0.1", Assert.Single(result.Candidates).HostName);
    }

    [Fact]
    public void Parse_KeywordSpaceEqualsValue_IsUnderstood()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName 10.0.0.1\n    Port =2222\n");

        Assert.Equal(2222, Assert.Single(result.Candidates).Port);
    }

    [Fact]
    public void Parse_TabSeparator_IsUnderstood()
    {
        var result = OpenSshConfigParser.Parse("Host\tapp\n\tHostName\t10.0.0.1\n\tPort\t=\t2200\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("10.0.0.1", candidate.HostName);
        Assert.Equal(2200, candidate.Port);
    }

    [Theory]
    [InlineData("Host=b")]
    [InlineData("Host = b")]
    public void Parse_HostWithEquals_OpensANewBlock(string hostLine)
    {
        var result = OpenSshConfigParser.Parse(
            $"Host a\n    HostName a.example.com\n{hostLine}\n    HostName b.example.com\n    User bob\n");

        Assert.Equal(["a", "b"], result.Candidates.Select(c => c.Alias).ToArray());
        Assert.Null(result.Candidates[0].User);
        Assert.Equal("bob", result.Candidates[1].User);
    }

    [Fact]
    public void Parse_EqualsInsideTheValue_IsLeftAlone()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    SetEnv FOO=bar\n");

        Assert.Equal(["FOO=bar"], Assert.Single(result.Candidates).EnvironmentVariables);
    }

    [Fact]
    public void Parse_SeparatorEqualsBeforeAnAssignment_KeepsTheAssignment()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    SetEnv=FOO=bar\n");

        Assert.Equal(["FOO=bar"], Assert.Single(result.Candidates).EnvironmentVariables);
    }

    [Fact]
    public void Parse_OnlyOneEqualsIsASeparator()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName==x\n");

        Assert.Equal("=x", Assert.Single(result.Candidates).HostName);
    }

    [Fact]
    public void Parse_QuotedValueAfterEquals_StillLosesItsOuterQuotes()
    {
        var result = OpenSshConfigParser.Parse("Host app\n    HostName=\"10.0.0.1\"\n");

        Assert.Equal("10.0.0.1", Assert.Single(result.Candidates).HostName);
    }

    [Fact]
    public void ParseFile_IncludeEquals_ExpandsTheGlob()
    {
        var root = Path.Combine(Path.GetTempPath(), "heimdall-l6-equals-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "conf.d"));
        try
        {
            File.WriteAllText(Path.Combine(root, "conf.d", "one.conf"), "Host included\n    HostName=10.0.0.7\n");
            var config = Path.Combine(root, "config");
            File.WriteAllText(config, "Include=conf.d/*\nHost direct\n    HostName 10.0.0.8\n");

            var result = OpenSshConfigParser.ParseFile(config, root);

            Assert.Equal(["included", "direct"], result.Candidates.Select(c => c.Alias).ToArray());
            Assert.Equal("10.0.0.7", result.Candidates[0].HostName);
            Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeDirectiveIgnored);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
