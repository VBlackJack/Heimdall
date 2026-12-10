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
/// Source guard over the toolbox files whose failures were moved off the exception's own text:
/// each file may read the message of a caught exception at most as many times as it does today.
/// </summary>
/// <remarks>
/// <para>A ceiling per file rather than a ban: the sites that stay are deliberate, and a count is
/// the form that lets a new site arrive only through this list, with its reason written beside
/// the number. Lowering a ceiling when a site is cleaned is the ratchet; raising one is the
/// decision this guard exists to make visible.</para>
/// <para>The count is taken over code, not over comments or string literals, and reads an exception
/// by how the file binds it (a catch declaration, a variable or parameter declared as an
/// exception type, a pattern variable or local taken from an inner exception), not by what the
/// variable is called. It counts <c>.Message</c>, <c>?.Message</c>, <c>.ToString()</c> and a bare
/// interpolation on such a name or on a chain from it (<c>InnerException</c>,
/// <c>GetBaseException()</c>), and on any inner exception.</para>
/// </remarks>
public sealed class ToolboxShownExceptionTextGuardTests
{
    private sealed record Ceiling(string File, int Max, string Remaining);

    private static readonly Ceiling[] Ceilings =
    {
        new(
            @"src\Heimdall.App\ViewModels\Tools\NotesToolViewModel.cs",
            0,
            "Every failure goes through ReportFailure, which describes it by its cause."),
        new(
            @"src\Heimdall.App\Views\Tools\NotesToolView.xaml.cs",
            2,
            "The Confluence and HTML exports, to a path the user chose in a save dialog."),
        new(
            @"src\Heimdall.App\Views\Tools\SshKeyAuditView.xaml.cs",
            6,
            "Diagnostics of the local SSH agent calls the user asked for, and the CSV export to a "
                + "path the user chose."),
        new(
            @"src\Heimdall.App\Views\Tools\SshKeyGeneratorView.xaml.cs",
            2,
            "The key generation on the user's own parameters and the load of the user's key into "
                + "the local SSH agent."),
        new(
            @"src\Heimdall.App\Views\Tools\SshServerAuditView.xaml.cs",
            6,
            "The clipboard copies and the HTML and CSV exports to a path the user chose."),
        new(
            @"src\Heimdall.App\Views\Tools\DiagramEditorView.xaml.cs",
            4,
            "Open, save, export and merge of a file the user chose."),        new(
            @"src\Heimdall.App\Views\Tools\NetworkCartographyView.xaml.cs",
            3,
            "The two exports to a path the user chose and the hand-over of the diagram to the editor."),
    };

    // The rule is syntactic, and it is the union of two rules, so it never counts less than the
    // first version of this guard did.
    //
    // The name rule (first version): e, ex, exX..., ...Ex, ...Exception, then .Message.
    //
    // The binding rule: a name is an exception when the file binds it as one: a catch
    // declaration, a parameter or local whose declared type ends in "Exception", a pattern
    // variable after an inner exception, a local initialised from an inner exception or from a
    // coalesce of exceptions. A chain starts from such a name, from any member whose name ends in
    // "Exception" (task.Exception, vm.LastException), from a parenthesised coalesce of exceptions,
    // or from an inner exception of anything. A read is the message or the ToString of a chain,
    // a bare interpolation of one, a concatenation with one, or one passed whole to Format.
    //
    // Every pattern avoids two adjacent quantifiers over the same characters: the lexer turns
    // comments into long runs of spaces, and "\s*[?!]?\s*" over such a run is cubic. A match
    // timeout on every expression turns any such shape into a failure instead of a slow test.
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(3);

    private const string LinkCore = @"(?:[?!]\s*)?\.\s*(?:InnerException|GetBaseException\s*\(\s*\))";

    private const string Link = @"\s*" + LinkCore;

    private const string TextTerminal = @"\s*(?:[?!]\s*)?\.\s*(?:(?<at>Message)\b|(?<at>ToString)\s*\()";

    // A parenthesised expression whose parentheses nest only as empty argument lists.
    private const string Balanced = @"(?:[^()]|\(\s*\))*";

    private const string WholeExceptionAhead = @"(?![\w.(\[?!])";

    private static readonly Regex NameRule = Build(
        @"\b(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\.\s*(?<at>Message)\b");

    // A declared type ending in Exception, then the bound name: the name must be followed by what
    // ends a declaration, which keeps "is IOException or ..." and "new IOException(" out.
    private static readonly Regex DeclaredException = Build(
        @"(?<![\w.@])(?:\w+\.)*\w*Exception\??\s+(?<name>@?\w+)\s*(?=[,;=)\]}]|\bin\b)");

    // "x.InnerException is { } name" and "x.InnerException is IOException name".
    private static readonly Regex InnerPatternVariable = Build(
        @"\.\s*(?:InnerException|GetBaseException\s*\(\s*\))\s+is\s*(?:\{\s*\}|(?:\w+\.)*\w*Exception)\s+(?<name>@?\w+)");

    // "var name = ...InnerException;" and "var name = new XException(...)".
    private static readonly Regex InferredException = Build(
        @"(?<![\w.@])var\s+(?<name>@?\w+)\s*=\s*(?:new\s+(?:\w+\.)*\w*Exception\b|[^;{}]*?(?:InnerException|GetBaseException\s*\(\s*\))\s*;)");

    // "foreach (var name in aggregate.InnerExceptions)".
    private static readonly Regex LoopedException = Build(
        @"\bforeach\s*\(\s*(?:var|(?:\w+\.)*\w*Exception)\s+(?<name>@?\w+)\s+in\s+[^;{})]*?\bInnerExceptions\b");

    private static readonly Regex InnerExceptionChain = Build(
        @"^\s*[^{}]*?" + LinkCore + "(?:" + Link + @")*\s*$");

    private static readonly Regex FormatCall = Build(@"\bFormat\s*\(");

    private static readonly Regex NameOfPrefix = Build(@"nameof\s*\(\s*$");

    private static Regex Build(string pattern, RegexOptions options = RegexOptions.None) =>
        new(pattern, options | RegexOptions.Compiled, RegexTimeout);

    private sealed record ExceptionTextRead(int Line, string Text);

    [Fact]
    public void NoListedFileReadsTheTextOfAnExceptionMoreOftenThanItsCeiling()
    {
        string root = FindRepoRoot();
        Dictionary<string, (string Source, int Max)> sources = Ceilings.ToDictionary(
            ceiling => ceiling.File,
            ceiling => (File.ReadAllText(Path.Combine(root, ceiling.File)), ceiling.Max),
            StringComparer.Ordinal);

        List<string> offenders = Offenders(sources);

        Assert.True(
            offenders.Count == 0,
            "A toolbox file reads the text of an exception more often than its ceiling. Describe the "
                + "failure by its cause (FileFailureText.Describe, SshDialogFailureText.Describe) or raise "
                + "the ceiling here with the reason:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryListedFileExists()
    {
        string root = FindRepoRoot();

        List<string> missing = Ceilings
            .Where(ceiling => !File.Exists(Path.Combine(root, ceiling.File)))
            .Select(ceiling => ceiling.File)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These listed source files were not found:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        Assert.Equal(Ceilings.Length, Ceilings.Select(ceiling => ceiling.File).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryCeilingDescribesWhatRemains()
    {
        List<string> undescribed = Ceilings
            .Where(ceiling => string.IsNullOrWhiteSpace(ceiling.Remaining))
            .Select(ceiling => ceiling.File)
            .ToList();

        Assert.True(
            undescribed.Count == 0,
            "These ceilings carry no reason:" + Environment.NewLine + string.Join(Environment.NewLine, undescribed));
    }

    [Fact]
    public void TheCounterSeesAnExceptionMessage()
    {
        string[] fixtures =
        {
            "catch (Exception ex) { ShowStatus(ex.Message); }",
            "catch (Exception ex) { Show(string.Format(L(\"Key\"), ex . Message)); }",
            "catch (IOException readEx) { Show(readEx.Message); }",
            "catch (Exception exFallback) { Show(exFallback.Message); }",
            "Show(failure.InnerException is { } innerException ? innerException.Message : string.Empty);",
        };

        List<string> missed = fixtures
            .Where(fixture => CountExceptionTextReads(fixture) != 1)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "An exception message went unnoticed or was counted twice in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void TheCounterIgnoresCommentsAndOrdinaryMembers()
    {
        string[] clean =
        {
            "// the status used to show ex.Message",
            "/// <summary>Never the ex.Message of the exception.</summary>",
            "/* ex.Message */ Show(ex.GetType().Name);",
            "Message = finding.Message,",
            "Show($\"{ex.GetType().Name} 0x{ex.HResult:X8}\");",
        };

        List<string> flagged = clean
            .Where(fixture => CountExceptionTextReads(fixture) != 0)
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A clean line was counted in:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    [Fact]
    public void TheCounterSeesTheFormsThatEscapedThePlainRead()
    {
        string[] fixtures =
        {
            "catch (Exception ex) { Show(ex?.Message); }",
            "catch (IOException err) { Show(err.Message); }",
            "catch (Exception failure) { Show(failure.Message); }",
            "catch (Exception exception) { Show(exception.Message); }",
            "catch (Exception ex) { Show(ex.InnerException?.Message); }",
            "catch (Exception ex) { Show(ex.InnerException!.Message); }",
            "catch (Exception ex) { Show(ex.InnerException.InnerException.Message); }",
            "catch (Exception ex) { Show(ex.GetBaseException().Message); }",
            "catch (Exception ex) { Show(ex.ToString()); }",
            "catch (Exception ex) { Show($\"Failed: {ex}\"); }",
            "catch (Exception ex) { Show($\"Failed: {ex.InnerException}\"); }",
            "catch (Exception ex) { Show($\"Failed: {ex,10}\"); }",
            "catch (System.IO.IOException problem) { Show(problem.Message); }",
            "void Report(Exception cause) { Show(cause.Message); }",
            "Exception? kept = null; Show(kept?.Message);",
            "if (result.Error is IOException io) { Show(io.Message); }",
            "var inner = ex.InnerException; Show(inner.Message);",
            "var made = new IOException(\"x\"); Show(made.Message);",
            "Show(failure.InnerException is { } deepest ? deepest.Message : string.Empty);",
            "foreach (var each in aggregate.InnerExceptions) { Show(each.Message); }",
            "Show(task.Exception.InnerException?.Message);",
        };

        List<string> missed = fixtures
            .Where(fixture => CountExceptionTextReads(fixture) != 1)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "An escaping form went unnoticed or was counted twice in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missed));
    }

    // Each of these was counted by the first version of this guard, which read an exception by
    // the name this repository gives one, except the last, which only the member rule sees. None
    // of them binds a name the file declares.
    private static readonly string[] NameRuleSamples =
    {
        "Show(t.Exception.Message);",
        "Show(args.Exception.Message);",
        "Show(vm.LastException.Message);",
        "Show(failures.InnerExceptions.Select(e => e.Message));",
        "Run(onError: ex => S(ex.Message));",
        "Show(this.ex.Message);",
        "Show(model.ex.Message);",
        "Show(vm?.LastException?.Message);",
    };

    [Fact]
    public void TheCounterKeepsEverythingTheNameRuleCounted()
    {
        List<string> missed = NameRuleSamples
            .Where(fixture => CountExceptionTextReads(fixture) != 1)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A read the name rule counted went unnoticed or was counted twice in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void TheCounterNeverCountsFewerReadsThanTheFirstVersionDid()
    {
        // The first version: comments removed with these two expressions, then the name rule on
        // the text, string literals included.
        Regex block = Build(@"/\*.*?\*/", RegexOptions.Singleline);
        Regex line = Build(@"^[ \t]*//.*$", RegexOptions.Multiline);
        Regex firstVersion = Build(@"\b(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\.\s*Message\b");

        string root = FindRepoRoot();
        List<(string Name, string Source)> inputs = Ceilings
            .Select(ceiling => (ceiling.File, File.ReadAllText(Path.Combine(root, ceiling.File))))
            .Concat(NameRuleSamples.Select(sample => (sample, sample)))
            .ToList();

        List<string> fewer = new();
        foreach ((string name, string source) in inputs)
        {
            int before = firstVersion.Matches(line.Replace(block.Replace(source, string.Empty), string.Empty)).Count;
            int now = CountExceptionTextReads(source);
            if (now < before)
            {
                fewer.Add($"{name}: {now} read(s) now, {before} with the first version");
            }
        }

        Assert.True(
            fewer.Count == 0,
            "The counter lost reads the first version counted:" + Environment.NewLine + string.Join(Environment.NewLine, fewer));
    }

    [Fact]
    public void TheCounterSeesCoalescedConcatenatedAndFormattedExceptions()
    {
        string[] fixtures =
        {
            "catch (Exception ex) { Show((ex.InnerException ?? ex).Message); }",
            "catch (Exception ex) { Show((ex.GetBaseException() ?? ex).ToString()); }",
            "catch (Exception ex) { var root = ex.InnerException ?? ex; Show(root.Message); }",
            "catch (Exception ex) { Show(\"Failed: \" + ex); }",
            "catch (Exception ex) { Show(ex + \" failed\"); }",
            "catch (Exception ex) { Show(\"Failed: \" + ex.InnerException); }",
            "catch (Exception ex) { Show(string.Format(f, ex)); }",
            "catch (Exception ex) { Show(string.Format(L(\"Key\"), 1, ex)); }",
            "Show(\"Failed: \" + vm.LastException);",
        };

        List<string> missed = fixtures
            .Where(fixture => CountExceptionTextReads(fixture) != 1)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A coalesced, concatenated or formatted exception went unnoticed or was counted twice in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void ALongRunOfBlanksIsHandledWithinTheMatchTimeout()
    {
        // The lexer blanks a comment to spaces, so a long comment is a long run of them. Every
        // expression of the counter carries a match timeout: a shape that backtracks over such a
        // run throws RegexMatchTimeoutException here instead of making the test slow.
        string blanks = new(' ', 5000);
        string[] sources =
        {
            "catch (Exception ex) { /*" + blanks + "*/ Show(ex" + blanks + ".Message); }",
            blanks + ".InnerException" + blanks + "?" + blanks + ".Message",
            "// " + blanks + Environment.NewLine + "catch (Exception ex) { Show(ex" + blanks + "); }",
            "catch (Exception ex) { var x = ex" + blanks + "; Show(Format(f," + blanks + "ex" + blanks + ")); }",
            "catch (Exception ex) { var x = ex" + blanks + "?? ex; Show(x" + blanks + "+" + blanks + "); }",
            "x" + blanks + "+" + blanks,
            blanks,
        };

        foreach (string source in sources)
        {
            Exception? failure = Record.Exception(() => CountExceptionTextReads(source));
            Assert.Null(failure);
        }

        Assert.Equal(1, CountExceptionTextReads(sources[0]));
    }

    [Fact]
    public void TheCounterIgnoresLookAlikesOfAnExceptionRead()
    {
        string[] clean =
        {
            "catch (Exception ex) { Show(result.Message); }",
            "catch (Exception ex) { Show(dialog.Message); Log(ex.GetType().Name); }",
            "catch (Exception ex) { Show(nameof(ex.Message)); }",
            "catch (Exception ex) { Show(\"ex.Message and ex.ToString()\"); }",
            "catch (Exception ex) { Show($\"literal ex.Message {ex.HResult:X8}\"); }",
            "catch (Exception ex) { Show(\"\"\"ex.Message\"\"\"); }",
            "catch (Exception ex) { Show(@\"ex.Message\"); }",
            "catch (Exception ex) { Show(ex.HResult.ToString(\"X8\")); }",
            "catch (Exception ex) { Show(ex.InnerException is null); }",
            "catch (Exception ex) { Show(ex.GetType().ToString()); }",
            "catch (Exception ex) { Show(\"a\" + ex.HResult); }",
            "catch (Exception ex) { Show(1 + ex.HResult); }",
            "catch (Exception ex) { Show(string.Format(f, ex.GetType().Name, ex.HResult)); }",
            "catch (Exception ex) { Show(index.Message, text.ToString()); }",
            "catch (Exception ex) { Show($\"{result}\"); }",
            "if (item is IOException or SecurityException) { Show(item.Length); }",
            "var made = new Finding(\"x\"); Show(made.Message);",
            "foreach (var each in findings) { Show(each.Message); }",
            "// catch (Exception ex) { Show(ex.InnerException.Message); }",
            "/* Exception ex; Show(ex.Message); */",
        };

        List<string> flagged = clean
            .Where(fixture => CountExceptionTextReads(fixture) != 0)
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A look-alike was counted in:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    [Fact]
    public void AReadOnAnInnerExceptionIsCountedWhateverItsRootIs()
    {
        Assert.Equal(1, CountExceptionTextReads("Show(a.b.InnerException.Message);"));
        Assert.Equal(1, CountExceptionTextReads("Show(a.GetBaseException()?.Message);"));
        Assert.Equal(1, CountExceptionTextReads("Show($\"{a.b.GetBaseException()}\");"));
        Assert.Equal(2, CountExceptionTextReads("catch (Exception ex) { Show(ex.Message); Show(ex.InnerException?.Message); }"));
    }

    [Fact]
    public void AnExceededCeilingFailsNamingTheFileAndTheCount()
    {
        const string SampleFile = @"src\Sample.cs";
        Dictionary<string, (string Source, int Max)> sources = new(StringComparer.Ordinal)
        {
            [SampleFile] = ("catch (Exception ex) { a(ex.Message); b(ex.Message); c(ex.Message); }", 2),
        };

        List<string> offenders = Offenders(sources);

        string offence = Assert.Single(offenders);
        Assert.Contains(SampleFile, offence, StringComparison.Ordinal);
        Assert.Contains("3", offence, StringComparison.Ordinal);
        Assert.Contains("2", offence, StringComparison.Ordinal);
        Assert.Empty(Offenders(new Dictionary<string, (string Source, int Max)>(StringComparer.Ordinal)
        {
            [SampleFile] = ("catch (Exception ex) { a(ex.Message); b(ex.Message); }", 2),
        }));
    }

    private static List<string> Offenders(Dictionary<string, (string Source, int Max)> sources)
    {
        List<string> offenders = new();
        foreach ((string file, (string source, int max)) in sources)
        {
            List<ExceptionTextRead> reads = FindExceptionTextReads(source);
            if (reads.Count > max)
            {
                string where = string.Join("; ", reads.Select(read => $"line {read.Line}: {read.Text}"));
                offenders.Add($"{file}: {reads.Count} read(s) of an exception message, the ceiling is {max} ({where})");
            }
        }

        return offenders;
    }

    private static int CountExceptionTextReads(string source) => FindExceptionTextReads(source).Count;

    // The lexer of the targeted log guard blanks comments and literal text and keeps interpolation
    // holes as code, so a string literal, a comment or a nameof never counts, and a hole does.
    private static List<ExceptionTextRead> FindExceptionTextReads(string source)
    {
        TargetedLogExceptionTextGuardTests.LexedSource lexed = TargetedLogExceptionTextGuardTests.Lex(source);
        string code = lexed.Code;
        HashSet<string> names = BoundExceptionNames(code);
        string nameAlternation = string.Join("|", names.Select(Regex.Escape));

        // A bound name, any member whose name ends in Exception, or a parenthesised coalesce of
        // exceptions; (?!) never matches, for a file that binds no name.
        string nameRoot = names.Count == 0 ? "(?!)" : @"(?<![\w.@])(?:" + nameAlternation + @")\b";
        string root = "(?:" + nameRoot + @"|(?<![\w@])\w*Exception\b|" + ParenthesisedCoalesce(nameRoot) + ")";
        string chain = root + "(?:" + Link + ")*";
        string anyChain = "(?:" + chain + "|" + LinkCore + "(?:" + Link + ")*)";

        // Offsets are keyed by the member they read (Message, ToString) or by where the construct
        // starts, so two rules that see the same read count it once.
        Dictionary<int, int> found = new();

        foreach (Match match in NameRule.Matches(code).Concat(Build(anyChain + TextTerminal).Matches(code)))
        {
            string before = code.Substring(Math.Max(0, match.Index - 16), Math.Min(16, match.Index));
            if (!NameOfPrefix.IsMatch(before))
            {
                found.TryAdd(match.Groups["at"].Index, match.Index);
            }
        }

        // The whole exception formats as its text: in a hole, joined to a string, or passed to Format.
        string prefix = @"(?:[\w?!]+\s*\.\s*)*?";
        Regex whole = Build(@"^\s*" + prefix + chain + @"\s*$");
        foreach (TargetedLogExceptionTextGuardTests.LexedHole hole in lexed.Holes)
        {
            string inner = hole.Text.Trim('{', '}');
            int tail = inner.IndexOfAny([',', ':']);
            string expression = tail < 0 ? inner : inner[..tail];
            if (whole.IsMatch(expression) || InnerExceptionChain.IsMatch(expression))
            {
                found.TryAdd(hole.Offset, hole.Offset);
            }
        }

        foreach (Match match in Build(chain + @"\s*\+(?!\+)").Matches(code))
        {
            found.TryAdd(match.Index, match.Index);
        }

        foreach (Match match in Build(@"\+=?\s*" + prefix + chain + WholeExceptionAhead).Matches(code))
        {
            found.TryAdd(match.Index, match.Index);
        }

        foreach (Match call in FormatCall.Matches(code))
        {
            foreach ((int offset, string argument) in ArgumentsOf(code, call.Index + call.Length))
            {
                if (whole.IsMatch(argument) || InnerExceptionChain.IsMatch(argument))
                {
                    found.TryAdd(offset, offset);
                }
            }
        }

        string[] lines = source.Split('\n');
        return found.Values
            .OrderBy(offset => offset)
            .Select(offset =>
            {
                int line = source.AsSpan(0, offset).Count('\n') + 1;
                return new ExceptionTextRead(line, lines[line - 1].Trim());
            })
            .ToList();
    }

    private static HashSet<string> BoundExceptionNames(string code)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (Regex binding in new[] { DeclaredException, InnerPatternVariable, InferredException, LoopedException })
        {
            foreach (Match match in binding.Matches(code))
            {
                names.Add(match.Groups["name"].Value.TrimStart('@'));
            }
        }

        // A local taken from a coalesce of exceptions may itself feed another one: repeat until
        // no name is added.
        int known;
        do
        {
            known = names.Count;
            string operand = (names.Count == 0 ? string.Empty : @"(?<![\w.@])(?:" + string.Join("|", names.Select(Regex.Escape)) + @")\b(?:" + Link + ")*|")
                + @"(?<![\w@])[\w.?!]*Exception\b|(?<![\w@])[\w.?!]*GetBaseException\s*\(\s*\)";
            Regex coalesced = Build(
                @"(?<![\w.@])var\s+(?<name>@?\w+)\s*=\s*(?=[^;{}]*\?\?)[^;{}]*?(?:" + operand + @")(?=\s*(?:\?\?|[;)]))");
            foreach (Match match in coalesced.Matches(code))
            {
                names.Add(match.Groups["name"].Value.TrimStart('@'));
            }
        }
        while (names.Count != known);

        return names;
    }

    // The coalesce "(a ?? b)" where one side is a bound name, a member ending in Exception, or an
    // inner exception: the parenthesis opens a chain such as "(ex.InnerException ?? ex).Message".
    private static string ParenthesisedCoalesce(string nameRoot) =>
        @"\((?=" + Balanced + "?(?:" + nameRoot + @"|Exception\b|GetBaseException))"
        + Balanced + @"\?\?" + Balanced + @"\)";

    // The top-level arguments of the call whose opening parenthesis precedes the offset, each with
    // the offset it starts at. Literals are blank in the code, so only real brackets nest.
    private static List<(int Offset, string Argument)> ArgumentsOf(string code, int from)
    {
        List<(int, string)> arguments = new();
        int depth = 1;
        int start = from;
        for (int index = from; index < code.Length && depth > 0; index++)
        {
            char c = code[index];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth == 0)
                {
                    arguments.Add((start, code[start..index]));
                }
            }
            else if (c == ',' && depth == 1)
            {
                arguments.Add((start, code[start..index]));
                start = index + 1;
            }
        }

        return arguments;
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
}
