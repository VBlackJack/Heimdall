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
using System.Reflection;
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A refusal happens before the first removal or transfer, at any depth and for every name the client
/// library would change or reject, and the kept listing is trusted no further than it can be.
/// </summary>
public sealed class FtpBrowserRefusalTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("/parent/target/sub/odd ")]
    [InlineData("/parent/target/sub/deep/odd ")]
    [InlineData("/parent/target/50%.txt")]
    [InlineData("/parent/target/sub/50%.txt")]
    [InlineData("/parent/target/sub/a;b")]
    [InlineData("/parent/target/sub/a|b")]
    [InlineData("/parent/target/sub/a..b")]
    [InlineData("/parent/target/sub/a\u202Eb")]
    public async Task AnOddNameAnywhereBelow_LeavesEverythingInPlace(string odd)
    {
        using ScriptedFtpServer server = Server(mlsd: true, "/parent/target/first.txt", "/parent/target/sub/second.txt", odd);
        using FtpBrowser browser = await ConnectAsync(server);

        RemoteNameRefusedException refusal = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.DeleteAsync("/parent/target").WaitAsync(Backstop));

        Assert.Equal(RemoteNameRefusalReason.NameNotSendable, refusal.Reason);
        Assert.True(server.Exists("/parent/target/first.txt"));
        Assert.True(server.Exists("/parent/target/sub/second.txt"));
        Assert.True(server.Exists(odd));
    }

    [Fact]
    public async Task AnOddHiddenName_IsFoundBeforeTheRetryRemovesAnything()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/target/.keep", "/parent/target/.d/50%.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.DeleteAsync("/parent/target").WaitAsync(Backstop));

        Assert.True(server.Exists("/parent/target/.keep"));
        Assert.True(server.Exists("/parent/target/.d/50%.txt"));
    }

    [Theory]
    [InlineData("notes.txt ")]
    [InlineData("a;b")]
    [InlineData("50%.txt")]
    public async Task UploadDownloadAndCreate_RefuseSuchAName_AndSendNothing(string name)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/parent/notes.txt", "the other file");
        server.AddFile("/parent/" + name, "the file meant");
        using FtpBrowser browser = await ConnectAsync(server);
        string local = Path.GetTempFileName();
        string target = local + ".download";
        try
        {
            int before = server.Commands.Count;

            await Assert.ThrowsAsync<RemoteNameRefusedException>(
                () => browser.UploadFileAsync(local, "/parent/" + name).WaitAsync(Backstop));
            await Assert.ThrowsAsync<RemoteNameRefusedException>(
                () => browser.DownloadFileAsync("/parent/" + name, target).WaitAsync(Backstop));
            await Assert.ThrowsAsync<RemoteNameRefusedException>(
                () => browser.CreateDirectoryAsync("/parent/new" + name).WaitAsync(Backstop));

            Assert.Equal(before, server.Commands.Count);
            Assert.False(File.Exists(target));
        }
        finally
        {
            File.Delete(local);
            File.Delete(target);
        }
    }

    [Theory]
    [InlineData(" a")]
    [InlineData("a b")]
    [InlineData("a\u00A0b")]
    public async Task AnOrdinaryNameWithSpaces_IsStillAccepted(string name)
    {
        using ScriptedFtpServer server = Server(mlsd: true, "/parent/" + name, "/parent/dir " + name + "/x.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync("/parent/" + name).WaitAsync(Backstop);
        await browser.DeleteAsync("/parent/dir " + name).WaitAsync(Backstop);

        Assert.False(server.Exists("/parent/" + name));
        Assert.False(server.Exists("/parent/dir " + name));
    }

    [Theory]
    [InlineData("/a/b", "/a/b/c", RemoteNameRefusalReason.DestinationInsideSource)]
    [InlineData("/a/b", "/a/bc", null)]
    public async Task OnlyADestinationInsideTheSource_IsRefused(
        string source, string destination, RemoteNameRefusalReason? reason)
    {
        using ScriptedFtpServer server = Server(mlsd: true, "/a/b/x.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        Exception? thrown = await Record.ExceptionAsync(
            () => browser.RenameAsync(source, destination).WaitAsync(Backstop));

        Assert.Equal(reason, (thrown as RemoteNameRefusedException)?.Reason);
        Assert.Equal(reason is null, server.Exists("/a/bc/x.txt"));
    }

    [Fact]
    public async Task ANameTheListingTrims_IsNotAnsweredFromTheKeptListing()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/keep.txt", "/parent/data ");
        using FtpBrowser browser = await ConnectAsync(server);
        await browser.DeleteAsync("/parent/keep.txt").WaitAsync(Backstop);
        server.AddFile("/parent/data");

        await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.DeleteAsync("/parent/data").WaitAsync(Backstop));

        Assert.True(server.Exists("/parent/data"));
        Assert.True(server.Exists("/parent/data "));
    }

    [Fact]
    public async Task TheKeptListingOfOneFolder_DoesNotAnswerForAnother()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/one/a.txt", "/two/a.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        await browser.DeleteAsync("/one/a.txt").WaitAsync(Backstop);

        await browser.DeleteAsync("/two/a.txt").WaitAsync(Backstop);

        Assert.Contains("LIST /two", server.Commands);
    }

    [Fact]
    public async Task AKeptListingOfAnEarlierClient_IsNotUsed()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/b.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        await browser.DeleteAsync("/parent/a.txt").WaitAsync(Backstop);
        FieldInfo field = typeof(FtpBrowser).GetField("_keptListing", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object? stale = field.GetValue(browser);
        await browser.DisconnectAsync().WaitAsync(Backstop);
        await ConnectExistingAsync(browser, server);

        // What a delete still running across a forced disconnect can leave behind.
        field.SetValue(browser, stale);
        int before = server.Commands.Count(static line => line == "LIST /parent");
        await browser.DeleteAsync("/parent/b.txt").WaitAsync(Backstop);

        Assert.Equal(before + 1, server.Commands.Count(static line => line == "LIST /parent"));
    }

    [Fact]
    public async Task RemovingACopiedTree_DropsTheKeptListing()
    {
        using ScriptedFtpServer server = Server(mlsd: false, "/parent/a.txt", "/parent/b.txt", "/parent/copied.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        await browser.DeleteAsync("/parent/a.txt").WaitAsync(Backstop);
        await browser.DeleteCopiedTreeAsync(["/parent/copied.txt"], []).WaitAsync(Backstop);

        await browser.DeleteAsync("/parent/b.txt").WaitAsync(Backstop);

        Assert.Equal(2, server.Commands.Count(static line => line == "LIST /parent"));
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

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await ConnectExistingAsync(browser, server);
        return browser;
    }

    private static Task ConnectExistingAsync(FtpBrowser browser, ScriptedFtpServer server)
        => browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
}
