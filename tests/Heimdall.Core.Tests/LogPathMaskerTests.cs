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

/// <summary>Pure rules of <see cref="LogPathMasker"/>.</summary>
public class LogPathMaskerTests
{
    private static readonly string Profile =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');

    [Theory]
    [InlineData(@"open C:\Users\alice\Documents\k.ppk failed", @"open C:\Users\<user>\Documents\k.ppk failed")]
    [InlineData(@"C:\users\ALICE\x", @"C:\users\<user>\x")]
    [InlineData("C:/Users/alice/x", "C:/Users/<user>/x")]
    [InlineData("/C:/Users/alice/x", "/C:/Users/<user>/x")]
    [InlineData(@"\\?\C:\Users\alice\x", @"\\?\C:\Users\<user>\x")]
    [InlineData(@"\\host\C$\Users\alice\x", @"\\host\C$\Users\<user>\x")]
    [InlineData(@"\\?\UNC\host\C$\Users\alice\x", @"\\?\UNC\host\C$\Users\<user>\x")]
    [InlineData(@"\\host\share\Users\alice\x", @"\\host\share\Users\<user>\x")]
    [InlineData(@"C:\Users\RUNNER~1\AppData\Local\Temp\x", @"C:\Users\<user>\AppData\Local\Temp\x")]
    [InlineData(@"C:\Users\Public\x", @"C:\Users\Public\x")]
    [InlineData(@"C:\Users\Default\x", @"C:\Users\Default\x")]
    [InlineData(@"C:\Users\Default User\x", @"C:\Users\Default User\x")]
    [InlineData(@"C:\Users\All Users\x", @"C:\Users\All Users\x")]
    [InlineData(@"C:\Users", @"C:\Users")]
    [InlineData("/home/alice/x", "~/x")]
    [InlineData("/home/alice", "~")]
    [InlineData("failed for /home/bob/.ssh/id (denied)", "failed for ~/.ssh/id (denied)")]
    [InlineData("host:/home/bob/x", "host:~/x")]
    [InlineData("\"/home/bob/x\"", "\"~/x\"")]
    [InlineData("/var/home/bob/x", "~/x")]
    [InlineData("/export/home/bob/x", "~/x")]
    [InlineData("/net/nas/home/bob/x", "~/x")]
    [InlineData("/home2/bob/x", "~/x")]
    [InlineData("/Users/bob/Library/x", "~/Library/x")]
    [InlineData("~bob/x", "~/x")]
    [InlineData("/srv/home/bob/x", "/srv/home/bob/x")]
    [InlineData("/homepage/bob/x", "/homepage/bob/x")]
    [InlineData("/root/.ssh/authorized_keys", "/root/.ssh/authorized_keys")]
    [InlineData("~/.ssh/known_hosts", "~/.ssh/known_hosts")]
    [InlineData("/etc/ssh/sshd_config", "/etc/ssh/sshd_config")]
    [InlineData(@"C:\Windows\System32\x.dll", @"C:\Windows\System32\x.dll")]
    [InlineData(@"relative\dir\file.txt", @"relative\dir\file.txt")]
    [InlineData("plain sentence with no path", "plain sentence with no path")]
    public void Mask_AppliesTheLiteralRows(string input, string expected)
    {
        Assert.Equal(expected, LogPathMasker.Mask(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Mask_PassesNullAndEmptyThrough(string? input)
    {
        Assert.Equal(input ?? string.Empty, LogPathMasker.Mask(input));
    }

    [Fact]
    public void Mask_ReplacesTheCurrentProfile_AndKeepsTheRest()
    {
        Assert.Equal(@"read %USERPROFILE%\Documents\k.ppk", LogPathMasker.Mask($@"read {Profile}\Documents\k.ppk"));
    }

    [Fact]
    public void Mask_MatchesTheProfileCaseInsensitively()
    {
        Assert.Equal(@"%USERPROFILE%\Documents", LogPathMasker.Mask(Profile.ToUpperInvariant() + @"\Documents"));
    }

    [Fact]
    public void Mask_MatchesTheProfileWithForwardSlashes()
    {
        Assert.Equal("%USERPROFILE%/Documents/k", LogPathMasker.Mask(Profile.Replace('\\', '/') + "/Documents/k"));
    }

    [Fact]
    public void Mask_MatchesTheProfileBehindAnExtendedPrefix()
    {
        Assert.Equal(@"\\?\%USERPROFILE%\k", LogPathMasker.Mask($@"\\?\{Profile}\k"));
    }

    [Fact]
    public void Mask_MasksTheProfileAtTheEndOfTheText()
    {
        Assert.Equal("dir %USERPROFILE%", LogPathMasker.Mask("dir " + Profile));
    }

    [Fact]
    public void Mask_DoesNotTreatASiblingProfileAsTheCurrentOne()
    {
        var masked = LogPathMasker.Mask(Profile + @"x\k");

        Assert.DoesNotContain("%USERPROFILE%", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void Mask_MasksTheCurrentUserNameInAShareSegment()
    {
        var name = Environment.UserName;
        Assert.Equal(@"\\fs\home$\%USERNAME%\docs", LogPathMasker.Mask($@"\\fs\home$\{name}\docs"));
    }

    [Fact]
    public void Mask_NeverAddsALineBreak()
    {
        var masked = LogPathMasker.Mask($@"a {Profile}\k /home/bob/x C:\Users\zed\y");

        Assert.DoesNotContain('\n', masked);
        Assert.DoesNotContain('\r', masked);
    }
}
