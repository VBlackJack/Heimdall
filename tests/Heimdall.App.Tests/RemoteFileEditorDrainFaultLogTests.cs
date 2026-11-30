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
/// An upload that faults while its edit session is drained is logged by the type of the failure,
/// never by its text (a remote refusal can name an account).
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class RemoteFileEditorDrainFaultLogTests : IDisposable
{
    private const string SecretText = "REMOTE-SECRET";

    private readonly string _logDirectory;

    public RemoteFileEditorDrainFaultLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-drain-log-{Guid.NewGuid():N}");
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
    public void AFaultedUpload_IsLoggedByItsInnerTypeName_WithoutItsText()
    {
        var session = new EditSession
        {
            RemotePath = "/etc/app.conf",
            LocalPath = Path.Combine(_logDirectory, "app.conf"),
        };
        session.TrackUploadIfReplaceable(Task.Run(async () =>
        {
            await Task.Delay(500);
            throw new IOException(SecretText);
        }));

        RemoteFileEditor.DrainSession(session);

        FileLogger.Flush();
        string log = File.ReadAllText(Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single());
        Assert.Contains("upload drain observed a fault", log, StringComparison.Ordinal);
        Assert.Contains(nameof(IOException), log, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, log, StringComparison.Ordinal);
    }
}
