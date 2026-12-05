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
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Renci.SshNet;

namespace Heimdall.App.Tests;

/// <summary>
/// Lines that used to write a host, a port, a server name or an error text into the log file,
/// read back from the file the shipped writer produces. Each test finds its own line by a fixed
/// marker first, so a line that never ran cannot pass for a clean one.
/// </summary>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class LogHygieneSweepTests : IDisposable
{
    private const string Sentinel = "zqsentinel";
    private const string SentinelHost = "zqsentinel-host.example.test";
    private const int SentinelPort = 40417;

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"heimdall-log-hygiene-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public LogHygieneSweepTests()
    {
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public async Task ToolGatewayConnected_LogsTheHopCount_NotTheTargetHostOrPort()
    {
        LocalizationManager localizer = new();
        HostKeyTrustService trust = new(new HostKeyStore());
        trust.Trust(SentinelHost, SentinelPort, "SHA256:zqfingerprint", "ssh-ed25519", HostKeySource.UserConfirmed);
        SshConnectionParams[] chain =
        [
            new SshConnectionParams
            {
                Host = SentinelHost,
                Port = SentinelPort,
                Username = "ops",
                Password = "secret"
            }
        ];

        using SshClient client = await ToolGatewayConnector.ConnectCoreAsync(
            chain,
            trust,
            localizer,
            keepAliveSeconds: 30,
            CancellationToken.None,
            createClient: (_, _) => new SshClient(SentinelHost, SentinelPort, "ops", "secret"),
            connectClient: (_, _) => Task.CompletedTask);

        string line = SingleLineContaining("Tool gateway connected");
        Assert.Contains("1 hop(s)", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SentinelPort.ToString(), line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task JanitorSweepFault_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        SensitiveFileJanitorScheduler scheduler = new(
            "HygieneJanitor",
            () => throw new IOException($"cannot read C:\\Users\\{Sentinel}\\secret.txt"),
            (_, _) => Task.CompletedTask,
            () => DateTime.UtcNow);

        await scheduler.RunAsync(CancellationToken.None);

        string line = SingleLineContaining("sweep loop failed");
        Assert.Contains("IOException", line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BulkConnectRefusingATooLongCommand_LogsNoServerName()
    {
        using SessionCoordinatorPreMountTests.TestHarness harness = SessionCoordinatorPreMountTests.TestHarness.Create();
        ServerProfileDto profile = new()
        {
            Id = "web-hygiene",
            DisplayName = $"Name {Sentinel}",
            ConnectionType = "WEB",
            RemoteServer = "intranet",
            WebOpenExternally = true,
            WebExternalProgram = "browser.exe",
            WebExternalArguments = new string('a', WebExternalLaunch.MaxDescribedArgumentsLength + 1),
        };
        await harness.PersistServerAsync(profile);

        await harness.Main.ServerList.ConnectServersBulkCoreAsync(
            harness.Main.ServerList.Servers.ToList(),
            CancellationToken.None);

        string line = SingleLineContaining("external command too long");
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SftpAutoOpenFailure_LogsNoServerErrorText()
    {
        string line = await FailSftpAutoOpenAsync(
            sftp => sftp.Result.SetResult(
                new ConnectionResult(false, $"Denied for user {Sentinel} on {SentinelHost}", null)),
            "SFTP auto-open failed");

        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SftpAutoOpenFailure_WithADiagnostic_LogsStageAndKey_NotTheDetail()
    {
        string line = await FailSftpAutoOpenAsync(
            sftp => sftp.Result.SetResult(new ConnectionResult(
                false,
                $"Denied for user {Sentinel}",
                null,
                new SessionDiagnostic(SessionFailureStage.SshAuth, "HygieneDiagnosticKey", 7, $"detail {Sentinel}"))),
            "SFTP auto-open failed");

        Assert.Contains(nameof(SessionFailureStage.SshAuth), line, StringComparison.Ordinal);
        Assert.Contains("HygieneDiagnosticKey", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SftpAutoOpenException_LogsTheExceptionTypeAndHResult_NotItsMessage()
    {
        string line = await FailSftpAutoOpenAsync(
            sftp => sftp.Result.SetException(new IOException($"cannot reach {SentinelHost} as {Sentinel}")),
            "SFTP auto-open error");

        Assert.Contains("IOException", line, StringComparison.Ordinal);
        Assert.Contains("HResult 0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> FailSftpAutoOpenAsync(
        Action<SessionCoordinatorPreMountTests.ControlledProtocolHandler> failSftp,
        string marker)
    {
        using SessionCoordinatorPreMountTests.TestHarness harness = SessionCoordinatorPreMountTests.TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await SessionCoordinatorPreMountTests.EnableSftpAutoOpenAsync(harness);
        SessionCoordinatorPreMountTests.ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        SessionCoordinatorPreMountTests.ControlledProtocolHandler sftp = harness.GetHandler("SFTP");

        Task<bool> restore = harness.Main.ServerList.RestoreServerAsync(server.Id, CancellationToken.None);
        await ssh.Started.Task.WaitAsync(SessionCoordinatorPreMountTests.TestTimeout);
        string sshSessionId = ssh.LastServer!.Id;
        Walk(harness, sshSessionId, ConnectionState.LaunchingSsh);
        ssh.Result.SetResult(SessionCoordinatorPreMountTests.SuccessWithTerminalSession());
        await restore.WaitAsync(SessionCoordinatorPreMountTests.TestTimeout);

        await sftp.Started.Task.WaitAsync(SessionCoordinatorPreMountTests.TestTimeout);
        Walk(harness, sftp.LastServer!.Id, ConnectionState.LaunchingSftp);
        failSftp(sftp);

        return await WaitForLineContainingAsync(marker);
    }

    private static void Walk(
        SessionCoordinatorPreMountTests.TestHarness harness,
        string sessionId,
        ConnectionState launching)
    {
        Assert.True(harness.StateMachine.TryTransition(sessionId, ConnectionState.ValidatingConfig));
        Assert.True(harness.StateMachine.TryTransition(sessionId, launching));
        Assert.True(harness.StateMachine.TryTransition(sessionId, ConnectionState.Connected));
    }

    private string SingleLineContaining(string marker)
    {
        FileLogger.Flush();
        return Assert.Single(ReadLog(), line => line.Contains(marker, StringComparison.Ordinal));
    }

    private async Task<string> WaitForLineContainingAsync(string marker)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            FileLogger.Flush();
            string? found = ReadLog().FirstOrDefault(line => line.Contains(marker, StringComparison.Ordinal));
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"No log line contained '{marker}'.");
    }

    private IReadOnlyList<string> ReadLog()
    {
        string path = Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log"));
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
