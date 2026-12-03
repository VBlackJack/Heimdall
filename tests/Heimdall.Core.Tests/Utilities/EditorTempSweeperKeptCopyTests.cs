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
using Heimdall.Core.Utilities;

namespace Heimdall.Core.Tests;

/// <summary>
/// How long the sweeper holds the working directory of a kept copy of an unsent save: for the
/// retention of the recovered edits, not for the day an ordinary directory gets.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EditorTempSweeperKeptCopyTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-kept-copy-sweeper",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void TheKeptCopyRetention_IsTheRetentionOfTheRecoveredEdits()
    {
        Assert.Equal(RecoveredEditStore.Retention, EditorTempSweeper.KeptCopyMinimumAge);
        Assert.Equal(TimeSpan.FromDays(7), EditorTempSweeper.KeptCopyMinimumAge);
    }

    [Fact]
    public void Sweep_AKeptCopyOlderThanADayButYoungerThanTheRetention_IsLeftAlone()
    {
        string kept = Aged("kept", TimeSpan.FromDays(3), marked: true);

        int removed = EditorTempSweeper.Sweep(_root, Now);

        Assert.Equal(0, removed);
        Assert.True(Directory.Exists(kept));
    }

    [Fact]
    public void Sweep_ADirectoryOfTheSameAgeWithNoMarker_IsStillRemoved()
    {
        string ordinary = Aged("ordinary", TimeSpan.FromDays(3), marked: false);

        int removed = EditorTempSweeper.Sweep(_root, Now);

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(ordinary));
    }

    [Fact]
    public void Sweep_AKeptCopyOlderThanTheRetention_IsRemoved()
    {
        string kept = Aged("kept", EditorTempSweeper.KeptCopyMinimumAge + TimeSpan.FromHours(1), marked: true);

        int removed = EditorTempSweeper.Sweep(_root, Now);

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(kept));
    }

    [Fact]
    public void TryMarkKept_WritesTheMarker_AndMovesAnOldDirectoryToNow()
    {
        string directory = Aged("marked-twice", TimeSpan.FromDays(5), marked: true);

        bool marked = EditorTempPaths.TryMarkKept(directory);

        Assert.True(marked);
        Assert.True(EditorTempPaths.IsMarkedKept(directory));

        // The marker already existed, so rewriting it leaves the directory entry alone: only the
        // explicit write time makes a second keep count from now.
        Assert.True(
            DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) < TimeSpan.FromMinutes(5),
            "the age of a kept copy counts from the keep");
    }

    [Fact]
    public void TryMarkKept_AMarkerThatCannotBeWritten_StillMovesTheDirectoryToNow()
    {
        string directory = Aged("marker-blocked", TimeSpan.FromDays(5), marked: false);

        // A folder in the marker's place: writing the file fails, as a locked or refused one would.
        Directory.CreateDirectory(Path.Combine(directory, EditorTempPaths.KeptMarkerFileName));
        Directory.SetLastWriteTimeUtc(directory, (Now - TimeSpan.FromDays(5)).UtcDateTime);

        bool marked = EditorTempPaths.TryMarkKept(directory);

        Assert.False(marked);
        Assert.False(EditorTempPaths.IsMarkedKept(directory));
        Assert.True(
            DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) < TimeSpan.FromMinutes(5),
            "a directory that could not be marked is still kept, from now");
    }

    [Fact]
    public void TryMarkKept_AMissingDirectory_ReportsFalseWithoutThrowing()
    {
        Assert.False(EditorTempPaths.TryMarkKept(Path.Combine(_root, "never-created")));
        Assert.False(EditorTempPaths.TryMarkKept(null));
    }

    private string Aged(string name, TimeSpan age, bool marked)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        if (marked)
        {
            File.WriteAllBytes(Path.Combine(path, EditorTempPaths.KeptMarkerFileName), []);
        }

        Directory.SetLastWriteTimeUtc(path, (Now - age).UtcDateTime);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
