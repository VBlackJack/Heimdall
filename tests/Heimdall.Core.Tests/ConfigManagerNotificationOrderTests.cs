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

using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests;

/// <summary>
/// Notifications must reach subscribers in the order the saves reached disk, one at a time.
/// </summary>
public sealed class ConfigManagerNotificationOrderTests : IDisposable
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        "Heimdall.NotificationOrder.Tests." + Guid.NewGuid().ToString("N"));

    public ConfigManagerNotificationOrderTests()
    {
        Directory.CreateDirectory(Path.Combine(_tempDirectory, "config"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public async Task SecondSaveFinishingWhileTheFirstIsBeingNotified_IsDeliveredAfterIt_NeverConcurrently()
    {
        var manager = new ConfigManager(
            _tempDirectory,
            Path.Combine(_tempDirectory, "config"),
            () => Task.CompletedTask);
        await manager.SaveSettingsAsync(new AppSettings());

        var firstInside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new List<bool>();
        var inside = 0;
        var overlapped = false;
        object gate = new();

        manager.SettingsChanged += settings =>
        {
            if (Interlocked.Increment(ref inside) > 1)
            {
                overlapped = true;
            }

            bool value = settings.GroupSessionTabsByFolder;
            lock (gate)
            {
                delivered.Add(value);
            }

            if (value)
            {
                firstInside.TrySetResult();
                releaseFirst.Task.Wait(TestTimeout);
            }

            Interlocked.Decrement(ref inside);
        };

        Task first = Task.Run(() => manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = true));
        await firstInside.Task.WaitAsync(TestTimeout);

        // The second save completes while the first is still inside its subscriber.
        Task second = Task.Run(() => manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = false));
        await Task.Delay(200);
        releaseFirst.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TestTimeout);

        Assert.False(overlapped);
        lock (gate)
        {
            Assert.Equal(new[] { true, false }, delivered);
        }
    }
}
