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
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// What the application log keeps of remote text: the standard error of a sudo script and the
/// messages of the VNC page. The sudo routes run through the real
/// <c>EnsureSudoSucceeded</c> against the real log file; the page messages through the helper the
/// VNC view writes them with.
/// </summary>
[Collection(ConnectionNamesInLogCollection.Name)]
public sealed class RemoteTextLogTests : IDisposable
{
    private const string Secret = "payroll-db01.contoso.example /home/svc-payroll/secret-plan.txt";

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-remote-log-{Guid.NewGuid():N}");

    public RemoteTextLogTests()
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
    public void AnEntryRefusal_LogsTheReasonTheStatusAndTheLength_NotTheText()
    {
        string stderr = PrivilegedFileCommands.EntryRefusedMarker + " changed\nRefusing: " + Secret;

        Assert.Throws<SudoEntryRefusedException>(
            () => EmbeddedSftpViewModel.EnsureSudoSucceeded(73, stderr, "rename", "/srv/" + Secret));

        string log = ReadLog();
        Assert.Contains("sudo rename refused the entry", log, StringComparison.Ordinal);
        Assert.Contains("reason=Changed", log, StringComparison.Ordinal);
        Assert.Contains("exit=73", log, StringComparison.Ordinal);
        Assert.Contains("stderrLength=" + stderr.Length, log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [Theory]
    [InlineData("pathlink", "PathLink")]
    [InlineData("hardlink", "HardLink")]
    public void APathRefusal_LogsTheReasonAndTheStatus_NotTheText(string token, string reason)
    {
        string stderr = PrivilegedFileCommands.TransferRefusedMarker + " " + token + "\nfolder " + Secret;

        Assert.Throws<PrivilegedTransferRefusedException>(
            () => EmbeddedSftpViewModel.EnsureSudoSucceeded(73, stderr, "upload", "/srv/" + Secret));

        string log = ReadLog();
        Assert.Contains("sudo upload refused the path", log, StringComparison.Ordinal);
        Assert.Contains("reason=" + reason, log, StringComparison.Ordinal);
        Assert.Contains("exit=73", log, StringComparison.Ordinal);
        Assert.Contains("stderrLength=" + stderr.Length, log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [Fact]
    public void AToolingRefusal_LogsTheStatusAndTheLength_NotTheText()
    {
        string stderr = "missing tool for " + Secret;

        Assert.Throws<SudoToolingUnavailableException>(
            () => EmbeddedSftpViewModel.EnsureSudoSucceeded(
                PrivilegedFileCommands.ToolingUnavailableExitStatus, stderr, "download"));

        string log = ReadLog();
        Assert.Contains("sudo download refused by the tooling probe", log, StringComparison.Ordinal);
        Assert.Contains("exit=" + PrivilegedFileCommands.ToolingUnavailableExitStatus, log, StringComparison.Ordinal);
        Assert.Contains("stderrLength=" + stderr.Length, log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [Theory]
    [InlineData("error", "error")]
    [InlineData("warn", "warn")]
    [InlineData("info", "info")]
    [InlineData("log", "log")]
    [InlineData("debug", "debug")]
    [InlineData("trace payroll-db01.contoso.example", "other")]
    [InlineData("", "other")]
    public void AConsoleLine_KeepsAKnownLevelAndTheLength_NeverTheText(string rawLevel, string expectedLevel)
    {
        string payload = rawLevel + ":connecting to ws://" + Secret + "?token=abc123";
        int textLength = "connecting to ws://".Length + Secret.Length + "?token=abc123".Length;

        string line = VncPageLogText.ConsoleLine(payload, out string level);

        Assert.Equal(expectedLevel, level);
        Assert.Equal($"VNC console [{expectedLevel}]: length={textLength}", line);
        AssertNoSecret(line);
    }

    [Fact]
    public void AConsoleLineWithoutASeparator_IsLoggedAsOtherWithItsLength()
    {
        string line = VncPageLogText.ConsoleLine(Secret, out string level);

        Assert.Equal("other", level);
        Assert.Equal($"VNC console [other]: length={Secret.Length}", line);
    }

    [Fact]
    public void ADisconnectDetail_KeepsTheFlagsAndNumbers_NotTheReason()
    {
        string json = "{\"clean\":false,\"code\":1006,\"reason\":\"" + Secret + "\",\"host\":\"payroll-db01\"}";

        string line = VncPageLogText.DisconnectDetailLine(json);

        Assert.Equal("VNC disconnect detail: clean=false code=1006 omitted=2", line);
        AssertNoSecret(line);
    }

    [Theory]
    [InlineData("not json " + Secret)]
    [InlineData("[\"" + Secret + "\"]")]
    [InlineData("\"" + Secret + "\"")]
    [InlineData("{\"reason\":\"" + Secret)]
    public void AMalformedDisconnectDetail_GivesAFixedLineWithTheLength(string payload)
    {
        string line = VncPageLogText.DisconnectDetailLine(payload);

        Assert.Equal($"VNC disconnect detail: unreadable payload, length={payload.Length}", line);
        AssertNoSecret(line);
    }

    [Fact]
    public void ADisconnectDetailWithAFreeTextFlag_IsNotCopied()
    {
        string line = VncPageLogText.DisconnectDetailLine("{\"clean\":\"" + Secret + "\",\"code\":\"" + Secret + "\"}");

        Assert.Equal("VNC disconnect detail: omitted=2", line);
    }

    [Fact]
    public void AVncError_NamesTheServerByItsShortIdAndTheLength_NotTheMessage()
    {
        const string serverId = "11111111-2222-3333-4444-555555555555";
        string message = "connect to " + Secret + " failed";

        string line = VncPageLogText.ErrorLine(LogIdentity.Session(serverId), message);

        Assert.Equal($"VNC error for {LogIdentity.Session(serverId)}: length={message.Length}", line);
        Assert.DoesNotContain(serverId, line, StringComparison.Ordinal);
        AssertNoSecret(line);
    }

    [Fact]
    public void ASecurityFailure_KeepsTheKey_NotTheServerReason()
    {
        string line = VncPageLogText.SecurityFailureLine("ErrorVncSecurityRefusedReason");

        Assert.Equal("VNC server refused the sign-in (ErrorVncSecurityRefusedReason)", line);
        Assert.DoesNotContain("contoso", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSecurityFailureLine_IsTheMessageKeyAlone_WhateverTheFailureCarries()
    {
        // The key is the only thing written. It can itself differ with the failure (a refusal
        // after a sent password has its own key); the line adds the server's reason to none.
        foreach (bool afterPassword in new[] { true, false })
        {
            foreach (bool canAsk in new[] { true, false })
            {
                VncSecurityFailure failure = new(afterPassword, Secret);
                string key = VncCredentialsPolicy.MessageKeyForSecurityFailure(failure, canAsk);

                string line = VncPageLogText.SecurityFailureLine(key);

                Assert.Equal($"VNC server refused the sign-in ({key})", line);
                AssertNoSecret(line);
            }
        }
    }

    [Theory]
    [InlineData("error", "Failed when connecting: Connection closed (code: 1006)", " phase=connecting code=1006")]
    [InlineData("error", "Failed while connected: Connection closed (code: 1000, reason: payroll-db01.contoso.example refused)", " phase=connected code=1000")]
    [InlineData("error", "Failed when connecting: Connection closed ", " phase=connecting")]
    [InlineData("error", "Failed when connecting: Connection closed (code: 1234567)", " phase=connecting")]
    [InlineData("error", "Failed while connected: payroll-db01.contoso.example said no", " phase=connected")]
    [InlineData("warn", "Failed when connecting: Connection closed (code: 1006)", " phase=connecting code=1006")]
    [InlineData("error", "The Failed when connecting: Connection closed (code: 1006)", "")]
    public void ASocketFailureLine_KeepsThePhaseAndTheCloseCodeAndNothingElse(string level, string text, string suffix)
    {
        string line = VncPageLogText.ConsoleLine(level + ":" + text, out _);

        Assert.Equal($"VNC console [{level}]: length={text.Length}{suffix}", line);
        AssertNoSecret(line);
    }

    [Fact]
    public void ADisconnectDetailWithAnEscapedLoneSurrogateInAMemberName_GivesTheFixedLineInsteadOfThrowing()
    {
        string payload = "{\"\\ud800\":1}";

        string line = VncPageLogText.DisconnectDetailLine(payload);

        Assert.Equal($"VNC disconnect detail: unreadable payload, length={payload.Length}", line);
    }

    [Fact]
    public void ADisconnectDetailWithALoneSurrogate_GivesTheFixedLineInsteadOfThrowing()
    {
        string payload = "{\"reason\":\"" + Secret + "\ud800\"}";

        string line = VncPageLogText.DisconnectDetailLine(payload);

        Assert.StartsWith("VNC disconnect detail:", line, StringComparison.Ordinal);
        AssertNoSecret(line);
    }

    private static void AssertNoSecret(string text)
    {
        foreach (string part in new[] { "contoso", "payroll", "svc-payroll", "secret-plan", "token=abc" })
        {
            Assert.DoesNotContain(part, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
    }
}
