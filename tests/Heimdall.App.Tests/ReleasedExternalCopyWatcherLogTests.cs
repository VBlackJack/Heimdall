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
using System.Runtime.Versioning;
using Heimdall.App.Services;
using Heimdall.Core.Logging;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// What the watcher of released copies writes to the log. The global <see cref="FileLogger"/> is
/// re-pointed here, so these tests run in the collection that serializes the others that do.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("ExternalToolLaunchFileLogger")]
public sealed class ReleasedExternalCopyWatcherLogTests : IDisposable
{
    private const string LeakMarker = "LEAKMARKER-alice";

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(),
        "heimdall-released-watch-log-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public ReleasedExternalCopyWatcherLogTests()
    {
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a temporary folder.
        }
    }

    [Fact]
    public async Task AFolderPathCarryingAMarker_AndAForcedFailure_LogTheTypeAndTheHResultOnly()
    {
        using ReleasedExternalCopyWatcherTests.WatchRig rig = new();
        string path = rig.NewCopy("baseline", folderName: LeakMarker + "-" + Guid.NewGuid().ToString("N"));
        rig.Watcher.Watch(rig.Copy(path, $"/srv/{LeakMarker}/a.conf"), new ExternalKeeperContext("profile-log", $"{LeakMarker}.example.test", "pane log"));
        await rig.SettleBaselineAsync();
        long armed = rig.Watcher.ArmedCount;
        rig.Save(path, "saved while the editor still holds the file");
        await ReleasedExternalCopyWatcherTests.WatchRig.WaitForAsync(() => rig.Watcher.ArmedCount > armed, "the change to be seen");

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await rig.AdvanceAndSettleAsync();
        }

        string text = ReadLog();
        Assert.Contains("Released copy watch started", text, StringComparison.Ordinal);
        Assert.Contains("Released copy save not kept: Failed, try 1", text, StringComparison.Ordinal);
        Assert.Contains("IOException 0x80070020", text, StringComparison.Ordinal);
        Assert.DoesNotContain(LeakMarker, text, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string logFile = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        using FileStream stream = new(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
