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

namespace Heimdall.Terminal.Tests;

/// <summary>
/// Fails when a log line of the Telnet session carries an exception message or omits the
/// exception type and HResult.
/// </summary>
/// <remarks>
/// A socket or dispose failure message can name the remote host, the port or library English, and
/// a Telnet target is a user-chosen host. The log therefore keeps the exception type and its
/// HResult only. The failure paths cannot be provoked deterministically from a test, so the
/// property is checked on the source, with a floor on the number of log lines so the sweep cannot
/// pass over an empty set.
/// </remarks>
public sealed class TelnetSessionLogHygieneGuardTests
{
    private const string SourceRelativePath = "src/Heimdall.Terminal/TelnetSession.cs";

    private const string LogCallToken = "FileLogger.";

    private const int MinimumLogLines = 8;

    [Fact]
    public void EveryLogLineKeepsTheExceptionTypeAndHResultOnly()
    {
        string[] lines = ReadSource();
        List<string> violations = [];
        int logLines = 0;

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (!line.Contains(LogCallToken, StringComparison.Ordinal))
            {
                continue;
            }

            logLines++;
            bool carriesMessage = line.Contains(".Message", StringComparison.Ordinal)
                || line.Contains("ex.ToString", StringComparison.Ordinal)
                || line.Contains("{ex}", StringComparison.Ordinal);
            bool carriesTypeAndHResult = line.Contains("ex.GetType().Name", StringComparison.Ordinal)
                && line.Contains("ex.HResult", StringComparison.Ordinal);

            if (carriesMessage || !carriesTypeAndHResult)
            {
                violations.Add($"  {SourceRelativePath}:{index + 1} - {line.Trim()}");
            }
        }

        Assert.True(
            logLines >= MinimumLogLines,
            $"Expected at least {MinimumLogLines} log lines in {SourceRelativePath}, found {logLines}.");
        Assert.True(
            violations.Count == 0,
            "A Telnet session log line carries an exception message or lacks the exception type and "
            + "HResult; log ex.GetType().Name and ex.HResult only:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    private static string[] ReadSource()
    {
        string path = Path.Combine(
            FindRepoRoot(),
            SourceRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Source file not found: {path}");
        return File.ReadAllLines(path);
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
            "Cannot find repository root containing Heimdall.slnx from test binary directory: "
            + AppContext.BaseDirectory);
    }
}
