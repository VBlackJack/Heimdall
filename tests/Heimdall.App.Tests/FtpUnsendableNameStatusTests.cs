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

using System.IO;
using System.Net;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;
using Heimdall.Sftp.Tests;

namespace Heimdall.App.Tests;

/// <summary>
/// A name the FTP connection cannot send is said as such, by a folder upload and by opening a folder.
/// </summary>
public sealed class FtpUnsendableNameStatusTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task FolderUpload_WhoseInventoryIsRefused_SendsNothingAndSaysWhy()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        string folder = Path.Combine(scratch.Path, "\u00E9");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "payload");
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { OmitUtf8 = true });
        server.AddDirectory("/dst");
        using FtpBrowser browser = await ConnectAsync(server);
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);
        int before = server.Commands.Count;

        await viewModel.UploadEntriesAsync([folder], "/dst").WaitAsync(Backstop);

        Assert.DoesNotContain(
            server.Commands.Skip(before),
            static line => line.StartsWith("MKD", StringComparison.Ordinal) || line.StartsWith("STOR", StringComparison.Ordinal));
        Assert.True(viewModel.IsErrorStatus);
        Assert.Equal(localizer.Format("SftpErrorNameNotSendable", "\u00E9"), viewModel.StatusText);
    }

    [Fact]
    public async Task OpeningARefusedFolder_SaysWhy_AndKeepsThePreviousFolder()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { OmitUtf8 = true });
        server.AddFile("/dst/here.txt");
        server.AddFile("/dst/?/twin.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);
        await viewModel.LoadDirectoryAsync("/dst").WaitAsync(Backstop);
        string[] shown = [.. viewModel.Files.Select(static file => file.Name)];
        Assert.Contains("here.txt", shown);

        await viewModel.LoadDirectoryAsync("/dst/\u00E9").WaitAsync(Backstop);

        Assert.Equal("/dst", viewModel.CurrentPath);
        Assert.Equal(shown, viewModel.Files.Select(static file => file.Name));
        Assert.True(viewModel.IsErrorStatus);
        Assert.Equal(localizer.Format("SftpErrorNameNotSendable", "\u00E9"), viewModel.StatusText);
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
