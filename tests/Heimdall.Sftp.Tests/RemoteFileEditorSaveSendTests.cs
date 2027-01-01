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

using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.Sftp.Tests;

/// <summary>What the external editor sends for a save: once, from a copy, without blocking the next one.</summary>
public sealed class RemoteFileEditorSaveSendTests
{
    private const string RemotePath = "/srv/app.conf";
    private const string FileName = "app.conf";

    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task TheEventsOfASaveJustSent_DoNotArmASecondSend()
    {
        using var harness = new Harness();
        harness.Save("first edit");
        await harness.SendAsync();
        harness.HoldInsideDebounceWindow();

        await harness.SendAsync();

        Assert.False(harness.Session.IsRetryArmed);
        Assert.Single(harness.Browser.Sent);
    }

    [Fact]
    public async Task ANewSaveInsideTheDebounceWindow_IsStillArmed()
    {
        using var harness = new Harness();
        harness.Save("first edit");
        await harness.SendAsync();
        harness.HoldInsideDebounceWindow();
        harness.Save("second edit, longer than the first");

        await harness.SendAsync();

        Assert.True(harness.Session.IsRetryArmed);
    }

    [Fact]
    public async Task ASecondSaveDuringASend_IsAcceptedAndStaysUnsent()
    {
        using var harness = new Harness();
        harness.Save("first edit");
        harness.Browser.WhileSending = () => harness.Save("second edit, made while the first is sent");

        await harness.SendAsync();

        Assert.Equal(["first edit"], harness.Browser.Sent);
        Assert.Equal([true], harness.Outcomes);
        Assert.True(harness.Session.HasUnsentSave());
    }

    [Fact]
    public async Task ASend_ReadsACopyOfTheSameNameAndRemovesItAfterwards()
    {
        using var harness = new Harness();
        harness.Save("first edit");

        await harness.SendAsync();

        string sent = Assert.Single(harness.Browser.SentPaths);
        Assert.NotEqual(harness.Session.LocalPath, sent);
        Assert.Equal(FileName, Path.GetFileName(sent));
        Assert.False(File.Exists(sent));
        Assert.False(Directory.Exists(Path.GetDirectoryName(sent)));
        Assert.False(harness.Session.HasUnsentSave());
    }

    [WindowsFact]
    public async Task AFileStillBeingWritten_IsNotSentAndIsRetried()
    {
        using var harness = new Harness();
        using var writer = new FileStream(harness.Session.LocalPath, FileMode.Open, FileAccess.Write, FileShare.Read);

        await harness.SendAsync();

        Assert.Empty(harness.Browser.Sent);
        Assert.True(harness.Session.IsRetryArmed);
    }

    private sealed class Harness : IDisposable
    {
        private readonly string _directory =
            Path.Combine(Path.GetTempPath(), "heimdall-savesend-" + Guid.NewGuid().ToString("N"));

        private readonly RemoteFileEditor _editor;

        public Harness()
        {
            Directory.CreateDirectory(_directory);
            string local = Path.Combine(_directory, FileName);
            File.WriteAllText(local, "downloaded");
            _editor = new RemoteFileEditor(Browser, new HostKeyStore(), RejectingHostKeyVerifier.Instance);
            Session = new EditSession
            {
                RemotePath = RemotePath,
                LocalPath = local,
                LastUploadTime = DateTime.UtcNow - RemoteFileEditor.UploadDebounceInterval - TimeSpan.FromSeconds(1),
            };
            Session.LastSentLocalCopy = Session.ReadLocalCopyStamp();
            Assert.True(_editor.AddSessionForTesting(Session));
            _editor.FileUploaded += (_, success) => Outcomes.Add(success);
        }

        public RecordingBrowser Browser { get; } = new();

        public EditSession Session { get; }

        public List<bool> Outcomes { get; } = [];

        public void Save(string content) => File.WriteAllText(Session.LocalPath, content);

        /// <summary>Keeps the next event inside the debounce window whatever the machine's load.</summary>
        public void HoldInsideDebounceWindow() => Session.LastUploadTime = DateTime.UtcNow.AddMinutes(5);

        public async Task SendAsync()
        {
            _editor.TriggerOnFileChangedForTesting(Session);
            Task upload = Session.CurrentUpload ?? throw new InvalidOperationException("No upload was started.");
            await upload.WaitAsync(Bound);
        }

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
                // A temporary directory left behind is harmless.
            }
        }
    }

    private sealed class RecordingBrowser : IRemoteBrowser
    {
        public List<string> Sent { get; } = [];

        public List<string> SentPaths { get; } = [];

        public Action? WhileSending { get; set; }

        public event Action<string>? DirectoryChanged { add { } remove { } }

        public event Action<SftpTransferProgress>? TransferProgress { add { } remove { } }

        public event Action<RemoteOperationWarning>? OperationWarningRaised { add { } remove { } }

        public event Action<string?>? Disconnected { add { } remove { } }

        public string CurrentDirectory => "/";

        public bool IsConnected => true;

        public Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct = default)
        {
            // Held open the way the real transports hold the file they read.
            using var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            WhileSending?.Invoke();
            using var reader = new StreamReader(source);
            Sent.Add(reader.ReadToEnd());
            SentPaths.Add(localPath);
            return Task.CompletedTask;
        }

        public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<SftpFileInfo>> ListDirectoryAsync(string? path = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SftpFileInfo>>([]);

        public Task<string> GetCurrentDirectoryAsync(CancellationToken ct = default) => Task.FromResult("/");

        public Task ChangeDirectoryAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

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
