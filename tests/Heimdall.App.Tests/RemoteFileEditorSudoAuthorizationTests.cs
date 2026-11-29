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
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A save that must run as root asks the application at the moment of the save, before any
/// connection is made: a setting changed since the file was opened is honoured, and a session with
/// nobody to ask is refused.
/// </summary>
public sealed class RemoteFileEditorSudoAuthorizationTests
{
    private const int TestTimeoutMs = 30000;

    [Fact]
    public async Task ASudoSessionWithNoAuthorizer_IsRefusedAndNothingIsAttempted()
    {
        using Fixture fixture = Fixture.Create(authorizer: null);

        await fixture.SaveAsync();

        RemoteEditSudoNotAuthorizedException refusal =
            Assert.IsType<RemoteEditSudoNotAuthorizedException>(Assert.Single(fixture.Refusals));
        Assert.Equal(RemoteEditSudoAuthorization.Declined, refusal.Authorization);
        Assert.Empty(fixture.SudoSaves);
        Assert.Empty(fixture.Uploaded);
    }

    [Fact]
    public async Task ASettingThatIsNeverNow_RefusesTheSaveWithItsReason()
    {
        using Fixture fixture = Fixture.Create(_ => Task.FromResult(RemoteEditSudoAuthorization.RefusedBySetting));

        await fixture.SaveAsync();

        RemoteEditSudoNotAuthorizedException refusal =
            Assert.IsType<RemoteEditSudoNotAuthorizedException>(Assert.Single(fixture.Refusals));
        Assert.Equal(RemoteEditSudoAuthorization.RefusedBySetting, refusal.Authorization);
        Assert.Empty(fixture.SudoSaves);
        Assert.Empty(fixture.Uploaded);
    }

    [Fact]
    public async Task EachSaveAsksAgain_TheAnswerOfTheFirstIsNotKept()
    {
        Queue<RemoteEditSudoAuthorization> answers = new(
            [RemoteEditSudoAuthorization.RefusedBySetting, RemoteEditSudoAuthorization.Declined]);
        int asked = 0;
        using Fixture fixture = Fixture.Create(_ =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult(answers.Dequeue());
        });

        await fixture.SaveAsync();
        fixture.AllowAnotherSave();
        await fixture.SaveAsync();

        Assert.Equal(2, asked);
        Assert.Equal(
            [RemoteEditSudoAuthorization.RefusedBySetting, RemoteEditSudoAuthorization.Declined],
            fixture.Refusals.Cast<RemoteEditSudoNotAuthorizedException>().Select(r => r.Authorization));
    }

    [Fact]
    public void ARefusalOfTheSetting_IsNotRetriedOnATimer()
    {
        Assert.True(RemoteFileEditor.IsDeterministicRefusal(
            new RemoteEditSudoNotAuthorizedException(RemoteEditSudoAuthorization.RefusedBySetting)));
        Assert.True(RemoteFileEditor.IsDeterministicRefusal(new RemoteLoginShellUnsupportedException()));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly RemoteFileEditor _editor;
        private readonly string _directory;

        private Fixture(RemoteFileEditor editor, EditSession session, string directory)
        {
            _editor = editor;
            Session = session;
            _directory = directory;
        }

        public EditSession Session { get; }

        public List<Exception> Refusals { get; } = [];

        public List<RemoteEditorSudoSaveCompleted> SudoSaves { get; } = [];

        public List<(string Path, bool Success)> Uploaded { get; } = [];

        public static Fixture Create(Func<CancellationToken, Task<RemoteEditSudoAuthorization>>? authorizer)
        {
            string directory = Path.Combine(Path.GetTempPath(), "HeimdallTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string local = Path.Combine(directory, "root.conf");
            File.WriteAllText(local, "edited");

            RemoteFileEditor editor = new(new NoBrowser(), new HostKeyStore(), RejectingHostKeyVerifier.Instance);
            EditSession session = new()
            {
                RemotePath = "/etc/root.conf",
                LocalPath = local,
                IsSudo = true,
                SshParams = new SshConnectionParams { Host = "example.test", Username = "tester" },
                SudoAuthorizer = authorizer,
                LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1),
            };
            Assert.True(editor.AddSessionForTesting(session));

            Fixture fixture = new(editor, session, directory);
            editor.FileUploadRefused += (_, refusal) => fixture.Refusals.Add(refusal);
            editor.SudoSaveCompleted += evt => fixture.SudoSaves.Add(evt);
            editor.FileUploaded += (path, success) => fixture.Uploaded.Add((path, success));
            return fixture;
        }

        public async Task SaveAsync()
        {
            _editor.TriggerOnFileChangedForTesting(Session);
            Task upload = Session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
            await upload.WaitAsync(TimeSpan.FromMilliseconds(TestTimeoutMs));
        }

        public void AllowAnotherSave()
            => Session.LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1);

        public void Dispose()
        {
            _editor.Dispose();
            Session.Dispose();
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class NoBrowser : IRemoteBrowser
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

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
            => throw new NotSupportedException();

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
