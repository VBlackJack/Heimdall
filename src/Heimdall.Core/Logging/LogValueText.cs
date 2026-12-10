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

namespace Heimdall.Core.Logging;

/// <summary>
/// Makes a value that comes from outside the application safe to write on one log line.
/// </summary>
/// <remarks>
/// A release tag read from a remote answer is the typical case: a forged answer could carry a
/// line break, which would forge a log line, or a very long text. Only the written text changes;
/// the value that is compared, downloaded or shown is never passed through here.
/// </remarks>
public static class LogValueText
{
    /// <summary>The longest value written to a log line; the rest is cut.</summary>
    public const int MaxLoggedValueLength = 64;

    private const char Replacement = '?';

    private const string CutMark = "...";

    /// <summary>
    /// The value with every control character and every line or paragraph separator replaced, and
    /// cut to <see cref="MaxLoggedValueLength"/> characters (the cut is marked). Null gives an
    /// empty text.
    /// </summary>
    /// <param name="value">The value to write.</param>
    public static string ForLog(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        int length = Math.Min(value.Length, MaxLoggedValueLength);
        StringBuilder builder = new(length + CutMark.Length);
        for (int index = 0; index < length; index++)
        {
            char character = value[index];
            UnicodeCategory category = char.GetUnicodeCategory(character);
            bool unsafeCharacter = char.IsControl(character)
                || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            builder.Append(unsafeCharacter ? Replacement : character);
        }

        if (value.Length > MaxLoggedValueLength)
        {
            builder.Append(CutMark);
        }

        return builder.ToString();
    }
}
