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

using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

/// <summary>The hook of <see cref="FileLogger"/> that masks the account segment of paths.</summary>
[Collection("FileLogger")]
public class FileLoggerPathMaskingTests : IDisposable
{
    private static readonly string Profile =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');

    private readonly string _tempDir;

    public FileLoggerPathMaskingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Heimdall.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_tempDir);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Fact]
    public void Warn_MasksAWindowsProfilePath_AndKeepsTheRest()
    {
        FileLogger.Warn($@"cannot read {Profile}\Documents\k.ppk");

        var content = ReadLog();

        Assert.DoesNotContain(Profile, content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"cannot read %USERPROFILE%\Documents\k.ppk", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Info_MasksAPosixHomePath()
    {
        FileLogger.Info("uploaded to /home/alice/x");

        var content = ReadLog();

        Assert.DoesNotContain("/home/alice", content, StringComparison.Ordinal);
        Assert.Contains("uploaded to ~/x", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Info_LeavesAPathWithNoAccountSegmentUnchanged()
    {
        FileLogger.Info("config at /etc/ssh/sshd_config and C:\\Windows\\System32\\x.dll");

        Assert.Contains("config at /etc/ssh/sshd_config and C:\\Windows\\System32\\x.dll", ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void Fatal_MasksAPathCarriedByTheMessageOfAnInnerException()
    {
        var ex = new InvalidOperationException("outer wrapper", ThrowMissingFileUnderProfile());

        FileLogger.Fatal("load failed", ex);

        var content = ReadLog();
        AssertProfileAbsent(content);
        Assert.Contains("outer wrapper", content, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorDetailed_NeverCarriesAProfilePathOfAStackTrace()
    {
        var ex = new ProfilePathStackException();

        FileLogger.ErrorDetailed("load failed", ex);

        var content = ReadLog();
        AssertProfileAbsent(content);
        Assert.DoesNotContain("injected-by-the-stack", content, StringComparison.Ordinal);
        Assert.Contains(nameof(ProfilePathStackException), content, StringComparison.Ordinal);
    }

    [Fact]
    public void Log_MasksAProfilePathOfAStackTraceText()
    {
        // The masker is the second line of defence for every entry that does carry stack text.
        FileLogger.Fatal("load failed", new ProfilePathStackException());

        var content = ReadLog();
        AssertProfileAbsent(content);
        Assert.Contains("%USERPROFILE%", content, StringComparison.Ordinal);
    }

    private sealed class ProfilePathStackException : Exception
    {
        public override string? StackTrace =>
            "   at injected-by-the-stack.Run() in " + Profile + @"\src\Injected.cs:line 12";
    }

    [Fact]
    public void Fatal_MasksThePathInTheMessageAndTheStack()
    {
        var ex = ThrowMissingFileUnderProfile();

        FileLogger.Fatal("load failed", ex);

        var content = ReadLog();
        AssertProfileAbsent(content);
        Assert.Contains("DirectoryNotFoundException", content, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", content, StringComparison.Ordinal);
    }

    private static void AssertProfileAbsent(string content)
    {
        Assert.DoesNotContain(Profile, content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\Users\" + Environment.UserName + @"\", content, StringComparison.OrdinalIgnoreCase);
    }

    private static Exception ThrowMissingFileUnderProfile()
    {
        try
        {
            File.ReadAllText(Path.Combine(Profile, "heimdall-missing-" + Guid.NewGuid().ToString("N"), "k.ppk"));
        }
        catch (IOException ex)
        {
            return ex;
        }

        throw new InvalidOperationException("The probe file unexpectedly exists.");
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        var logFile = Directory.GetFiles(_tempDir, "heimdall_*.log").FirstOrDefault();
        return logFile is null ? string.Empty : File.ReadAllText(logFile);
    }
}
