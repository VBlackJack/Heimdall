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

/// <summary>Renaming and moving over FTP work for files and folders and never replace an entry.</summary>
public sealed class FtpBrowserRenameTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("/data/renamed")]
    [InlineData("/other/proj")]
    public async Task AFolder_IsRenamedOrMoved_WithItsContent(string destination)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/data/proj/a.txt");
        server.AddDirectory("/other");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.RenameAsync("/data/proj", destination).WaitAsync(Backstop);

        Assert.False(server.Exists("/data/proj"));
        Assert.True(server.Exists(destination + "/a.txt"));
    }

    [Fact]
    public async Task AFile_IsStillRenamed()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/data/a.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.RenameAsync("/data/a.txt", "/data/b.txt").WaitAsync(Backstop);

        Assert.False(server.Exists("/data/a.txt"));
        Assert.True(server.Exists("/data/b.txt"));
    }

    [Theory]
    [InlineData("/data/proj", "/data/taken.txt")]
    [InlineData("/data/proj", "/data/empty")]
    [InlineData("/data/a.txt", "/data/taken.txt")]
    [InlineData("/data/a.txt", "/data/empty")]
    public async Task ATakenDestination_IsRefused_AndNothingMoves(string source, string destination)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/data/proj/a.txt");
        server.AddFile("/data/a.txt");
        server.AddFile("/data/taken.txt");
        server.AddDirectory("/data/empty");
        using FtpBrowser browser = await ConnectAsync(server);

        IOException refusal = await Assert.ThrowsAnyAsync<IOException>(
            () => browser.RenameAsync(source, destination).WaitAsync(Backstop));

        Assert.Contains("destination already exists", refusal.Message, StringComparison.Ordinal);
        Assert.True(server.Exists(source));
        Assert.DoesNotContain(server.Commands, line => line.StartsWith("RNFR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMissingSource_IsReportedAsNotFound()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddDirectory("/data");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => browser.RenameAsync("/data/gone", "/data/new").WaitAsync(Backstop));
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
