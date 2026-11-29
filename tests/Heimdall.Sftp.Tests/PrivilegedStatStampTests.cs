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
/// The root-side read of a file's size and time: the command that asks for it and the reading of
/// its one line of answer.
/// </summary>
public sealed class PrivilegedStatStampTests
{
    [Fact]
    public void TheAnswerOfStat_IsReadAsSizeThenSeconds()
    {
        Assert.True(PrivilegedFileCommands.TryParseStamp("1234 1700000000\n", out RemoteFileStamp stamp));

        Assert.Equal(1234, stamp.Size);
        Assert.Equal(1_700_000_000, stamp.MtimeUnixSeconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("1234")]
    [InlineData("1234 1700000000 9")]
    [InlineData("abc 1700000000")]
    [InlineData("1234 -5")]
    [InlineData("-1 5")]
    [InlineData("1234 17.5")]
    public void AnythingElse_IsNotAStamp(string? output)
    {
        Assert.False(PrivilegedFileCommands.TryParseStamp(output, out RemoteFileStamp stamp));

        Assert.Equal(default, stamp);
    }

    [Fact]
    public void TheStatCommand_ReadsTheEntryItselfAndPassesThePathAsData()
    {
        string body = PrivilegedFileCommands.BuildNoFollowStatBody("/srv/-odd name's.txt");

        Assert.StartsWith("sh -c ", body, StringComparison.Ordinal);
        Assert.Contains("stat -c", body, StringComparison.Ordinal);
        Assert.Contains("%s %Y", body, StringComparison.Ordinal);
        Assert.Contains(" -- ", body, StringComparison.Ordinal);
        Assert.DoesNotContain(" -L", body, StringComparison.Ordinal);
        Assert.DoesNotContain("--dereference", body, StringComparison.Ordinal);
        Assert.EndsWith(PathEscaper.EscapeForLoginShell("/srv/-odd name's.txt"), body, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStatCommand_HoldsNoBang_SoNoLoginShellReadsHistory()
    {
        Assert.DoesNotContain("!", PrivilegedFileCommands.BuildNoFollowStatBody("/srv/a.txt"), StringComparison.Ordinal);
    }

    [Fact]
    public void ABlankPath_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => PrivilegedFileCommands.BuildNoFollowStatBody(" "));
    }
}
