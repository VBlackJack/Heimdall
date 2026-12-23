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
/// The LIST parser trims names, so without MLSD a nested name ending in white space cannot be sent
/// back. The folder is refused before the first removal. In the collection that serializes the tests
/// re-pointing the global logger.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class FtpBrowserTrimmedNameDeleteTests
{
    private const string Target = "/parent/target";
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("file")]
    [InlineData("folder")]
    [InlineData("link")]
    public async Task NoMlsd_ANestedNameEndingInASpace_IsRefusedBeforeAnyRemoval(string kind)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile(Target + "/a.txt");
        string entry = Target + "/sub/data ";
        switch (kind)
        {
            case "file":
                server.AddFile(entry);
                break;
            case "folder":
                server.AddFile(entry + "/inner.txt");
                break;
            default:
                server.AddLink(entry, "/elsewhere");
                break;
        }

        server.AddFile(Target + "/sub/clean.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        RemoteNameRefusedException refusal = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.DeleteAsync(Target).WaitAsync(Backstop));

        Assert.Equal(RemoteNameRefusalReason.NameNotSendable, refusal.Reason);
        Assert.DoesNotContain(
            server.Commands,
            line => line.StartsWith("DELE ", StringComparison.Ordinal) || line.StartsWith("RMD ", StringComparison.Ordinal));
        Assert.True(server.Exists(Target + "/a.txt"));
        Assert.True(server.Exists(Target + "/sub/clean.txt"));
    }

    [Fact]
    public async Task NoMlsd_InnerSpacesAndACleanLink_AreStillDeleted()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/elsewhere/kept.txt");
        server.AddFile(Target + "/my file.txt");
        server.AddFile(Target + "/my folder/a -> b.txt");
        server.AddLink(Target + "/my link", "/elsewhere");
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(Target).WaitAsync(Backstop);

        Assert.False(server.Exists(Target));
        Assert.True(server.Exists("/elsewhere/kept.txt"));
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
