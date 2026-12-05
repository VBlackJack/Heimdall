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
/// Source guard over <c>SshHandler.cs</c> and <c>SshHandler.PlinkHelpers.cs</c>: no log call
/// writes the profile name, host, port, user name, gateway id, key fingerprint or exception
/// message, whether through an explicit hole or through a two-argument logger overload that
/// appends the exception message.
/// </summary>
public sealed class SshHandlerHostLogGuardTests
{
    private static readonly string[] SourcePaths =
    {
        @"src\Heimdall.App\Services\Handlers\SshHandler.cs",
        @"src\Heimdall.App\Services\Handlers\SshHandler.PlinkHelpers.cs",
    };

    // Floor: the total of log calls measured when the guard was written is recorded in the
    // commit that added it; the floor leaves slack for a few refactors.
    private const int LogCallFloor = 30;

    private const int TerminalSizeLogCallCount = 3;
    private const string PtyMarker = "SSH opening the PTY at the ";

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

    private static readonly Regex LogCallStart = new(
        @"(?:FileLogger\s*\.\s*\w+|\bTerminalSizeLog)\s*\(",
        RegexOptions.Compiled);
    private static readonly Regex InterpolationHole = new(@"\{[^{}]*\}", RegexOptions.Compiled);
    private static readonly Regex ForbiddenHole = new(
        @"server\s*\.\s*(DisplayName|RemoteServer|SshPort|SshUsername|SshGatewayId)|\btargetHost\b|\btargetPort\b|[Ff]ingerprint|\.Message\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoLogCallInterpolatesAnIdentityOrAnExceptionMessage()
    {
        List<string> offenders = new();

        foreach (string call in AllCalls())
        {
            foreach (Match hole in InterpolationHole.Matches(call))
            {
                if (ForbiddenHole.IsMatch(hole.Value))
                {
                    offenders.Add($"{hole.Value} in: {Compact(call)}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "An SSH handler log call interpolates an identity or an exception message:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void NoFileLoggerCallPassesAnExceptionAsASecondArgument()
    {
        List<string> offenders = AllCalls()
            .Where(call => call.StartsWith("Core.Logging.FileLogger", StringComparison.Ordinal)
                || call.StartsWith("FileLogger", StringComparison.Ordinal))
            .Where(HasTopLevelComma)
            .Select(Compact)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "A FileLogger call passes a second argument, the overload that appends the exception message:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheRewrittenLinesCarryOnlyTheApprovedHoles()
    {
        List<string> calls = AllCalls();
        List<string> offenders = new();

        foreach (string marker in TargetMarkers.Append(PtyMarker))
        {
            foreach (string call in calls.Where(call => call.Contains(marker, StringComparison.Ordinal)))
            {
                foreach (Match hole in InterpolationHole.Matches(call))
                {
                    if (!AllowedTargetHoles.Contains(hole.Value))
                    {
                        offenders.Add($"{hole.Value} in: {Compact(call)}");
                    }
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "A rewritten SSH handler log line carries a hole that is not approved:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheGuardFoundTheLogCallsAndEachTargetLine()
    {
        List<string> calls = AllCalls();

        Assert.True(
            calls.Count >= LogCallFloor,
            $"Only {calls.Count} log calls were found, the guard expects at least {LogCallFloor}.");

        foreach (string marker in TargetMarkers)
        {
            int located = calls.Count(call => call.Contains(marker, StringComparison.Ordinal));
            Assert.True(located == 1, $"The target log line '{marker}' was located {located} times, expected exactly 1.");
        }

        int ptyLines = calls.Count(call => call.Contains(PtyMarker, StringComparison.Ordinal));
        Assert.True(ptyLines == 2, $"The PTY size line was located {ptyLines} times, expected exactly 2.");

        List<string> sizeCalls = calls
            .Where(call => call.StartsWith("TerminalSizeLog", StringComparison.Ordinal))
            .ToList();
        Assert.True(
            sizeCalls.Count == TerminalSizeLogCallCount,
            $"{sizeCalls.Count} TerminalSizeLog calls were found, expected exactly {TerminalSizeLogCallCount}.");

        int ptyAmongSize = sizeCalls.Count(call => call.Contains(PtyMarker, StringComparison.Ordinal));
        Assert.True(ptyAmongSize == 2, $"{ptyAmongSize} PTY lines go through TerminalSizeLog, expected both.");
    }

    private static List<string> AllCalls()
    {
        List<string> calls = new();
        foreach (string relative in SourcePaths)
        {
            calls.AddRange(LogCalls(ReadSource(relative)));
        }

        return calls;
    }

    private static List<string> LogCalls(string source)
    {
        var calls = new List<string>();
        foreach (Match start in LogCallStart.Matches(source))
        {
            int end = ArgumentsEnd(source, start.Index + start.Length);
            calls.Add(source.Substring(start.Index, end - start.Index));
        }

        return calls;
    }

    private static int ArgumentsEnd(string source, int from)
    {
        int depth = 1;
        int index = from;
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

        return index;
    }

    // A comma at the first nesting level of the call, outside any string, separates arguments.
    private static bool HasTopLevelComma(string call)
    {
        int open = call.IndexOf('(', StringComparison.Ordinal);
        int depth = 0;
        bool inString = false;
        for (int index = open; index < call.Length; index++)
        {
            char c = call[index];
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
            else if (!inString && depth == 1 && c == ',')
            {
                return true;
            }
        }

        return false;
    }

    private static string Compact(string call) => Regex.Replace(call, @"\s+", " ");

    private static string ReadSource(string relative)
    {
        string path = Path.Combine(FindRepoRoot(), relative);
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
