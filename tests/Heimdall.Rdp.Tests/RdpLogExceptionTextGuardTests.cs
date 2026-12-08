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

namespace Heimdall.Rdp.Tests;

/// <summary>
/// Source guard over the RDP library and the application's RDP files: no log call writes the text
/// of an exception, whether through <c>.Message</c>, a whole exception in a hole, an exception's
/// <c>ToString</c> or inner exception, or a logger overload that appends the exception. A failure
/// is logged with its type and HResult only, as on the SSH side.
/// </summary>
/// <remarks>
/// The scanner is a copy of the lexer in <c>SshLibraryLogIdentityGuardTests</c>: it understands
/// comments, character literals, regular, verbatim and raw strings (interpolated or not) and
/// nested holes, so a word in the fixed part of a message is never an offence. Unlike the SSH
/// guard it does not police hosts, ports or profile names: on the RDP side those are still
/// written by connect lines, which is an open decision, not a defect this guard pins. Two files log
/// through an injected delegate instead of FileLogger, and their delegate calls are read like a
/// FileLogger call. The external launch must also build every diagnostic it shows the user from
/// the neutral failure sentence, not from the exception text.
/// </remarks>
public sealed class RdpLogExceptionTextGuardTests
{
    // Floors: measured on 2026-12-07 after the change.
    private const int LogCallFloor = 240;
    private const int FileFloor = 30;

    private static readonly string[] ScannedDirectories =
    {
        @"src\Heimdall.Rdp",
    };

    private static readonly string[] ScannedFiles =
    {
        @"src\Heimdall.App\Services\Handlers\RdpHandler.cs",
        @"src\Heimdall.App\Services\Handlers\RdpExternalClientLauncher.cs",
        @"src\Heimdall.App\Services\RdpProfileResolver.cs",
        @"src\Heimdall.App\Services\RdpKeyboardEscapeHook.cs",
        @"src\Heimdall.App\Services\RdpCertificatePersistence.cs",
        @"src\Heimdall.App\ViewModels\Settings\TrustedRdpCertificatesSettingsViewModel.cs",
        @"src\Heimdall.App\Views\EmbeddedRdpView.xaml.cs",
    };

    // Files that log through an injected delegate rather than through FileLogger: the helper that
    // sweeps stale credentials (warn) and the host pool (_log). Their delegate calls are scanned
    // like a FileLogger call.
    private static readonly string[] DelegateLoggerFileNames =
    {
        "CredentialManagerHelper.cs",
        "ReusableHostPool.cs",
    };

    // Files that must be reached and carry at least one log call, so an empty scan cannot pass.
    private static readonly string[] ReachedFileNames =
    {
        "RdpActiveXHost.cs",
        "CredentialAutofill.cs",
        "RdpHandler.cs",
        "EmbeddedRdpView.xaml.cs",
        "RdpKeyboardEscapeHook.cs",
        "TrustedRdpCertificatesSettingsViewModel.cs",
        "CredentialManagerHelper.cs",
        "ReusableHostPool.cs",
    };

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);

    // A call through an injected logging delegate: warn(, warn?.Invoke(, _log(, _log?.Invoke(.
    // Never preceded by a word character or a dot, so a member such as options.warn( is not taken
    // for it.
    private static readonly Regex DelegateLogCallStart = new(
        @"(?<![\w.])_?(?:warn|log)\s*(?:\?\s*\.\s*Invoke\s*)?\(",
        RegexOptions.Compiled);

    // The calls of RdpHandler that turn an exception into the diagnostic shown to the user. The
    // second argument is the formatter of RdpFailureDetail; without it the diagnostic carries the
    // exception text, which can hold a gateway host or a temporary path with the Windows user name.
    private static readonly Regex DiagnosticFromExceptionStart = new(
        @"RdpSessionDiagnosticFactory\s*\.\s*From(?:RdpFileWrite|MstscLaunch|Generic)Exception\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex ExceptionMessage = new(@"\.Message\b", RegexOptions.Compiled);

    // A whole exception in a hole: a bare identifier named like one (ex, e, launchEx, exFallback,
    // innerException), since its ToString carries the message, the stack and the inner exceptions.
    // Case-sensitive, so a name such as "index" that merely ends in "ex" is not one.
    private static readonly Regex WholeExceptionHole = new(
        @"^\{\s*(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\}$",
        RegexOptions.Compiled);

    // An exception's own ToString or inner exception; the HResult's ToString("X8") is fine.
    private static readonly Regex WholeExceptionCode = new(
        @"\bInnerException\b|\b(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\.\s*ToString\s*\(",
        RegexOptions.Compiled);

    [Fact]
    public void NoLogCallWritesTheTextOfAnException()
    {
        List<string> offenders = Offenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A log call writes exception text; log the type and HResult instead:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EverySourceFileWasReachedAndCarriesALogCall()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();

        List<string> withoutCalls = ReachedFileNames
            .Where(name => !byFile.TryGetValue(name, out List<LogCall>? calls) || calls.Count < 1)
            .ToList();

        Assert.True(
            withoutCalls.Count == 0,
            "These source files were not reached or carry no log call:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, withoutCalls));
    }

    [Fact]
    public void TheGuardFoundTheFilesAndTheLogCalls()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();
        int files = byFile.Count;
        int calls = byFile.Values.Sum(list => list.Count);

        Assert.True(files >= FileFloor, $"Only {files} files were scanned, the guard expects at least {FileFloor}.");
        Assert.True(calls >= LogCallFloor, $"Only {calls} log calls were found, the guard expects at least {LogCallFloor}.");
    }

    [Fact]
    public void AnExceptionMessageIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"lookup: {ex.Message}");""",
            """FileLogger.Warn($"fallback: {exFallback.Message}");""",
            """FileLogger.Warn("broker " + JsonSerializer.Serialize(new Log(error.Message)));""",
        };

        AssertAllCaught(fixtures);
    }

    [Fact]
    public void AWholeExceptionIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"lookup: {ex}");""",
            """FileLogger.Warn($"lookup: {e}");""",
            """FileLogger.Warn($"lookup: {launchEx}");""",
            """FileLogger.Warn($"lookup: {ex.ToString()}");""",
            """FileLogger.Warn($"lookup: {ex.InnerException}");""",
            """FileLogger.Warn($"lookup: {connectException}");""",
        };

        AssertAllCaught(fixtures);
    }

    [Fact]
    public void ATwoArgumentLoggerCallIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Error("Launch failed", ex);""",
            """FileLogger.Error($"Resolver failed: {inputs}", ex);""",
            """FileLogger.ErrorDetailed("Launch failed", ex);""",
            """FileLogger.WarnDetailed($"Release failed reason={reason}", ex);""",
        };

        AssertAllCaught(fixtures);
    }

    [Fact]
    public void ACallThroughALoggingDelegateIsCaught()
    {
        string[] fixtures =
        {
            """warn?.Invoke($"Stale RDP credential sweep: could not delete '{credential.TargetName}': {ex.Message}");""",
            """_log?.Invoke($"ReusableHostPool: parking a host failed: {ex.GetType().Name}: {ex.Message}");""",
            """_log($"ReusableHostPool: disposing a host failed: {ex}");""",
        };

        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture, DelegateLogCallStart)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "Exception text went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void ADelegateCallWithoutExceptionTextOrAMemberNamedLogIsNotAnOffence()
    {
        string[] fixtures =
        {
            """_log?.Invoke($"ReusableHostPool: parking a host failed: {ex.GetType().Name} 0x{ex.HResult:X8}");""",
            """warn?.Invoke("Stale RDP credential sweep: ownership could not be verified for one entry");""",
        };

        List<string> flagged = fixtures
            .Where(fixture =>
            {
                List<LogCall> calls = CallsIn("Other.cs", fixture, DelegateLogCallStart);
                return calls.Count != 1 || Offenders(calls).Count != 0;
            })
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A clean call was flagged:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
        Assert.Empty(CallsIn("Other.cs", "Math.Log(value); options.warn(ex.Message);", DelegateLogCallStart));
    }

    [Fact]
    public void TheExternalLaunchPassesTheFailureFormatterToEveryDiagnosticFromAnException()
    {
        string path = Path.Combine(FindRepoRoot(), @"src\Heimdall.App\Services\Handlers\RdpHandler.cs");
        Assert.True(File.Exists(path), $"Source file not found: {path}");

        List<LogCall> calls = CallsIn("RdpHandler.cs", File.ReadAllText(path), DiagnosticFromExceptionStart);

        Assert.True(calls.Count >= 5, $"Only {calls.Count} diagnostic calls were found, the guard expects at least 5.");
        List<string> bare = calls
            .Where(call => !HasTopLevelComma(call.Code))
            .Select(call => Compact(call.Raw))
            .ToList();

        Assert.True(
            bare.Count == 0,
            "A diagnostic is built from the exception text; pass the failure formatter:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, bare));
    }

    [Fact]
    public void ADiagnosticCallWithoutTheFormatterIsCaught()
    {
        List<LogCall> calls = CallsIn(
            "Other.cs",
            "RdpSessionDiagnosticFactory.FromRdpFileWriteException(swEx); RdpSessionDiagnosticFactory.FromGenericException(ex, FormatFailureDetail);",
            DiagnosticFromExceptionStart);

        Assert.Equal(2, calls.Count);
        Assert.False(HasTopLevelComma(calls[0].Code));
        Assert.True(HasTopLevelComma(calls[1].Code));
    }

    [Fact]
    public void TheTypeAndHResultAndOrdinaryHolesAreNotAnOffence()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"RDP cleanup failed: {ex.GetType().Name} 0x{ex.HResult:X8}");""",
            """FileLogger.Warn($"put failed hr=0x{ex.HResult.ToString("X8", CultureInfo.InvariantCulture)}");""",
            """FileLogger.Debug($"UIA edit[{index}]: enabled={isEnabled}");""",
            """FileLogger.Info($"outcome={result.Outcome} type={result.FailureTypeName}");""",
            """FileLogger.Warn("The exception message is never written.");""",
        };

        List<string> flagged = fixtures
            .Where(fixture =>
            {
                List<LogCall> calls = CallsIn("Other.cs", fixture);
                return calls.Count != 1 || Offenders(calls).Count != 0;
            })
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A clean call was flagged:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    private static void AssertAllCaught(string[] fixtures)
    {
        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "Exception text went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    private static List<LogCall> AllCalls() => CallsByFile().Values.SelectMany(calls => calls).ToList();

    private static Dictionary<string, List<LogCall>> CallsByFile()
    {
        string root = FindRepoRoot();
        List<string> paths = new();
        foreach (string relative in ScannedDirectories)
        {
            string directory = Path.Combine(root, relative);
            Assert.True(Directory.Exists(directory), $"Source directory not found: {directory}");
            paths.AddRange(Directory
                .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsInBuildOutput(directory, path)));
        }

        paths.AddRange(ScannedFiles.Select(relative => Path.Combine(root, relative)));

        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            Assert.True(File.Exists(path), $"Source file not found: {path}");
            string name = Path.GetFileName(path);
            string source = File.ReadAllText(path);
            List<LogCall> calls = CallsIn(name, source, LogCallStart);
            if (DelegateLoggerFileNames.Contains(name, StringComparer.Ordinal))
            {
                calls.AddRange(CallsIn(name, source, DelegateLogCallStart));
            }

            if (byFile.TryGetValue(name, out List<LogCall>? existing))
            {
                existing.AddRange(calls);
            }
            else
            {
                byFile[name] = calls;
            }
        }

        return byFile;
    }

    private static bool IsInBuildOutput(string projectDirectory, string path)
    {
        string[] parts = Path.GetRelativePath(projectDirectory, path)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part is "obj" or "bin");
    }

    private static IEnumerable<(LogCall Call, string Rule, string Match)> Findings(IEnumerable<LogCall> calls)
    {
        foreach (LogCall call in calls)
        {
            foreach (Match found in ExceptionMessage.Matches(call.Code))
            {
                yield return (call, "exception message", found.Value);
            }

            foreach (Match found in WholeExceptionCode.Matches(call.Code))
            {
                yield return (call, "whole exception", found.Value);
            }

            foreach (string hole in call.Holes.Where(hole => WholeExceptionHole.IsMatch(hole)))
            {
                yield return (call, "whole exception", hole);
            }

            if (HasTopLevelComma(call.Code))
            {
                yield return (call, "second argument", ",");
            }
        }
    }

    private static List<string> Offenders(IEnumerable<LogCall> calls) =>
        Findings(calls)
            .Select(finding => $"{finding.Call.File}: {finding.Rule} '{finding.Match}' in: {Compact(finding.Call.Raw)}")
            .ToList();

    private static List<LogCall> CallsIn(string file, string source) => CallsIn(file, source, LogCallStart);

    private static List<LogCall> CallsIn(string file, string source, Regex callStart)
    {
        LexedSource lexed = Lex(source);
        List<LogCall> calls = new();
        foreach (Match start in callStart.Matches(lexed.Code))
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
