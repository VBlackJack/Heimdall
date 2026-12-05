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
/// Source guard over <c>EmbeddedSessionManager.cs</c>: the VNC and web console host wiring never
/// logs the free-text error a host raised, nor an exception message, because either can name the
/// destination or carry library English. Scoped to the error text (<c>errorMsg</c>), the base
/// exception and message holes, not to every hole of the file.
/// </summary>
public sealed class EmbeddedSessionManagerHostLogGuardTests
{
    private const string SourcePath = @"src\Heimdall.App\Services\EmbeddedSessionManager.cs";

    // Floor: 22 FileLogger calls were measured when the guard was written; the floor leaves slack
    // for a few refactors.
    private const int LogCallFloor = 15;

    // The only hole that may mention errorMsg: its length, which names nothing.
    private const string AllowedErrorTextHole = "{errorMsg?.Length ?? 0}";

    private static readonly string[] TargetMarkers =
    {
        "VNC error for",
        "Web console error for",
        "VNC init failed for",
        "Web console init failed for",
    };

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);
    private static readonly Regex InterpolationHole = new(@"\{[^{}]*\}", RegexOptions.Compiled);
    private static readonly Regex ForbiddenHole = new(
        @"\berrorMsg\b|GetBaseException\s*\(\s*\)|\.Message\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoHostLogCallInterpolatesTheErrorTextOrAnExceptionMessage()
    {
        List<string> calls = LogCalls(ReadSource());
        List<string> offenders = new();

        foreach (string call in calls)
        {
            foreach (Match hole in InterpolationHole.Matches(call))
            {
                if (hole.Value != AllowedErrorTextHole && ForbiddenHole.IsMatch(hole.Value))
                {
                    offenders.Add($"{hole.Value} in: {Compact(call)}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "An EmbeddedSessionManager log call interpolates the error text or an exception message:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheGuardFoundTheLogCallsAndEachTargetLine()
    {
        List<string> calls = LogCalls(ReadSource());

        Assert.True(
            calls.Count >= LogCallFloor,
            $"Only {calls.Count} FileLogger calls were found, the guard expects at least {LogCallFloor}.");

        foreach (string marker in TargetMarkers)
        {
            int located = calls.Count(call => call.Contains(marker, StringComparison.Ordinal));
            Assert.True(located == 1, $"The target log line '{marker}' was located {located} times, expected exactly 1.");
        }
    }

    private static List<string> LogCalls(string source)
    {
        var calls = new List<string>();
        foreach (Match start in LogCallStart.Matches(source))
        {
            int depth = 1;
            int index = start.Index + start.Length;
            bool inString = false;
            for (; index < source.Length && depth > 0; index++)
            {
                char c = source[index];
                if (c == '\\' && inString)
                {
                    index++;
                }
                else if (c == '"')
                {
                    inString = !inString;
                }
                else if (!inString && c == '(')
                {
                    depth++;
                }
                else if (!inString && c == ')')
                {
                    depth--;
                }
            }

            calls.Add(source.Substring(start.Index, index - start.Index));
        }

        return calls;
    }

    private static string Compact(string call) => Regex.Replace(call, @"\s+", " ");

    private static string ReadSource()
    {
        string path = Path.Combine(FindRepoRoot(), SourcePath);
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
}
