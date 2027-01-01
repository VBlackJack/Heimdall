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

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Heimdall.App.Views;

namespace Heimdall.App.Tests.TerminalPage;

/// <summary>A fact that needs node. Skipped without it on a developer machine, never in CI.</summary>
internal sealed class NodeFactAttribute : FactAttribute
{
    public NodeFactAttribute()
    {
        if (TerminalPageHarness.NodePath is null && Environment.GetEnvironmentVariable("CI") is null)
        {
            Skip = "node is not on PATH";
        }
    }
}

/// <summary>What the page did with a list of host messages.</summary>
internal sealed record TerminalPageResult(
    string[] Posted,
    string[] Errors,
    string[] Writes,
    string[] Lines,
    TerminalPageApi Api,
    int LiveMarkers,
    TerminalPageDecoration[] Decorations,
    int DecorationCount,
    int[] Scrolls,
    double? PaneScrollLeft);

/// <summary>Where the shipped xterm.js exposes the OSC handler registration.</summary>
internal sealed record TerminalPageApi(string Terminal, string Parser);

/// <summary>A decoration the page registered, with the style its render callback set.</summary>
internal sealed record TerminalPageDecoration(int Line, Dictionary<string, string> Style, bool Disposed);

/// <summary>Runs the script of the shipped terminal page in node.</summary>
internal static class TerminalPageHarness
{
    private static readonly TimeSpan RunBound = TimeSpan.FromMinutes(2);

    public static string? NodePath { get; } = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(directory => Path.Combine(directory, "node.exe"))
        .FirstOrDefault(File.Exists);

    public static TerminalPageResult Run(params object[] steps)
    {
        Assert.NotNull(NodePath);
        string page = Path.Combine(Path.GetTempPath(), $"terminal-page-{Guid.NewGuid():N}.html");
        File.WriteAllText(page, EmbeddedSshView.BuildReadOnlyTerminalHtml(null, null));
        try
        {
            ProcessStartInfo start = new(NodePath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(Path.Combine(SourceDirectory(), "terminal-page-harness.js"));
            start.ArgumentList.Add(page);

            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            process.StandardInput.Write(JsonSerializer.Serialize(steps));
            process.StandardInput.Close();
            if (!process.WaitForExit(RunBound))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("The page script did not finish.");
            }

            Assert.True(process.ExitCode == 0, error.Result);
            return JsonSerializer.Deserialize<TerminalPageResult>(
                output.Result,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        }
        finally
        {
            File.Delete(page);
        }
    }

    private static string SourceDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Heimdall.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "tests", "Heimdall.App.Tests", "TerminalPage");
    }
}
