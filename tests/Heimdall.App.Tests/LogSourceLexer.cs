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

/// <summary>An interpolation hole of a lexed source: where its expression starts, and its text.</summary>
internal sealed record LexedHole(int Offset, string Text);

/// <summary>A source with comments and literal text blanked and the interpolation holes kept as code.</summary>
internal sealed record LexedSource(string Code, IReadOnlyList<LexedHole> Holes);

/// <summary>
/// The one lexer of the source guards that read C# as text: it blanks comments, character and
/// string literals (offsets and line breaks are kept) and leaves interpolation holes as code.
/// </summary>
internal static class LogSourceLexer
{
    public static LexedSource Lex(string source)
    {
        SourceLexer lexer = new(source);
        return lexer.Run();
    }
}

/// <summary>
/// One pass over a C# source: comments and literal text are blanked to spaces (offsets and line
/// breaks are kept), interpolation holes stay as code, and each hole's text is recorded.
/// </summary>
internal sealed class SourceLexer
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
