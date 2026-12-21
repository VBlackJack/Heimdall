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

/// <summary>Environment and remote command, written for OpenSSH and read back by Heimdall.</summary>
public sealed class SshConfigExportRoundTripTests
{
    [Fact]
    public void ExportSingleHost_QuotesAVariableHoldingAnApostrophe()
    {
        Assert.Contains("SetEnv \"A=it's\"", Export(["A=it's"], command: null), StringComparison.Ordinal);
    }

    [Fact]
    public void ExportSingleHost_DoublesPercentAndAsksForATerminal()
    {
        string block = Export([], "date +%F");

        Assert.Contains("RemoteCommand date +%%F", block, StringComparison.Ordinal);
        Assert.Contains("RequestTTY yes", block, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportSingleHost_WithoutACommand_AsksForNoTerminal()
    {
        Assert.DoesNotContain("RequestTTY", Export(["A=1"], command: null), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("date +%F")]
    [InlineData("printf '%%s %h'")]
    [InlineData("echo 'a # b' && echo \"c # d\"")]
    [InlineData("\"/opt/my tools/run\" --name \"x\"")]
    public void ExportThenImport_KeepsTheRemoteCommand(string command)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(Export([], command));

        Assert.Equal(command, Assert.Single(result.Candidates).RemoteCommand);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.UnknownDirectiveIgnored);
    }

    [Theory]
    [InlineData("A=1", "B=two words")]
    [InlineData("A=two words", "B=x # y")]
    [InlineData("A=it's", "B=")]
    public void ExportThenImport_KeepsEveryVariable(string first, string second)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(Export([first, second], command: null));

        Assert.Equal([first, second], Assert.Single(result.Candidates).EnvironmentVariables);
    }

    [Theory]
    [InlineData("uptime %h", "uptime %h")]
    [InlineData("date +%%F", "date +%F")]
    [InlineData("htop # monitor", "htop")]
    [InlineData("\"tmux a\"", "tmux a")]
    public void Parse_HandWrittenRemoteCommand(string written, string expected)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  RemoteCommand {written}\n");

        Assert.Equal(expected, Assert.Single(result.Candidates).RemoteCommand);
    }

    private static string Export(IReadOnlyList<string> variables, string? command)
        => SshConfigExporter.ExportSingleHost(new SshConfigHostEntry(
            "web",
            "web.test",
            EnvironmentVariables: variables,
            StartupCommand: command));
}
