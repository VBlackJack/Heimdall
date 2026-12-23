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

using System.Net;
using FluentFTP.Exceptions;
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// Some MLSD servers leave links out of their listing, so the folder looks empty while RMD says it is
/// not. LIST -a is then read once and links, only links, are removed. In the collection that serializes
/// the tests re-pointing the global logger: the recovery can write a warning.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class FtpBrowserUnlistedLinkDeleteTests
{
    private const string Kept = "/elsewhere/kept";
    private const string Target = "/parent/target";
    private const string Link = Target + "/link";
    private const string DroppedLinkType = "OS.unix=slink:" + Kept;
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(Target)]
    [InlineData(Target + "/sub")]
    public async Task ALinkTypedSoThatItIsDropped_IsRemovedWithItsFolder(string holder)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true, MlsdLinkType = DroppedLinkType });
        AddKeptFolder(server);
        server.AddFile(holder + "/visible.txt");
        server.AddLink(holder + "/link", Kept);
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(Target).WaitAsync(Backstop);

        Assert.False(server.Exists(holder + "/link"));
        Assert.False(server.Exists(holder + "/visible.txt"));
        Assert.False(server.Exists(Target));
        Assert.Equal(1, server.Commands.Count(IsFullListing));
        AssertKeptFolderUntouched(server);
    }

    [Fact]
    public async Task ADanglingLinkAbsentFromMlsd_IsRemoved()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            HiddenFromMlsd = new HashSet<string>(StringComparer.Ordinal) { Link },
        });
        server.AddFile(Target + "/visible.txt");
        server.AddLink(Link, "/nowhere");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(Target).WaitAsync(Backstop);

        Assert.False(server.Exists(Link));
        Assert.False(server.Exists(Target));
        Assert.Equal(1, server.Commands.Count(IsFullListing));
    }

    [Theory]
    [InlineData(Target + "/unlisted.txt", Target + "/unlisted.txt")]
    [InlineData(Target + "/unlisted/inner.txt", Target + "/unlisted")]
    [InlineData(Target + "/bad\\name", Target + "/bad\\name")]
    public async Task AnUnlistedEntryThatIsNotALink_KeepsEverything(string file, string hidden)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            HiddenFromMlsd = new HashSet<string>(StringComparer.Ordinal) { Link, hidden },
        });
        AddKeptFolder(server);
        server.AddLink(Link, Kept);
        server.AddFile(file);
        using FtpBrowser browser = await ConnectAsync(server);

        FtpCommandException refusal = await Assert.ThrowsAsync<FtpCommandException>(
            () => browser.DeleteAsync(Target).WaitAsync(Backstop));

        Assert.Contains("not empty", refusal.Message, StringComparison.Ordinal);
        Assert.True(server.Exists(Link));
        Assert.True(server.Exists(file));
        Assert.DoesNotContain(server.Commands, line => line.StartsWith("DELE ", StringComparison.Ordinal));
        Assert.Equal(1, server.Commands.Count(line => line == "RMD " + Target));
        Assert.Equal(1, server.Commands.Count(IsFullListing));
        AssertKeptFolderUntouched(server);
    }

    [Fact]
    public async Task ARefusedDeleOfTheLink_SendsNoRmdOnIt_AndPropagates()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            MlsdLinkType = DroppedLinkType,
            RefusedDele = new HashSet<string>(StringComparer.Ordinal) { Link },
        });
        AddKeptFolder(server);
        server.AddLink(Link, Kept);
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<FtpCommandException>(() => browser.DeleteAsync(Target).WaitAsync(Backstop));

        Assert.True(server.Exists(Link));
        Assert.DoesNotContain(server.Commands, line => line == "RMD " + Link);
        Assert.Equal(1, server.Commands.Count(line => line == "RMD " + Target));
        AssertKeptFolderUntouched(server);
    }

    [Fact]
    public async Task ACancellationDuringTheFullListing_IsNotReportedAsARefusedDelete()
    {
        using CancellationTokenSource cancellation = new();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            HiddenFromMlsd = new HashSet<string>(StringComparer.Ordinal) { Link },
            OnCommand = line =>
            {
                if (IsFullListing(line))
                {
                    cancellation.Cancel();
                }
            },
        });
        server.AddLink(Link, "/nowhere");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => browser.DeleteAsync(Target, cancellation.Token).WaitAsync(Backstop));

        Assert.True(server.Exists(Link));
    }

    private static bool IsFullListing(string line)
        => line.StartsWith("LIST -a", StringComparison.OrdinalIgnoreCase);

    private static void AddKeptFolder(ScriptedFtpServer server)
    {
        server.AddFile(Kept + "/a.txt");
        server.AddFile(Kept + "/.hidden");
    }

    /// <summary>The target of the link is intact, and was never entered nor removed from.</summary>
    private static void AssertKeptFolderUntouched(ScriptedFtpServer server)
    {
        Assert.True(server.Exists(Kept + "/a.txt"));
        Assert.True(server.Exists(Kept + "/.hidden"));
        Assert.DoesNotContain(
            server.Commands,
            line => (line.StartsWith("DELE ", StringComparison.Ordinal)
                    || line.StartsWith("RMD ", StringComparison.Ordinal)
                    || line.StartsWith("CWD ", StringComparison.Ordinal))
                && (line.Contains(Kept, StringComparison.Ordinal)
                    || line.Contains(Link + "/", StringComparison.Ordinal)));
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
