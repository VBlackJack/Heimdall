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
/// The session-end sweep on real file panes: the pane keeps what the user typed, leaves alone an
/// edit the user agreed to discard, writes the exit reason over a stale noted reconnect, and a
/// later disposal adds nothing and leaves the registry.
/// </summary>
/// <remarks>
/// Offscreen only: the views are never shown and no dialog is ever opened. The store is the real
/// one over a temporary data root.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedSftpPreserveAllNowTests
{
    private const string DownloadedContent = "initial";
    private const string TypedText = "text typed after the file was opened";

    [Fact]
    public async Task TheSweep_KeepsADirtyPaneNobodyConsentedFor_WithTheExitReason()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            fixture.ShuttingDown = true;
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            fixture.Recovery.Register(owner);

            fixture.Recovery.PreserveAllNow();

            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(TypedText, fixture.Store.TryReadText(entry.Id));
            Assert.Equal(RecoveredEditReason.ApplicationExit, entry.Reason);
            owner.Dispose();
        }).Task.Unwrap();
    }

    [Fact]
    public async Task TheSweep_SkipsAPaneWhoseExitTokenTheUserConfirmed()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            fixture.ShuttingDown = true;
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            fixture.Recovery.Register(owner);
            CloseRequest request = await fixture.ConsentAsync(owner);
            ((IInlineEditTeardownTarget)owner).ConfirmExitConsent(request.RequestId);

            fixture.Recovery.PreserveAllNow();

            Assert.Empty(fixture.Store.List(DateTimeOffset.UtcNow));
            owner.Dispose();
        }).Task.Unwrap();
    }

    [Fact]
    public async Task TheSweep_WritesTheExitReason_OverAStaleNotedReconnect()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            fixture.ShuttingDown = true;
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            fixture.Recovery.Register(owner);
            ((IInlineEditTeardownTarget)owner).NoteTeardown(CloseRequest.Silent(DisconnectReason.ReconnectInitiated));

            fixture.Recovery.PreserveAllNow();

            RecoveredEditEntry entry = Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(RecoveredEditReason.ApplicationExit, entry.Reason);
            owner.Dispose();
        }).Task.Unwrap();
    }

    [Fact]
    public async Task ALaterDisposal_AddsNoSecondEntry_AndTheViewLeavesTheRegistry()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(async () =>
        {
            using Fixture fixture = await Fixture.CreateAsync();
            fixture.ShuttingDown = true;
            (EmbeddedSftpView owner, EmbeddedEditorView editor) = await fixture.OpenEditorAsync();
            editor.Editor.Text = TypedText;
            fixture.Recovery.Register(owner);
            Assert.Equal(1, fixture.Recovery.RegisteredCount);

            fixture.Recovery.PreserveAllNow();
            owner.Dispose();

            Assert.Single(fixture.Store.List(DateTimeOffset.UtcNow));
            Assert.Equal(0, fixture.Recovery.RegisteredCount);
        }).Task.Unwrap();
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
                () => ShuttingDown,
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

        public bool ShuttingDown { get; set; }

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
