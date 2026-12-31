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
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The remote delete confirmation says that a folder is deleted on the server with everything
/// inside it, including entries Heimdall does not show, in every shipped language.
/// </summary>
public sealed class SftpDeleteConfirmHiddenEntriesTests
{
    [Theory]
    [InlineData("en", "Heimdall does not show")]
    [InlineData("fr", "Heimdall n'affiche pas")]
    [InlineData("es", "Heimdall no muestra")]
    public async Task DeletingAFolder_Declined_AsksWithTheTextThatNamesTheEntriesNotShown(
        string locale,
        string phrase)
    {
        FiveArgConfirmDialogService dialog = new() { Answer = false };
        LocalizationManager localizer = await CreateLocalizerAsync(locale);
        EmbeddedSftpViewModel viewModel = CreateViewModel(dialog, localizer);

        await viewModel.DeleteEntriesAsync([CreateEntry("logs", RemoteEntryKind.Directory)]);

        string shown = Assert.Single(dialog.LabeledCalls).Message;
        Assert.Equal(localizer.Format("SftpConfirmDelete", "logs"), shown);
        Assert.Contains(phrase, shown, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', shown);
    }

    [Theory]
    [InlineData("en", "Heimdall does not show")]
    [InlineData("fr", "Heimdall n'affiche pas")]
    [InlineData("es", "Heimdall no muestra")]
    public async Task DeletingSeveralItems_Declined_AsksWithTheTextThatNamesTheEntriesNotShown(
        string locale,
        string phrase)
    {
        FiveArgConfirmDialogService dialog = new() { Answer = false };
        LocalizationManager localizer = await CreateLocalizerAsync(locale);
        EmbeddedSftpViewModel viewModel = CreateViewModel(dialog, localizer);

        await viewModel.DeleteEntriesAsync(
        [
            CreateEntry("one.txt", RemoteEntryKind.File),
            CreateEntry("logs", RemoteEntryKind.Directory),
        ]);

        string shown = Assert.Single(dialog.LabeledCalls).Message;
        Assert.Equal(localizer.Format("SftpConfirmDeleteMultiple", "2"), shown);
        Assert.Contains(phrase, shown, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', shown);
    }

    /// <remarks>Delete then Enter must cancel: the buttons name their acts and the declining one is the default.</remarks>
    [Fact]
    public async Task TheDeleteQuestion_NamesItsTwoAnswers_SoThatEnterCancels()
    {
        FiveArgConfirmDialogService dialog = new() { Answer = false };
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        EmbeddedSftpViewModel viewModel = CreateViewModel(dialog, localizer);

        await viewModel.DeleteEntriesAsync([CreateEntry("logs", RemoteEntryKind.Directory)]);

        Assert.Empty(dialog.PlainTitles);
        LabeledConfirmCall call = Assert.Single(dialog.LabeledCalls);
        Assert.Equal(localizer["SftpConfirmDeleteTitle"], call.Title);
        Assert.Equal("warning", call.Severity);
        Assert.Equal(localizer["BtnDelete"], call.ConfirmLabel);
        Assert.Equal(localizer["BtnCancel"], call.DeclineLabel);
    }

    private static EmbeddedSftpViewModel CreateViewModel(
        FiveArgConfirmDialogService dialog,
        LocalizationManager localizer)
    {
        EmbeddedSftpViewModel viewModel = new(new FakeUiDispatcher());
        SetField(viewModel, "_browser", new NoOpBrowser());
        SetField(viewModel, "_localizer", localizer);
        viewModel.SetDialogService(dialog);
        return viewModel;
    }

    private static SftpFileInfo CreateEntry(string name, RemoteEntryKind kind)
        => new(
            name,
            "/srv/" + name,
            kind,
            0,
            DateTime.UnixEpoch,
            "rwxr-xr-x",
            "1000",
            "1000");

    private static void SetField(EmbeddedSftpViewModel viewModel, string name, object value)
    {
        FieldInfo? field = typeof(EmbeddedSftpViewModel).GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(viewModel, value);
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        LocalizationManager manager = new();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return manager;
    }

    /// <summary>A connected browser that never fails; the confirmation is declined before any call reaches it.</summary>
    private sealed class NoOpBrowser : IRemoteBrowser
    {
        public event Action<string>? DirectoryChanged
        {
            add { }
            remove { }
        }

        public event Action<SftpTransferProgress>? TransferProgress
        {
            add { }
            remove { }
        }

        public event Action<RemoteOperationWarning>? OperationWarningRaised
        {
            add { }
            remove { }
        }

        public event Action<string?>? Disconnected
        {
            add { }
            remove { }
        }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(
            string? path = null,
            CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default)
            => Task.FromResult(CurrentDirectory);

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DownloadFileAsync(string remotePath, string localPath, bool overwrite, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task UploadFileAsync(string localPath, string remotePath, bool overwrite, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
            => Task.CompletedTask;

        public void Disconnect()
        {
        }

        public void Dispose()
        {
        }
    }
}
