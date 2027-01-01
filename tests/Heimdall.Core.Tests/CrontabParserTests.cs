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

using Heimdall.Core.CronJob;

namespace Heimdall.Core.Tests;

public sealed class CrontabParserTests
{
    [Fact]
    public void Parse_Null_ReturnsEmpty()
    {
        Assert.Empty(CrontabParser.Parse(null));
    }

    [Fact]
    public void Parse_Whitespace_ReturnsEmpty()
    {
        Assert.Empty(CrontabParser.Parse(" \r\n\t "));
    }

    [Fact]
    public void Parse_SkipsCommentsAndVariableAssignments()
    {
        const string input = """
# comment
SHELL=/bin/bash
MAILTO=root@example.com
*/5 * * * * /usr/bin/echo hello
""";

        var entries = CrontabParser.Parse(input);

        Assert.Single(entries);
        Assert.Equal("*/5", entries[0].Minute);
        Assert.Equal("/usr/bin/echo hello", entries[0].Command);
    }

    [Fact]
    public void Parse_VariableAssignmentWithSpaces_IsNotSkipped()
    {
        const string input = "0 0 * * * MAILTO = root@example.com";

        var entries = CrontabParser.Parse(input);

        Assert.Single(entries);
        Assert.Equal("MAILTO = root@example.com", entries[0].Command);
    }

    [Theory]
    [InlineData("MAILTO = root")]
    [InlineData("PATH = /usr/bin")]
    [InlineData("MAILTO\t=\troot")]
    [InlineData("\"MAIL TO\" = root")]
    [InlineData("'MAILTO'=root")]
    public void ParseDocument_VariableWithSpacesAroundTheSign_IsNotAnUnreadLine(string line)
    {
        CrontabParseResult result = CrontabParser.ParseDocument(line);

        Assert.Empty(result.Entries);
        Assert.Equal(0, result.UnreadLineCount);
    }

    [Fact]
    public void ParseDocument_TabSeparatedJobWithAnAssignment_IsKeptAsAnEntry()
    {
        CrontabParseResult result = CrontabParser.ParseDocument("0\t1\t*\t*\t*\tFOO=bar /x");

        CrontabEntry entry = Assert.Single(result.Entries);
        Assert.Equal("FOO=bar /x", entry.Command);
        Assert.Equal(0, result.UnreadLineCount);
    }

    [Fact]
    public void Parse_TabsAndExtraSpaces_AreCollapsed()
    {
        const string input = "0\t12\t*\t*\t1-5\t/usr/bin/python   script.py  --flag";

        var entries = CrontabParser.Parse(input);

        Assert.Single(entries);
        Assert.Equal("0", entries[0].Minute);
        Assert.Equal("12", entries[0].Hour);
        Assert.Equal("/usr/bin/python   script.py  --flag", entries[0].Command);
    }

    [Fact]
    public void Parse_LinesWithTooFewFields_AreSkipped()
    {
        const string input = """
0 0 * *
0 0 * * * /ok
""";

        var entries = CrontabParser.Parse(input);

        Assert.Single(entries);
        Assert.Equal("/ok", entries[0].Command);
    }

    [Theory]
    [InlineData("@hourly", "0 * * * *")]
    [InlineData("@daily", "0 0 * * *")]
    [InlineData("@midnight", "0 0 * * *")]
    [InlineData("@weekly", "0 0 * * 0")]
    [InlineData("@monthly", "0 0 1 * *")]
    [InlineData("@yearly", "0 0 1 1 *")]
    [InlineData("@annually", "0 0 1 1 *")]
    public void Parse_Shortcut_IsReadAsItsFiveFields(string shortcut, string fields)
    {
        CrontabEntry entry = Assert.Single(CrontabParser.Parse($"{shortcut} /x/backup.sh --a --b --c --d"));

        Assert.Equal(fields, string.Join(' ', entry.ScheduleFields()));
        Assert.Equal("/x/backup.sh --a --b --c --d", entry.Command);
    }

    [Fact]
    public void Parse_RebootShortcut_IsKeptAsAnEntry()
    {
        var entries = CrontabParser.Parse("@daily /x\n@reboot /y\n0 1 * * * /z");

        Assert.Equal(["/x", "/y", "/z"], entries.Select(entry => entry.Command));
        Assert.Equal("@reboot", entries[1].Minute);
    }

    [Fact]
    public void Parse_PreservesTrimmedRawLine()
    {
        const string input = "   15 6 * * 0 /usr/bin/backup   ";

        var entries = CrontabParser.Parse(input);

        Assert.Single(entries);
        Assert.Equal("15 6 * * 0 /usr/bin/backup", entries[0].RawLine);
    }
}
