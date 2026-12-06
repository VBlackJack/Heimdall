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
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.UiTests;

/// <summary>
/// An unsaved inline edit that a teardown nobody consented to would drop is kept, and one the user
/// consented to discard is not. Built out of production parts end to end - the real pane, the real
/// editor overlay, the real close arbiter and the real store - because the defect lives at the
/// junctions between them.
/// </summary>
/// <remarks>
/// Offscreen only: the views are never shown and no dialog is ever opened. The store is the real
/// one over a temporary data root, so what is asserted is what a later process could read.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedSftpInlineEditorRecoveryTests
{
    private const string DownloadedContent = "initial";
    private const string TypedText = "text typed after the file was opened";

    [Fact]
    public async Task Teardown_KeepsTheTextTheEditorHoldsNow_AndNotWhatWasDownloaded()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;

            owner.Dispose();

            // The editor is gone, and the entry is already there: the hook runs before the editor
            // is dismissed, which is what clears the text it reads.
            Assert.Null(GetActiveInlineEditor(owner));
            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(TypedText, fixture.Store.TryReadText(entry.Id));
            Assert.NotEqual(DownloadedContent, fixture.Store.TryReadText(entry.Id));
            Assert.Equal("settings.conf", entry.FileName);
            Assert.Equal("/remote/settings.conf", entry.RemotePath);
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_OfACleanEditor_KeepsNothing()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, _) = await fixture.OpenEditorAsync();

            owner.Dispose();

            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Empty(fixture.Notices);
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_AfterTheUserConsentedToDiscard_KeepsNothing()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;

            CloseRequest request = await fixture.ConsentAsync(owner);
            ((IInlineEditTeardownTarget)owner).NoteTeardown(request);
            owner.Dispose();

            Assert.Equal(1, fixture.Dialogs.ConfirmCount);
            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_OfADifferentRequestThanTheOneAsked_KeepsTheEdit()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;

            _ = await fixture.ConsentAsync(owner);
            ((IInlineEditTeardownTarget)owner).NoteTeardown(CloseRequest.Interactive(DisconnectReason.TabClose));
            owner.Dispose();

            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(TypedText, fixture.Store.TryReadText(entry.Id));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_AfterConsentThenMoreTyping_KeepsTheEdit()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;

            CloseRequest request = await fixture.ConsentAsync(owner);
            editor.Editor.Text = TypedText + " and then more";
            ((IInlineEditTeardownTarget)owner).NoteTeardown(request);
            owner.Dispose();

            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(TypedText + " and then more", fixture.Store.TryReadText(entry.Id));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_AfterConsentToATransferOnly_KeepsTheEdit()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            owner.ViewModel.IsTransferInProgress = true;

            // The guard asks about the transfer first; the yes it gets says nothing about the text.
            CloseRequest request = await fixture.ConsentAsync(owner);
            ((IInlineEditTeardownTarget)owner).NoteTeardown(request);
            owner.ViewModel.IsTransferInProgress = false;
            owner.Dispose();

            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(TypedText, fixture.Store.TryReadText(entry.Id));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_DuringASave_KeepsTheEdit()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            EmbeddedEditorViewModel viewModel = Assert.IsType<EmbeddedEditorViewModel>(editor.DataContext);

            Task<bool> save = viewModel.SaveAsync(editor.CurrentText);
            await fixture.Browser.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            owner.Dispose();

            Assert.False(await save);
            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(TypedText, fixture.Store.TryReadText(entry.Id));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_ForAReconnect_KeepsTheEditWithTheReconnectReason()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;

            ((IInlineEditTeardownTarget)owner).NoteTeardown(CloseRequest.Silent(DisconnectReason.ReconnectInitiated));
            owner.Dispose();

            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(RecoveredEditReason.Reconnect, entry.Reason);
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_WhenTheStoreFails_KeepsADistinctFileInTheEditorFolder_InTheOriginalEncoding()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync(storeFails: true);
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            string editorFolder = GetActiveInlineEditorTempPath(owner);
            string downloaded = Path.Combine(editorFolder, "settings.conf");

            try
            {
                owner.Dispose();

                // The folder survives the teardown because the copy is in it, and the copy is a file of
                // its own: the downloaded working copy is not overwritten with the typed text.
                Assert.True(Directory.Exists(editorFolder));
                string kept = Assert.Single(Directory.GetFiles(editorFolder), path => path != downloaded);
                Assert.StartsWith("unsaved-", Path.GetFileName(kept), StringComparison.Ordinal);

                // The file was downloaded as UTF-8 with a byte order mark, so the copy is too.
                byte[] expected = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(TypedText)];
                Assert.Equal(expected, await File.ReadAllBytesAsync(kept));
                Assert.Equal(
                    fixture.Localizer[RecoveredEditLocaleKeys.KeptInEditorFolderStatus],
                    Assert.Single(fixture.Notices));
            }
            finally
            {
                // The teardown left this folder on purpose: it holds the kept copy.
                Directory.Delete(editorFolder, recursive: true);
            }
        }).Task.Unwrap();
    }

    [Fact]
    public async Task Teardown_WhenNothingCanKeepTheText_IsLostWithoutThrowing()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync(storeFails: true);
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            Directory.Delete(GetActiveInlineEditorTempPath(owner), recursive: true);

            Exception? thrown = Record.Exception(owner.Dispose);

            Assert.Null(thrown);
            Assert.Equal(
                fixture.Localizer[RecoveredEditLocaleKeys.LostStatus],
                Assert.Single(fixture.Notices));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task KeepingTheSameRevisionTwice_LeavesOneEntry_AndANewerRevisionReplacesIt()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;

            owner.KeepUnsavedInlineEdit();
            owner.KeepUnsavedInlineEdit();
            RecoveredEditEntry first = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));

            editor.Editor.Text = "a newer revision";
            owner.KeepUnsavedInlineEdit();

            RecoveredEditEntry only = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(first.Id, only.Id);
            Assert.Equal("a newer revision", fixture.Store.TryReadText(only.Id));
            owner.Dispose();
            Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task ASuccessfulSave_DeletesTheEntryTheSameViewKept()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            owner.KeepUnsavedInlineEdit();
            Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            EmbeddedEditorViewModel viewModel = Assert.IsType<EmbeddedEditorViewModel>(editor.DataContext);

            Task<bool> save = viewModel.SaveAsync(editor.CurrentText);
            await fixture.Browser.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Browser.ReleaseUpload();

            Assert.True(await save);
            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
            owner.Dispose();
            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
        }).Task.Unwrap();
    }

    [Fact]
    public async Task ADismissalTheUserWasAskedAbout_DeletesTheEntryTheSameViewKept()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            owner.KeepUnsavedInlineEdit();
            Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            EmbeddedEditorViewModel viewModel = Assert.IsType<EmbeddedEditorViewModel>(editor.DataContext);
            MethodInfo setDialog = typeof(EmbeddedEditorViewModel).GetMethod(
                "SetDialogService",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            _ = setDialog.Invoke(viewModel, [fixture.Dialog]);

            await viewModel.RequestClose();

            Assert.Null(GetActiveInlineEditor(owner));
            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
            owner.Dispose();
        }).Task.Unwrap();
    }

    [Fact]
    public async Task AViewWithNoRecoveryAttached_TearsDownExactlyAsItAlwaysDid()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            owner.EditRecovery = null;

            owner.Dispose();

            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Empty(fixture.Notices);
        }).Task.Unwrap();
    }

    private static string GetActiveInlineEditorTempPath(EmbeddedSftpView owner)
    {
        FieldInfo? field = typeof(EmbeddedSftpView).GetField(
            "_activeInlineEditorTempPath",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<string>(field.GetValue(owner));
    }

    private static EmbeddedEditorView? GetActiveInlineEditor(EmbeddedSftpView owner)
    {
        PropertyInfo? property = typeof(EmbeddedSftpView).GetProperty(
            "ActiveInlineEditor",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(property);
        return property.GetValue(owner) as EmbeddedEditorView;
    }

    /// <summary>
    /// One pane with a recovery attached over a real store in a temporary data root, and the
    /// parts the tests look at: the notices, the dialogs the user would have seen, the upload.
    /// </summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "heimdall-inline-recovery-ui-" + Guid.NewGuid().ToString("N"));

        private Fixture(bool storeFails, LocalizationManager localizer)
        {
            Directory.CreateDirectory(_root);
            if (storeFails)
            {
                // A file where the store's folder should be: every write fails closed.
                string folder = Heimdall.Core.Configuration.ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root);
                File.WriteAllText(folder, "not a directory");
            }

            Store = new RecoveredEditStore(_root);
            Localizer = localizer;
            Recovery = new InlineEditRecovery(
                Store,
                new ImmediateUiDispatcher(),
                Localizer,
                () => false,
                () => false)
            {
                SetStatusText = Notices.Add,
            };
            Dialog = DispatchProxy.Create<IDialogService, YesDialogProxy>();
            Dialogs = (YesDialogProxy)(object)Dialog;
        }

        /// <summary>
        /// Built asynchronously: the locale catalogue is read with an await that continues on the
        /// dispatcher, so blocking the dispatcher on it would never finish.
        /// </summary>
        public static async Task<Fixture> CreateAsync(bool storeFails = false)
        {
            LocalizationManager localizer = new();
            await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
            return new Fixture(storeFails, localizer);
        }

        public RecoveredEditStore Store { get; }

        public LocalizationManager Localizer { get; }

        public InlineEditRecovery Recovery { get; }

        public IDialogService Dialog { get; }

        public YesDialogProxy Dialogs { get; }

        public List<string> Notices { get; } = [];

        public UploadBlockingBrowser Browser { get; } = new();

        public async Task<(EmbeddedSftpView Owner, EmbeddedEditorView Editor)> OpenEditorAsync()
        {
            ConstructorInfo? constructor = typeof(EmbeddedSftpView).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                [typeof(IUiDispatcher), typeof(IRemoteClipboardService), typeof(IHostKeyVerifier)],
                modifiers: null);
            Assert.NotNull(constructor);
            EmbeddedSftpView owner = Assert.IsType<EmbeddedSftpView>(constructor.Invoke(
            [
                new ImmediateUiDispatcher(),
                new RemoteClipboardService(),
                RejectingHostKeyVerifier.Instance
            ]));
            SessionPaneModel pane = new() { HostControl = owner };
            SessionTabViewModel sessionTab = new() { RootContent = pane };
            owner.SetOwningPane(pane);
            owner.EditRecovery = Recovery;
            owner.InitializeSession(
                Browser,
                sessionTab,
                "Test SFTP",
                "test.example:22",
                Localizer,
                Dialog,
                new HostKeyStore());

            MethodInfo? edit = typeof(EmbeddedSftpView).GetMethod(
                "EditFileAsync",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(edit);
            SftpFileInfo file = new(
                "settings.conf",
                "/remote/settings.conf",
                RemoteEntryKind.File,
                7,
                DateTime.UtcNow,
                "rw-r--r--",
                "1000",
                "1000");
            await Assert.IsAssignableFrom<Task>(edit.Invoke(owner, [file]));

            EmbeddedEditorView editor = Assert.IsType<EmbeddedEditorView>(GetActiveInlineEditor(owner));
            return (owner, editor);
        }

        /// <summary>Asks the way a tab close does, and answers yes to what the pane asks.</summary>
        public async Task<CloseRequest> ConsentAsync(EmbeddedSftpView owner)
        {
            PaneCloseArbiter arbiter = new();
            CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
            Assert.Equal(CloseVerdict.Defer, arbiter.Poll(request, [owner]).Verdict);
            Assert.True(await arbiter.ResolveAsync(request, [owner]));
            return request;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a temporary folder the next run cleans up.
            }
        }
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();

        public T Invoke<T>(Func<T> func) => func();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action) => action();

        public bool CheckAccess() => true;
    }

    /// <summary>Answers yes to every confirmation and counts them; ignores everything else.</summary>
    private class YesDialogProxy : DispatchProxy
    {
        public int ConfirmCount { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            _ = args;
            if (targetMethod?.Name == nameof(IDialogService.ShowConfirmAsync))
            {
                ConfirmCount++;
                return Task.FromResult(true);
            }

            Type returnType = targetMethod?.ReturnType ?? typeof(void);
            if (returnType == typeof(void))
            {
                return null;
            }

            if (returnType == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                Type resultType = returnType.GetGenericArguments()[0];
                object? defaultResult = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                MethodInfo fromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType);
                return fromResult.Invoke(null, [defaultResult]);
            }

            return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
        }
    }

    /// <summary>
    /// A browser that downloads a small UTF-8 file with a byte order mark and holds every upload
    /// until released, so a save can be in flight while the pane is torn down.
    /// </summary>
    private sealed class UploadBlockingBrowser : IRemoteBrowser
    {
        private readonly TaskCompletionSource _releaseUpload = new(TaskCreationOptions.RunContinuationsAsynchronously);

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

        public string CurrentDirectory => "/remote";

        public bool IsConnected => true;

        public TaskCompletionSource UploadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseUpload() => _releaseUpload.TrySetResult();

        public Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
            => Task.FromResult<RemoteFileStamp?>(new RemoteFileStamp(Size: 7, MtimeUnixSeconds: 1_700_000_000));

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult(CurrentDirectory);

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public async Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => await File.WriteAllTextAsync(localPath, DownloadedContent, Encoding.UTF8, ct);

        public async Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        {
            UploadStarted.TrySetResult();
            await _releaseUpload.Task.WaitAsync(ct);
        }

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default) => Task.CompletedTask;

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default) => Task.CompletedTask;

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
