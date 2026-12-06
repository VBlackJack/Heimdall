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
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The keeper at work behind a real remote editor and a real store, and the places in the file view
/// that wire it, read from the source because the view needs a desktop.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ExternalKeptCopyWiringTests : IDisposable
{
    private const string RemotePath = "/srv/app/wiring.conf";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-wiring-" + Guid.NewGuid().ToString("N"));

    private readonly List<string> _directories = [];
    private readonly List<InlineEditRecovery> _recoveries = [];

    public ExternalKeptCopyWiringTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (InlineEditRecovery recovery in _recoveries)
        {
            recovery.Dispose();
        }

        foreach (string directory in _directories.Append(_root))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a temporary folder.
            }
        }
    }

    [Fact]
    public async Task AnUnsentCloseThroughTheRealEditor_LeavesOneEncryptedEntryAndNoPlaintext()
    {
        (RemoteFileEditor editor, InlineEditRecovery recovery, RecoveredEditStore store, ExternalKeptCopyKeeper keeper) =
            await NewRigAsync();
        using (editor)
        {
            EditSession session = AddSession(editor, unsent: true);
            List<bool> storedAtNotice = [];
            editor.UnsentSaveKept += _ => storedAtNotice.Add(keeper.TakeLastStored());

            editor.CloseEdit(RemotePath);

            RecoveredEditEntry entry = Assert.Single(store.List(DateTimeOffset.UtcNow));
            Assert.Equal(RecoveredEditReason.ExternalSaveNotSent, entry.Reason);
            Assert.Equal(recovery.ProcessId, entry.ProcessId);
            Assert.Equal("saved in the editor and never sent, longer than the download", store.TryReadText(entry.Id));
            Assert.False(File.Exists(session.LocalPath), "a stored copy is not left in plaintext");
            Assert.Equal([true], storedAtNotice);
        }
    }

    [Fact]
    public async Task AnUnsentCloseWhoseEditorMayStillRun_KeepsTheEntryAndThePlaintext()
    {
        (RemoteFileEditor editor, _, RecoveredEditStore store, _) = await NewRigAsync();
        using (editor)
        {
            EditSession session = AddSession(editor, unsent: true);
            session.EditorMayOutliveProcess = true;

            editor.CloseEdit(RemotePath);

            _ = Assert.Single(store.List(DateTimeOffset.UtcNow));
            Assert.True(File.Exists(session.LocalPath), "the editor may save again: its file stays");
        }
    }

    [Fact]
    public void TheView_AssignsTheKeeperAfterTheEditorIsBuilt_AndOnlyWithARecovery()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
        string initialize = Flatten(SourceStatements.Method(logic, "public void InitializeSession("));

        string construct = Flatten(
            "_editor = new RemoteFileEditor(operationsBrowser, hostKeyStore: hostKeyStore, hostKeyVerifier: _hostKeyVerifier, editorPath: editorPath);");
        string guard = Flatten("if (EditRecovery is not null)");
        string create = Flatten("_externalKeeper = EditRecovery.CreateExternalKeeper(ReadKeeperContext);");
        string assign = Flatten("_editor.KeptCopyKeeper = _externalKeeper;");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(initialize, construct));
        SourceStatements.AssertStatementChain(initialize, guard, create);
        SourceStatements.AssertStatementChain(initialize, guard, assign);
        Assert.True(
            initialize.IndexOf(construct, StringComparison.Ordinal) is var built and >= 0
                && built < initialize.IndexOf(guard, StringComparison.Ordinal),
            "the keeper is assigned after the editor is built");
    }

    [Fact]
    public void TheSignOutKeep_PreservesTheUnsentCopiesAfterTheInlineEdit()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");
        string body = Flatten(SourceStatements.Method(logic, "void IInlineEditTeardownTarget.KeepUnsavedEdit("));

        string inline = Flatten("KeepUnsavedInlineEdit();");
        string preserve = Flatten("_ = _editor?.PreserveUnsentNow();");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(body, inline));
        SourceStatements.AssertStatementChain(body, Flatten("try"), preserve);
        Assert.True(
            body.IndexOf(inline, StringComparison.Ordinal) < body.IndexOf(preserve, StringComparison.Ordinal),
            "the unsent copies are preserved after the inline edit is kept");
    }

    [Fact]
    public void TheRemoteStampLog_NamesNoRemotePath()
    {
        string source = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(),
            "src",
            "Heimdall.App",
            "Views",
            "EmbeddedSftpView.xaml.cs"));
        string body = ViewSource.HandlerBody(source, "private static async Task<RemoteFileStamp?> ReadRemoteStampAsync(");

        Assert.DoesNotContain("{remotePath}", body, StringComparison.Ordinal);
    }

    private async Task<(RemoteFileEditor Editor, InlineEditRecovery Recovery, RecoveredEditStore Store, ExternalKeptCopyKeeper Keeper)> NewRigAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = new(
            store,
            new NoDispatcher(),
            localizer,
            () => false,
            () => false,
            keptCopyIdentity: new KeptCopyIdentity(_root));
        _recoveries.Add(recovery);
        ExternalKeptCopyKeeper keeper = recovery.CreateExternalKeeper(
            () => new ExternalKeeperContext("profile-wiring", "host-wiring.example.test", "pane wiring"));
        RemoteFileEditor editor = new(
            new NullBrowser(),
            new HostKeyStore(),
            RejectingHostKeyVerifier.Instance,
            Path.Combine(Environment.SystemDirectory, "hostname.exe"))
        {
            KeptCopyKeeper = keeper,
        };
        return (editor, recovery, store, keeper);
    }

    private EditSession AddSession(RemoteFileEditor editor, bool unsent)
    {
        string directory = Path.Combine(EditorTempPaths.Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _directories.Add(directory);
        string path = Path.Combine(directory, Path.GetFileName(RemotePath));
        File.WriteAllText(path, "staged");
        EditSession session = new() { RemotePath = RemotePath, LocalPath = path };
        session.LastSentLocalCopy = session.ReadLocalCopyStamp();
        if (unsent)
        {
            File.WriteAllText(path, "saved in the editor and never sent, longer than the download");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        }

        Assert.True(editor.AddSessionForTesting(session));
        return session;
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private sealed class NoDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action) => Task.CompletedTask;

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }

    private sealed class NullBrowser : IRemoteBrowser
    {
        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult("/");

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task<RemoteFileStamp?> GetFileStampAsync(string path, CancellationToken ct = default)
            => Task.FromResult<RemoteFileStamp?>(new RemoteFileStamp(1, 1));

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();

        public Task ChmodAsync(string path, short mode, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default) => throw new NotSupportedException();

        public Task CopyAsync(string sourcePath, string destinationPath, bool recursive, CancellationToken ct = default)
            => throw new NotSupportedException();

        public void Disconnect()
        {
        }

        public void Dispose()
        {
        }
    }
}
