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
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.Tests;

/// <summary>
/// The log lines <see cref="EmbeddedSessionManager.DisconnectSession"/> writes must not carry the
/// pane title or an exception message, either of which can name a server, a host or a profile.
/// </summary>
/// <remarks>
/// The monitor enumeration line and the library-capture line are not covered: the first needs the
/// real screens, the second a dispatcher-bound callback.
/// </remarks>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class EmbeddedSessionManagerLogTests : IDisposable
{
    private const string SecretTitle = "secret-host-title-7Q";
    private const string SecretMessage = "secret-host-message-4Z";
    private const string StartedMarker = "EmbeddedSessionManager.DisconnectSession started";
    private const string DisposeFailedMarker = "EmbeddedSessionManager.DisconnectSession host dispose failed";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-session-manager-log-" + Guid.NewGuid().ToString("N"));

    private readonly string _logDirectory;
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public EmbeddedSessionManagerLogTests()
    {
        _logDirectory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void DisconnectSession_StartedLine_CarriesThePaneIdAndNotTheTitle()
    {
        EmbeddedSessionManager manager = CreateManager();
        SessionPaneModel pane = CreatePane(new ThrowingHost(null));

        manager.DisconnectSession(pane, DisconnectReason.UserAction);

        string line = FindLine(ReadLog(), StartedMarker);
        Assert.Contains("paneId=log-pane", line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretTitle, ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void DisconnectSession_HostDisposeFault_KeepsTypeAndStackAndDropsTheMessage()
    {
        EmbeddedSessionManager manager = CreateManager();
        SessionPaneModel pane = CreatePane(new ThrowingHost(new InvalidOperationException(SecretMessage)));

        manager.DisconnectSession(pane, DisconnectReason.UserAction);

        string log = ReadLog();
        string[] lines = log.Split('\n');
        int index = Array.FindIndex(lines, l => l.Contains(DisposeFailedMarker, StringComparison.Ordinal));
        Assert.True(index >= 0, "the dispose-failed line was not logged");
        Assert.Contains("InvalidOperationException", lines[index], StringComparison.Ordinal);
        Assert.Contains("   at ", string.Join('\n', lines.Skip(index + 1)), StringComparison.Ordinal);
        Assert.DoesNotContain(SecretMessage, log, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretTitle, log, StringComparison.Ordinal);
    }

    private static EmbeddedSessionManager CreateManager()
        => new EmbeddedSessionManager(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, AlwaysAvailableToolAvailability.Instance);

    private static SessionPaneModel CreatePane(object host)
        => new SessionPaneModel
        {
            PaneId = "log-pane",
            Title = SecretTitle,
            ConnectionType = "RDP",
            HostControl = host
        };

    private static string FindLine(string log, string marker)
        => Assert.Single(log.Split('\n'), l => l.Contains(marker, StringComparison.Ordinal));

    private string ReadLog()
    {
        FileLogger.Flush();
        string logFile = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        using FileStream stream = new(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private sealed class ThrowingHost(Exception? toThrow) : IDisposable
    {
        public void Dispose()
        {
            if (toThrow is not null)
            {
                throw toThrow;
            }
        }
    }
}
