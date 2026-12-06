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
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A download that left out refused remote names stays in the transfer queue as completed with skips
/// until it is cleared; it is not retryable, and a clean download still leaves the queue by itself.
/// </summary>
public sealed class TransferCompletedWithSkipsTests
{
    private static RefusingRemoteBrowser BrowserWithRefusals(int count)
    {
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory("/srv/proj", SftpTestKit.File("/srv/proj/ok.txt", 1));
        RefusingRemoteBrowser browser = new(scripted);
        browser.SetRefused("/srv/proj", count);
        return browser;
    }

    [Fact]
    public async Task CompletedWithSkips_IsNotRetryable_ButCountsAsFinished_AndClearFinishedRemovesIt()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(BrowserWithRefusals(2), localizer: localizer);

        await viewModel.DownloadFilesAsync([SftpTestKit.Directory("/srv/proj")], scratch.Path);

        SftpTransferJob job = Assert.Single(viewModel.TransferJobs);
        Assert.Equal(SftpTransferJobStatus.CompletedWithSkips, job.Status);
        Assert.False(job.CanRetry);
        Assert.True(job.IsFinished);
        Assert.True(viewModel.HasFinishedTransferJobs);

        viewModel.ClearFinishedJobsCommand.Execute(null);

        Assert.Empty(viewModel.TransferJobs);
        Assert.False(viewModel.HasFinishedTransferJobs);
    }

    [Theory]
    [InlineData(1, "WarnRemoteNamesRefusedOne")]
    [InlineData(3, "WarnRemoteNamesRefused")]
    public async Task CompletedWithSkips_DetailIsTheRefusedSentence(int refused, string key)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(BrowserWithRefusals(refused), localizer: localizer);

        await viewModel.DownloadFilesAsync([SftpTestKit.Directory("/srv/proj")], scratch.Path);

        Assert.Equal(localizer.Format(key, refused), Assert.Single(viewModel.TransferJobs).Detail);
    }

    [Fact]
    public async Task Download_WithoutRefusedNames_StillCompletesAndLeavesTheQueue()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(BrowserWithRefusals(0), localizer: localizer);

        await viewModel.DownloadFilesAsync([SftpTestKit.Directory("/srv/proj")], scratch.Path);

        Assert.Empty(viewModel.TransferJobs);
        Assert.False(viewModel.HasFinishedTransferJobs);
    }

    [Fact]
    public void IsFinished_FollowsTheStatus()
    {
        SftpTransferJob job = new(1, "t", Array.Empty<Heimdall.Sftp.SftpFileInfo>(), "C:/Temp");
        int raised = 0;
        job.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(SftpTransferJob.IsFinished) ? 1 : 0;

        Assert.False(job.IsFinished);
        job.Status = SftpTransferJobStatus.CompletedWithSkips;

        Assert.True(job.IsFinished);
        Assert.Equal(1, raised);
        job.Status = SftpTransferJobStatus.Completed;
        Assert.False(job.IsFinished);
    }
}
