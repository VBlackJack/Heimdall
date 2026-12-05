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

using System.Net;
using FluentFTP.Exceptions;
using Heimdall.Core.Logging;
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// Deleting a folder over FTP on a server without MLSD: the plain LIST hides dot entries, the recursive
/// delete misses them and RMD is refused. One retry with a full listing (LIST -a) is the remedy; it must
/// never happen on the first attempt, with MLSD, for a file, or after a cancellation.
/// In the collection that serializes the tests re-pointing the global logger: the retry writes a warning.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class FtpBrowserHiddenDeleteRetryTests
{
    private const string Target = "/parent/target";
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task NoMlsd_HiddenFile_RetriesOnceWithAFullListingAfterTheFirstRmdFailed()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile(Target + "/visible.txt");
        server.AddFile(Target + "/.hidden");
        server.AddFile("/parent/sibling.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(Target).WaitAsync(Backstop);

        Assert.False(server.Exists(Target));
        Assert.True(server.Exists("/parent/sibling.txt"));
        IReadOnlyList<string> commands = server.Commands;
        int firstRmd = IndexOfFirst(commands, line => IsRmdOf(line, Target));
        int fullListings = commands.Count(IsFullListing);
        Assert.True(firstRmd >= 0, Describe(commands));
        Assert.Equal(1, fullListings);
        Assert.True(IndexOfFirst(commands, IsFullListing) > firstRmd, Describe(commands));
        Assert.Equal(2, commands.Count(line => IsRmdOf(line, Target)));
    }

    [Fact]
    public async Task NoMlsd_NothingHidden_NeverAsksForAFullListing()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile(Target + "/visible.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(Target).WaitAsync(Backstop);

        Assert.False(server.Exists(Target));
        IReadOnlyList<string> commands = server.Commands;
        Assert.DoesNotContain(commands, IsFullListing);
        Assert.Equal(1, commands.Count(line => IsRmdOf(line, Target)));
    }

    [Fact]
    public async Task MlsdAdvertised_RefusedRmd_IsAttemptedOnceAndTheFailurePropagates()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            RefusedRmd = new HashSet<string>(StringComparer.Ordinal) { Target }
        });
        server.AddFile(Target + "/visible.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<FtpCommandException>(() => browser.DeleteAsync(Target).WaitAsync(Backstop));

        IReadOnlyList<string> commands = server.Commands;
        Assert.DoesNotContain(commands, IsFullListing);
        Assert.Equal(1, commands.Count(line => IsRmdOf(line, Target)));
    }

    [Fact]
    public async Task NoMlsd_RetryAlsoFails_ThrowsAfterExactlyTwoAttempts()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            RefusedRmd = new HashSet<string>(StringComparer.Ordinal) { Target }
        });
        server.AddFile(Target + "/visible.txt");
        server.AddFile(Target + "/.hidden");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<FtpCommandException>(() => browser.DeleteAsync(Target).WaitAsync(Backstop));

        IReadOnlyList<string> commands = server.Commands;
        Assert.Equal(2, commands.Count(line => IsRmdOf(line, Target)));
        Assert.Equal(1, commands.Count(IsFullListing));
    }

    [Fact]
    public async Task NoMlsd_CancelledWhileTheFirstRmdIsRefused_DoesNotRetry()
    {
        using CancellationTokenSource cancellation = new();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            RefusedRmd = new HashSet<string>(StringComparer.Ordinal) { Target },
            OnCommand = line =>
            {
                if (IsRmdOf(line, Target))
                {
                    cancellation.Cancel();
                }
            }
        });
        server.AddFile(Target + "/visible.txt");
        server.AddFile(Target + "/.hidden");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<Exception>(() => browser.DeleteAsync(Target, cancellation.Token).WaitAsync(Backstop));

        IReadOnlyList<string> commands = server.Commands;
        Assert.DoesNotContain(commands, IsFullListing);
        Assert.Equal(1, commands.Count(line => IsRmdOf(line, Target)));
    }

    [Fact]
    public async Task NoMlsd_AlreadyCancelledToken_SendsNothingAndDoesNotRetry()
    {
        using CancellationTokenSource cancellation = new();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile(Target + "/.hidden");
        using FtpBrowser browser = await ConnectAsync(server);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => browser.DeleteAsync(Target, cancellation.Token));

        Assert.True(server.Exists(Target + "/.hidden"));
        Assert.DoesNotContain(server.Commands, IsFullListing);
    }

    [Fact]
    public async Task NoMlsd_RefusedSingleFileDelete_IsNotRetried()
    {
        const string file = "/parent/locked.txt";
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            RefusedDele = new HashSet<string>(StringComparer.Ordinal) { file }
        });
        server.AddFile(file);
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<FtpCommandException>(() => browser.DeleteAsync(file).WaitAsync(Backstop));

        IReadOnlyList<string> commands = server.Commands;
        Assert.Equal(1, commands.Count(line => line.Equals("DELE " + file, StringComparison.Ordinal)));
        Assert.DoesNotContain(commands, IsFullListing);
        Assert.DoesNotContain(commands, line => line.StartsWith("RMD", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoMlsd_FullListingWithDotEntries_LeavesTheParentAndTheSiblingsAlone()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { ListAllReturnsDotEntries = true });
        server.AddFile(Target + "/visible.txt");
        server.AddFile(Target + "/.hidden");
        server.AddFile(Target + "/.dir/.inner");
        server.AddFile("/parent/sibling.txt");
        server.AddFile("/parent/other/kept.txt");
        server.AddFile("/outside.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(Target).WaitAsync(Backstop);

        Assert.False(server.Exists(Target));
        Assert.True(server.Exists("/parent"));
        Assert.True(server.Exists("/parent/sibling.txt"));
        Assert.True(server.Exists("/parent/other/kept.txt"));
        Assert.True(server.Exists("/outside.txt"));
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }

    private static bool IsFullListing(string line)
        => line.StartsWith("LIST -a", StringComparison.OrdinalIgnoreCase);

    private static bool IsRmdOf(string line, string path)
        => line.Equals("RMD " + path, StringComparison.Ordinal);

    private static int IndexOfFirst(IReadOnlyList<string> commands, Func<string, bool> predicate)
    {
        for (int i = 0; i < commands.Count; i++)
        {
            if (predicate(commands[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static string Describe(IReadOnlyList<string> commands) => string.Join(" | ", commands);
}

/// <summary>
/// What the retry writes to the log: the exception type and HResult, never the path.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class FtpBrowserHiddenDeleteRetryLogTests : IDisposable
{
    private const string LeakMarker = "LEAKMARKER-alice";
    private const string RetryLine = "recursive delete failed";
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    private readonly string _logDirectory;

    public FtpBrowserHiddenDeleteRetryLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-ftp-retry-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary directory left behind is harmless.
        }
    }

    [Fact]
    public async Task TheRetry_IsLoggedOnceWithTheTypeAndTheHResultOnly()
    {
        string target = $"/srv/{LeakMarker}/target";
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile(target + "/visible.txt");
        server.AddFile(target + "/.hidden");
        using FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);

        await browser.DeleteAsync(target).WaitAsync(Backstop);

        string text = ReadLog();
        Assert.Equal(1, CountOccurrences(text, RetryLine));
        Assert.Contains("FtpCommandException", text, StringComparison.Ordinal);
        Assert.Contains("retrying once with a full listing", text, StringComparison.Ordinal);
        Assert.DoesNotContain(LeakMarker, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledDelete_LogsNoRetry()
    {
        string target = $"/srv/{LeakMarker}/target";
        using CancellationTokenSource cancellation = new();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            OnCommand = line =>
            {
                if (line.StartsWith("RMD ", StringComparison.Ordinal))
                {
                    cancellation.Cancel();
                }
            }
        });
        server.AddFile(target + "/visible.txt");
        server.AddFile(target + "/.hidden");
        using FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);

        await Assert.ThrowsAnyAsync<Exception>(() => browser.DeleteAsync(target, cancellation.Token).WaitAsync(Backstop));

        Assert.DoesNotContain(RetryLine, ReadLog(), StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0;
        for (int index = text.IndexOf(needle, StringComparison.Ordinal); index >= 0; index = text.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string[] files = Directory.Exists(_logDirectory)
            ? Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").ToArray()
            : [];
        if (files.Length == 0)
        {
            return string.Empty;
        }

        using FileStream stream = new(files[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
