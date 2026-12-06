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

namespace Heimdall.Core.Recipes;

/// <summary>
/// Builds the command line of a process the way .NET builds it from an argument list, so that the
/// program reads back exactly the arguments the recipe gave it (the MSVCRT / CommandLineToArgvW rules).
/// </summary>
internal static class RecipeCommandLine
{
    private const char Quote = '"';

    private const char Backslash = '\\';

    /// <summary>
    /// The command line for <paramref name="program"/> and <paramref name="arguments"/>: the program
    /// path first, always in quotes, then each argument quoted only when it needs it.
    /// </summary>
    /// <exception cref="ArgumentException">An argument holds a NUL character, which would cut the command line short.</exception>
    public static string Build(string program, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        if (program.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The program path holds a NUL character.", nameof(program));

        StringBuilder line = new();

        // The program token is always quoted and never escaped: a path holds no quote, and the
        // program is also given to CreateProcess on its own, so this token only becomes argv[0].
        line.Append(Quote).Append(program).Append(Quote);

        foreach (string argument in arguments)
        {
            if (argument is null)
                throw new ArgumentException("An argument is null.", nameof(arguments));

            if (argument.Contains('\0', StringComparison.Ordinal))
                throw new ArgumentException("An argument holds a NUL character.", nameof(arguments));

            line.Append(' ');
            AppendArgument(line, argument);
        }

        return line.ToString();
    }

    private static void AppendArgument(StringBuilder line, string argument)
    {
        if (argument.Length != 0 && !NeedsQuotes(argument))
        {
            line.Append(argument);
            return;
        }

        line.Append(Quote);
        int index = 0;
        while (index < argument.Length)
        {
            char c = argument[index++];
            if (c == Backslash)
            {
                int run = 1;
                while (index < argument.Length && argument[index] == Backslash)
                {
                    index++;
                    run++;
                }

                if (index == argument.Length)
                {
                    // The closing quote follows: the backslashes are doubled so it is not escaped.
                    line.Append(Backslash, run * 2);
                }
                else if (argument[index] == Quote)
                {
                    // Doubled, plus one that escapes the quote.
                    line.Append(Backslash, (run * 2) + 1);
                    line.Append(Quote);
                    index++;
                }
                else
                {
                    line.Append(Backslash, run);
                }

                continue;
            }

            if (c == Quote)
            {
                line.Append(Backslash).Append(Quote);
                continue;
            }

            line.Append(c);
        }

        line.Append(Quote);
    }

    private static bool NeedsQuotes(string argument)
    {
        foreach (char c in argument)
        {
            if (char.IsWhiteSpace(c) || c == Quote)
                return true;
        }

        return false;
    }
}
