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

using System.Reflection;

namespace Heimdall.Sftp.Tests;

/// <summary>Tests that replace the local time zone of the process run alone.</summary>
[CollectionDefinition(nameof(LocalTimeZoneCollection), DisableParallelization = true)]
public sealed class LocalTimeZoneCollection;

/// <summary>
/// A root listing stamps its entries in local time, and the server answers in UTC: the same
/// instant must compare as unchanged on a machine that is not on UTC.
/// </summary>
[Collection(nameof(LocalTimeZoneCollection))]
public sealed class SftpBrowserCopiedTreeTimeZoneTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ALocalStampOfTheSameInstant_IsUnchanged()
    {
        using ScriptedSftpTree server = new();
        server.AddDirectory("/src");
        server.AddFile("/src/a.txt", 3);
        // Set here, not taken from the machine: on a UTC build agent the two kinds would agree.
        TimeSpan offset = TimeSpan.FromHours(2);
        using LocalZoneOverride zone = new(offset);
        DateTime listed = DateTime.UnixEpoch.ToLocalTime();
        Assert.Equal(DateTimeKind.Local, listed.Kind);
        Assert.Equal(offset.Ticks, listed.Ticks - DateTime.UnixEpoch.Ticks);

        await server.Browser.DeleteUnchangedCopiedTreeAsync(
                [new CopiedSourceFile("/src/a.txt", 3, listed)],
                [])
            .WaitAsync(Backstop);

        Assert.False(server.Exists("/src/a.txt"));
    }

    /// <summary>Makes the process see a fixed local offset until disposed.</summary>
    private sealed class LocalZoneOverride : IDisposable
    {
        public LocalZoneOverride(TimeSpan offset)
        {
            _ = TimeZoneInfo.Local;
            object cache = typeof(TimeZoneInfo)
                .GetField("s_cachedData", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null)!;
            cache.GetType()
                .GetField("_localTimeZone", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(cache, TimeZoneInfo.CreateCustomTimeZone("Test/Fixed", offset, "Fixed", "Fixed"));
        }

        public void Dispose() => TimeZoneInfo.ClearCachedData();
    }
}
