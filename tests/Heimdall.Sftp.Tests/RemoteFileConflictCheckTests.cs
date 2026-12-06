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

using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The comparison that decides whether a saved file changed on the server since it was opened:
/// size and time both count, an unknown is a change, and a session that records nothing looks for
/// nothing.
/// </summary>
public sealed class RemoteFileConflictCheckTests
{
    private static readonly RemoteFileStamp Opened = new(Size: 120, MtimeUnixSeconds: 1_700_000_000);

    [Fact]
    public void ASameSizeAndTime_IsNotAConflict()
    {
        Assert.False(RemoteFileConflictCheck.IsConflict(new RemoteFileBaseline(Opened), Opened));
    }

    [Fact]
    public void ADifferentTime_WithTheSameSize_IsAConflict()
    {
        RemoteFileStamp touched = Opened with { MtimeUnixSeconds = Opened.MtimeUnixSeconds + 5 };

        Assert.True(RemoteFileConflictCheck.IsConflict(new RemoteFileBaseline(Opened), touched));
    }

    [Fact]
    public void ADifferentSize_WithTheSameTime_IsAConflict()
    {
        RemoteFileStamp grown = Opened with { Size = Opened.Size + 1 };

        Assert.True(RemoteFileConflictCheck.IsConflict(new RemoteFileBaseline(Opened), grown));
    }

    [Fact]
    public void AFileThatCannotBeReadNow_IsAConflict()
    {
        Assert.True(RemoteFileConflictCheck.IsConflict(new RemoteFileBaseline(Opened), current: null));
    }

    [Fact]
    public void AStampThatWasUnknownAtTheOpen_IsAConflictWhateverTheFileIsNow()
    {
        Assert.True(RemoteFileConflictCheck.IsConflict(new RemoteFileBaseline(Stamp: null), Opened));
        Assert.True(RemoteFileConflictCheck.IsConflict(new RemoteFileBaseline(Stamp: null), current: null));
    }

    [Fact]
    public void ASessionThatRecordsNothing_NeverLooksForAChange()
    {
        Assert.False(RemoteFileConflictCheck.IsConflict(baseline: null, Opened));
        Assert.False(RemoteFileConflictCheck.IsConflict(baseline: null, current: null));
    }

    [Fact]
    public void AStampBuiltFromAListingTime_KeepsWholeSecondsAndTheSize()
    {
        DateTime listed = new(2024, 5, 6, 7, 8, 9, 750, DateTimeKind.Utc);

        RemoteFileStamp stamp = RemoteFileStamp.From(42, listed);

        Assert.Equal(42, stamp.Size);
        Assert.Equal(new DateTimeOffset(listed).ToUnixTimeSeconds(), stamp.MtimeUnixSeconds);
    }
}
