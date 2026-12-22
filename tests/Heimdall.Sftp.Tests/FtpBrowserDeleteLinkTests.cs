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
/// Deleting over FTP must never reach through a link: only an entry the parent listing reports as a
/// directory is emptied. In the collection that serializes the tests re-pointing the global logger.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class FtpBrowserDeleteLinkTests
{
    private const string Kept = "/elsewhere/kept";
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALinkToAFullFolder_IsRemoved_AndTheTargetIsUntouched(bool mlsd)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = mlsd });
        AddKeptFolder(server);
        server.AddLink("/parent/link", Kept);
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync("/parent/link").WaitAsync(Backstop);

        Assert.False(server.Exists("/parent/link"));
        AssertKeptFolder(server);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderHoldingALink_IsRemoved_AndTheTargetIsUntouched(bool mlsd)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = mlsd });
        AddKeptFolder(server);
        server.AddFile("/parent/target/visible.txt");
        server.AddLink("/parent/target/link", Kept);
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync("/parent/target").WaitAsync(Backstop);

        Assert.False(server.Exists("/parent/target"));
        AssertKeptFolder(server);
    }

    [Fact]
    public async Task ALinkTheListingDrops_IsRemovedWithoutRecursion()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            MlsdLinkType = "OS.unix=slink:" + Kept,
        });
        AddKeptFolder(server);
        server.AddLink("/parent/link", Kept);
        using FtpBrowser browser = await ConnectAsync(server);
        Assert.Empty(await browser.ListDirectoryAsync("/parent").WaitAsync(Backstop));

        await browser.DeleteAsync("/parent/link").WaitAsync(Backstop);

        Assert.False(server.Exists("/parent/link"));
        AssertKeptFolder(server);
    }

    [Fact]
    public async Task AHiddenLinkMetByTheRetry_IsRemoved_AndTheTargetIsUntouched()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        AddKeptFolder(server);
        server.AddFile("/parent/target/visible.txt");
        server.AddLink("/parent/target/.link", Kept);
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync("/parent/target").WaitAsync(Backstop);

        Assert.False(server.Exists("/parent/target"));
        AssertKeptFolder(server);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOrdinaryFolderWithSubfolders_IsRemovedWhole(bool mlsd)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = mlsd,
            MlsdReturnsCurrentAndParent = true,
        });
        server.AddFile("/parent/target/a.txt");
        server.AddFile("/parent/target/sub/b.txt");
        server.AddFile("/parent/target/sub/deeper/c.txt");
        server.AddDirectory("/parent/target/empty");
        server.AddFile("/parent/sibling.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync("/parent/target").WaitAsync(Backstop);

        Assert.False(server.Exists("/parent/target"));
        Assert.True(server.Exists("/parent/sibling.txt"));
    }

    [Fact]
    public async Task AnEntryTheListingDoesNotShow_IsNeverEmptied()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/parent/.secret/a.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<FtpCommandException>(
            () => browser.DeleteAsync("/parent/.secret").WaitAsync(Backstop));

        Assert.True(server.Exists("/parent/.secret/a.txt"));
    }

    [Fact]
    public async Task AnUnsafeChildName_StopsTheDeleteBeforeAnythingInThatFolderIsRemoved()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/parent/target/a.txt");
        server.AddFile("/parent/target/bad\\name");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<IOException>(() => browser.DeleteAsync("/parent/target").WaitAsync(Backstop));

        Assert.True(server.Exists("/parent/target/a.txt"));
        Assert.True(server.Exists("/parent/target/bad\\name"));
    }

    [Theory]
    [InlineData("/parent/a\r\nDELE b")]
    [InlineData("/parent/a\\b")]
    public async Task APathThatCouldChangeTheCommand_IsRefusedBeforeAnythingIsSent(string path)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        await Assert.ThrowsAnyAsync<IOException>(() => browser.DeleteAsync(path).WaitAsync(Backstop));

        Assert.Equal(before, server.Commands.Count);
    }

    private static void AddKeptFolder(ScriptedFtpServer server)
    {
        server.AddFile(Kept + "/a.txt");
        server.AddFile(Kept + "/.hidden");
    }

    private static void AssertKeptFolder(ScriptedFtpServer server)
    {
        Assert.True(server.Exists(Kept + "/a.txt"));
        Assert.True(server.Exists(Kept + "/.hidden"));
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
