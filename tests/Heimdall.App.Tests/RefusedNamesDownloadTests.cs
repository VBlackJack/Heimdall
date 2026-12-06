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

using System.Globalization;
using System.IO;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A recursive download that leaves out entries whose name the listing refused must say how many, in
/// the singular for one and in the plural otherwise, and must never log a path, a name or a message.
/// </summary>
public sealed class RefusedNamesDownloadTests
{
    private sealed class NullOperationLog : ISessionOperationLog
    {
        public void LogOperation(SessionOperationRecord record)
        {
        }

        public void Dispose()
        {
        }
    }

    private static RefusingRemoteBrowser BrowserWithRefusals(int count)
    {
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory("/srv/proj", SftpTestKit.File("/srv/proj/ok.txt", 1));
        RefusingRemoteBrowser browser = new(scripted);
        browser.SetRefused("/srv/proj", count);
        return browser;
    }

    [Theory]
    [InlineData(1, "WarnRemoteNamesRefusedOne")]
    [InlineData(3, "WarnRemoteNamesRefused")]
    public async Task Download_RefusedNames_AreCountedInTheSummary_WithTheRightSentence(int refused, string key)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        RefusingRemoteBrowser browser = BrowserWithRefusals(refused);
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);

        await viewModel.DownloadFilesAsync([SftpTestKit.Directory("/srv/proj")], scratch.Path);

        Assert.Equal(localizer.Format(key, refused), viewModel.StatusText);
        Assert.Contains(refused.ToString(CultureInfo.InvariantCulture), viewModel.StatusText);
        Assert.Single(browser.Inner.Downloads);
        Assert.Equal(SftpTransferJobStatus.CompletedWithSkips, Assert.Single(viewModel.TransferJobs).Status);
        Assert.False(viewModel.IsErrorStatus);
    }

    [Fact]
    public async Task Download_WithNoRefusedName_AddsNoRefusalWarning()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        RefusingRemoteBrowser browser = BrowserWithRefusals(0);
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);

        await viewModel.DownloadFilesAsync([SftpTestKit.Directory("/srv/proj")], scratch.Path);

        Assert.DoesNotContain(localizer.Format("WarnRemoteNamesRefusedOne", 0), viewModel.StatusText);
        Assert.DoesNotContain(localizer.Format("WarnRemoteNamesRefused", 0), viewModel.StatusText);
    }

    [Fact]
    public async Task LoggingRemoteBrowser_ForwardsTheInnerRefusedCount()
    {
        RefusingRemoteBrowser inner = BrowserWithRefusals(3);
        using LoggingRemoteBrowser logging = new(inner, new NullOperationLog(), () => true, "SFTP", "host.example");

        RemoteListing listing = await ((IRemoteListingWithRefusals)logging)
            .ListDirectoryWithRefusalsAsync("/srv/proj");

        Assert.Equal(3, listing.RefusedNameCount);
        Assert.Single(listing.Entries);
    }

    [Fact]
    public async Task LoggingRemoteBrowser_OverABrowserThatCannotCount_ReportsZeroAndKeepsTheEntries()
    {
        ScriptedRemoteBrowser inner = new();
        inner.AddDirectory("/srv/proj", SftpTestKit.File("/srv/proj/ok.txt", 1));
        using LoggingRemoteBrowser logging = new(inner, new NullOperationLog(), () => true, "SFTP", "host.example");

        RemoteListing listing = await ((IRemoteListingWithRefusals)logging)
            .ListDirectoryWithRefusalsAsync("/srv/proj");

        Assert.Equal(0, listing.RefusedNameCount);
        Assert.Single(listing.Entries);
    }

    [Fact]
    public void TheSudoFallback_KeepsTheRefusedCount()
    {
        // The privileged listing must come through the counting parser: the plain one drops the count.
        Assert.DoesNotContain("SudoDirectoryListing.Parse(", ReadViewModelSource("EmbeddedSftpViewModel.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheDownloadLogLines_CarryNoPathNameOrMessage()
    {
        string source = ReadViewModelSource("EmbeddedSftpViewModel.Transfers.cs");

        // Six lines are in scope: permission denied twice, the failure, unsupported, unsafe and refused.
        Assert.True(source.Split("EmbeddedSFTP download").Length >= 4, "the download log lines were not reached");
        Assert.True(source.Split("EmbeddedSFTP left out").Length >= 2, "the refused log line was not reached");

        Assert.DoesNotMatch(
            @"FileLogger\.(?:Warn|Info)\(\s*\$?""EmbeddedSFTP (?:download|skipped (?!upload)|left out)[^""\r\n]*(?:\{path\}|\{fileName\}|\.Message)",
            source);
    }

    private static string ReadViewModelSource(string fileName)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Heimdall.App", "ViewModels", fileName));

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Heimdall.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
