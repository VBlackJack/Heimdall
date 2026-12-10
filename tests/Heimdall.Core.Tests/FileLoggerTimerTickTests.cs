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

/// <summary>
/// A periodic flush that finds another flush running returns at once instead of waiting for the
/// write lock, so a write that takes long does not hold one pool thread per tick. An explicit
/// flush still waits, because it promises the entries are on disk.
/// </summary>
/// <remarks>
/// The running flush is held inside the lock by the file's access restriction, which runs after
/// the batch is written and before the lock is released.
/// </remarks>
[Collection("FileLogger")]
public sealed class FileLoggerTimerTickTests : IDisposable
{
    private const int NeverFlushMs = 600_000;
    private const long LargeCapBytes = 10_000_000;
    private const int RetentionDays = 30;
    private const int TicksWhileHeld = 1000;

    /// <summary>Only turns a hang into a failure; no assertion depends on how much of it is used.</summary>
    private static readonly TimeSpan GenerousBound = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long an explicit flush is watched for returning while the first one still holds the
    /// lock. A flush that waits never returns in it, so a longer window cannot fail a correct run.
    /// </summary>
    private static readonly TimeSpan EarlyReturnWindow = TimeSpan.FromMilliseconds(100);

    private readonly string _dir;

    public FileLoggerTimerTickTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "Heimdall.LogTimerTick." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_dir, NeverFlushMs, LargeCapBytes, RetentionDays);
    }

    public void Dispose()
    {
        FileLogger.AclApplier = FileLogger.RestrictToOwner;

        // Leave a singleton that points at nothing under the folder about to be deleted.
        FileLogger.Initialize(Path.Combine(Path.GetTempPath(), "Heimdall.LogTimerTick.idle"));
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void TicksDuringARunningFlush_SkipAtOnce_AndTheEntriesLoggedMeanwhileReachTheDisk()
    {
        using var held = new Hold();
        FileLogger.AclApplier = held.Block;
        FileLogger.Info("before-the-hold");
        Thread running = StartOnThread(FileLogger.Flush, held, "running-flush");
        Assert.True(held.Entered.Wait(GenerousBound), "the first flush never reached the lock");
        FileLogger.Info("during-the-hold");

        int skipped = 0;
        Thread ticks = StartOnThread(
            () =>
            {
                for (int i = 0; i < TicksWhileHeld; i++)
                {
                    if (FileLogger.TimerTickForTest())
                    {
                        skipped++;
                    }
                }
            },
            held,
            "ticks");
        bool ticksReturned = ticks.Join(GenerousBound);

        Assert.True(ticksReturned, "a timer tick waited for the running flush");
        Assert.Equal(TicksWhileHeld, skipped);
        Assert.DoesNotContain("during-the-hold", ReadLog(), StringComparison.Ordinal);

        held.Release.Set();
        Assert.True(running.Join(GenerousBound), "the running flush never ended");
        held.ThrowIfFailed();
        FileLogger.Flush();

        string content = ReadLog();
        Assert.Contains("before-the-hold", content, StringComparison.Ordinal);
        Assert.Contains("during-the-hold", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExplicitFlush_StillWaitsForTheRunningFlush_ThenWritesWhatWasQueued()
    {
        using var held = new Hold();
        FileLogger.AclApplier = held.Block;
        FileLogger.Info("before-the-hold");
        Thread running = StartOnThread(FileLogger.Flush, held, "running-flush");
        Assert.True(held.Entered.Wait(GenerousBound), "the first flush never reached the lock");
        FileLogger.Info("during-the-hold");

        int explicitReturned = 0;
        Thread explicitFlush = StartOnThread(
            () =>
            {
                FileLogger.Flush();
                Volatile.Write(ref explicitReturned, 1);
            },
            held,
            "explicit-flush");
        SpinWait.SpinUntil(() => Volatile.Read(ref explicitReturned) == 1, EarlyReturnWindow);
        bool returnedEarly = Volatile.Read(ref explicitReturned) == 1;

        held.Release.Set();
        Assert.True(running.Join(GenerousBound), "the running flush never ended");
        Assert.True(explicitFlush.Join(GenerousBound), "the explicit flush never ended");
        held.ThrowIfFailed();

        Assert.False(returnedEarly, "an explicit flush returned while another flush held the lock");
        Assert.Contains("during-the-hold", ReadLog(), StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        string? file = Directory.GetFiles(_dir, "heimdall_*.log").FirstOrDefault();
        return file is null ? string.Empty : File.ReadAllText(file);
    }

    private static Thread StartOnThread(Action work, Hold held, string name)
    {
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                held.Failures.Add(ex);
            }
        })
        {
            IsBackground = true,
            Name = name,
        };
        thread.Start();
        return thread;
    }

    /// <summary>The access-restriction stand-in that keeps the first flush inside the lock.</summary>
    private sealed class Hold : IDisposable
    {
        private int _first;

        public ManualResetEventSlim Entered { get; } = new(false);

        public ManualResetEventSlim Release { get; } = new(false);

        public System.Collections.Concurrent.ConcurrentBag<Exception> Failures { get; } = [];

        public void Block(string path)
        {
            if (Interlocked.Exchange(ref _first, 1) != 0)
            {
                return;
            }

            Entered.Set();
            Release.Wait(GenerousBound);
        }

        public void ThrowIfFailed()
        {
            if (!Failures.IsEmpty)
            {
                throw new AggregateException(Failures);
            }
        }

        public void Dispose()
        {
            Release.Set();
            Entered.Dispose();
            Release.Dispose();
        }
    }
}
