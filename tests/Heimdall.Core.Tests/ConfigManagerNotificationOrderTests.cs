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
    public async Task SecondSaveFinishingWhileTheFirstEventIsBlocked_IsDeliveredAfterIt()
    {
        ConfigManager manager = await CreateManagerAsync();
        var aBlocking = NewSignal();
        var releaseA = NewSignal();
        var turnAwaited = NewSignal();
        var seenByB = new List<bool>();
        var firstCall = true;
        manager.NotificationTurnAwaited = () => turnAwaited.TrySetResult();

        // Subscriber A holds the first event until released; B, registered after it, records.
        manager.SettingsChanged += _ =>
        {
            if (Interlocked.Exchange(ref firstCall, false))
            {
                aBlocking.TrySetResult();
                releaseA.Task.Wait(TestTimeout);
            }
        };
        manager.SettingsChanged += settings =>
        {
            lock (seenByB)
            {
                seenByB.Add(settings.GroupSessionTabsByFolder);
            }
        };

        Task save1 = Task.Run(() => manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = true));
        await aBlocking.Task.WaitAsync(TestTimeout);

        Task save2 = Task.Run(() => manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = false));
        await Task.WhenAny(save2, turnAwaited.Task).WaitAsync(TestTimeout);

        releaseA.TrySetResult();
        await Task.WhenAll(save1, save2).WaitAsync(TestTimeout);

        lock (seenByB)
        {
            Assert.Equal(new[] { true, false }, seenByB);
        }
    }

    [Fact]
    public async Task ASaveReturnsOnlyAfterItsOwnEventWasDelivered()
    {
        ConfigManager manager = await CreateManagerAsync();
        var aBlocking = NewSignal();
        var releaseA = NewSignal();
        var turnAwaited = NewSignal();
        var seenByB = new List<bool>();
        var firstCall = true;
        manager.NotificationTurnAwaited = () => turnAwaited.TrySetResult();
        manager.SettingsChanged += _ =>
        {
            if (Interlocked.Exchange(ref firstCall, false))
            {
                aBlocking.TrySetResult();
                releaseA.Task.Wait(TestTimeout);
            }
        };
        manager.SettingsChanged += settings =>
        {
            lock (seenByB)
            {
                seenByB.Add(settings.GroupSessionTabsByFolder);
            }
        };

        Task save1 = Task.Run(() => manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = true));
        await aBlocking.Task.WaitAsync(TestTimeout);
        Task save2 = Task.Run(() => manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = false));
        await turnAwaited.Task.WaitAsync(TestTimeout);

        // The second writer is waiting for its turn: it has not returned.
        Assert.False(save2.IsCompleted);

        releaseA.TrySetResult();
        await save2.WaitAsync(TestTimeout);

        lock (seenByB)
        {
            Assert.False(seenByB[^1]);
            Assert.Equal(2, seenByB.Count);
        }

        await save1.WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task AFireAndForgetSaveStartedFromAHandler_IsDeliveredAfterTheCurrentEvent()
    {
        ConfigManager manager = await CreateManagerAsync();
        var seen = new List<bool>();
        Task? inner = null;

        manager.SettingsChanged += settings =>
        {
            lock (seen)
            {
                seen.Add(settings.GroupSessionTabsByFolder);
            }

            if (settings.GroupSessionTabsByFolder)
            {
                inner = manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = false);
            }
        };

        await manager.MergeSettingAsync(s => s.GroupSessionTabsByFolder = true).WaitAsync(TestTimeout);
        Assert.NotNull(inner);
        await inner!.WaitAsync(TestTimeout);

        lock (seen)
        {
            Assert.Equal(new[] { true, false }, seen);
        }
    }

    private async Task<ConfigManager> CreateManagerAsync()
    {
        var manager = new ConfigManager(
            _tempDirectory,
            Path.Combine(_tempDirectory, "config"),
            () => Task.CompletedTask);
        await manager.SaveSettingsAsync(new AppSettings());
        return manager;
    }

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
