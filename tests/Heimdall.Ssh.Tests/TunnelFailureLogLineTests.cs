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

using System.Net.Sockets;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Renci.SshNet.Common;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The line written when a tunnel opening fails holds the exception type and its HResult and
/// nothing else, and the result never carries the exception text.
/// </summary>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class TunnelFailureLogLineTests : IDisposable
{
    private const string SentinelHost = "zq-sentinel-gw.example";
    private const string SentinelPrint = "SHA256:zqSentinelFingerprint";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), $"heimdall-tunnel-failure-log-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public TunnelFailureLogLineTests()
    {
        Directory.CreateDirectory(_directory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_directory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public void AFailedOpening_LogsTheTypeAndTheHResultOnly()
    {
        SshConnectionException failure = new($"cannot reach {SentinelHost}:2222 as ops");

        TunnelResult result = TunnelManager.ClassifyAndBuildFailureResult(failure, () => { }, isChained: false);

        string log = ReadLog();
        Assert.Contains($"Tunnel opening failed: SshConnectionException HResult=0x{failure.HResult:X8}", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelHost, log, StringComparison.Ordinal);
        Assert.DoesNotContain("2222", log, StringComparison.Ordinal);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public void AHostKeyRefusal_LogsNoHostPortOrFingerprint_AndKeepsTheTextOutOfTheResult()
    {
        HostKeyRejectedException rejection = new(SentinelHost, 2222, "ssh-ed25519", SentinelPrint, "SHA256:zqStored");

        TunnelResult result = TunnelManager.ClassifyAndBuildFailureResult(rejection, () => { }, isChained: true);

        string log = ReadLog();
        Assert.Contains("Tunnel opening failed: HostKeyRejectedException HResult=0x", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelHost, log, StringComparison.Ordinal);
        Assert.DoesNotContain("zqSentinel", log, StringComparison.Ordinal);
        Assert.DoesNotContain("zqStored", log, StringComparison.Ordinal);
        Assert.Null(result.ErrorMessage);
        Assert.True(result.DescribeByFailureCode);
    }

    [Fact]
    public void ASocketError_LogsTheTypeAndHResult_NotTheOperatingSystemText()
    {
        SocketException failure = new((int)SocketError.ConnectionRefused);

        TunnelManager.ClassifyAndBuildFailureResult(failure, () => { }, isChained: false);

        string log = ReadLog();
        Assert.Contains($"Tunnel opening failed: SocketException HResult=0x{failure.HResult:X8}", log, StringComparison.Ordinal);
        Assert.DoesNotContain(failure.Message, log, StringComparison.Ordinal);
    }

    [Fact]
    public void ACancelledOpening_IsLoggedAtDebug_AndAFailureAtWarn()
    {
        TunnelManager.ClassifyAndBuildFailureResult(new OperationCanceledException(), () => { }, isChained: false);
        TunnelManager.ClassifyAndBuildFailureResult(new SshConnectionException("x"), () => { }, isChained: false);

        string[] lines = ReadLog().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line.Contains("[DEBUG] Tunnel opening failed: OperationCanceledException", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("[WARN] Tunnel opening failed: SshConnectionException", StringComparison.Ordinal));
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string[] files = Directory.GetFiles(_directory, "heimdall_*.log");
        return files.Length == 0 ? string.Empty : File.ReadAllText(Assert.Single(files));
    }
}
