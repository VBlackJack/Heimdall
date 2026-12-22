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

/// <summary>Removing a copied tree deletes the listed paths only, and reports what the server kept.</summary>
public sealed class FtpBrowserCopiedTreeDeleteTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ARefusedFile_KeepsItsFolder_AndTheOtherCopiesAreStillRemoved()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            RefusedDele = new HashSet<string>(StringComparer.Ordinal) { "/src/proj/locked.txt" },
        });
        server.AddFile("/src/proj/locked.txt");
        server.AddFile("/src/proj/a.txt");
        server.AddFile("/src/proj/sub/b.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        RemoteCopiedTreeNotRemovedException failure = await Assert.ThrowsAsync<RemoteCopiedTreeNotRemovedException>(
            () => browser.DeleteCopiedTreeAsync(
                    ["/src/proj/locked.txt", "/src/proj/a.txt", "/src/proj/sub/b.txt"],
                    ["/src/proj", "/src/proj/sub"])
                .WaitAsync(Backstop));

        Assert.Equal(2, failure.RefusedCount);
        Assert.True(server.Exists("/src/proj/locked.txt"));
        Assert.False(server.Exists("/src/proj/a.txt"));
        Assert.False(server.Exists("/src/proj/sub"));
        Assert.DoesNotContain(server.Commands, line => line.StartsWith("LIST", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/src/..")]
    [InlineData("/src/a\r\nDELE b")]
    public async Task OneUnsafePath_StopsEverythingBeforeTheFirstRemoval(string unsafeDirectory)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/src/a.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAnyAsync<Exception>(
            () => browser.DeleteCopiedTreeAsync(["/src/a.txt"], [unsafeDirectory]).WaitAsync(Backstop));

        Assert.True(server.Exists("/src/a.txt"));
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
