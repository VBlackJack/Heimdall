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
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;
using Heimdall.Sftp.Tests;

namespace Heimdall.App.Tests;

/// <summary>
/// A cut from a real FTP browser to another server removes from the source only what was copied. The
/// server has no MLSD, so its plain listing, and therefore the copy, never sees the dot files.
/// </summary>
public sealed class FtpCrossPasteCutTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Cut_OfAFolderWithAHiddenFile_KeepsThatFile_RemovesTheCopies_AndWarns()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/src/proj/a.txt");
        server.AddFile("/src/proj/.htaccess");
        server.AddFile("/src/proj/sub/b.txt");
        server.AddFile("/src/proj/deep/.env");
        using FtpBrowser source = await ConnectAsync(server);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = RefusedNamesCrossPasteTests.Arrange(
            target, source, SftpClipboardMode.Cut, localizer, RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.Equal(["/dst/proj/a.txt", "/dst/proj/sub/b.txt"], target.PublishedFiles.Order(StringComparer.Ordinal));
        Assert.True(server.Exists("/src/proj/.htaccess"));
        Assert.True(server.Exists("/src/proj/deep/.env"));
        Assert.False(server.Exists("/src/proj/a.txt"));
        Assert.False(server.Exists("/src/proj/sub"));
        Assert.DoesNotContain(server.Commands, line => line.StartsWith("LIST -a", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(localizer["SftpCutSourceFolderNotRemoved"], viewModel.StatusText);
        Assert.NotNull(clipboard.Current);
    }

    [Fact]
    public async Task Cut_KeepsAFileThatAppearedDuringTheCopy()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedFtpServer? running = null;
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            OnCommand = line =>
            {
                if (line == "RETR /src/proj/a.txt")
                {
                    running!.AddFile("/src/proj/late.txt");
                }
            },
        });
        running = server;
        server.AddFile("/src/proj/a.txt");
        using FtpBrowser source = await ConnectAsync(server);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            target, source, SftpClipboardMode.Cut, localizer, RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.True(server.Exists("/src/proj/late.txt"));
        Assert.False(server.Exists("/src/proj/a.txt"));
    }

    [Fact]
    public async Task Cut_OfAPlainTreeAndASingleFile_RemovesThemWhole()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/src/proj/a.txt");
        server.AddFile("/src/proj/sub/deeper/b.txt");
        server.AddFile("/src/one.txt");
        server.AddFile("/src/kept.txt");
        using FtpBrowser source = await ConnectAsync(server);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = RefusedNamesCrossPasteTests.Arrange(
            target, source, SftpClipboardMode.Cut, localizer, RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory("/src/proj"), SftpTestKit.File("/src/one.txt", 3));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.False(server.Exists("/src/proj"));
        Assert.False(server.Exists("/src/one.txt"));
        Assert.True(server.Exists("/src/kept.txt"));
        Assert.Null(clipboard.Current);
        Assert.Equal(localizer["SftpStatusPasteComplete"], viewModel.StatusText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cut_OfANameEndingInWhiteSpace_RemovesNeitherItNorItsSibling(bool folder)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = true });
        string tail = folder ? "/a.txt" : string.Empty;
        server.AddFile("/src/data" + tail);
        server.AddFile("/src/data " + tail);
        using FtpBrowser source = await ConnectAsync(server);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = RefusedNamesCrossPasteTests.Arrange(
            target, source, SftpClipboardMode.Cut, localizer, RefusedNamesCrossPasteTests.SourceEndpoint,
            folder ? SftpTestKit.Directory("/src/data ") : SftpTestKit.File("/src/data ", 3));

        await viewModel.PasteClipboardAsync().WaitAsync(Backstop);

        Assert.True(server.Exists("/src/data" + tail));
        Assert.True(server.Exists("/src/data " + tail));
        Assert.True(viewModel.IsErrorStatus);
        Assert.NotNull(clipboard.Current);
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
