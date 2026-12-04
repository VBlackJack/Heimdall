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
/// Source guard over the four tunnel source files: a log line that reports a caught exception carries
/// the exception type and its HResult and nothing else. The exception message can hold a host
/// name, a path or a user name, and a port, a server id or a tunnel name identifies the
/// destination, so none of them may reach the log.
/// </summary>
public sealed class TunnelLogHygieneGuardTests
{
    private const string TunnelManagerPath = @"src\Heimdall.Ssh\TunnelManager.cs";
    private const string TunnelManagerBuildPath = @"src\Heimdall.Ssh\TunnelManager.Build.cs";
    private const string TunnelServicePath = @"src\Heimdall.App\Services\TunnelService.cs";
    private const string TunnelsViewModelPath = @"src\Heimdall.App\ViewModels\Tunnels\TunnelsViewModel.cs";

    // Floors sit a margin below the count measured when the guard was written (14, 9, 4, 8), so one
    // refactor does not trip them but a wholesale removal of the logging does.
    private static readonly (string Path, int Floor)[] Files =
    {
        (TunnelManagerPath, 10),
        (TunnelManagerBuildPath, 6),
        (TunnelServicePath, 3),
        (TunnelsViewModelPath, 6),
    };

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);
    private static readonly Regex ExceptionReference = new(@"\b(?:ex|chainEx)\b|args\s*\.\s*Exception\b", RegexOptions.Compiled);
    // An exception object handed to a logger as an argument: the logger writes its message.
    private static readonly Regex ExceptionArgument = new(
        @",\s*(?:\w*[eE]x|\w*Exception|e|exception|args\s*\.\s*Exception)\s*[,)]", RegexOptions.Compiled);

    private static readonly Regex InterpolationHole = new(@"\{[^{}]*\}", RegexOptions.Compiled);

    private static readonly string[] AllowedHoles =
    {
        "{ex.GetType().Name}",
        "{ex.HResult:X8}",
        "{args.Exception.GetType().Name}",
        "{args.Exception.HResult:X8}",
        "{chainEx.GetType().Name}",
        "{chainEx.HResult:X8}",
        "{chainEx.Code}",
        "{ex.SocketErrorCode}",
        "{cancelLogMessage}",
        "{logMessage}",
        "{logContext}",
        "{label}",
        "{logSuffix}",
        "{attempt}",
        "{maxAttempts}",
    };

    [Fact]
    public void NoTunnelLogCall_FormatsAnExceptionMessage()
    {
        foreach ((string path, _) in Files)
        {
            foreach (string call in LogCalls(ReadSource(path)))
            {
                Assert.False(
                    Regex.IsMatch(call, @"\.Message\b"),
                    $"{path}: a log call formats an exception message: {Compact(call)}");
            }
        }
    }

    [Fact]
    public void NoTunnelLogCall_PassesAnExceptionObject()
    {
        foreach ((string path, _) in Files)
        {
            foreach (string call in LogCalls(ReadSource(path)))
            {
                Assert.False(
                    ExceptionArgument.IsMatch(call),
                    $"{path}: a log call passes an exception object to the logger: {Compact(call)}");
            }
        }
    }

    [Fact]
    public void EveryExceptionLogCall_CarriesTypeAndHResultOnly()
    {
        foreach ((string path, int floor) in Files)
        {
            int inspected = 0;
            foreach (string call in LogCalls(ReadSource(path)))
            {
                if (!call.Contains("$\"", StringComparison.Ordinal) || !ExceptionReference.IsMatch(call))
                {
                    continue;
                }

                inspected++;
                Assert.Contains("HResult", call, StringComparison.Ordinal);
                foreach (Match hole in InterpolationHole.Matches(call))
                {
                    Assert.True(
                        Array.IndexOf(AllowedHoles, hole.Value) >= 0,
                        $"{path}: a log call that reports an exception interpolates {hole.Value}: {Compact(call)}");
                }
            }

            Assert.True(
                inspected >= floor,
                $"{path}: only {inspected} exception log calls were found, the guard expects at least {floor}.");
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

    private static string ReadSource(string relativePath)
    {
        string path = Path.Combine(FindRepoRoot(), relativePath);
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
