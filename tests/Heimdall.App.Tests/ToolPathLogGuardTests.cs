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

using System.IO;
using System.Text.RegularExpressions;

namespace Heimdall.App.Tests;

/// <summary>
/// Source guard over the files that launch or locate an external tool: no log call writes a tool
/// path (the Windows account name and the install layout travel with it), whether through a hole,
/// through a concatenation, or through a two-argument logger overload that appends the exception
/// message.
/// </summary>
/// <remarks>
/// The scanner is a copy of the lexer in <c>SshHandlerHostLogGuardTests</c>: that one is private
/// and answers to the SSH handler scope, this one answers to the tool launchers. It understands
/// comments, character literals, regular, verbatim and raw strings (interpolated or not) and
/// nested holes, so a quote, a parenthesis or a brace inside a literal never moves the end of a
/// call. The delegates <c>_logInfo</c> and <c>_logWarning</c> count as log calls too.
/// </remarks>
public sealed class ToolPathLogGuardTests
{
    private const string CSharpExtension = ".cs";

    // Floor: measured on 2026-12-05 after the change, 89 log calls across the nine files.
    private const int LogCallFloor = 85;

    private static readonly string[] SourcePaths =
    {
        @"src\Heimdall.App\Services\PlinkHostKeyProbe.cs",
        @"src\Heimdall.App\Services\ConnectionHelpers.cs",
        @"src\Heimdall.App\Services\Handlers\PlinkCompatibilityAttestation.cs",
        @"src\Heimdall.App\Services\ExternalToolLaunchService.cs",
        @"src\Heimdall.App\Services\Handlers\LocalShellHandler.cs",
        @"src\Heimdall.App\Services\X11ServerManager.cs",
        @"src\Heimdall.Core\Security\CommandCredentialProvider.cs",
        @"src\Heimdall.Ssh\Plink\PlinkTunnelRunner.cs",
        @"src\Heimdall.App\Services\TunnelService.cs",
    };

    private static readonly Regex LogCallStart = new(
        @"(?:FileLogger\s*\.\s*\w+|\b_log(?:Info|Warning))\s*\(",
        RegexOptions.Compiled);

    // A tool path, or the local that holds a candidate one, written into a log line.
    private static readonly Regex ForbiddenPathHole = new(
        @"(?i)\b\w*(path|filename|exe|executable|launcher)\b|\bcandidate\b",
        RegexOptions.Compiled);

    // An exception message can carry a path, a host or a user name. No call writes one now: the
    // exception goes to the log overload, which writes its types and codes. The list stays so that
    // a call parked for an owner decision has a place; each entry is a file plus a fragment of the
    // call's literal text, never a line number, and an entry that matches no call fails the guard.
    private static readonly (string File, string Fragment)[] ParkedMessageCalls = Array.Empty<(string File, string Fragment)>();

    // The one second argument that is allowed: the exception, as a plain variable, which the overload
    // reduces to its types and codes.
    private static readonly Regex BareVariable = new(@"^\s*@?\w+\s*$", RegexOptions.Compiled);

    private static readonly Regex RawLogCall = new(@"FileLogger\s*\.\s*Log\s*\(", RegexOptions.Compiled);

    private static readonly Regex ExceptionMessage = new(@"(?i)\.Message\b", RegexOptions.Compiled);

    // The probe sees the host, the port and the fingerprint of the server it questions; none of
    // them may reach its log.
    private const string ProbeSourceName = "PlinkHostKeyProbe.cs";

    private static readonly Regex ProbeIdentityHole = new(
        @"(?i)\b(host|port|fingerprint)\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoUnparkedLogCallWritesAnExceptionMessage()
    {
        List<string> offenders = MessageOffenders(AllCalls(), ParkedMessageCalls);

        Assert.True(
            offenders.Count == 0,
            "A log call writes an exception message:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryParkedMessageCallStillExists()
    {
        List<string> stale = StaleParkedEntries(AllCalls(), ParkedMessageCalls);

        Assert.True(
            stale.Count == 0,
            "These parked entries match no call that writes an exception message; remove them:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, stale));
    }

    [Fact]
    public void NoProbeLogCallWritesTheHostThePortOrAFingerprint()
    {
        List<string> offenders = ProbeIdentityOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A host key probe log call writes the host, the port or a fingerprint:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void AnUnparkedExceptionMessageIsCaught()
    {
        List<LogCall> calls = CallsIn("Other.cs", """FileLogger.Warn($"lookup: {ex.Message}");""");

        Assert.True(MessageOffenders(calls, ParkedMessageCalls).Count > 0, "An exception message went unnoticed.");
    }

    [Fact]
    public void AParkedExceptionMessageIsAllowedAndAStaleEntryIsReported()
    {
        List<LogCall> calls = CallsIn("Shell.cs", """FileLogger.Warn($"[Shell] lookup: {ex.Message}");""");
        (string File, string Fragment)[] matching = { ("Shell.cs", "] lookup") };
        (string File, string Fragment)[] stale = { ("Shell.cs", "] no such call") };

        Assert.True(
            MessageOffenders(calls, matching).Count == 0 && StaleParkedEntries(calls, matching).Count == 0,
            "A parked call was refused or reported stale.");
        Assert.True(StaleParkedEntries(calls, stale).Count == 1, "A stale parked entry went unnoticed.");
        Assert.True(MessageOffenders(calls, stale).Count > 0, "An unmatched entry parked a call.");
    }

    [Fact]
    public void AProbeHostPortOrFingerprintHoleIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"Host key probe: {host}:{port}");""",
            """FileLogger.Info($"Extracted {fingerprint}");""",
        };

        List<string> missed = fixtures
            .Where(fixture => ProbeIdentityOffenders(CallsIn(ProbeSourceName, fixture)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A probe identity hole went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void NoLogCallWritesAToolPath()
    {
        List<string> offenders = PathOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A tool launcher log call writes a path:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void NoFileLoggerCallPassesAnythingButAnExceptionVariableAsASecondArgument()
    {
        List<string> offenders = SecondArgumentOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A FileLogger call passes a second argument that is not a bare exception variable (the overload writes the types and codes, never the text):"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void NoSourceFileCallsTheRawLogMethodByName()
    {
        string root = FindRepoRoot();
        List<string> offenders = Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(path => RawLogCall.IsMatch(Lex(File.ReadAllText(path)).Code))
            .Select(path => Path.GetRelativePath(root, path))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "FileLogger.Log takes a ready-made line and bypasses the exception overloads; call Debug, Info, Warn or Error:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheRawLogMethodIsRecognisedInCodeAndNotInTextOrComments()
    {
        Assert.Matches(RawLogCall, Lex("""Core.Logging.FileLogger . Log("WARN", text);""").Code);
        Assert.DoesNotMatch(RawLogCall, Lex("""Show("FileLogger.Log(x)"); // FileLogger.Log(y)""").Code);
        Assert.DoesNotMatch(RawLogCall, Lex("""FileLogger.Warn("x", ex);""").Code);
    }

    [Fact]
    public void EverySourceFileWasReachedAndCarriesALogCall()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();

        List<string> withoutCalls = SourcePaths
            .Select(Path.GetFileName)
            .Where(name => name is not null && (!byFile.ContainsKey(name) || byFile[name].Count < 1))
            .Select(name => name!)
            .ToList();

        Assert.True(
            withoutCalls.Count == 0,
            "These source files were not reached or carry no log call:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, withoutCalls));
    }

    [Fact]
    public void TheGuardFoundTheLogCalls()
    {
        int total = AllCalls().Count;

        Assert.True(
            total >= LogCallFloor,
            $"Only {total} log calls were found, the guard expects at least {LogCallFloor}.");
    }

    [Fact]
    public void AnInterpolatedPathIsCaught()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Info($"Using {embeddedPath}");""");

        Assert.True(PathOffenders(calls).Count > 0, "An interpolated path went unnoticed.");
    }

    [Fact]
    public void AConcatenatedPathIsCaught()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Info("Using " + psi.FileName);""");

        Assert.True(PathOffenders(calls).Count > 0, "A concatenated path went unnoticed.");
    }

    [Fact]
    public void ACandidateHoleIsCaughtInADelegateLogCall()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """_logWarning($"override rejected: {candidate}");""");

        Assert.True(
            calls.Count == 1 && PathOffenders(calls).Count > 0,
            "A candidate path written through a log delegate went unnoticed.");
    }

    [Fact]
    public void ASecondArgumentThatIsNotABareExceptionVariableIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Error("Launch failed", ex.Message);""",
            """FileLogger.Error("Launch failed", ex.ToString());""",
            """FileLogger.Error("Launch failed", $"{ex}");""",
            """FileLogger.Error("Launch failed", ex, extra);""",
        };

        List<string> missed = fixtures
            .Where(fixture => SecondArgumentOffenders(CallsIn("fixture.cs", fixture)).Count == 0)
            .ToList();

        Assert.True(missed.Count == 0, "A second argument went unnoticed in: " + string.Join(" | ", missed));
    }

    [Fact]
    public void AnExceptionVariablePassedToAnOverloadIsAllowed()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Error("Launch failed", ex);""");

        Assert.True(
            calls.Count == 1 && SecondArgumentOffenders(calls).Count == 0 && MessageOffenders(calls, ParkedMessageCalls).Count == 0,
            "The exception overload was refused.");
    }

    [Fact]
    public void AToolWordInsideALiteralIsNotAnOffence()
    {
        List<LogCall> calls = CallsIn(
            "fixture.cs",
            """FileLogger.Info($"Using the bundled plink; the path is not written ({count} candidate files).");""");

        Assert.True(
            calls.Count == 1 && PathOffenders(calls).Count == 0 && SecondArgumentOffenders(calls).Count == 0,
            "A literal word without a hole was flagged.");
    }

    private static List<LogCall> AllCalls() => CallsByFile().Values.SelectMany(calls => calls).ToList();

    private static Dictionary<string, List<LogCall>> CallsByFile()
    {
        string root = FindRepoRoot();
        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string relative in SourcePaths)
        {
            string path = Path.Combine(root, relative);
            Assert.True(path.EndsWith(CSharpExtension, StringComparison.Ordinal), $"Not a C# file: {path}");
            string name = Path.GetFileName(path);
            byFile[name] = CallsIn(name, ReadSource(path));
        }

        return byFile;
    }

    private static List<string> PathOffenders(IEnumerable<LogCall> calls)
    {
        List<string> offenders = new();
        foreach (LogCall call in calls)
        {
            foreach (string hole in call.Holes)
            {
                if (ForbiddenPathHole.IsMatch(hole))
                {
                    offenders.Add($"{call.File}: {hole} in: {Compact(call.Raw)}");
                }
            }

            foreach (Match found in ForbiddenPathHole.Matches(call.Code))
            {
                offenders.Add($"{call.File}: {found.Value} (outside any literal) in: {Compact(call.Raw)}");
            }
        }

        return offenders;
    }

    private static bool IsParked(LogCall call, (string File, string Fragment)[] parked) =>
        parked.Any(entry => entry.File == call.File
            && call.Raw.Contains(entry.Fragment, StringComparison.Ordinal));

    private static bool WritesAMessage(LogCall call) =>
        call.Holes.Any(hole => ExceptionMessage.IsMatch(hole)) || ExceptionMessage.IsMatch(call.Code);

    private static List<string> MessageOffenders(IEnumerable<LogCall> calls, (string File, string Fragment)[] parked) =>
        calls
            .Where(call => WritesAMessage(call) && !IsParked(call, parked))
            .Select(call => $"{call.File}: {Compact(call.Raw)}")
            .ToList();

    private static List<string> StaleParkedEntries(IEnumerable<LogCall> calls, (string File, string Fragment)[] parked)
    {
        List<LogCall> messageCalls = calls.Where(WritesAMessage).ToList();
        return parked
            .Where(entry => !messageCalls.Any(call => call.File == entry.File
                && call.Raw.Contains(entry.Fragment, StringComparison.Ordinal)))
            .Select(entry => $"{entry.File}: {entry.Fragment}")
            .ToList();
    }

    private static List<string> ProbeIdentityOffenders(IEnumerable<LogCall> calls) =>
        calls
            .Where(call => call.File == ProbeSourceName)
            .SelectMany(call => call.Holes
                .Where(hole => ProbeIdentityHole.IsMatch(hole))
                .Select(hole => $"{hole} in: {Compact(call.Raw)}"))
            .ToList();

    private static List<string> SecondArgumentOffenders(IEnumerable<LogCall> calls) =>
        calls
            .Where(call => call.Code.StartsWith("FileLogger", StringComparison.Ordinal))
            .Where(call => SecondArgumentOf(call.Code) is { } second && !BareVariable.IsMatch(second))
            .Select(call => $"{call.File}: {Compact(call.Raw)}")
            .ToList();

    private static List<LogCall> CallsIn(string file, string source)
    {
        LexedSource lexed = Lex(source);
        List<LogCall> calls = new();
        foreach (Match start in LogCallStart.Matches(lexed.Code))
        {
            int end = ArgumentsEnd(lexed.Code, start.Index + start.Length);
            List<string> holes = lexed.Holes
                .Where(hole => hole.Offset >= start.Index && hole.Offset < end)
                .Select(hole => hole.Text)
                .ToList();
            calls.Add(new LogCall(
                file,
                source.Substring(start.Index, end - start.Index),
                lexed.Code.Substring(start.Index, end - start.Index),
                holes));
        }

        return calls;
    }

    // Literals are blanked out of the code text, so only real parentheses are counted here.
    private static int ArgumentsEnd(string code, int from)
    {
        int depth = 1;
        int index = from;
        for (; index < code.Length && depth > 0; index++)
        {
            if (code[index] == '(')
            {
                depth++;
            }
            else if (code[index] == ')')
            {
                depth--;
            }
        }

        return index;
    }

    // A comma at the first nesting level of the call, outside any literal and any hole, separates
    // arguments. Literal text is already blank and a hole's alignment or format is blank too;
    // brackets and braces nest like parentheses, so a comma inside a hole never counts.
    // Everything after the first top-level comma of the call (up to its closing parenthesis), or null
    // when the call has a single argument.
    private static string? SecondArgumentOf(string code)
    {
        int open = code.IndexOf('(', StringComparison.Ordinal);
        int depth = 0;
        for (int index = open; index >= 0 && index < code.Length; index++)
        {
            char c = code[index];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (depth == 1 && c == ',')
            {
                int close = code.LastIndexOf(')');
                return close > index ? code[(index + 1)..close] : code[(index + 1)..];
            }
        }

        return null;
    }

    private static string Compact(string call) => Regex.Replace(call, @"\s+", " ");

    private static LexedSource Lex(string source)
    {
        SourceLexer lexer = new(source);
        return lexer.Run();
    }

    private static string ReadSource(string path)
    {
        Assert.True(File.Exists(path), $"Source file not found: {path}");
        return File.ReadAllText(path);
    }

    private static string FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Heimdall.slnx")))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException(
            $"Cannot find repository root containing Heimdall.slnx from test binary directory: {AppContext.BaseDirectory}");
    }

    private sealed record LogCall(string File, string Raw, string Code, IReadOnlyList<string> Holes);

    private sealed record LexedHole(int Offset, string Text);

    private sealed record LexedSource(string Code, IReadOnlyList<LexedHole> Holes);

    /// <summary>
    /// One pass over a C# source: comments and literal text are blanked to spaces (offsets and line
    /// breaks are kept), interpolation holes stay as code, and each hole's text is recorded.
    /// </summary>
    private sealed class SourceLexer
    {
        private readonly string _text;
        private readonly char[] _code;
        private readonly List<LexedHole> _holes = new();

        public SourceLexer(string text)
        {
            _text = text;
            _code = text.ToCharArray();
        }

        public LexedSource Run()
        {
            _ = ScanCode(0, inHole: false);
            return new LexedSource(new string(_code), _holes);
        }

        // Scans code; in a hole it stops at the hole's closing brace, or at the first top-level
        // comma or colon, which starts an alignment or a format. Returns the index it stopped at.
        private int ScanCode(int index, bool inHole)
        {
            int depth = 0;
            while (index < _text.Length)
            {
                char c = _text[index];
                if (c == '/' && Peek(index + 1) == '/')
                {
                    int end = LineEnd(index);
                    Blank(index, end);
                    index = end;
                    continue;
                }

                if (c == '/' && Peek(index + 1) == '*')
                {
                    int close = _text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    int end = close < 0 ? _text.Length : close + 2;
                    Blank(index, end);
                    index = end;
                    continue;
                }

                if (c == '\'')
                {
                    index = ScanCharacter(index);
                    continue;
                }

                if (c is '"' or '$' or '@')
                {
                    int next = ScanString(index);
                    if (next > index)
                    {
                        index = next;
                        continue;
                    }
                }

                if (inHole)
                {
                    if (c == ':' && Peek(index + 1) == ':')
                    {
                        index += 2;
                        continue;
                    }

                    if (c is '(' or '[' or '{')
                    {
                        depth++;
                    }
                    else if (c is ')' or ']')
                    {
                        depth--;
                    }
                    else if (c == '}')
                    {
                        if (depth == 0)
                        {
                            return index;
                        }

                        depth--;
                    }
                    else if (depth == 0 && c is ',' or ':')
                    {
                        return index;
                    }
                }

                index++;
            }

            return index;
        }

        private int ScanCharacter(int start)
        {
            int index = start + 1;
            while (index < _text.Length && _text[index] != '\'' && _text[index] != '\n')
            {
                index += _text[index] == '\\' ? 2 : 1;
            }

            index = Math.Min(index + 1, _text.Length);
            Blank(start, index);
            return index;
        }

        // Returns the index after the string that starts at the offset, or the offset itself when
        // the dollars and at-signs there are not the prefix of a string (a verbatim identifier).
        private int ScanString(int start)
        {
            int quote = start;
            int dollars = 0;
            bool verbatim = false;
            while (quote < _text.Length && _text[quote] is '$' or '@')
            {
                if (_text[quote] == '$')
                {
                    dollars++;
                }
                else
                {
                    verbatim = true;
                }

                quote++;
            }

            if (quote >= _text.Length || _text[quote] != '"')
            {
                return start;
            }

            int quotes = RunLength(quote, '"');
            if (!verbatim && quotes >= 3)
            {
                return ScanRawString(start, quote, quotes, dollars);
            }

            if (!verbatim && quotes == 2)
            {
                Blank(start, quote + 2);
                return quote + 2;
            }

            return ScanRegularString(start, quote + 1, verbatim, dollars > 0);
        }

        private int ScanRegularString(int start, int contentStart, bool verbatim, bool interpolated)
        {
            Blank(start, contentStart);
            int index = contentStart;
            while (index < _text.Length)
            {
                char c = _text[index];
                if (!verbatim && c == '\\')
                {
                    int end = Math.Min(index + 2, _text.Length);
                    Blank(index, end);
                    index = end;
                }
                else if (c == '"')
                {
                    if (verbatim && Peek(index + 1) == '"')
                    {
                        Blank(index, index + 2);
                        index += 2;
                        continue;
                    }

                    Blank(index, index + 1);
                    return index + 1;
                }
                else if (interpolated && c == '{')
                {
                    if (Peek(index + 1) == '{')
                    {
                        Blank(index, index + 2);
                        index += 2;
                    }
                    else
                    {
                        index = ScanHole(index, 1);
                    }
                }
                else if (interpolated && c == '}' && Peek(index + 1) == '}')
                {
                    Blank(index, index + 2);
                    index += 2;
                }
                else
                {
                    Blank(index, index + 1);
                    index++;
                }
            }

            return index;
        }

        // A raw string of N quotes closes only on a run of at least N quotes. With D dollars, a run
        // of k >= D braces opens a hole after its first k - D braces, which are literal text; a
        // shorter run is literal text. There is no brace escape.
        private int ScanRawString(int start, int quote, int delimiter, int dollars)
        {
            int index = quote + delimiter;
            Blank(start, index);
            while (index < _text.Length)
            {
                char c = _text[index];
                if (c == '"')
                {
                    int run = RunLength(index, '"');
                    Blank(index, index + run);
                    index += run;
                    if (run >= delimiter)
                    {
                        return index;
                    }
                }
                else if (dollars > 0 && c == '{')
                {
                    int run = RunLength(index, '{');
                    if (run < dollars)
                    {
                        Blank(index, index + run);
                        index += run;
                    }
                    else
                    {
                        int literal = run - dollars;
                        Blank(index, index + literal);
                        index = ScanHole(index + literal, dollars);
                    }
                }
                else
                {
                    Blank(index, index + 1);
                    index++;
                }
            }

            return index;
        }

        // The offset is the first brace of the hole's opening run; the run is braceCount long. The
        // format or alignment is blanked from the code text and kept in the recorded hole text.
        private int ScanHole(int open, int braceCount)
        {
            int expressionStart = open + braceCount;
            int stop = ScanCode(expressionStart, inHole: true);
            int close = stop;
            if (close < _text.Length && _text[close] != '}')
            {
                close = _text.IndexOf('}', stop);
                if (close < 0)
                {
                    close = _text.Length;
                }

                Blank(stop, close);
            }

            string inner = Regex.Replace(_text.Substring(expressionStart, close - expressionStart), @"\s+", " ").Trim();
            _holes.Add(new LexedHole(expressionStart, "{" + inner + "}"));

            int after = close;
            int taken = 0;
            while (after < _text.Length && _text[after] == '}' && taken < braceCount)
            {
                after++;
                taken++;
            }

            return after;
        }

        private char Peek(int index) => index < _text.Length ? _text[index] : '\0';

        private int RunLength(int index, char c)
        {
            int end = index;
            while (end < _text.Length && _text[end] == c)
            {
                end++;
            }

            return end - index;
        }

        private int LineEnd(int index)
        {
            int end = index;
            while (end < _text.Length && _text[end] != '\n' && _text[end] != '\r')
            {
                end++;
            }

            return end;
        }

        private void Blank(int from, int to)
        {
            for (int index = from; index < to && index < _code.Length; index++)
            {
                if (_code[index] is not ('\r' or '\n'))
                {
                    _code[index] = ' ';
                }
            }
        }
    }
}
