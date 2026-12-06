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
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Network;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The plink runner rejected a bad username, host or key path with a message that carried the
/// value, and the application showed and logged that message in English. The texts are value-free
/// now and the failure carries a locale key chosen from the rejected parameter.
/// </summary>
public sealed class PlinkTunnelRunnerValidationMessageTests : IDisposable
{
    private const string Sentinel = "zqsentinel";
    private const string ValidFingerprint = "SHA256:test";

    private readonly PlinkTunnelRunner _runner = new();
    private readonly string _plinkStandIn = Path.GetTempFileName();

    public void Dispose()
    {
        _runner.Dispose();
        File.Delete(_plinkStandIn);
    }

    // Proved against the mutant that puts the rejected value back into every exception text: one
    // case per rejected parameter and per key-path branch, each carrying the sentinel.
    [Theory]
    [InlineData("gatewayHost")]
    [InlineData("username")]
    [InlineData("remoteHost")]
    [InlineData("keyPathQuote")]
    [InlineData("keyPathRelative")]
    [InlineData("keyPathMissing")]
    public void ValidateConnectionInputs_RejectionMessage_CarriesNoValue(string rejected)
    {
        Exception? thrown = Record.Exception(() => PlinkTunnelRunner.ValidateConnectionInputs(
            rejected == "gatewayHost" ? $"{Sentinel} host" : "gw.test",
            22,
            rejected == "username" ? $"{Sentinel} user" : "ops",
            KeyPathFor(rejected),
            rejected == "remoteHost" ? $"{Sentinel} host" : "remote.test",
            22,
            10022));

        Assert.NotNull(thrown);
        Assert.DoesNotContain(Sentinel, thrown.Message, StringComparison.OrdinalIgnoreCase);
        if (thrown is FileNotFoundException notFound)
        {
            Assert.Null(notFound.FileName);
        }
    }

    // The exception types are part of the contract of the callers that catch them.
    [Theory]
    [InlineData("gatewayHost", typeof(ArgumentException))]
    [InlineData("username", typeof(ArgumentException))]
    [InlineData("remoteHost", typeof(ArgumentException))]
    [InlineData("keyPathQuote", typeof(ArgumentException))]
    [InlineData("keyPathRelative", typeof(ArgumentException))]
    [InlineData("keyPathMissing", typeof(FileNotFoundException))]
    public void ValidateConnectionInputs_RejectionKeepsItsExceptionType(string rejected, Type expected)
    {
        Exception? thrown = Record.Exception(() => PlinkTunnelRunner.ValidateConnectionInputs(
            rejected == "gatewayHost" ? $"{Sentinel} host" : "gw.test",
            22,
            rejected == "username" ? $"{Sentinel} user" : "ops",
            KeyPathFor(rejected),
            rejected == "remoteHost" ? $"{Sentinel} host" : "remote.test",
            22,
            10022));

        Assert.NotNull(thrown);
        Assert.Equal(expected, thrown.GetType());
    }

    // Proved against the mutant that returns no key, and against the one that classifies a port
    // by its parameter name before its exception type.
    [Theory]
    [InlineData("gatewayHost", TunnelMessageKeys.MessageKeyPlinkInvalidGatewayHost)]
    [InlineData("username", TunnelMessageKeys.MessageKeyPlinkInvalidUsername)]
    [InlineData("remoteHost", TunnelMessageKeys.MessageKeyPlinkInvalidRemoteHost)]
    [InlineData("gatewayPort", TunnelMessageKeys.MessageKeyPlinkInvalidPort)]
    [InlineData("remotePort", TunnelMessageKeys.MessageKeyPlinkInvalidPort)]
    [InlineData("localPort", TunnelMessageKeys.MessageKeyPlinkInvalidPort)]
    [InlineData("keyPathQuote", TunnelMessageKeys.MessageKeyPlinkInvalidKeyPath)]
    [InlineData("keyPathRelative", TunnelMessageKeys.MessageKeyPlinkInvalidKeyPath)]
    public async Task StartAsync_RejectedInput_ReturnsTheKeyOfTheRejectedParameter(string rejected, string expectedKey)
    {
        PlinkTunnelResult result = await _runner.StartAsync(
            _plinkStandIn,
            rejected == "gatewayHost" ? $"{Sentinel} host" : "gw.test",
            rejected == "gatewayPort" ? 0 : 22,
            rejected == "username" ? $"{Sentinel} user" : "ops",
            KeyPathFor(rejected),
            null,
            rejected == "remoteHost" ? $"{Sentinel} host" : "remote.test",
            rejected == "remotePort" ? 70000 : 22,
            rejected == "localPort" ? 0 : 10022,
            ValidFingerprint);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.Unknown, result.FailureCode);
        Assert.Equal(expectedKey, result.MessageKey);
        Assert.Empty(result.MessageArguments);
        Assert.DoesNotContain(Sentinel, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    // The missing key file is the one failure whose sentence names the path, by the convention of
    // the key-file sentence. The path travels as an argument, never inside the runner's own text.
    [Fact]
    public async Task StartAsync_MissingKeyFile_ReturnsTheKeyFileKeyWithThePathAsArgument()
    {
        string keyPath = KeyPathFor("keyPathMissing")!;

        PlinkTunnelResult result = await _runner.StartAsync(
            _plinkStandIn, "gw.test", 22, "ops", keyPath, null, "remote.test", 22, 10022, ValidFingerprint);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.Unknown, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyPlinkKeyFileNotFound, result.MessageKey);
        Assert.Equal([keyPath], result.MessageArguments);
        Assert.DoesNotContain(Sentinel, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    // Proved against the mutant that drops the redaction of the username line.
    [Fact]
    public void SanitizeForLog_RedactsTheUsernameOfPlinksUsingUsernameLine()
    {
        string sanitized = PlinkTunnelRunner.SanitizeForLog($"Using username \"{Sentinel}\".");

        Assert.DoesNotContain(Sentinel, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Using username", sanitized, StringComparison.Ordinal);
    }

    private static string? KeyPathFor(string rejected) => rejected switch
    {
        "keyPathQuote" => $"C:\\Users\\{Sentinel}\\\"k.ppk",
        "keyPathRelative" => $"{Sentinel}\\k.ppk",
        "keyPathMissing" => $"C:\\Users\\{Sentinel}\\k.ppk",
        _ => null
    };
}

/// <summary>
/// The stderr of plink is logged line by line while it runs. Its first line names the account the
/// user signs in with.
/// </summary>
[CollectionDefinition(PlinkStderrLogCollection.Name, DisableParallelization = true)]
public sealed class PlinkStderrLogCollection
{
    public const string Name = "Plink stderr log file";
}

[Collection(PlinkStderrLogCollection.Name)]
public sealed class PlinkTunnelRunnerStderrLogTests : IDisposable
{
    private const string Sentinel = "zqsentinel";

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"heimdall-plink-log-{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public PlinkTunnelRunnerStderrLogTests()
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

    // Proved against the mutant that drops the redaction: the line reaches the log as plink wrote it.
    [Fact]
    public async Task StartAsync_UsingUsernameLine_IsLoggedWithoutTheUsername()
    {
        string plinkStandIn = Path.GetTempFileName();
        using PlinkTunnelRunner runner = new(
            new PlinkTunnelRunnerOptions(PortCheckIntervalMs: 1000, KillGracePeriodMs: 100),
            new NothingListeningProbe(),
            _ => new ExitedPlinkProcess($"Using username \"{Sentinel}\".\r\nAccess denied\r\n"));

        try
        {
            PlinkTunnelResult result = await runner.StartAsync(
                plinkStandIn,
                "gw.test", 22, "ops", null, null,
                "remote.test", 22, GetAvailableLoopbackPort(), "SHA256:test");

            FileLogger.Flush();
            string log = File.ReadAllText(Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log")));

            Assert.False(result.Success);
            Assert.Contains("Plink stderr line received (port ", log, StringComparison.Ordinal);
            Assert.DoesNotContain("Access denied", log, StringComparison.Ordinal);
            Assert.DoesNotContain(Sentinel, log, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Sentinel, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(plinkStandIn);
        }
    }

    private static int GetAvailableLoopbackPort()
    {
        System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class NothingListeningProbe : ITcpListenerOwnershipProbe
    {
        public TcpListenerOwnership Probe(string bindHost, int port, int expectedProcessId) =>
            TcpListenerOwnership.NothingListening;
    }

    private sealed class ExitedPlinkProcess(string stderr) : IPlinkProcess
    {
        private static int _nextProcessId = 30000;
        private readonly StreamReader _standardError = new(new MemoryStream(Encoding.UTF8.GetBytes(stderr)));

        public event EventHandler? Exited;

        public int Id { get; } = Interlocked.Increment(ref _nextProcessId);

        public bool HasExited { get; private set; }

        public int ExitCode => 1;

        public StreamReader StandardError => _standardError;

        public bool Start()
        {
            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public void Kill()
        {
        }

        public bool WaitForExit(int milliseconds) => true;

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() => _standardError.Dispose();
    }
}
