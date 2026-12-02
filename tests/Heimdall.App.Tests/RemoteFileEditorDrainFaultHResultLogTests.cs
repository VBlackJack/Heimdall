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

using Heimdall.Core.Logging;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// The upload drain fault line carries the failure type and its HResult, and neither the remote
/// path (it can carry an account name) nor the failure text.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class RemoteFileEditorDrainFaultHResultLogTests : IDisposable
{
    private const string SecretText = "REMOTE-SECRET";
    private const string RemotePath = "/home/some-account/secret-file.conf";

    private readonly string _logDirectory;

    public RemoteFileEditorDrainFaultHResultLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-drain-hr-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public void AFaultedUpload_IsLoggedWithItsHResult_AndWithoutTheRemotePath()
    {
        var session = new EditSession
        {
            RemotePath = RemotePath,
            LocalPath = Path.Combine(_logDirectory, "secret-file.conf"),
        };
        TaskCompletionSource upload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.TrackUploadIfReplaceable(upload.Task);

        // Fault the upload only once the draining thread is blocked waiting for it.
        Thread drain = new(() => RemoteFileEditor.DrainSession(session));
        drain.Start();
        for (int i = 0; i < 1000 && (drain.ThreadState & ThreadState.WaitSleepJoin) == 0; i++)
        {
            Thread.Sleep(10);
        }

        upload.SetException(new IOException(SecretText));
        Assert.True(drain.Join(TimeSpan.FromSeconds(10)));

        FileLogger.Flush();
        string log = File.ReadAllText(Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single());
        string line = log.Split('\n')
            .Single(static l => l.Contains("upload drain observed a fault", StringComparison.Ordinal));
        Assert.Contains("HResult 0x" + new IOException(SecretText).HResult.ToString("X8"), line, StringComparison.Ordinal);
        Assert.DoesNotContain(RemotePath, line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, line, StringComparison.Ordinal);
    }
}
