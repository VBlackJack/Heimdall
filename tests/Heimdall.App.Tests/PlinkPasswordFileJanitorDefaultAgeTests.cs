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
using Heimdall.App.Services;
using Heimdall.Core.Logging;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the default age of the password-file sweep through behaviour: the janitor is built
/// without a max age, so the production default decides what is deleted.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class PlinkPasswordFileJanitorDefaultAgeTests : IDisposable
{
    private static readonly DateTime FixedUtcNow =
        new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory;
    private readonly string _logDirectory;

    public PlinkPasswordFileJanitorDefaultAgeTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"heimdall_plink_janitor_age_{Guid.NewGuid():N}");
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall_plink_janitor_log_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        foreach (string directory in new string[] { _directory, _logDirectory })
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temporary directory is not worth failing a test over.
            }
            catch (UnauthorizedAccessException)
            {
                // Same.
            }
        }
    }

    [Fact]
    public void DefaultMaxAge_DeletesElevenMinuteOldFile_AndKeepsNineMinuteOldOne()
    {
        string stalePath = CreateFile("stale", FixedUtcNow.AddMinutes(-11));
        string youngPath = CreateFile("young", FixedUtcNow.AddMinutes(-9));
        PlinkPasswordFileJanitor janitor = CreateJanitor();

        SensitiveFileJanitorSweepResult result = janitor.SweepStale();

        Assert.Equal(1, result.Removed);
        Assert.False(File.Exists(stalePath));
        Assert.True(File.Exists(youngPath));
        Assert.Equal(FixedUtcNow.AddMinutes(1), result.NextEligibleUtc);
    }

    [Fact]
    public void WhenEnumerationFails_TheLogCarriesTheExceptionTypeAndHResult_ButNotItsText()
    {
        PlinkPasswordFileJanitor janitor = new PlinkPasswordFileJanitor(
            tempDirectory: () => _directory,
            enumerateFiles: _ => throw new IOException("alice-secret-path-text"),
            utcNow: () => FixedUtcNow);

        janitor.SweepStale();

        string line = Assert.Single(ReadJanitorLines());
        Assert.Contains(nameof(IOException), line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-path-text", line, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenDeleteFails_TheLogCarriesTheExceptionTypeAndHResult_ButNotItsTextOrTheFileName()
    {
        string stalePath = CreateFile("locked-name", FixedUtcNow.AddMinutes(-30));
        PlinkPasswordFileJanitor janitor = new PlinkPasswordFileJanitor(
            tempDirectory: () => _directory,
            isOwnedByCurrentUser: _ => true,
            delete: _ => throw new UnauthorizedAccessException("alice-secret-path-text"),
            utcNow: () => FixedUtcNow);

        janitor.SweepStale();

        string line = Assert.Single(ReadJanitorLines());
        Assert.Contains(nameof(UnauthorizedAccessException), line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-path-text", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFileName(stalePath), line, StringComparison.Ordinal);
    }

    private PlinkPasswordFileJanitor CreateJanitor()
    {
        // Ownership is stubbed: an elevated host creates temp files owned by
        // BUILTIN\Administrators, which the production check would skip.
        return new PlinkPasswordFileJanitor(
            tempDirectory: () => _directory,
            isOwnedByCurrentUser: _ => true,
            utcNow: () => FixedUtcNow);
    }

    private string CreateFile(string suffix, DateTime lastWriteUtc)
    {
        string path = Path.Combine(_directory, $"{PlinkPasswordFileNaming.Prefix}{suffix}");
        File.WriteAllText(path, "secret");
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    private IReadOnlyList<string> ReadJanitorLines()
    {
        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        return File.ReadAllLines(path)
            .Where(line => line.Contains("[PlinkPasswordFileJanitor]", StringComparison.Ordinal))
            .ToList();
    }
}
