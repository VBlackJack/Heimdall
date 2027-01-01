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

namespace Heimdall.Core.CronJob;

/// <summary>
/// Parses raw crontab text into structured entries while preserving legacy heuristics.
/// </summary>
public static class CrontabParser
{
    private const char ShortcutMarker = '@';
    private const int ScheduleFieldCount = 5;

    private static readonly Dictionary<string, string[]> Shortcuts = new(StringComparer.Ordinal)
    {
        ["@hourly"] = ["0", "*", "*", "*", "*"],
        ["@daily"] = ["0", "0", "*", "*", "*"],
        ["@midnight"] = ["0", "0", "*", "*", "*"],
        ["@weekly"] = ["0", "0", "*", "*", "0"],
        ["@monthly"] = ["0", "0", "1", "*", "*"],
        ["@yearly"] = ["0", "0", "1", "1", "*"],
        ["@annually"] = ["0", "0", "1", "1", "*"],
        // No calendar schedule: the entry is listed, without a next run.
        [CrontabEntry.RebootShortcut] = [CrontabEntry.RebootShortcut, "", "", "", ""],
    };

    public static IReadOnlyList<CrontabEntry> Parse(string? content) => ParseDocument(content).Entries;

    /// <summary>
    /// The entries of <paramref name="content"/>, and the number of lines that are neither
    /// blank, comment, variable nor a readable schedule.
    /// </summary>
    public static CrontabParseResult ParseDocument(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return new CrontabParseResult(Array.Empty<CrontabEntry>(), 0);
        }

        var entries = new List<CrontabEntry>();
        var unreadLineCount = 0;
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.StartsWith(ShortcutMarker))
            {
                CrontabEntry? shortcut = ParseShortcut(trimmed);
                if (shortcut is null)
                {
                    unreadLineCount++;
                }
                else
                {
                    entries.Add(shortcut);
                }

                continue;
            }

            if (IsVariableAssignment(trimmed))
            {
                continue;
            }

            var parts = trimmed.Split([' ', '\t'], 6, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < ScheduleFieldCount + 1)
            {
                unreadLineCount++;
                continue;
            }

            entries.Add(new CrontabEntry(
                parts[0],
                parts[1],
                parts[2],
                parts[3],
                parts[4],
                string.Join(" ", parts[5..]),
                trimmed));
        }

        return new CrontabParseResult(entries, unreadLineCount);
    }

    /// <summary>
    /// Whether the text before the first '=' is a variable name: one word, or a quoted string.
    /// crontab(5) allows blanks around the sign, and a job has blanks between its fields.
    /// </summary>
    private static bool IsVariableAssignment(string line)
    {
        int signIndex = line.IndexOf('=');
        if (signIndex <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> name = line.AsSpan(0, signIndex).TrimEnd();
        bool isQuoted = name.Length > 1 && name[0] is '"' or '\'' && name[^1] == name[0];
        return isQuoted || name.IndexOfAny(' ', '\t') < 0;
    }

    private static CrontabEntry? ParseShortcut(string line)
    {
        var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !Shortcuts.TryGetValue(parts[0], out var fields))
        {
            return null;
        }

        return new CrontabEntry(
            fields[0],
            fields[1],
            fields[2],
            fields[3],
            fields[4],
            parts[1].TrimStart(),
            line);
    }
}
