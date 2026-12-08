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
using Heimdall.Core.Logging;

namespace Heimdall.App.Tests;

/// <summary>
/// The log lines of the tool locators and the host-key probe write neither a tool path nor the
/// probed host and port. Read from the log file the shipped writer produces.
/// </summary>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class ToolPathLogRuntimeTests : IDisposable
{
    private const string ProbeHost = "probe-sentinel.invalid";
    private const int ProbePort = 2222;
    private const int ProbeTimeoutMs = 5000;

    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(), $"Heimdall.ToolPathLog.Tests.{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public ToolPathLogRuntimeTests()
    {
        Directory.CreateDirectory(_sandbox);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_sandbox, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_sandbox, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public async Task TheHostKeyProbe_LogsNeitherThePlinkPathNorTheHostNorThePort()
    {
        string missingPlink = Path.Combine(_sandbox, "no-plink-here", "plink.exe");

        PlinkHostKeyPresentation? presentation = await PlinkHostKeyProbe.ProbeAsync(
            missingPlink,
            ProbeHost,
            ProbePort,
            username: null,
            timeoutMs: ProbeTimeoutMs,
            CancellationToken.None,
            new InMemoryPuttySessionRegistry());

        string log = ReadLog();

        Assert.Null(presentation);
        Assert.Contains("Host key probe started.", log, StringComparison.Ordinal);
        Assert.DoesNotContain(ProbeHost, log, StringComparison.Ordinal);
        Assert.DoesNotContain(ProbePort.ToString(), log, StringComparison.Ordinal);
        Assert.DoesNotContain("no-plink-here", log, StringComparison.Ordinal);
        Assert.DoesNotContain("plink.exe", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetFileName(_sandbox), log, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadingAKeyFromAProbeTranscript_LogsNeitherTheFingerprintNorTheAlgorithm()
    {
        const string fingerprint = "SHA256:abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";
        string transcript = "Server's host key fingerprint:" + Environment.NewLine
            + "ssh-ed25519-sentinel 255 " + fingerprint + Environment.NewLine;

        PlinkHostKeyPresentation? full = PlinkHostKeyProbe.TryParsePresentation(transcript);
        PlinkHostKeyPresentation? fallback = PlinkHostKeyProbe.TryParsePresentation("key is " + fingerprint);

        string log = ReadLog();

        Assert.NotNull(full);
        Assert.NotNull(fallback);
        Assert.Contains("Extracted a host key presentation", log, StringComparison.Ordinal);
        Assert.Contains("Extracted a host key fingerprint", log, StringComparison.Ordinal);
        Assert.DoesNotContain(fingerprint, log, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghij", log, StringComparison.Ordinal);
        Assert.DoesNotContain("ed25519-sentinel", log, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvingTheBundledPlink_LogsNoPath()
    {
        string tools = Path.Combine(_sandbox, "Assets", "Tools");
        Directory.CreateDirectory(tools);
        File.WriteAllBytes(Path.Combine(tools, "plink.exe"), []);

        string? resolved = ConnectionHelpers.ResolvePlinkPath(null, _sandbox);

        string log = ReadLog();

        Assert.NotNull(resolved);
        Assert.Contains("Using the bundled plink.", log, StringComparison.Ordinal);
        Assert.DoesNotContain("plink.exe", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetFileName(_sandbox), log, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvingThePuttyBesideACustomPlink_LogsNoPath()
    {
        string custom = Path.Combine(_sandbox, "customdir-sentinel");
        Directory.CreateDirectory(custom);
        string customPlink = Path.Combine(custom, "plink.exe");
        File.WriteAllBytes(customPlink, []);
        File.WriteAllBytes(Path.Combine(custom, "putty.exe"), []);

        string? resolved = ConnectionHelpers.ResolvePuttyPath(null, customPlink);

        string log = ReadLog();

        Assert.NotNull(resolved);
        Assert.Contains("Using the PuTTY found beside the custom Plink.", log, StringComparison.Ordinal);
        Assert.DoesNotContain("putty.exe", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("customdir-sentinel", log, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFileName(_sandbox), log, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        return File.ReadAllText(Assert.Single(Directory.GetFiles(_sandbox, "heimdall_*.log")));
    }
}
