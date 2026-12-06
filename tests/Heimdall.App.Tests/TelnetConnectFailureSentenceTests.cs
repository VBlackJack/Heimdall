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
using System.Net.Sockets;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.StateMachine;
using Heimdall.Terminal;

namespace Heimdall.App.Tests;

/// <summary>
/// A failed Telnet connect shows a fixed localized sentence by kind, never the exception text, and
/// records a session diagnostic that carries the same sentence.
/// </summary>
public sealed class TelnetConnectFailureSentenceTests
{
    private const string LeakSentinel = "LEAK_SENTINEL_TEXT";

    [Theory]
    [InlineData(SocketError.HostNotFound, TelnetHandler.HostNotFoundMessageKey)]
    [InlineData(SocketError.TryAgain, TelnetHandler.HostNotFoundMessageKey)]
    [InlineData(SocketError.NoData, TelnetHandler.HostNotFoundMessageKey)]
    [InlineData(SocketError.HostUnreachable, TelnetHandler.HostUnreachableMessageKey)]
    [InlineData(SocketError.NetworkUnreachable, TelnetHandler.HostUnreachableMessageKey)]
    [InlineData(SocketError.NetworkDown, TelnetHandler.HostUnreachableMessageKey)]
    [InlineData(SocketError.ConnectionRefused, TelnetConnectFailureMapper.FailedMessageKey)]
    [InlineData(SocketError.ConnectionReset, TelnetConnectFailureMapper.FailedMessageKey)]
    public async Task ConnectAsync_SocketFailure_ReportsTheSentenceOfItsKind(SocketError error, string expectedKey)
    {
        ConnectionResult result = await ConnectAsync(new SocketException((int)error));

        Assert.False(result.Success);
        Assert.Equal(expectedKey, result.ErrorMessage);
        Assert.NotNull(result.Failure);
        Assert.Equal(expectedKey, result.Failure!.MessageKey);
    }

    [Fact]
    public async Task ConnectAsync_SocketFailureWrappedInAnotherException_StillReportsItsKind()
    {
        Exception wrapped = new IOException(
            LeakSentinel,
            new SocketException((int)SocketError.HostNotFound));

        ConnectionResult result = await ConnectAsync(wrapped);

        Assert.Equal(TelnetHandler.HostNotFoundMessageKey, result.ErrorMessage);
    }

    [Fact]
    public async Task ConnectAsync_UnclassifiedFailure_ReportsTheGenericSentence()
    {
        ConnectionResult result = await ConnectAsync(new InvalidOperationException(LeakSentinel));

        Assert.Equal(TelnetConnectFailureMapper.FailedMessageKey, result.ErrorMessage);
    }

    [Fact]
    public async Task ConnectAsync_Failure_RecordsAGenericDiagnosticWithTheSameSentence()
    {
        ConnectionResult result = await ConnectAsync(new SocketException((int)SocketError.ConnectionRefused));

        SessionDiagnostic failure = Assert.IsType<SessionDiagnostic>(result.Failure);
        Assert.Equal(SessionFailureStage.GenericFailure, failure.Stage);
        Assert.Equal(result.ErrorMessage, failure.Detail);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task ConnectAsync_Failure_NeverShowsTheExceptionTextInAnyLanguage(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        Exception[] failures =
        [
            new InvalidOperationException(LeakSentinel),
            new IOException(LeakSentinel, new SocketException((int)SocketError.HostNotFound)),
            new IOException(LeakSentinel, new SocketException((int)SocketError.NetworkUnreachable))
        ];

        foreach (Exception failure in failures)
        {
            ConnectionResult result = await ConnectAsync(failure, localizer);

            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.DoesNotContain(LeakSentinel, result.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("host.example.com", result.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(LeakSentinel, result.Failure!.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(
                TelnetConnectFailureMapper.FailedMessageKey,
                result.ErrorMessage,
                StringComparison.Ordinal);
        }
    }

    internal static Task<ConnectionResult> ConnectAsync(Exception failure, LocalizationManager? localizer = null)
    {
        TelnetHandler handler = new(
            new ConnectionStateMachine(),
            localizer ?? new LocalizationManager(),
            (_, _, _) => new ThrowingSession(failure));
        return handler.ConnectAsync(CreateServer(), new AppSettings(), CancellationToken.None);
    }

    internal static ServerProfileDto CreateServer()
        => new()
        {
            Id = "telnet-sentence-test",
            DisplayName = "Telnet Sentence Test",
            RemoteServer = "host.example.com",
            ConnectionType = "Telnet",
            TelnetPort = 2323
        };

    /// <summary>A session whose start fails with the exception it was given.</summary>
    private sealed class ThrowingSession : ITerminalSession
    {
        private readonly Exception _failure;

        public ThrowingSession(Exception failure) => _failure = failure;

        public event Action<ReadOnlyMemory<byte>>? DataReceived { add { } remove { } }

        public event Action<int>? ProcessExited { add { } remove { } }

        public bool IsRunning => false;

        public int? ProcessId => null;

        public Dictionary<string, string>? EnvironmentVariables { get; set; }

        public Task StartAsync(
            string executable,
            string arguments,
            int columns = 80,
            int rows = 24,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
            => Task.FromException(_failure);

        public void Write(ReadOnlySpan<byte> data)
        {
        }

        public void Write(string text)
        {
        }

        public void Resize(int columns, int rows)
        {
        }

        public void Kill()
        {
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>A failed Telnet connect is logged by exception type and HResult only.</summary>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class TelnetConnectFailureLogTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public TelnetConnectFailureLogTests()
    {
        _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "Heimdall.TelnetFailureLog.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_tempDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public async Task ConnectAsync_Failure_LogsTypeAndHResultWithoutTextHostOrPort()
    {
        await TelnetConnectFailureSentenceTests.ConnectAsync(
            new InvalidOperationException("LEAK_SENTINEL_TEXT for host.example.com"));

        FileLogger.Flush();
        string logFile = Assert.Single(Directory.GetFiles(_tempDirectory, "heimdall_*.log"));
        string log = File.ReadAllText(logFile);
        Assert.Contains("InvalidOperationException HResult=0x", log, StringComparison.Ordinal);
        Assert.DoesNotContain("LEAK_SENTINEL_TEXT", log, StringComparison.Ordinal);
        Assert.DoesNotContain("host.example.com", log, StringComparison.Ordinal);
    }
}
