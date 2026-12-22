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

/// <summary>A date the server reports outside the range of <see cref="DateTime"/> keeps the listing.</summary>
public sealed class SudoDirectoryListingDateTests
{
    private static string Listing(string seconds)
        => $"f\0644\0root\0root\01\0{seconds}\0a.txt\0f\0644\0root\0root\01\00\0b.txt\0";

    [Theory]
    [InlineData("1e300")]
    [InlineData("253402300800")]
    [InlineData("Infinity")]
    public void ADateAboveTheRange_IsTheLastDate(string seconds)
    {
        IReadOnlyList<SftpFileInfo> entries = SudoDirectoryListing.Parse(Listing(seconds), "/root");

        Assert.Equal(2, entries.Count);
        Assert.Equal(DateTime.MaxValue, entries[0].LastModified);
    }

    [Theory]
    [InlineData("-1e300")]
    [InlineData("-62135596800")]
    [InlineData("-Infinity")]
    public void ADateBelowTheRange_IsTheFirstDate(string seconds)
    {
        IReadOnlyList<SftpFileInfo> entries = SudoDirectoryListing.Parse(Listing(seconds), "/root");

        Assert.Equal(2, entries.Count);
        Assert.Equal(DateTime.MinValue, entries[0].LastModified);
    }

    // The nearest dates inside the range go through the conversion to local time, which must hold.
    [Theory]
    [InlineData("253402300799")]
    [InlineData("-62135596799")]
    public void ADateAtTheEdgeOfTheRange_IsConverted(string seconds)
    {
        IReadOnlyList<SftpFileInfo> entries = SudoDirectoryListing.Parse(Listing(seconds), "/root");

        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void ADateThatIsNotANumber_StillFailsTheListing()
    {
        Assert.Throws<FormatException>(() => SudoDirectoryListing.Parse(Listing("soon"), "/root"));
    }

    // "NaN" never failed: it reads as the first day of 1970, and still does.
    [Fact]
    public void ADateOfNaN_IsStillListed()
    {
        Assert.Equal(2, SudoDirectoryListing.Parse(Listing("NaN"), "/root").Count);
    }
}
