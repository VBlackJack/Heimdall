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
/// A name must reach the server as it is, or not at all: FluentFTP trims trailing white space, its LIST
/// parsers trim names, and either one can turn a removal or a rename onto another entry.
/// </summary>
public sealed class FtpBrowserNameSafetyTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(" ")]
    [InlineData("\u00A0")]
    public async Task DeletingAFileWhoseNameEndsInWhiteSpace_IsRefused_AndNothingIsSent(string suffix)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/parent/notes.txt");
        server.AddFile("/parent/notes.txt" + suffix);
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        await Assert.ThrowsAnyAsync<IOException>(
            () => browser.DeleteAsync("/parent/notes.txt" + suffix).WaitAsync(Backstop));

        Assert.Equal(before, server.Commands.Count);
        Assert.True(server.Exists("/parent/notes.txt"));
        Assert.True(server.Exists("/parent/notes.txt" + suffix));
    }

    [Theory]
    [InlineData("/parent/data ")]
    [InlineData("/parent/data /a.txt")]
    public async Task DeletingThroughAFolderWhoseNameEndsInWhiteSpace_IsRefused(string path)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/parent/data/a.txt");
        server.AddFile("/parent/data /a.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<IOException>(() => browser.DeleteAsync(path).WaitAsync(Backstop));

        Assert.True(server.Exists("/parent/data/a.txt"));
        Assert.True(server.Exists("/parent/data /a.txt"));
    }

    [Theory]
    [InlineData("/parent/target/notes.txt ")]
    [InlineData("/parent/target/data /a.txt")]
    public async Task AFolderHoldingSuchAName_IsLeftAsItWas(string odd)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/parent/target/first.txt");
        server.AddFile("/parent/target/notes.txt");
        server.AddFile(odd);
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<IOException>(() => browser.DeleteAsync("/parent/target").WaitAsync(Backstop));

        Assert.True(server.Exists("/parent/target/first.txt"));
        Assert.True(server.Exists("/parent/target/notes.txt"));
        Assert.True(server.Exists(odd));
    }

    [Theory]
    [InlineData("/parent/notes.txt ", "/parent/new.txt")]
    [InlineData("/parent/notes.txt", "/parent/new.txt ")]
    public async Task RenamingFromOrToSuchAName_IsRefused_AndNothingIsSent(string source, string destination)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/parent/notes.txt");
        server.AddFile("/parent/notes.txt ");
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        await Assert.ThrowsAnyAsync<IOException>(
            () => browser.RenameAsync(source, destination).WaitAsync(Backstop));

        Assert.Equal(before, server.Commands.Count);
        Assert.True(server.Exists("/parent/notes.txt"));
        Assert.True(server.Exists("/parent/notes.txt "));
    }

    [Theory]
    [InlineData("/a/b/b")]
    [InlineData("/a/b/c/d")]
    [InlineData("/a/b")]
    public async Task MovingAFolderIntoItself_IsRefused_AndNothingIsSent(string destination)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/a/b/x.txt");
        server.AddDirectory("/a/b/c");
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        await Assert.ThrowsAnyAsync<IOException>(
            () => browser.RenameAsync("/a/b", destination).WaitAsync(Backstop));

        Assert.Equal(before, server.Commands.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoEntriesTheListingGivesOneName_RefuseTheDelete(bool otherIsFile)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        if (otherIsFile)
        {
            server.AddFile("/parent/data");
        }
        else
        {
            server.AddFile("/parent/data/a.txt");
        }

        server.AddFile("/parent/data /b.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<IOException>(() => browser.DeleteAsync("/parent/data").WaitAsync(Backstop));

        Assert.True(server.Exists(otherIsFile ? "/parent/data" : "/parent/data/a.txt"));
        Assert.True(server.Exists("/parent/data /b.txt"));
    }

    [Fact]
    public async Task InsideADeletedFolder_AFolderAndALinkGivenOneName_DoNotReachTheLinkTarget()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/elsewhere/kept/a.txt");
        server.AddFile("/parent/target/x /b.txt");
        server.AddLink("/parent/target/x", "/elsewhere/kept");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<IOException>(() => browser.DeleteAsync("/parent/target").WaitAsync(Backstop));

        Assert.True(server.Exists("/elsewhere/kept/a.txt"));
        Assert.True(server.Exists("/parent/target/x"));
    }

    [Fact]
    public async Task RemovingACopiedTreeThatHoldsSuchAName_RemovesNothing()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        server.AddFile("/src/a.txt");
        server.AddFile("/src/notes.txt");
        server.AddFile("/src/notes.txt ");
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        await Assert.ThrowsAnyAsync<IOException>(
            () => browser.DeleteCopiedTreeAsync(["/src/a.txt", "/src/notes.txt "], ["/src"]).WaitAsync(Backstop));

        Assert.Equal(before, server.Commands.Count);
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
