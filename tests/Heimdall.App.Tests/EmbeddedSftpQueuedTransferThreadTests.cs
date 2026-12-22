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
using System.Reflection;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;

namespace Heimdall.App.Tests;

/// <summary>
/// A batch that waited behind a move, a paste or a delete runs where any other batch runs, on the
/// UI thread, and the conflict question it asks can be withdrawn with the batch.
/// </summary>
public sealed class EmbeddedSftpQueuedTransferThreadTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ABatchThatWaited_AsksItsConflictQuestionOnTheUiThread()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        await File.WriteAllTextAsync(Path.Combine(scratch.Path, "a.txt"), "mine");
        TaskCompletionSource renameGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedRemoteBrowser browser = new()
        {
            RenameHandler = (_, _, _) => renameGate.Task,
        };
        browser.AddDirectory("/dest");
        ThreadRecordingPresenter presenter = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, presenter);
        FakeUiDispatcher dispatcher = DispatcherOf(viewModel);
        dispatcher.InvokeAsyncActionHandler = presenter.RunOnUi;

        Task move = viewModel.MoveEntriesAsync([SftpTestKit.File("/srv/m.txt", 1)], "/dest");
        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.txt", 1)], scratch.Path);
        renameGate.SetResult();
        await move.WaitAsync(Patience);
        await presenter.Asked.WaitAsync(Patience);

        Assert.True(presenter.AskedOnUiThread);
    }

    [Fact]
    public async Task ADownloadBatch_HandsItsCancellationToTheConflictQuestion()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        await File.WriteAllTextAsync(Path.Combine(scratch.Path, "a.txt"), "mine");
        ThreadRecordingPresenter presenter = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(new ScriptedRemoteBrowser(), presenter);

        await viewModel.DownloadFilesAsync([SftpTestKit.File("/srv/a.txt", 1)], scratch.Path);

        Assert.True(presenter.Token.CanBeCanceled);
    }

    [Fact]
    public async Task AnUploadBatch_HandsItsCancellationToTheConflictQuestion()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string local = Path.Combine(scratch.Path, "a.txt");
        await File.WriteAllTextAsync(local, "mine");
        ScriptedRemoteBrowser browser = new();
        browser.AddDirectory("/dest", SftpTestKit.File("/dest/a.txt", 1));
        ThreadRecordingPresenter presenter = new();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, presenter);

        await viewModel.UploadEntriesAsync([local], "/dest");

        Assert.Equal(1, presenter.CallCount);
        Assert.True(presenter.Token.CanBeCanceled);
    }

    [Fact]
    public async Task TheRealPresenter_AsksNothingWhenTheBatchIsAlreadyCancelled()
    {
        IFileConflictDialogPresenter presenter = new WpfFileConflictDialogPresenter();
        FileConflictDialogViewModel question = new([], localizer: null, _ => null);

        FileConflictDialogResult? result = await presenter.ShowAsync(question, new CancellationToken(canceled: true));

        Assert.Null(result);
    }

    private static FakeUiDispatcher DispatcherOf(EmbeddedSftpViewModel viewModel)
    {
        FieldInfo? field = typeof(EmbeddedSftpViewModel).GetField(
            "_uiDispatcher",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<FakeUiDispatcher>(field!.GetValue(viewModel));
    }

    /// <summary>Skips every collision, noting the thread it was asked from and the token it was given.</summary>
    private sealed class ThreadRecordingPresenter : IFileConflictDialogPresenter
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ThreadLocal<bool> _onUiThread = new();

        public Task Asked => _asked.Task;

        public bool AskedOnUiThread { get; private set; }

        public int CallCount { get; private set; }

        public CancellationToken Token { get; private set; }

        public void RunOnUi(Action action)
        {
            bool previous = _onUiThread.Value;
            _onUiThread.Value = true;
            try
            {
                action();
            }
            finally
            {
                _onUiThread.Value = previous;
            }
        }

        public Task<FileConflictDialogResult?> ShowAsync(FileConflictDialogViewModel viewModel)
        {
            CallCount++;
            AskedOnUiThread = _onUiThread.Value;
            _asked.TrySetResult();
            return Task.FromResult<FileConflictDialogResult?>(null);
        }

        public Task<FileConflictDialogResult?> ShowAsync(
            FileConflictDialogViewModel viewModel,
            CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return ShowAsync(viewModel);
        }
    }
}
