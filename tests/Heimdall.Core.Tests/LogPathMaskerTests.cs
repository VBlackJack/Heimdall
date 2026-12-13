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
    [InlineData(@"\\fs\Users\alice\x", @"\\fs\Users\<user>\x")]
    [InlineData(@"C:\Users\ZQXOTH~1\AppData\Local\Temp\x", @"C:\Users\<user>\AppData\Local\Temp\x")]
    [InlineData(@"C:\Users\John Smith\Docs\x", @"C:\Users\<user>\Docs\x")]
    [InlineData(@"C:\Users\bob, retry", @"C:\Users\<user>, retry")]
    [InlineData(@"C:\users\all users\x", @"C:\users\all users\x")]
    [InlineData(@"C:\Users\DEFAULT USER\x", @"C:\Users\DEFAULT USER\x")]
    [InlineData(@"copied C:\Users\bob to the folder\sub", @"copied C:\Users\<user> to the folder\sub")]
    [InlineData("C:\\Users\\bob is missing from conf/x", "C:\\Users\\<user> is missing from conf/x")]
    [InlineData("C:\\Users\\bob is on/x", "C:\\Users\\<user> is on/x")]
    [InlineData(@"C:\users\all users", @"C:\users\all users")]
    [InlineData("mac:/Users/bob/x", "mac:~/x")]
    [InlineData("denied for /home/bob, retry", "denied for ~, retry")]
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
    public void Mask_MasksASpaceSeparatedSiblingProfileAsOtherUser()
    {
        var masked = LogPathMasker.Mask(Profile + @" Sibling\k.pem");

        Assert.Contains("<user>", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("Sibling", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("%USERPROFILE%", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void Mask_MasksTheCurrentUserNameInAShareSegment()
    {
        var name = Environment.UserName;
        Assert.Equal(@"\\fs\home$\%USERNAME%\docs", LogPathMasker.Mask($@"\\fs\home$\{name}\docs"));
    }

    [Fact]
    public void Mask_LeavesAUrlHoldingTheUserNameAlone()
    {
        var url = $"https://api.example.com/{Environment.UserName}/42";

        Assert.Equal(url, LogPathMasker.Mask(url));
    }

    [Fact]
    public void Mask_LeavesAPosixPathHoldingTheUserNameAlone()
    {
        var path = $"/srv/data/{Environment.UserName}/x";

        Assert.Equal(path, LogPathMasker.Mask(path));
    }

    [Fact]
    public void Mask_MasksTheUserNameInAQuotedDrivePath()
    {
        Assert.Equal("open \"D:\\data\\%USERNAME%\\x\"", LogPathMasker.Mask($"open \"D:\\data\\{Environment.UserName}\\x\""));
    }

    [Fact]
    public void Mask_MasksTheUserNameWhenAPrefixPrecedesTheDrivePath()
    {
        var name = Environment.UserName;

        Assert.Equal("path=D:\\data\\%USERNAME%\\x", LogPathMasker.Mask($"path=D:\\data\\{name}\\x"));
        Assert.Equal("(D:\\data\\%USERNAME%\\x)", LogPathMasker.Mask($"(D:\\data\\{name}\\x)"));
        Assert.Equal("a.txt,D:\\data\\%USERNAME%\\x", LogPathMasker.Mask($"a.txt,D:\\data\\{name}\\x"));
        Assert.Equal("url=file:///D:/data/%USERNAME%", LogPathMasker.Mask($"url=file:///D:/data/{name}"));
    }

    [Fact]
    public void Mask_MasksTheUserNameWhenASpaceSitsBeforeIt()
    {
        var name = Environment.UserName;

        Assert.Equal("\"\\\\nas\\Team Share\\%USERNAME%\\x\"", LogPathMasker.Mask($"\"\\\\nas\\Team Share\\{name}\\x\""));
        Assert.Equal("D:\\My Data\\%USERNAME%\\x", LogPathMasker.Mask($"D:\\My Data\\{name}\\x"));
    }

    [Fact]
    public void Mask_LeavesASlashHitAfterABackslashPathAndSpaceAlone()
    {
        var name = Environment.UserName;
        var first = $"C:\\tmp\\x copied to /{name}/y";
        var second = $"C:\\keys\\id copied to ./{name}/x";

        Assert.Equal(first, LogPathMasker.Mask(first));
        Assert.Equal(second, LogPathMasker.Mask(second));
    }

    [Fact]
    public void Mask_MasksAFolderNamedLikeTheUserUnderTheProfile()
    {
        var name = Environment.UserName;

        Assert.Equal("%USERPROFILE%\\src\\%USERNAME%\\x", LogPathMasker.Mask($"{Profile}\\src\\{name}\\x"));
    }

    [Fact]
    public void Mask_LeavesHitsAlone_WhenAUrlWhitespaceOrAStopCharacterSeparatesThemFromTheRoot()
    {
        var name = Environment.UserName;
        var viaUrl = $"C:/a,https://h/{name}";
        var viaSpace = $"C:/a then /srv/{name}";
        var viaQuote = $"C:\\a\"x/{name}\"";

        Assert.Equal(viaUrl, LogPathMasker.Mask(viaUrl));
        Assert.Equal(viaSpace, LogPathMasker.Mask(viaSpace));
        Assert.Equal(viaQuote, LogPathMasker.Mask(viaQuote));
    }

    [Fact]
    public void Mask_LeavesAUrlAfterADrivePathAlone()
    {
        var text = $"copied C:\\a then https://api.example.com/{Environment.UserName}/1";

        Assert.Equal(text, LogPathMasker.Mask(text));
    }

    [Fact]
    public void Mask_AppliesTheEightDotThreeAliasOfTheProfile()
    {
        var temp = Path.GetTempPath();
        var aliased = System.Text.RegularExpressions.Regex.IsMatch(
            temp,
            @"[\\/]Users[\\/][^\\/]*~\d+[\\/]",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (aliased)
        {
            Assert.StartsWith("%USERPROFILE%\\", LogPathMasker.Mask(temp), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("%USERPROFILE%\\x", LogPathMasker.Mask(Profile + "\\x"));
        }
    }

    [Fact]
    public void Mask_NeverAddsALineBreak()
    {
        var masked = LogPathMasker.Mask($@"a {Profile}\k /home/bob/x C:\Users\zed\y");

        Assert.DoesNotContain('\n', masked);
        Assert.DoesNotContain('\r', masked);
    }
}
