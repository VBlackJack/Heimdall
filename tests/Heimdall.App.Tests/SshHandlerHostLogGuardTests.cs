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
/// Source guard over every <c>SshHandler*.cs</c> file and <c>PlinkHostKeyDecider.cs</c>: no log
/// call writes the profile name, host, port, user name, gateway id, key fingerprint or exception
/// message, whether through a hole, through a concatenation, or through a two-argument logger
/// overload that appends the exception message. Every hole of every log call must be on a
/// reviewed list.
/// </summary>
/// <remarks>
/// The scanner is a small lexer of its own: the shared source helpers blank interpolation holes,
/// and a guard that must read holes cannot use them. It understands comments, character literals,
/// regular, verbatim and raw strings (interpolated or not) and nested holes, so a quote, a
/// parenthesis or a brace inside a literal never moves the end of a call.
/// </remarks>
public sealed class SshHandlerHostLogGuardTests
{
    private const string HandlersDirectory = @"src\Heimdall.App\Services\Handlers";
    private const string HandlerSourcePattern = "SshHandler*.cs";
    private const string HandlerSourcePrefix = "SshHandler";
    private const string CSharpExtension = ".cs";
    private const string DeciderSourcePath = @"src\Heimdall.App\Services\PlinkHostKeyDecider.cs";

    // Floor: measured on 2026-12-05 at dae23958, 32 log calls in total: 26 in SshHandler.cs,
    // 5 in SshHandler.PlinkHelpers.cs and 1 in PlinkHostKeyDecider.cs. The floor leaves slack
    // for a few refactors; each expected file must still carry at least one call.
    private const int LogCallFloor = 30;

    private const int TerminalSizeLogCallCount = 3;
    private const string PtyMarker = "SSH opening the PTY at the ";

    private static readonly string[] ExpectedFiles =
    {
        "SshHandler.cs",
        "SshHandler.PlinkHelpers.cs",
        "PlinkHostKeyDecider.cs",
    };

    private static readonly string[] TargetMarkers =
    {
        "ConnectSshAsync:",
        "SSH using Plink fallback",
        "terminal size wait cancelled",
        "terminal size lookup failed",
        "X11 server check failed",
        "no X11 server is available",
        "Launching PuTTY",
        "Launched putty.exe",
        "SSH connection refused: agent key",
    };

    // The only holes the rewritten lines may carry.
    private static readonly string[] AllowedTargetHoles =
    {
        "{viaGateway}",
        "{ex.GetType().Name}",
        "{ex.HResult:X8}",
        "{DescribeSizeSource(lookup.Source)}",
        "{size.Columns}",
        "{size.Rows}",
        "{TerminalSize.DefaultColumns}",
        "{TerminalSize.DefaultRows}",
        "{reason}",
        "{processId}",
        "{refusal}",
    };

    // Every hole any scanned log call may carry: the rewritten lines' holes plus the other
    // reviewed ones, measured on 2026-12-05 at dae23958. A hole outside the list fails the guard,
    // and a listed hole that no call uses fails it too, so the list stays honest.
    private static readonly string[] AllowedHoles = AllowedTargetHoles.Concat(new[]
    {
        "{sshModeName}",
        "{capabilityNotice.LogDescription}",
        "{failure.Code}",
        "{relayFailure.GetType().Name}",
        "{externalNotice.LogDescription}",
        "{hasCustomPlink}",
        "{originalFailure}",
        "{terminalSession.GetType().Name}",
        "{plinkNotice.LogDescription}",
        "{terminalSession.ProcessId}",
        "{sshOrigin}",
        "{sshCapabilities.Version}",
        "{ex.Reason}",
        "{context}",
    }).ToArray();

    private static readonly Regex LogCallStart = new(
        @"(?:FileLogger\s*\.\s*\w+|\bTerminalSizeLog)\s*\(",
        RegexOptions.Compiled);
    private static readonly Regex ForbiddenHole = new(
        @"server\s*[?!]?\s*\.\s*(DisplayName|RemoteServer|SshPort|SshUsername|SshGatewayId)|\btargetHost\b|\btargetPort\b|[Ff]ingerprint|\.Message\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoLogCallInterpolatesAnIdentityOrAnExceptionMessage()
    {
        List<string> offenders = ForbiddenOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "An SSH handler log call writes an identity or an exception message:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    // A tool path is not an identity, but it carries the Windows account name and the install
    // layout, so no log call may write one. Matched against the holes and against the code outside
    // the literals, so a concatenated path is caught as well as an interpolated one.
    private static readonly Regex ForbiddenPathHole = new(
        @"(?i)\b\w*(path|filename|exe|executable|launcher)\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoLogCallWritesAToolPath()
    {
        List<string> offenders = PathOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "An SSH handler log call writes a tool path:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void NoReviewedHoleIsAPathHole()
    {
        List<string> pathHoles = AllowedHoles.Where(hole => ForbiddenPathHole.IsMatch(hole)).ToList();

        Assert.True(
            pathHoles.Count == 0,
            "The reviewed hole list carries a path hole:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, pathHoles));
    }

    [Fact]
    public void AToolPathHoleIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"Plink {settings.PlinkPath}");""",
            """FileLogger.Info($"ssh {sshExePath}");""",
            """FileLogger.Info($"pin {attestation.LaunchPath}");""",
            """FileLogger.Info($"start {psi.FileName}");""",
            """FileLogger.Info("start " + psi.FileName);""",
        };

        List<string> missed = fixtures
            .Where(fixture => PathOffenders(CallsIn("fixture.cs", fixture)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A tool path went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void NoFileLoggerCallPassesAnExceptionAsASecondArgument()
    {
        List<string> offenders = SecondArgumentOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A FileLogger call passes a second argument, the overload that appends the exception message:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheRewrittenLinesCarryOnlyTheApprovedHoles()
    {
        List<string> offenders = TargetHoleOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A rewritten SSH handler log line carries a hole that is not approved:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryHoleOfEveryLogCallIsOnTheReviewedList()
    {
        List<string> offenders = UnlistedHoleOffenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "An SSH handler log call carries a hole that is not on the reviewed list:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryReviewedHoleIsUsedByAtLeastOneLogCall()
    {
        List<string> unused = UnusedAllowedHoles(AllCalls());

        Assert.True(
            unused.Count == 0,
            "The reviewed hole list carries entries that no log call uses; remove them:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, unused));
    }

    [Fact]
    public void TheGuardFoundTheLogCallsAndEachTargetLine()
    {
        List<LogCall> calls = AllCalls();

        Assert.True(
            calls.Count >= LogCallFloor,
            $"Only {calls.Count} log calls were found, the guard expects at least {LogCallFloor}.");

        foreach (string marker in TargetMarkers)
        {
            int located = calls.Count(call => call.Raw.Contains(marker, StringComparison.Ordinal));
            Assert.True(located == 1, $"The target log line '{marker}' was located {located} times, expected exactly 1.");
        }

        int ptyLines = calls.Count(call => call.Raw.Contains(PtyMarker, StringComparison.Ordinal));
        Assert.True(ptyLines == 2, $"The PTY size line was located {ptyLines} times, expected exactly 2.");

        List<LogCall> sizeCalls = calls
            .Where(call => call.Raw.StartsWith("TerminalSizeLog", StringComparison.Ordinal))
            .ToList();
        Assert.True(
            sizeCalls.Count == TerminalSizeLogCallCount,
            $"{sizeCalls.Count} TerminalSizeLog calls were found, expected exactly {TerminalSizeLogCallCount}.");

        int ptyAmongSize = sizeCalls.Count(call => call.Raw.Contains(PtyMarker, StringComparison.Ordinal));
        Assert.True(ptyAmongSize == 2, $"{ptyAmongSize} PTY lines go through TerminalSizeLog, expected both.");
    }

    [Fact]
    public void EveryExpectedSourceFileWasReachedAndCarriesALogCall()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();

        List<string> unreached = UnreachedFiles(byFile.Keys);
        Assert.True(
            unreached.Count == 0,
            "The guard never reached these expected source files:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, unreached));

        List<string> withoutCalls = ExpectedFiles
            .Where(name => !byFile.ContainsKey(name) || byFile[name].Count < 1)
            .ToList();
        Assert.True(
            withoutCalls.Count == 0,
            "These expected source files were reached but no log call was found in them:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, withoutCalls));
    }

    [Fact]
    public void TheSourceSelectionKeepsOnlyTheSshHandlerPartials()
    {
        string[] listing =
        {
            "SshHandler.cs",
            "SshHandler.PlinkHelpers.cs",
            "SshHandler.NewPart.cs",
            "SshAgentKeyPreflight.cs",
            "SshHandler.csx",
        };
        string[] expected = { "SshHandler.cs", "SshHandler.PlinkHelpers.cs", "SshHandler.NewPart.cs" };

        List<string> kept = SelectHandlerSources(listing);

        List<string> missing = expected.Except(kept, StringComparer.Ordinal).ToList();
        List<string> extra = kept.Except(expected, StringComparer.Ordinal).ToList();
        Assert.True(
            missing.Count == 0 && extra.Count == 0,
            $"Missing: [{string.Join(", ", missing)}] Extra: [{string.Join(", ", extra)}]");
    }

    [Fact]
    public void AnEmptyListingReportsEveryExpectedFileAsUnreached()
    {
        List<string> unreached = UnreachedFiles(Array.Empty<string>());

        Assert.True(
            unreached.Count == ExpectedFiles.Length && ExpectedFiles.Except(unreached, StringComparer.Ordinal).Count() == 0,
            $"An empty listing reported {unreached.Count} unreached files, expected {ExpectedFiles.Length}.");
    }

    [Fact]
    public void AConcatenatedIdentityIsCaught()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Info("Connecting to " + server.DisplayName);""");

        Assert.True(ForbiddenOffenders(calls).Count > 0, "A concatenated identity went unnoticed.");
    }

    [Fact]
    public void AnIdentityReachedThroughANullConditionalOrANullForgivingAccessIsCaught()
    {
        List<LogCall> conditional = CallsIn("fixture.cs", """FileLogger.Info("Host " + server?.RemoteServer);""");
        List<LogCall> forgiving = CallsIn("fixture.cs", """FileLogger.Info("Host " + server!.SshUsername);""");

        Assert.True(ForbiddenOffenders(conditional).Count > 0, "A null-conditional identity access went unnoticed.");
        Assert.True(ForbiddenOffenders(forgiving).Count > 0, "A null-forgiving identity access went unnoticed.");
    }

    [Fact]
    public void AnExceptionMessageInsideAHelperCallIsCaught()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Warn(Describe(ex.Message));""");

        Assert.True(ForbiddenOffenders(calls).Count > 0, "An exception message passed to a helper went unnoticed.");
    }

    [Fact]
    public void AnUnlistedHoleIsCaught()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Info($"SSH alias: {alias}");""");

        Assert.True(UnlistedHoleOffenders(calls).Count > 0, "A hole outside the reviewed list went unnoticed.");
    }

    [Fact]
    public void ASecondArgumentIsCaughtAfterACharacterLiteralHoldingAQuote()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Warn('"' + "SSH failed", ex);""");

        Assert.True(SecondArgumentOffenders(calls).Count > 0, "A second argument went unnoticed after a quote character literal.");
    }

    [Fact]
    public void ASecondArgumentIsCaughtAfterAVerbatimStringEndingInABackslash()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """FileLogger.Warn(@"say ""hi"" at C:\", ex);""");

        Assert.True(SecondArgumentOffenders(calls).Count > 0, "A second argument went unnoticed after a verbatim string.");
    }

    [Fact]
    public void ASecondArgumentIsCaughtAfterARawStringHoldingAParenthesis()
    {
        List<LogCall> calls = CallsIn("fixture.cs", """"FileLogger.Warn("""a ")" b""", ex);"""");

        Assert.True(
            calls.Count == 1 && SecondArgumentOffenders(calls).Count > 0,
            "A raw string holding a parenthesis cut the call short and hid its second argument.");
    }

    [Fact]
    public void AForbiddenHoleIsCaughtInsideInterpolatedRawStrings()
    {
        List<LogCall> single = CallsIn("fixture.cs", """"FileLogger.Info($"""at ")" {server.SshPort}""");"""");
        List<LogCall> doubled = CallsIn("fixture.cs", """"FileLogger.Info($$"""{"x":")"} {{server.SshUsername}}""");"""");

        Assert.True(ForbiddenOffenders(single).Count > 0, "A forbidden hole went unnoticed in a $\"\"\" raw string.");
        Assert.True(ForbiddenOffenders(doubled).Count > 0, "A forbidden hole went unnoticed in a $$\"\"\" raw string.");

        List<string> holes = doubled.SelectMany(call => call.Holes).ToList();
        Assert.True(
            holes.Count == 1 && holes[0] == "{server.SshUsername}",
            $"The literal braces of a $$ raw string were reported as holes: [{string.Join(", ", holes)}]");
    }

    [Fact]
    public void AnInterpolatedHoleKeepsItsFormatAndNestedLiterals()
    {
        List<LogCall> calls = CallsIn(
            "fixture.cs",
            """FileLogger.Info($"a {ex.HResult:X8} b {size.Columns,5} c {(flag ? "x" : "y")}");""");

        List<string> holes = calls.SelectMany(call => call.Holes).ToList();
        string[] expected = { "{ex.HResult:X8}", "{size.Columns,5}", "{(flag ? \"x\" : \"y\")}" };
        Assert.True(
            calls.Count == 1 && holes.SequenceEqual(expected, StringComparer.Ordinal),
            $"Unexpected holes: [{string.Join(", ", holes)}]");
        Assert.True(
            SecondArgumentOffenders(calls).Count == 0,
            "An alignment or a nested literal was read as a second argument.");
    }

    [Fact]
    public void AnIdentityWordInsideALiteralIsNotAnOffence()
    {
        List<LogCall> calls = CallsIn(
            "fixture.cs",
            """FileLogger.Warn($"Host-key probe returned no presentation; proceeding with stored Heimdall fingerprint.");""");

        Assert.True(
            calls.Count == 1 && ForbiddenOffenders(calls).Count == 0,
            "A literal word 'fingerprint' without a hole was flagged.");
    }

    private static List<LogCall> AllCalls() => CallsByFile().Values.SelectMany(calls => calls).ToList();

    // The scope is the pattern, not a fixed list, so a new SshHandler partial is scanned without
    // anyone remembering to add it; the decider is outside the pattern and listed once.
    private static Dictionary<string, List<LogCall>> CallsByFile()
    {
        string root = FindRepoRoot();
        string handlers = Path.Combine(root, HandlersDirectory);
        Assert.True(Directory.Exists(handlers), $"Source directory not found: {handlers}");

        List<string> paths = SelectHandlerSources(Directory.GetFiles(handlers, HandlerSourcePattern));
        paths.Add(Path.Combine(root, DeciderSourcePath));

        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            string name = Path.GetFileName(path);
            byFile[name] = CallsIn(name, ReadSource(path));
        }

        return byFile;
    }

    // The directory pattern alone is not trusted: a three-letter extension pattern can also match
    // longer extensions, so the name is checked again against the real extension.
    private static List<string> SelectHandlerSources(IEnumerable<string> paths) =>
        paths
            .Where(path =>
            {
                string name = Path.GetFileName(path);
                return name.StartsWith(HandlerSourcePrefix, StringComparison.Ordinal)
                    && name.EndsWith(CSharpExtension, StringComparison.Ordinal);
            })
            .ToList();

    private static List<string> UnreachedFiles(IEnumerable<string> reached) =>
        ExpectedFiles.Except(reached, StringComparer.Ordinal).ToList();

    private static List<string> ForbiddenOffenders(IEnumerable<LogCall> calls)
    {
        List<string> offenders = new();
        foreach (LogCall call in calls)
        {
            foreach (string hole in call.Holes)
            {
                if (ForbiddenHole.IsMatch(hole))
                {
                    offenders.Add($"{hole} in: {Compact(call.Raw)}");
                }
            }

            foreach (Match found in ForbiddenHole.Matches(call.Code))
            {
                offenders.Add($"{found.Value} (outside any literal) in: {Compact(call.Raw)}");
            }
        }

        return offenders;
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
                    offenders.Add($"{hole} in: {Compact(call.Raw)}");
                }
            }

            foreach (Match found in ForbiddenPathHole.Matches(call.Code))
            {
                offenders.Add($"{found.Value} (outside any literal) in: {Compact(call.Raw)}");
            }
        }

        return offenders;
    }

    private static List<string> SecondArgumentOffenders(IEnumerable<LogCall> calls) =>
        calls
            .Where(call => call.Code.StartsWith("FileLogger", StringComparison.Ordinal))
            .Where(call => HasTopLevelComma(call.Code))
            .Select(call => Compact(call.Raw))
            .ToList();

    private static List<string> TargetHoleOffenders(IReadOnlyList<LogCall> calls)
    {
        List<string> offenders = new();
        foreach (string marker in TargetMarkers.Append(PtyMarker))
        {
            foreach (LogCall call in calls.Where(call => call.Raw.Contains(marker, StringComparison.Ordinal)))
            {
                foreach (string hole in call.Holes)
                {
                    if (!AllowedTargetHoles.Contains(hole))
                    {
                        offenders.Add($"{hole} in: {Compact(call.Raw)}");
                    }
                }
            }
        }

        return offenders;
    }

    private static List<string> UnlistedHoleOffenders(IEnumerable<LogCall> calls)
    {
        List<string> offenders = new();
        foreach (LogCall call in calls)
        {
            foreach (string hole in call.Holes)
            {
                if (!AllowedHoles.Contains(hole))
                {
                    offenders.Add($"{hole} in: {Compact(call.Raw)}");
                }
            }
        }

        return offenders;
    }

    private static List<string> UnusedAllowedHoles(IEnumerable<LogCall> calls)
    {
        HashSet<string> used = new(calls.SelectMany(call => call.Holes), StringComparer.Ordinal);
        return AllowedHoles.Where(hole => !used.Contains(hole)).ToList();
    }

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
    private static bool HasTopLevelComma(string code)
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
                return true;
            }
        }

        return false;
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
