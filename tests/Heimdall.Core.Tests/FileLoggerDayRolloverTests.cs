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
using System.Reflection;
using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

/// <summary>
/// The log file carries the day of its lines: an application left open overnight writes to the
/// file of the new day, and purges the expired ones then.
/// </summary>
[Collection("FileLogger")]
public sealed class FileLoggerDayRolloverTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"heimdall-log-day-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public void AFlushAfterMidnight_WritesToTheFileOfTheNewDayAndPurges()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_directory, flushIntervalMs: 60000);
        string yesterday = FileOfDay(DateTime.Now.AddDays(-1));
        StartedOn(yesterday);
        string expired = FileOfDay(DateTime.Now.AddDays(-FileLogger.LogRetentionDays - 2));
        File.WriteAllText(expired, "old");
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-FileLogger.LogRetentionDays - 2));

        FileLogger.Info("written after midnight");
        FileLogger.Flush();

        Assert.False(File.Exists(yesterday));
        Assert.Contains("written after midnight", File.ReadAllText(FileOfDay(DateTime.Now)), StringComparison.Ordinal);
        Assert.False(File.Exists(expired));
    }

    private string FileOfDay(DateTime day)
        => Path.Combine(_directory, $"heimdall_{day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");

    /// <summary>Puts the running logger in the state of one started on the day of <paramref name="path"/>.</summary>
    private static void StartedOn(string path)
    {
        object logger = typeof(FileLogger)
            .GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
        typeof(FileLogger)
            .GetField("_logPath", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(logger, path);
    }
}
