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

using Heimdall.App.ViewModels;

namespace Heimdall.App.Tests;

/// <summary>Several failed batches can be run again without waiting for the first to end.</summary>
public sealed class EmbeddedSftpRetrySeveralJobsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task WhileARetriedBatchRuns_AnotherCanBeRetried()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        ScriptedRemoteBrowser browser = new()
        {
            DownloadHandler = (_, _, _) => Task.FromException(new InvalidOperationException("boom")),
        };
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser);
        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.txt", 1)], scratch.Path);
        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/b.txt", 1)], scratch.Path);
        SftpTransferJob first = viewModel.TransferJobs[0];
        SftpTransferJob second = viewModel.TransferJobs[1];
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.DownloadHandler = (_, _, _) => gate.Task;

        Task retryFirst = viewModel.RetryJobCommand.ExecuteAsync(first);
        bool canRetrySecond = viewModel.RetryJobCommand.CanExecute(second);
        Task retrySecond = viewModel.RetryJobCommand.ExecuteAsync(second);
        gate.SetResult();
        await Task.WhenAll(retryFirst, retrySecond).WaitAsync(Patience);

        Assert.True(canRetrySecond);
        Assert.Empty(viewModel.TransferJobs);
    }

    [Fact]
    public void PreparingAJobForAnotherRun_ReleasesWhoeverWaitsOnTheRunBefore()
    {
        SftpTransferJob job = new(1, "title", ["a"], "/dest");
        Task previous = job.Completion;

        job.ResetForRetry();

        Assert.True(previous.IsCompleted);
        Assert.False(job.Completion.IsCompleted);
    }
}
