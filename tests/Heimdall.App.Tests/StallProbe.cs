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

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;

namespace Heimdall.App.Tests;

/// <summary>
/// Measures the stalls of the test process: a sampler that tells a starved thread pool from a
/// frozen process or machine.
/// </summary>
/// <remarks>
/// <para>
/// Off by default. Set the environment variable named by <see cref="EnvironmentVariableName"/> to
/// the path of a file, then run the suite; with the variable absent or empty nothing at all is
/// started. The sampler is a dedicated background thread, outside the pool, so it neither takes
/// a pool thread nor keeps the process alive, and nothing it does can throw into a test.
/// </para>
/// <para>
/// Every <see cref="SampleIntervalMilliseconds"/> ms it appends one line of <c>key=value</c> pairs:
/// <c>utc</c> (ISO 8601), <c>threadLateMs</c> (how late the sampler itself woke up, so late means
/// the process or the machine was frozen), <c>poolDelayMs</c> (how long a work item queued on the
/// pool waited before it ran; <c>poolState=waiting</c> means it had not run yet and the figure is
/// the age so far), <c>threads</c> and <c>pending</c> (pool thread count and queued items),
/// <c>gcPauseMs</c> (total time spent paused for garbage collection since the start) and
/// <c>cpuMs</c> (process CPU time since the start). A late pool item with an on-time sampler is
/// pool starvation; both late at once points at the process or the machine.
/// </para>
/// <para>
/// Example: <c>$env:HEIMDALL_TEST_STALL_PROBE_FILE = 'C:\temp\stall-probe.txt'; dotnet test ...</c>
/// </para>
/// </remarks>
internal static class StallProbe
{
    /// <summary>Environment variable holding the path of the file the probe appends to.</summary>
    internal const string EnvironmentVariableName = "HEIMDALL_TEST_STALL_PROBE_FILE";

    /// <summary>Time between two samples.</summary>
    internal const int SampleIntervalMilliseconds = 250;

    private const string ThreadName = "stall-probe";

    private static long _queuedAtTicks;
    private static long _ranAtTicks;
    private static int _outstanding;

    [ModuleInitializer]
    internal static void Start()
    {
        try
        {
            string? path = Environment.GetEnvironmentVariable(EnvironmentVariableName);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var thread = new Thread(() => Run(path))
            {
                IsBackground = true,
                Name = ThreadName,
            };
            thread.Start();
        }
        catch (Exception)
        {
            // A measuring tool must never disturb the run it measures.
        }
    }

    private static void Run(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream) { AutoFlush = true };
            long startTicks = Stopwatch.GetTimestamp();
            long lastTicks = startTicks;

            while (true)
            {
                Thread.Sleep(SampleIntervalMilliseconds);
                long now = Stopwatch.GetTimestamp();
                double lateMs = Stopwatch.GetElapsedTime(lastTicks, now).TotalMilliseconds - SampleIntervalMilliseconds;
                lastTicks = now;

                (double poolMs, string poolState) = ReadPoolDelay(now);
                writer.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"utc={DateTime.UtcNow:O} threadLateMs={lateMs:F0} poolDelayMs={poolMs:F0} poolState={poolState} "
                    + $"threads={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount} "
                    + $"gcPauseMs={GC.GetTotalPauseDuration().TotalMilliseconds:F0} "
                    + $"cpuMs={Environment.CpuUsage.TotalTime.TotalMilliseconds:F0}"));
            }
        }
        catch (Exception)
        {
            // The probe stops quietly: it has nothing to report to and nobody to tell.
        }
    }

    /// <summary>
    /// Queues one work item when none is outstanding, and reports how long the last one waited,
    /// or how long the outstanding one has waited so far.
    /// </summary>
    private static (double Milliseconds, string State) ReadPoolDelay(long now)
    {
        if (Volatile.Read(ref _outstanding) == 1)
        {
            long queuedAt = Volatile.Read(ref _queuedAtTicks);
            return (Stopwatch.GetElapsedTime(queuedAt, now).TotalMilliseconds, "waiting");
        }

        double lastDelay = Stopwatch.GetElapsedTime(
            Volatile.Read(ref _queuedAtTicks),
            Volatile.Read(ref _ranAtTicks)).TotalMilliseconds;
        Volatile.Write(ref _queuedAtTicks, Stopwatch.GetTimestamp());
        Volatile.Write(ref _outstanding, 1);
        ThreadPool.UnsafeQueueUserWorkItem(
            static _ =>
            {
                Volatile.Write(ref _ranAtTicks, Stopwatch.GetTimestamp());
                Volatile.Write(ref _outstanding, 0);
            },
            null);
        return (Math.Max(lastDelay, 0), "done");
    }
}
