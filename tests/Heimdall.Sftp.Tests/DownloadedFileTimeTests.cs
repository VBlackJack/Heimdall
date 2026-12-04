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

namespace Heimdall.Sftp.Tests;

/// <summary>A downloaded file takes the time the server listed, when that time is usable.</summary>
public sealed class DownloadedFileTimeTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = new(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Marker = new(2026, 5, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _directory;

    public DownloadedFileTimeTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "Heimdall", "DownloadedFileTimeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public void AUtcTime_IsApplied()
    {
        string path = NewFile();

        Assert.True(DownloadedFileTime.TryApply(path, Noon, Now));

        Assert.Equal(Noon, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void AnUnspecifiedTime_IsReadAsUtc()
    {
        string path = NewFile();

        Assert.True(DownloadedFileTime.TryApply(path, DateTime.SpecifyKind(Noon, DateTimeKind.Unspecified), Now));

        Assert.Equal(Noon, File.GetLastWriteTimeUtc(path));
    }

    /// <remarks>
    /// The two bounds compare ticks, so a local time that is not converted is read an offset away
    /// from its instant: an instant just before now looks like the future east of UTC, and an
    /// instant just after the epoch looks like before it west of UTC. On a machine at UTC offset
    /// zero the two readings coincide and this cannot tell them apart.
    /// </remarks>
    [Fact]
    public void ALocalTimeNearABound_IsJudgedByItsInstant()
    {
        string justBeforeNow = NewFile();
        string justAfterEpoch = NewFile();
        DateTime early = DateTime.UnixEpoch.AddMinutes(1);
        DateTime late = Now.AddMinutes(-1);

        Assert.True(DownloadedFileTime.TryApply(justBeforeNow, late.ToLocalTime(), Now));
        Assert.True(DownloadedFileTime.TryApply(justAfterEpoch, early.ToLocalTime(), Now));

        Assert.Equal(late, File.GetLastWriteTimeUtc(justBeforeNow));
        Assert.Equal(early, File.GetLastWriteTimeUtc(justAfterEpoch));
    }

    [Fact]
    public void ALocalTime_IsConvertedToTheSameInstant()
    {
        string path = NewFile();

        Assert.True(DownloadedFileTime.TryApply(path, Noon.ToLocalTime(), Now));

        Assert.Equal(Noon, File.GetLastWriteTimeUtc(path));
    }

    [Theory]
    [InlineData("1970-01-01T00:00:00Z")]
    [InlineData("1969-12-31T23:59:59Z")]
    [InlineData("0001-01-01T00:00:00Z")]
    public void AnUnknownOrPre1970Time_IsRefusedAndTheFileKeepsItsTime(string value)
    {
        string path = NewFile();

        Assert.False(DownloadedFileTime.TryApply(path, Parse(value), Now));

        Assert.Equal(Marker, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void AFutureTime_IsRefusedAndTheFileKeepsItsTime()
    {
        string path = NewFile();

        Assert.False(DownloadedFileTime.TryApply(path, Now.AddTicks(1), Now));

        Assert.Equal(Marker, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void ATimeEqualToNow_IsApplied()
    {
        string path = NewFile();

        Assert.True(DownloadedFileTime.TryApply(path, Now, Now));

        Assert.Equal(Now, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void AMissingFile_ReturnsFalseWithoutThrowing()
    {
        string path = Path.Combine(_directory, "missing.bin");

        Assert.False(DownloadedFileTime.TryApply(path, Noon, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad\0name.bin")]
    public void AnInvalidPath_ReturnsFalseWithoutThrowing(string path)
    {
        Assert.False(DownloadedFileTime.TryApply(path, Noon, Now));
    }

    private static DateTime Parse(string value)
        => DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);

    private string NewFile()
    {
        string path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(path, []);
        File.SetLastWriteTimeUtc(path, Marker);
        return path;
    }
}
