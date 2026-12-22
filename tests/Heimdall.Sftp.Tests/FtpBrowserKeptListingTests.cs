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
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The parent listing is kept for one use only, a file it shows once, so that a batch of deletes does
/// not list the folder once per entry.
/// </summary>
public sealed class FtpBrowserKeptListingTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeveralFilesOfOneFolder_ListItOnce(bool mlsd)
    {
        using ScriptedFtpServer server = Server(mlsd, "/parent/a.txt", "/parent/b.txt", "/parent/c.txt");
        using FtpBrowser browser = await ConnectAsync(server, new ManualClock());

        foreach (string name in new[] { "a.txt", "b.txt", "c.txt" })
        {
            await DeleteAsync(browser, "/parent/" + name);
            Assert.False(server.Exists("/parent/" + name));
        }

        Assert.Equal(1, Listings(server));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderOrALink_AlwaysReadsAFreshListing(bool link)
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/elsewhere/kept.txt");
        if (link)
        {
            server.AddLink("/parent/other", "/elsewhere");
        }
        else
        {
            server.AddDirectory("/parent/other");
        }

        using FtpBrowser browser = await ConnectAsync(server, new ManualClock());
        await DeleteAsync(browser, "/parent/a.txt");

        await DeleteAsync(browser, "/parent/other");

        Assert.Equal(2, Listings(server));
        Assert.True(server.Exists("/elsewhere/kept.txt"));
    }

    [Fact]
    public async Task ARepeatedName_IsStillRefusedOnTheSecondDelete()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/data", "/parent/data /b.txt");
        using FtpBrowser browser = await ConnectAsync(server, new ManualClock());
        await DeleteAsync(browser, "/parent/a.txt");

        await Assert.ThrowsAsync<RemoteNameRefusedException>(() => DeleteAsync(browser, "/parent/data"));

        Assert.True(server.Exists("/parent/data"));
        Assert.True(server.Exists("/parent/data /b.txt"));
    }

    [Theory]
    [InlineData(9, 1)]
    [InlineData(11, 2)]
    public async Task TheKeptListing_Expires(int seconds, int listings)
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/b.txt");
        ManualClock clock = new();
        using FtpBrowser browser = await ConnectAsync(server, clock);
        await DeleteAsync(browser, "/parent/a.txt");

        clock.Advance(TimeSpan.FromSeconds(seconds));
        await DeleteAsync(browser, "/parent/b.txt");

        Assert.Equal(listings, Listings(server));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("upload")]
    [InlineData("create")]
    [InlineData("list")]
    [InlineData("reconnect")]
    public async Task AnOperationThatCanChangeNamesOrShowThem_DropsTheKeptListing(string operation)
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/b.txt", "/parent/old.txt");
        using FtpBrowser browser = await ConnectAsync(server, new ManualClock());
        await DeleteAsync(browser, "/parent/a.txt");
        int before = 0;

        switch (operation)
        {
            case "rename":
                await browser.RenameAsync("/parent/old.txt", "/parent/new.txt").WaitAsync(Backstop);
                break;
            case "upload":
                string local = Path.GetTempFileName();
                try
                {
                    await browser.UploadFileAsync(local, "/parent/up.txt").WaitAsync(Backstop);
                }
                finally
                {
                    File.Delete(local);
                }

                break;
            case "create":
                await browser.CreateDirectoryAsync("/parent/made").WaitAsync(Backstop);
                break;
            case "list":
                await browser.ListDirectoryAsync("/parent").WaitAsync(Backstop);
                break;
            default:
                await browser.DisconnectAsync().WaitAsync(Backstop);
                await ConnectExistingAsync(browser, server);
                break;
        }

        before = Listings(server);
        await DeleteAsync(browser, "/parent/b.txt");

        Assert.Equal(before + 1, Listings(server));
        Assert.False(server.Exists("/parent/b.txt"));
    }

    [Fact]
    public async Task ADeletedName_ComeBackAsAFolder_IsListedAfreshBeforeAnythingIsRemoved()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/b.txt");
        using FtpBrowser browser = await ConnectAsync(server, new ManualClock());
        await DeleteAsync(browser, "/parent/a.txt");
        server.AddFile("/parent/a.txt/inside.txt");
        int before = server.Commands.Count;

        await DeleteAsync(browser, "/parent/a.txt");

        string first = server.Commands.Skip(before).First(static line =>
            line.StartsWith("LIST", StringComparison.Ordinal)
            || line.StartsWith("DELE", StringComparison.Ordinal)
            || line.StartsWith("RMD", StringComparison.Ordinal));
        Assert.Equal("LIST /parent", first);
    }

    [Fact]
    public async Task AKeptFile_TurnedIntoAFolder_IsNotEmptied()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/b.txt");
        using FtpBrowser browser = await ConnectAsync(server, new ManualClock());
        await DeleteAsync(browser, "/parent/a.txt");
        server.AddFile("/parent/b.txt/inside.txt");

        await Assert.ThrowsAsync<RemoteNameRefusedException>(() => DeleteAsync(browser, "/parent/b.txt"));

        Assert.Equal(2, Listings(server));
        Assert.True(server.Exists("/parent/b.txt/inside.txt"));
    }

    private static ScriptedFtpServer Server(bool mlsd, params string[] files)
    {
        ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = mlsd });
        foreach (string file in files)
        {
            server.AddFile(file);
        }

        return server;
    }

    private static int Listings(ScriptedFtpServer server)
        => server.Commands.Count(static line => line is "LIST /parent" or "MLSD /parent");

    private static Task DeleteAsync(FtpBrowser browser, string path)
        => browser.DeleteAsync(path).WaitAsync(Backstop);

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server, TimeProvider clock)
    {
        FtpBrowser browser = new(clock);
        await ConnectExistingAsync(browser, server);
        return browser;
    }

    private static Task ConnectExistingAsync(FtpBrowser browser, ScriptedFtpServer server)
        => browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
    }
}
