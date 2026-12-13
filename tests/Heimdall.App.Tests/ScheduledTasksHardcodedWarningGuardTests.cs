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
/// Guards <c>ScheduledTasksViewModel.cs</c> against surfacing a hardcoded English
/// "Server '...' not found" sentence in user-visible status text instead of using
/// the localized <c>ErrorScheduledTaskServerNotFound</c> resource key.
/// </summary>
public sealed class ScheduledTasksHardcodedWarningGuardTests
{
    private static readonly Regex s_hardcodedServerNotFound = new(
        @"Server\s+'[^']*'\s+not\s+found",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    [Fact]
    public void ScheduledTasksViewModel_DoesNotHardcodeEnglishServerNotFoundWarning()
    {
        string sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Heimdall.App", "ViewModels", "Scheduled", "ScheduledTasksViewModel.cs"));

        string content = File.ReadAllText(sourcePath);

        List<string> violations = FindHardcodedWarnings(content);

        Assert.True(
            violations.Count == 0,
            "Hardcoded English server-not-found status text found in ScheduledTasksViewModel.cs:\n"
            + string.Join("\n", violations));
    }

    [Fact]
    public void TheScan_DetectsHardcodedEnglishServerNotFoundWarning()
    {
        string sample = "_main.StatusText = _localizer.Format(\"ErrorScheduledTaskFailed\", $\"Server '{task.ServerName}' not found\");";

        Assert.Single(FindHardcodedWarnings(sample));
    }

    private static List<string> FindHardcodedWarnings(string content)
    {
        List<string> violations = [];
        foreach (Match match in s_hardcodedServerNotFound.Matches(content))
        {
            violations.Add($"ScheduledTasksViewModel.cs:{GetLineNumber(content, match.Index)} -> {match.Value}");
        }

        return violations;
    }

    private static int GetLineNumber(string content, int index)
    {
        int line = 1;
        for (int i = 0; i < index; i++)
        {
            if (content[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }
}
