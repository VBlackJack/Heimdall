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
using Heimdall.App.Logging;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.WinRm;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Microsoft.Extensions.Logging;

namespace Heimdall.App.Tests;

/// <summary>
/// What reaches the application log through a callback, a result or an <c>ILogger</c> argument
/// holds no exception text and no host: the WinRM preflight, the NDJSON append log, the session
/// log service and the exit steps, run through their real code against the real log file.
/// </summary>
[Collection(ConnectionNamesInLogCollection.Name)]
public sealed class IndirectLogTextTests : IDisposable
{
    private const string SecretHost = "payroll-db01.contoso.example";
    private const int SecretPort = 59871;
    private const string ProbeFailure = "probe to payroll-db01.contoso.example refused for account svc-payroll";
    private const string SessionKey = "customer-payroll-session-key";
    private const int NdjsonWaitMs = 5000;

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-indirect-log-{Guid.NewGuid():N}");

    public IndirectLogTextTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task WinRmPreflight_LogsTheFailureKind_NeverTheHostThePortOrTheMessage()
    {
        WinRmPreflight preflight = new(
            tcpProbe: (_, _, _, _) => throw new TimeoutException(ProbeFailure));
        ServerProfileDto server = new()
        {
            ConnectionType = "WINRM",
            RemoteServer = SecretHost,
            WinRmPort = SecretPort,
            WinRmUseSsl = false,
            WinRmIdentityMode = WinRmIdentityMode.CurrentUser,
        };

        WinRmPreflightException exception = await Assert.ThrowsAsync<WinRmPreflightException>(
            () => preflight.EnsureReachableAsync(server, CancellationToken.None));

        Assert.Equal("ErrorWinRmPreflightUnreachable", exception.LocalizationKey);
        string log = ReadLog();
        Assert.Contains("WinRM TCP preflight failed", log, StringComparison.Ordinal);
        Assert.Contains(nameof(TimeoutException), log, StringComparison.Ordinal);
        AssertAbsent(log, "contoso", SecretHost, SecretPort.ToString(), "svc-payroll", ProbeFailure);
        AssertAbsent(exception.Message, "contoso", SecretHost, SecretPort.ToString(), "svc-payroll");
    }

    [Fact]
    public void NdjsonAppendLog_WhenTheWriteFails_LogsTheExceptionKindAndNotItsMessage()
    {
        string blockingFile = Path.Combine(_logDirectory, "not-a-folder");
        Directory.CreateDirectory(_logDirectory);
        File.WriteAllText(blockingFile, "a file where the log folder should be");
        string systemMessage = CaptureIoMessage(() => Directory.CreateDirectory(blockingFile));

        using (FailingNdjsonLog log = new(blockingFile))
        {
            log.Append("record");
        }

        string text = ReadLog();
        Assert.Contains("write failed", text, StringComparison.Ordinal);
        Assert.Contains(nameof(IOException), text, StringComparison.Ordinal);
        AssertAbsent(text, PathFreeFragment(systemMessage));
    }

    [Fact]
    public void SessionLogService_WhenAStartFails_LogsTheExceptionKindAndNotItsMessageOrTheSessionKey()
    {
        string blockingFile = Path.Combine(_logDirectory, "transcripts");
        Directory.CreateDirectory(_logDirectory);
        File.WriteAllText(blockingFile, "a file where the transcript folder should be");
        string systemMessage = CaptureIoMessage(() => Directory.CreateDirectory(blockingFile));
        ILogger<SessionLogService> logger = new LoggerFactory([new FileLoggerProvider(LogLevel.Information)])
            .CreateLogger<SessionLogService>();
        using SessionLogService service = new(
            blockingFile,
            new SessionLogOptions(1024, 60000),
            logger,
            key => key == "LogSessionLogWriteError" ? "Session log write failed for {0}: {1}" : key);

        string? path = service.StartSession(new SessionLogContext(SessionKey, "SSH", SecretHost, SecretHost, DateTime.UtcNow));

        Assert.Null(path);
        string text = ReadLog();
        Assert.Contains("Session log write failed for", text, StringComparison.Ordinal);
        Assert.Contains(nameof(IOException), text, StringComparison.Ordinal);
        AssertAbsent(text, PathFreeFragment(systemMessage), SessionKey);
    }

    [Fact]
    public async Task ConnectionService_WhenAHandlerReturnsAWarning_LogsTheProfileAndNotTheWarningText()
    {
        const string warning = "FTP cleartext: ftp-payroll01.contoso.example:21 sends its password unencrypted.";
        string root = Path.Combine(_logDirectory, "config");
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        using CredentialProtectorStateScope scope = new();
        using ConnectionService service = new(
            new ConfigManager(root),
            localizer,
            new NoTunnel(),
            [new FixedHandler(new ConnectionResult(true, null, null, Warning: warning))]);
        ServerProfileDto server = new()
        {
            Id = "3f9a1b2c-1111-4222-8333-444455556666",
            DisplayName = "Payroll FTP",
            ConnectionType = "SSH",
            RemoteServer = "ftp-payroll01.contoso.example",
            SshMode = "OpenSsh",
        };

        ConnectionResult result = await service.ConnectSshAsync(server, new AppSettings());

        Assert.Equal(warning, result.Warning);
        string text = ReadLog();
        Assert.Contains("Connection warning shown for profile=3f9a1b2c protocol=SSH", text, StringComparison.Ordinal);
        AssertAbsent(text, "ftp-payroll01", "contoso", "sends its password");
    }

    [Fact]
    public async Task ExitStep_LogsTheExceptionKindAndNotItsMessage()
    {
        const string message = "disposing the payroll-db01 session failed for svc-payroll";
        List<string> warnings = [];

        bool completed = await ExitStep.RunBoundedAsync(
            "Dispose",
            () => throw new InvalidOperationException(message),
            TimeSpan.FromSeconds(5),
            warnings.Add);

        Assert.False(completed);
        string warning = Assert.Single(warnings);
        Assert.Contains(nameof(InvalidOperationException), warning, StringComparison.Ordinal);
        AssertAbsent(warning, message, "svc-payroll");
    }

    // The longest part of a system message that holds no path: the log masks the paths of a line,
    // so a whole message that names one would be absent from it for that reason alone.
    private static string PathFreeFragment(string message)
    {
        string fragment = message
            .Split('\'')
            .Where(part => part.IndexOfAny(['\\', '/']) < 0)
            .OrderByDescending(part => part.Length)
            .First()
            .Trim();
        Assert.True(fragment.Length >= 12, "The system message has no path-free fragment long enough to be a witness.");
        return fragment;
    }

    private sealed class FixedHandler(ConnectionResult result) : IProtocolHandler
    {
        public string Protocol => "SSH";

        public Task<ConnectionResult> ConnectAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
            => Task.FromResult(result);
    }

    private sealed class NoTunnel : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
            => Task.FromResult(new TunnelSetupOutcome(true, false, server.RemoteServer ?? string.Empty, remotePort, (string?)null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort)
            => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private static string CaptureIoMessage(Action action)
    {
        try
        {
            action();
        }
        catch (IOException ex)
        {
            return ex.Message;
        }

        throw new InvalidOperationException("The action was expected to fail with an IOException.");
    }

    private static void AssertAbsent(string text, params string[] forbidden)
    {
        foreach (string value in forbidden)
        {
            Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
    }

    private sealed class FailingNdjsonLog : NdjsonAppendLog<string>
    {
        public FailingNdjsonLog(string rootDirectory)
            : base(rootDirectory, "events.log", maxBytes: 1024, flushIntervalMs: NdjsonWaitMs)
        {
        }

        protected override string DiagnosticName => "Test event log";

        public void Append(string record) => Enqueue(record);

        protected override string ToNdjsonLine(string record) => record;
    }
}
