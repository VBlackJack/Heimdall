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

namespace Heimdall.Sftp;

/// <summary>
/// The size and the modification time of a remote file, as the server reports them, in whole seconds.
/// </summary>
/// <remarks>
/// Whole seconds because SFTP version 3 carries no more (and an FTP listing carries minutes): two
/// writes inside one second that keep the size cannot be told apart, which is a limit of the
/// protocol and is documented, not hidden.
/// </remarks>
/// <param name="Size">The size in bytes.</param>
/// <param name="MtimeUnixSeconds">The modification time as Unix seconds.</param>
public readonly record struct RemoteFileStamp(long Size, long MtimeUnixSeconds)
{
    /// <summary>Builds a stamp from a size and a UTC modification time.</summary>
    public static RemoteFileStamp From(long size, DateTime lastModifiedUtc)
        => new(size, new DateTimeOffset(DateTime.SpecifyKind(lastModifiedUtc, DateTimeKind.Utc)).ToUnixTimeSeconds());
}

/// <summary>
/// What an edit session recorded about the remote file when it opened it. The stamp inside is
/// <see langword="null"/> when the server could not report it: that is a known unknown, and it
/// compares as a change.
/// </summary>
/// <param name="Stamp">The stamp taken before the download, or null when it could not be read.</param>
public sealed record RemoteFileBaseline(RemoteFileStamp? Stamp);

/// <summary>Decides whether a remote file changed since it was opened.</summary>
public static class RemoteFileConflictCheck
{
    /// <summary>Whether the file on the server is no longer the one the session opened.</summary>
    /// <param name="baseline">What the session recorded, or null when the session records nothing (no check).</param>
    /// <param name="current">The stamp the server reports now, or null when it could not be read or the file is gone.</param>
    /// <returns>
    /// False without a baseline. True when either side is unknown, because an unknown cannot be
    /// shown to be unchanged. Otherwise true when the size or the time differs.
    /// </returns>
    public static bool IsConflict(RemoteFileBaseline? baseline, RemoteFileStamp? current)
    {
        if (baseline is null)
        {
            return false;
        }

        if (baseline.Stamp is not { } recorded || current is not { } now)
        {
            return true;
        }

        return recorded.Size != now.Size || recorded.MtimeUnixSeconds != now.MtimeUnixSeconds;
    }
}
