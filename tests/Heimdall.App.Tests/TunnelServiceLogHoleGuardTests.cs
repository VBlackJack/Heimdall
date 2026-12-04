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
/// Source guard over <c>TunnelService.cs</c>: a log call interpolates only holes from an
/// allowlist of non-identifying values (codes, types, counters, local loopback ports). A server
/// id, a gateway id, a host, a remote port, a display name or a message can each name the
/// destination, so none of them may reach the log through an interpolation.
/// </summary>
public sealed class TunnelServiceLogHoleGuardTests
{
    private const string TunnelServicePath = @"src\Heimdall.App\Services\TunnelService.cs";

    // Floor: 13 interpolating log calls were measured when the guard was written (12 inspected plus
    // the 1 exempted call); the floor leaves slack for one refactor.
    private const int InterpolatingCallFloor = 10;

    // The one call that is out of scope for this guard: the Plink fallback failure line. It still
    // names the server, the gateway and the error text, and is pending an owner decision. Matched
    // as the whole compacted call, never by a pattern, so it cannot cover any other call.
    private const string ExemptPlinkFallbackFailureCall =
        "FileLogger.Error( $\"Plink tunnel failed for {serverId} via {gatewayParams.Host}:{gatewayParams.Port}: {errorMsg}\")";

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);
    private static readonly Regex InterpolationHole = new(@"\{[^{}]*\}", RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedHoles = new(StringComparer.Ordinal)
    {
        "{ex.GetType().Name}",
        "{ex.HResult:X8}",
        "{chainEx.GetType().Name}",
        "{chainEx.HResult:X8}",
        "{chainEx.Code}",
        "{chain.Count}",
        "{preflight.FailedHopIndex + 1}",
        "{preflightCode}",
        "{gatewayParams.ProxyType}",
        "{existing.LocalPort}",
        "{localPort}",
        "{plinkLocalPort}",
        "{runner.ProcessId?.ToString() ?? \"unknown\"}",
    };

    [Fact]
    public void EveryTunnelServiceLogCall_InterpolatesOnlyAllowlistedHoles()
    {
        string source = ReadSource();
        int inspected = 0;
        int exempted = 0;
        List<string> offenders = new();

        foreach (string call in LogCalls(source))
        {
            if (!call.Contains("$\"", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(Compact(call), ExemptPlinkFallbackFailureCall, StringComparison.Ordinal))
            {
                exempted++;
                continue;
            }

            inspected++;
            foreach (Match hole in InterpolationHole.Matches(call))
            {
                if (!AllowedHoles.Contains(hole.Value))
                {
                    offenders.Add($"{hole.Value} in: {Compact(call)}");
                }
            }
        }

        Assert.True(
            inspected >= InterpolatingCallFloor,
            $"Only {inspected} interpolating log calls were found, the guard expects at least {InterpolatingCallFloor}.");
        Assert.True(
            exempted == 1,
            $"The named exemption matched {exempted} calls, expected exactly 1: it has either gone stale or grown.");
        Assert.True(
            offenders.Count == 0,
            "A TunnelService log call interpolates a value outside the allowlist:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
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
        string path = Path.Combine(FindRepoRoot(), TunnelServicePath);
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
