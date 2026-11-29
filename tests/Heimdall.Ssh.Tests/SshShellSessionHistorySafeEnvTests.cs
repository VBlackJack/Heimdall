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
using Heimdall.Core.Ssh;
using Heimdall.Core.Terminal;
using Renci.SshNet;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The environment variables of a profile reach the shell on a line that starts with a space, so
/// a shell that ignores space-prefixed lines keeps the values out of its history.
/// </summary>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class SshShellSessionHistorySafeEnvTests : IDisposable
{
    private const string SecretValue = "zqsentinel-env-value";
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"Heimdall.SshEnv.Tests.{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public SshShellSessionHistorySafeEnvTests()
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
    public async Task TheEnvironmentValue_IsNeverLogged()
    {
        RecordingStream stream = new();
        using SshShellSession session = new(null, TransportFor(stream));

        await session.ConnectAsync(
            ConnectionParams([$"API_TOKEN={SecretValue}"], "uptime"),
            new HostKeyStore(),
            NeverAskedVerifier.Instance).WaitAsync(Backstop);
        FileLogger.Flush();

        Assert.Contains(SecretValue, stream.Written(), StringComparison.Ordinal);
        string log = string.Concat(Directory
            .GetFiles(_logDirectory, "heimdall_*.log")
            .Select(File.ReadAllText));
        Assert.DoesNotContain(SecretValue, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFirstWrite_IsTheExportLineWithALeadingSpace()
    {
        RecordingStream stream = new();
        using SshShellSession session = new(null, TransportFor(stream));

        await session.ConnectAsync(
            ConnectionParams(["API_TOKEN=abc123"], "uptime"),
            new HostKeyStore(),
            NeverAskedVerifier.Instance).WaitAsync(Backstop);

        Assert.Equal(" export API_TOKEN='abc123'\nuptime\n", stream.Written());
    }

    [Fact]
    public async Task WithoutEnvironmentVariables_TheStartupCommandIsNotPrefixed()
    {
        RecordingStream stream = new();
        using SshShellSession session = new(null, TransportFor(stream));

        await session.ConnectAsync(
            ConnectionParams([], "uptime"),
            new HostKeyStore(),
            NeverAskedVerifier.Instance).WaitAsync(Backstop);

        Assert.Equal("uptime\n", stream.Written());
    }

    private static SshShellSession.Transport TransportFor(ISshShellStream stream) =>
        SshShellSession.Transport.Default with
        {
            ResolveHostKeyAsync = static (parameters, _, _, _) => Task.FromResult(
                new PinnedFingerprintVerifier(parameters.Host, parameters.Port, "SHA256:pinned")),
            CreateClient = static _ => new ConnectedFakeSshClient(),
            ConnectAsync = static (_, _) => Task.CompletedTask,
            CreateShellStream = (_, _, _) => stream
        };

    private static SshConnectionParams ConnectionParams(IReadOnlyList<string> env, string? startupCommand) =>
        new SshConnectionParams
        {
            Host = "example.test",
            Port = 22,
            Username = "user",
            Password = "secret",
            EnvironmentVariables = env,
            StartupCommand = startupCommand
        };

    /// <summary>Keeps what is written and blocks the read until it is cancelled.</summary>
    private sealed class RecordingStream : ISshShellStream
    {
        private readonly StringBuilder _written = new();

        public string Written()
        {
            lock (_written)
            {
                return _written.ToString();
            }
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public void Write(byte[] data, int offset, int count)
        {
            lock (_written)
            {
                _written.Append(Encoding.UTF8.GetString(data, offset, count));
            }
        }

        public void Flush()
        {
        }

        public void ChangeWindowSize(uint columns, uint rows, uint width, uint height)
        {
        }

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class ConnectedFakeSshClient : SshClient
    {
        public ConnectedFakeSshClient()
            : base(new ConnectionInfo("example.test", 22, "user", new NoneAuthenticationMethod("user")))
        {
        }

        public override bool IsConnected => true;
    }

    private sealed class NeverAskedVerifier : IHostKeyVerifier
    {
        public static NeverAskedVerifier Instance { get; } = new();

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("The host key is pinned before the handshake in these tests.");
    }
}
