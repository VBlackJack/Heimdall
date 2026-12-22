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

using System.Text;

namespace Heimdall.Core.Ssh;

/// <summary>Splits a line into words the way OpenSSH does before it reads any keyword.</summary>
internal static class OpenSshWords
{
    /// <summary>
    /// Both quote characters open a span, a backslash escapes a quote or a backslash (and a space
    /// outside quotes), and a hash starting a word ends the line. Returns false on a quote that never
    /// closes, which makes ssh refuse the whole file.
    /// </summary>
    public static bool TrySplit(string line, out List<string> words)
    {
        words = [];
        var word = new StringBuilder();
        var inWord = false;
        var quote = '\0';
        for (var index = 0; index < line.Length; index++)
        {
            var current = line[index];
            if (quote == '\0' && char.IsWhiteSpace(current))
            {
                if (inWord)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                }

                continue;
            }

            if (!inWord && current == '#')
            {
                break;
            }

            inWord = true;
            if (current == '\\' && index + 1 < line.Length && IsEscapable(line[index + 1], quote))
            {
                word.Append(line[++index]);
            }
            else if (quote == '\0' && current is '"' or '\'')
            {
                quote = current;
            }
            else if (current == quote)
            {
                quote = '\0';
            }
            else
            {
                word.Append(current);
            }
        }

        if (inWord)
        {
            words.Add(word.ToString());
        }

        return quote == '\0';
    }

    private static bool IsEscapable(char next, char quote)
    {
        return next is '"' or '\'' or '\\' || (quote == '\0' && next == ' ');
    }
}
