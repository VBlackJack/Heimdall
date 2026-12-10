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
using System.Text;
using Heimdall.App.Logging;
using Heimdall.Core.Logging;
using Microsoft.Extensions.Logging;

namespace Heimdall.App.Tests;

/// <summary>
/// The default sink of <see cref="FileLoggerProvider"/>: a failure that comes with an exception
/// reaches the log through the exception overloads, as its types and never as its text.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class FileLoggerProviderDefaultSinkTests : IDisposable
{
    private const string SecretText = "secret-provider-text-4c71";
    private const int IdleFlushIntervalMs = 60000;

    private readonly string _logDir;

    public FileLoggerProviderDefaultSinkTests()
    {
        _logDir = Path.Combine(Path.GetTempPath(), $"heimdall-provider-sink-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_logDir);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDir, flushIntervalMs: IdleFlushIntervalMs);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDir, recursive: true);
        }
        catch (IOException)
        {
            // Test cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Test cleanup.
        }
    }

    [Fact]
    public void AWarningWithAnException_IsLoggedWithItsTypeAndNotItsText()
    {
        using FileLoggerProvider provider = new(LogLevel.Warning);
        ILogger logger = provider.CreateLogger("TwinShell.Sync");

        logger.LogWarning(new InvalidOperationException(SecretText), "Rollback failed");

        string log = ReadLog();
        Assert.Contains("[WARN]", log, StringComparison.Ordinal);
        Assert.Contains("[TwinShell.Sync] Rollback failed", log, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, log, StringComparison.Ordinal);
    }

    [Fact]
    public void AnErrorAndACriticalWithAnException_AreLoggedWithTheirTypeAndNotTheirText()
    {
        using FileLoggerProvider provider = new(LogLevel.Warning);
        ILogger logger = provider.CreateLogger("TwinShell.Sync");

        logger.LogError(new TimeoutException(SecretText), "Import failed");
        logger.LogCritical(new InvalidOperationException(SecretText), "Store failed");

        string log = ReadLog();
        Assert.Equal(2, log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(line => line.Contains("[ERROR]", StringComparison.Ordinal)));
        Assert.Contains("TimeoutException", log, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, log, StringComparison.Ordinal);
    }

    [Fact]
    public void AWarningWithoutAnException_IsUnchanged()
    {
        using FileLoggerProvider provider = new(LogLevel.Warning);
        ILogger logger = provider.CreateLogger("TwinShell.Sync");

        logger.LogWarning("Fallback selected for {Mode}", "offline");

        Assert.Contains("[TwinShell.Sync] Fallback selected for offline", ReadLog(), StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        StringBuilder all = new();
        foreach (string file in Directory.GetFiles(_logDir, "heimdall_*.log"))
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            all.Append(reader.ReadToEnd());
        }

        return all.ToString();
    }
}
