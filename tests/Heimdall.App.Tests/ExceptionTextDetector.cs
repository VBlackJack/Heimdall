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

using System.Text.RegularExpressions;

namespace Heimdall.App.Tests;

/// <summary>One read of the text of an exception in a source: where, and the line it is on.</summary>
internal sealed record ExceptionTextRead(int Line, int Offset, string Text);

/// <summary>
/// The detector of the source guards over exception text: it finds, in a C# source, the places
/// that read the text of an exception (<c>.Message</c>, <c>?.Message</c>, <c>.ToString()</c>, a
/// whole exception in an interpolation hole, joined to a string or passed to <c>Format</c>).
/// </summary>
/// <remarks>
/// <para>The count is taken over code, not over comments or string literals, and reads an exception
/// by how the file binds it (a catch declaration, a variable or parameter declared as an
/// exception type, a pattern variable or local taken from an inner exception), not by what the
/// variable is called, on top of the names this repository gives an exception.</para>
/// <para>Passing an exception as an argument is not a read: it is how a logger overload receives it.</para>
/// </remarks>
internal static class ExceptionTextDetector
{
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

    private const string TextTerminal = @"\s*(?:[?!]\s*)?\.\s*(?:(?<at>Message)\b|(?<at>Data)\b|(?<at>ToString)\s*\()";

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

    private static readonly Regex FormatCall = Build(@"\b(?:Format|Concat)\s*\(");

    private static readonly Regex NameOfPrefix = Build(@"nameof\s*\(\s*$");

    private static Regex Build(string pattern, RegexOptions options = RegexOptions.None) =>
        new(pattern, options | RegexOptions.Compiled, RegexTimeout);

    // The patterns built from the names a source binds are built once per source: compiling each of
    // them would cost more than matching it, over every file of the repository.
    private static Regex BuildPerSource(string pattern) => new(pattern, RegexOptions.None, RegexTimeout);

    internal static int Count(string source) => Find(source).Count;

    // The lexer of the targeted log guard blanks comments and literal text and keeps interpolation
    // holes as code, so a string literal, a comment or a nameof never counts, and a hole does.
    internal static List<ExceptionTextRead> Find(string source)
    {
        LexedSource lexed = LogSourceLexer.Lex(source);
        string code = lexed.Code;
        HashSet<string> names = BoundExceptionNames(code);
        string nameAlternation = string.Join("|", names.Select(Regex.Escape));

        // A bound name, any member whose name ends in Exception, or a parenthesised coalesce of
        // exceptions; (?!) never matches, for a file that binds no name.
        string nameRoot = names.Count == 0 ? "(?!)" : @"(?<![\w.@])(?:" + nameAlternation + @")\b";
        string root = "(?:" + nameRoot + @"|(?<![\w@])\w*Exception\b|" + ParenthesisedCoalesce(nameRoot)
            + "|" + ParenthesisedConditional(nameRoot) + ")";
        string chain = root + "(?:" + Link + ")*";
        string anyChain = "(?:" + chain + "|" + LinkCore + "(?:" + Link + ")*)";

        // Offsets are keyed by the member they read (Message, ToString) or by where the construct
        // starts, so two rules that see the same read count it once.
        Dictionary<int, int> found = new();

        foreach (Match match in NameRule.Matches(code).Concat(BuildPerSource(anyChain + TextTerminal).Matches(code)))
        {
            string before = code.Substring(Math.Max(0, match.Index - 16), Math.Min(16, match.Index));
            if (!NameOfPrefix.IsMatch(before))
            {
                found.TryAdd(match.Groups["at"].Index, match.Index);
            }
        }

        // The whole exception formats as its text: in a hole, joined to a string, or passed to Format.
        string prefix = @"(?:[\w?!]+\s*\.\s*)*?";
        Regex whole = BuildPerSource(@"^\s*" + prefix + chain + @"\s*$");
        foreach (LexedHole hole in lexed.Holes)
        {
            string inner = hole.Text.Trim('{', '}');
            int tail = TopLevelTail(inner);
            string expression = tail < 0 ? inner : inner[..tail];
            if (whole.IsMatch(expression) || InnerExceptionChain.IsMatch(expression))
            {
                found.TryAdd(hole.Offset, hole.Offset);
            }
        }

        foreach (Match match in BuildPerSource(chain + @"\s*\+(?!\+)").Matches(code))
        {
            found.TryAdd(match.Index, match.Index);
        }

        foreach (Match match in BuildPerSource(@"\+=?\s*" + prefix + chain + WholeExceptionAhead).Matches(code))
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
                return new ExceptionTextRead(line, offset, lines[line - 1].Trim());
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
            Regex coalesced = BuildPerSource(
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

    // Where the alignment or the format of a hole starts: the first comma or colon outside brackets.
    private static int TopLevelTail(string expression)
    {
        int depth = 0;
        for (int index = 0; index < expression.Length; index++)
        {
            char c = expression[index];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (depth == 0 && c is ',' or ':')
            {
                return index;
            }
        }

        return -1;
    }

    // The conditional "(flag ? ex : null)" or "(flag ? null : ex)" where a branch is a bound name or
    // a member ending in Exception: the whole parenthesis stands for the exception.
    private static string ParenthesisedConditional(string nameRoot)
    {
        string branch = "(?:" + nameRoot + @"|(?<![\w@])\w*Exception\b)(?:" + Link + ")*";
        return @"\((?:[^()?:]*\?\s*" + branch + @"\s*:[^()]*|[^()?]*\?[^()?:]*:\s*" + branch + @"\s*)\)";
    }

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
}
