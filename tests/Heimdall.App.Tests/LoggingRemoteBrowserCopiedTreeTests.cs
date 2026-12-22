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

using System.Net;
using Heimdall.App.Services;
using Heimdall.Sftp;
using Heimdall.Sftp.Tests;

namespace Heimdall.App.Tests;

/// <summary>
/// The operations-log decorator offers the copied tree removal only when the browser it wraps has it,
/// and records it as a delete of the cut root.
/// </summary>
public sealed class LoggingRemoteBrowserCopiedTreeTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Fact]
    public void AnInnerBrowserWithoutTheCapability_IsNotClaimedToHaveIt()
    {
        using LoggingRemoteBrowser decorator = Decorate(new ScriptedRemoteBrowser(), new RecordingLog());

        Assert.Null(((IRemoteCopiedTreeDeleteCapability)decorator).CopiedTreeDeleter);
    }

    [Fact]
    public async Task ACapableInnerBrowser_RemovesThroughTheDecorator_WithOneDeleteRecord()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions());
        server.AddFile("/src/proj/sub/a.txt");
        using FtpBrowser inner = new();
        await inner.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        RecordingLog log = new();
        using LoggingRemoteBrowser decorator = Decorate(inner, log);
        IRemoteCopiedTreeDeleter? deleter = ((IRemoteCopiedTreeDeleteCapability)decorator).CopiedTreeDeleter;
        Assert.NotNull(deleter);

        await deleter.DeleteCopiedTreeAsync(["/src/proj/sub/a.txt"], ["/src/proj", "/src/proj/sub"])
            .WaitAsync(Backstop);

        Assert.False(server.Exists("/src/proj"));
        SessionOperationRecord record = Assert.Single(log.Records);
        Assert.Equal(SessionOperationKind.Delete, record.Op);
        Assert.Equal(SessionOperationResult.Success, record.Result);
        Assert.Equal("/src/proj", record.RemotePath);
    }

    private static LoggingRemoteBrowser Decorate(IRemoteBrowser inner, RecordingLog log)
        => new(inner, log, () => true, "FTP", "host.example");

    private sealed class RecordingLog : ISessionOperationLog
    {
        public List<SessionOperationRecord> Records { get; } = [];

        public void LogOperation(SessionOperationRecord record) => Records.Add(record);

        public void Dispose()
        {
        }
    }
}
