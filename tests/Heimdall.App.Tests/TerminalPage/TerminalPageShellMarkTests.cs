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

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.App.Views;

namespace Heimdall.App.Tests.TerminalPage;

/// <summary>
/// The shell-integration sequences (OSC 133, 7 and 52) on the shipped page and the shipped
/// xterm.js: nothing between the sequence and the host message is a stand-in.
/// </summary>
public sealed class TerminalPageShellMarkTests
{
    private const string Escape = "\u001b";
    private const string Bell = "\u0007";
    private const string PromptStart = Escape + "]133;A" + Bell;
    private const string OutputStart = Escape + "]133;C" + Bell;
    private const string Succeeded = Escape + "]133;D;0" + Bell;
    private const string Failed = Escape + "]133;D;3" + Bell;
    private const string Prompt = "user@box:~$ ";
    private const string CopyRequest = "copy-last-command-output:";
    private const string LastOutputPrefix = "last-cmd-output:";
    private const string CwdPrefix = "cwd:";
    private const string Osc52Prefix = "osc52-write:";
    private const string DonePrefix = "cmd-done:";
    private const int PageScrollbackLines = 10_000;
    private const int MaxPromptMarks = 500;

    // The three markers a running command and the last finished one can hold besides the prompts.
    private const int OutputMarkers = 4;

    [NodeFact]
    public void TheShippedXtermRegistersOscHandlersOnItsParserOnly()
    {
        TerminalPageResult result = Run(Data(Cwd("host", "/var/log")));

        Assert.Equal("undefined", result.Api.Terminal);
        Assert.Equal("function", result.Api.Parser);
        Assert.Equal(["/var/log"], Directories(result));
    }

    [NodeFact]
    public void TheCopyIsTheOutput_WithoutTheNextPrompt()
    {
        TerminalPageResult result = Run(
            Data(Command("ls", "alpha\r\nbeta\r\n", Succeeded)),
            Host(CopyRequest));

        Assert.Equal("alpha\nbeta", Copied(result));
    }

    [NodeFact]
    public void OutputWithoutAFinalNewline_KeepsItsText_AndLosesThePrompt()
    {
        TerminalPageResult result = Run(
            Data(Command("printf foo", "foo", Succeeded)),
            Host(CopyRequest));

        Assert.Equal("foo", Copied(result));
    }

    [NodeFact]
    public void ACommandWithNoOutput_CopiesNothing()
    {
        TerminalPageResult result = Run(
            Data(Command("true", string.Empty, Succeeded)),
            Host(CopyRequest));

        Assert.Equal(string.Empty, Copied(result));
    }

    [NodeFact]
    public void OutputThatFillsOrWrapsTheRow_ComesBackWhole()
    {
        string exact = new('e', 80);
        string wrapped = new('w', 200);

        Assert.Equal(exact, Copied(Run(Data(Command("a", exact, Succeeded)), Host(CopyRequest))));
        Assert.Equal(wrapped, Copied(Run(Data(Command("b", wrapped + "\r\n", Succeeded)), Host(CopyRequest))));
    }

    [NodeFact]
    public void ALastCommandWhoseOutputWasCleared_IsNotReplacedByAnOlderOne()
    {
        TerminalPageResult result = Run(
            Data(Command("first", "older\r\n", Succeeded)),
            Data(PromptStart + Prompt + "clear\r\n" + OutputStart + Escape + "[H" + Escape + "[2J" + Escape + "[3J" + Succeeded),
            Host(CopyRequest));

        Assert.Equal(string.Empty, Copied(result));
    }

    [NodeFact]
    public void OutputLongerThanTheScrollback_CopiesNothing()
    {
        string flood = string.Concat(Enumerable.Repeat("line\r\n", PageScrollbackLines + 100));

        TerminalPageResult result = Run(
            Data(Command("first", "older\r\n", Succeeded)),
            Data(Command("yes", flood, Succeeded)),
            Host(CopyRequest));

        Assert.Equal(string.Empty, Copied(result));
    }

    [NodeFact]
    public void AMissingEndMark_DoesNotReturnTheCommandBefore()
    {
        TerminalPageResult result = Run(
            Data(Command("first", "older\r\n", Succeeded)),
            Data(PromptStart + Prompt + "ssh x\r\n" + OutputStart + "newer\r\n" + PromptStart + Prompt),
            Host(CopyRequest));

        Assert.Equal(string.Empty, Copied(result));
    }

    [NodeFact]
    public void ARunningCommandWhosePromptLeftTheScrollback_StillCopies()
    {
        string head = string.Concat(Enumerable.Repeat("head\r\n", 200));
        string tail = string.Concat(Enumerable.Repeat("tail\r\n", PageScrollbackLines - 100));

        TerminalPageResult result = Run(
            Data(PromptStart + Prompt + "run\r\n" + head + OutputStart + "kept\r\n" + tail),
            Key("ArrowUp"),
            Data(Succeeded + PromptStart + Prompt),
            Host(CopyRequest));

        Assert.StartsWith("kept\ntail\n", Copied(result), StringComparison.Ordinal);
    }

    [NodeFact]
    public void AColumnResize_KeepsColumnZeroMarks_AndDropsTheOthers()
    {
        string whole = Command("ls", "alpha\r\nbeta\r\n", Succeeded);
        string partial = Command("printf", "foo", Succeeded);

        Assert.Equal("alpha\nbeta", Copied(Run(Data(whole), Host("resize-cols-rows:40,24"), Host(CopyRequest))));
        Assert.Equal("foo", Copied(Run(Data(partial), Host("resize-cols-rows:80,10"), Host(CopyRequest))));
        Assert.Equal(string.Empty, Copied(Run(Data(partial), Host("resize-cols-rows:40,24"), Host(CopyRequest))));
    }

    [NodeFact]
    public void AFullReset_ForgetsEveryMark_AndLaterMarksWork()
    {
        string commands = Command("a", "one\r\n", Succeeded) + Command("b", Lines(40), Succeeded);
        // The reset the replay player sends on every seek.
        string reset = Escape + "[?1049l" + Escape + "[0m" + Escape + "c";

        TerminalPageResult cleared = Run(Data(commands), Data(reset + Lines(60)), Key("ArrowUp"), Key("ArrowDown"), Host(CopyRequest));
        Assert.Equal(string.Empty, Copied(cleared));
        Assert.DoesNotContain(cleared.Scrolls, line => line >= 0);
        Assert.Equal(0, cleared.LiveMarkers);

        TerminalPageResult again = Run(Data(commands), Data(reset), Data(reset + Command("c", "fresh\r\n", Succeeded)), Host(CopyRequest));
        Assert.Equal("fresh", Copied(again));
    }

    [NodeFact]
    public void TheArrowsJumpToThePromptMarks()
    {
        TerminalPageResult result = Run(
            Data(Command("a", Lines(40), Succeeded) + Lines(40)),
            Key("ArrowUp"));

        Assert.Equal([41], result.Scrolls);
    }

    [NodeFact]
    public void MarksFromTheAlternateScreen_AreIgnored()
    {
        TerminalPageResult inside = Run(
            Data(Escape + "[?1049h" + PromptStart + OutputStart + "x\r\n" + Succeeded + Escape + "[?1049l"),
            Host(CopyRequest));
        Assert.Equal(string.Empty, Copied(inside));
        Assert.Equal(0, inside.DecorationCount);

        TerminalPageResult around = Run(
            Data(PromptStart + Prompt + "vim\r\n" + OutputStart + Escape + "[?1049h" + "screen" + Escape + "[?1049l"
                + "saved\r\n" + Succeeded + PromptStart + Prompt),
            Host(CopyRequest));
        Assert.Equal("saved", Copied(around));
    }

    [NodeFact]
    public void HostileMarks_StayBounded_AndTheTerminalKeepsWriting()
    {
        TerminalPageResult result = Run(
            Data(PromptStart + Repeat(OutputStart, 100_000)),
            Data(Repeat(PromptStart, 100_000)),
            Data(Repeat(PromptStart + Succeeded + "\r\n", 2_000)),
            Data("after"));

        Assert.True(result.LiveMarkers <= MaxPromptMarks + OutputMarkers, $"live markers: {result.LiveMarkers}");
        Assert.DoesNotContain(result.Posted, message => message.StartsWith(DonePrefix, StringComparison.Ordinal));
        Assert.Equal("after", result.Lines[^1]);
    }

    [NodeFact]
    public void APayloadNoHandlerCanRead_NeverStopsTheTerminal()
    {
        string large = new('A', 3 * 1024 * 1024);
        string[] payloads =
        [
            "7;file://host/%E0%A4%A", "7;file://host/%", "7;", "7;" + large, "7;file://host/" + large,
            "52;", "52;c", "52;c;" + large, "133;", "133;;;", "133;D;x", "133;" + large, "7;file://host/\ud800",
        ];

        List<object> steps = [];
        for (int index = 0; index < payloads.Length; index++)
        {
            steps.Add(Data(Escape + "]" + payloads[index] + Bell + $"alive{index}\r\n"));
        }

        // A sequence cut between two messages.
        steps.Add(Data(Escape + "]133;"));
        steps.Add(new { drain = true });
        steps.Add(Data("A" + Bell + "cut"));

        TerminalPageResult result = Run([.. steps]);

        Assert.Equal(
            [.. Enumerable.Range(0, payloads.Length).Select(index => $"alive{index}"), "cut"],
            result.Lines);
    }

    [NodeFact]
    public void MarksCarryingShellParameters_AreAccepted()
    {
        string start = Escape + "]133;C;cmdline_url=" + new string('a', 2_000) + Bell;

        TerminalPageResult result = Run(
            Data(Escape + "]133;A;click_events=1" + Bell + Prompt + "ls\r\n" + start + "out\r\n" + Succeeded),
            Host(CopyRequest));

        Assert.Equal("out", Copied(result));
    }

    [NodeFact]
    public void ALongCommand_IsReportedOnce_FromTheHostThresholdOn()
    {
        Assert.Equal([DonePrefix + "3:12000"], Done(TimedCommand(12_000)));
        Assert.Equal(
            [$"{DonePrefix}3:{EmbeddedSshView.LongCommandAlertThresholdMs}"],
            Done(TimedCommand(EmbeddedSshView.LongCommandAlertThresholdMs)));
        Assert.Empty(Done(TimedCommand(EmbeddedSshView.LongCommandAlertThresholdMs - 1)));

        TerminalPageResult unstarted = Run(
            new { clock = 0 },
            Data(PromptStart + Prompt),
            new { drain = true },
            new { clock = 60_000 },
            Data(Failed));
        Assert.Empty(Done(unstarted));
    }

    [NodeFact]
    public void EachFinishedCommand_MarksItsPrompt_InAColourAndAWidthOfItsOwn()
    {
        TerminalPageResult result = Run(Data(Command("a", "x\r\n", Succeeded) + Command("b", "y\r\n", Failed)));

        Assert.Equal(2, result.DecorationCount);
        Assert.Equal([0, 2], result.Decorations.Select(decoration => decoration.Line));
        string success = result.Decorations[0].Style["borderLeft"];
        string failure = result.Decorations[1].Style["borderLeft"];
        Assert.StartsWith("2px solid #", success, StringComparison.Ordinal);
        Assert.StartsWith("4px solid #", failure, StringComparison.Ordinal);
        Assert.NotEqual(success[3..], failure[3..]);
    }

    [NodeFact]
    public void ThePromptBars_SitInTheLeftPadding_AndCoverNoCharacter()
    {
        string page = EmbeddedSshView.BuildReadOnlyTerminalHtml(null, null);
        Match rule = Regex.Match(page, @"^\s*\.xterm \{[^}]*?padding:\s*(\d+)px;", RegexOptions.Multiline);
        Assert.True(rule.Success, "The page no longer pads the terminal.");
        int padding = int.Parse(rule.Groups[1].Value, CultureInfo.InvariantCulture);

        TerminalPageResult result = Run(Data(Command("a", "x\r\n", Succeeded) + Command("b", "y\r\n", Failed)));

        Assert.Equal(2, result.DecorationCount);
        foreach (TerminalPageDecoration decoration in result.Decorations)
        {
            // The decoration starts on column 0: only a bar wholly left of it covers nothing.
            Assert.Equal($"-{padding}px", decoration.Style.GetValueOrDefault("marginLeft"));
            int width = int.Parse(decoration.Style["borderLeft"].Split("px")[0], CultureInfo.InvariantCulture);
            Assert.InRange(width, 1, padding);
        }
    }

    [NodeFact]
    public void ThePromptBar_IsAsTallAsARowIsNow()
    {
        TerminalPageResult result = Run(Data(Command("a", "x\r\n", Succeeded)));

        // xterm sizes a decoration once; the font shrinks and grows afterwards. 9 px is the harness row.
        Assert.Equal("9px", Assert.Single(result.Decorations).Style.GetValueOrDefault("height"));
    }

    [NodeFact]
    public void AHeldPaneScrolledBackToColumnZero_ShowsTheGutterOfTheBars()
    {
        // 80 columns of 8 px in a 200 px pane: the end of a long line scrolls the pane right.
        object pane = new { pane = new { clientWidth = 200, clientHeight = 1000 } };
        string longLine = new('x', 60);

        TerminalPageResult scrolled = Run(pane, Host("hold-grid:80,24"), Data(longLine));
        TerminalPageResult back = Run(pane, Host("hold-grid:80,24"), Data(longLine), new { drain = true }, Data("\r"));

        Assert.Empty(back.Errors);
        Assert.True(scrolled.PaneScrollLeft > 0, "The long line did not scroll the pane.");
        // Column 0 starts at the left padding: scrolled there, the bars left of it are hidden.
        Assert.Equal(0, back.PaneScrollLeft);
    }

    [NodeFact]
    public void APromptArrivingWithTheLineBreak_ScrollsTheHeldPaneBackToTheBars()
    {
        object pane = new { pane = new { clientWidth = 200, clientHeight = 1000 } };

        // One write leaves the cursor after the prompt, never on column 0. The shorter line
        // scrolls the pane less than the width of the prompt, the longer one more.
        foreach (int length in new[] { 26, 60 })
        {
            TerminalPageResult result = Run(
                pane,
                Host("hold-grid:80,24"),
                Data(new string('x', length)),
                new { drain = true },
                Data("\r\n" + Prompt));

            Assert.Empty(result.Errors);
            Assert.Equal(0, result.PaneScrollLeft);
        }
    }

    [NodeFact]
    public void OutputDroppedUnderAFlood_LeavesNoCommandToCopy()
    {
        TerminalPageResult result = Run(
            Data(PromptStart + Prompt + "cat big\r\n" + OutputStart),
            new { flood = new { line = "flood " + new string('x', 72), linesPerMessage = 13_000, messages = 60 } },
            Data("tail\r\n" + Succeeded + PromptStart + Prompt),
            Host(CopyRequest));

        Assert.Contains(result.Writes, text => text.Contains("Output was dropped", StringComparison.Ordinal));
        Assert.Equal(string.Empty, Copied(result));
    }

    [NodeFact]
    public void TheDirectory_IsPostedForTheFirstHostOnly()
    {
        TerminalPageResult result = Run(
            Data(Cwd("host", "/srv/my%20d%C3%A9p%C3%B4t")),
            Data(Cwd("inner", "/root")),
            Data(Cwd("HOST", "/srv")),
            Data(Escape + "]7;kitty-shell-cwd://host/tmp" + Bell),
            Data(Cwd("host", "/bad%zz")),
            Data(Cwd("host", "/" + new string('a', 40_960))),
            Data(Cwd("host", "/back")));

        Assert.Equal(
            ["/srv/my d\u00e9p\u00f4t", string.Empty, "/srv", string.Empty, string.Empty, string.Empty, "/back"],
            Directories(result));
    }

    [NodeFact]
    public void AClipboardPayloadCutOverSeveralMessages_IsNotRewrittenByHighlighting()
    {
        // The rule matches inside the payload itself.
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('p', 900)));
        string sequence = Escape + "]52;c;" + payload + Bell;

        List<object> steps =
        [
            Host("set-highlight-rules:[{\"pattern\":\"cHBw\",\"flags\":\"g\",\"ansi\":\"\\u001b[31m\"}]"),
            Host("set-highlights:true"),
        ];
        for (int offset = 0; offset < sequence.Length; offset += 300)
        {
            steps.Add(Data(sequence.Substring(offset, Math.Min(300, sequence.Length - offset))));
            steps.Add(new { drain = true });
        }

        TerminalPageResult result = Run([.. steps]);

        Assert.Equal([Osc52Prefix + payload], Clipboard(result));
    }

    [NodeFact]
    public void TheClipboardSequence_PostsWritesOnly_UpToItsCap()
    {
        string atCap = new('A', EmbeddedSshView.MaxOsc52Base64Length);

        TerminalPageResult result = Run(
            Data(Escape + "]52;c;?" + Bell),
            Data(Escape + "]52;c;" + Bell),
            Data(Escape + "]52;c;" + atCap + "AAAA" + Bell),
            Data(Escape + "]52;c;" + atCap + Bell));

        Assert.Equal([Osc52Prefix + atCap], Clipboard(result));
    }

    private static TerminalPageResult TimedCommand(long durationMs) => Run(
        new { clock = 0 },
        Data(PromptStart + Prompt + "sleep\r\n" + OutputStart),
        new { drain = true },
        new { clock = durationMs },
        Data(Failed));

    // A command as an integrated shell draws it, followed by the next prompt.
    private static string Command(string line, string output, string end)
        => PromptStart + Prompt + line + "\r\n" + OutputStart + output + end + PromptStart + Prompt;

    private static string Cwd(string host, string encodedPath)
        => Escape + "]7;file://" + host + encodedPath + Bell;

    private static string Lines(int count) => Repeat("row\r\n", count);

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static object Data(string data) => new { data };

    private static object Host(string host) => new { host };

    private static object Key(string key) => new { key };

    private static TerminalPageResult Run(params object[] steps)
    {
        List<object> all = [];
        foreach (object step in steps)
        {
            all.Add(step);
            all.Add(new { drain = true });
        }

        TerminalPageResult result = TerminalPageHarness.Run([.. all]);
        Assert.Empty(result.Errors);
        return result;
    }

    private static string Copied(TerminalPageResult result)
    {
        string message = Assert.Single(result.Posted, posted => posted.StartsWith(LastOutputPrefix, StringComparison.Ordinal));
        string payload = message[LastOutputPrefix.Length..];
        return payload.Length == 0 ? string.Empty : Decode(payload[2..]);
    }

    private static string[] Directories(TerminalPageResult result) =>
    [
        .. result.Posted
            .Where(posted => posted.StartsWith(CwdPrefix, StringComparison.Ordinal))
            .Select(posted => Decode(posted[CwdPrefix.Length..]))
    ];

    private static string[] Done(TerminalPageResult result)
        => [.. result.Posted.Where(posted => posted.StartsWith(DonePrefix, StringComparison.Ordinal))];

    private static string[] Clipboard(TerminalPageResult result)
        => [.. result.Posted.Where(posted => posted.StartsWith(Osc52Prefix, StringComparison.Ordinal))];

    private static string Decode(string base64) => Encoding.UTF8.GetString(Convert.FromBase64String(base64));
}
