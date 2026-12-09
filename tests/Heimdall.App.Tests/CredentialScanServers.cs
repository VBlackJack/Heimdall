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
using System.Net;
using System.Net.Sockets;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>A loopback port that is bound and not listening: a connection to it is refused.</summary>
internal sealed class ClosedLoopbackPort : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

    public ClosedLoopbackPort()
    {
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
    }

    public int Port { get; }

    public void Dispose() => _socket.Dispose();
}

/// <summary>A loopback server that accepts one client and runs a script against its stream.</summary>
internal sealed class ScriptedTcpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _run;

    public ScriptedTcpServer(Func<NetworkStream, CancellationToken, Task> script)
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _run = RunAsync(script);
    }

    public int Port { get; }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            _run.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The script ends with the listener.
        }

        _cts.Dispose();
    }

    /// <summary>Reads whatever the client sends next, once.</summary>
    public static async Task ReadSomeAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[1024];
        _ = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
    }

    public static Task WriteAsync(NetworkStream stream, string text, CancellationToken ct)
        => stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(text), ct).AsTask();

    private async Task RunAsync(Func<NetworkStream, CancellationToken, Task> script)
    {
        try
        {
            using TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            await script(client.GetStream(), _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
        {
            // The test is over, or the client went away.
        }
    }
}

/// <summary>Builds the scanner every connect-failure test uses: key names stand for their texts.</summary>
internal static class CredentialScanTestScanner
{
    public const string Loopback = "127.0.0.1";

    /// <summary>
    /// Far past the product's 5 s limit on a VNC exchange: the fake VNC servers answer from a pool
    /// thread, and a busy test host held one back until the limit fired, which read as an error
    /// instead of the server's answer.
    /// </summary>
    public const int VncExchangeTimeoutMs = 60000;

    /// <summary>
    /// Far past the product's 5 s limit on an SSH connect: a refused connection to a closed port
    /// takes about 2 s on Windows, and a busy test host let the limit fire first, which read as a
    /// timeout instead of a refusal.
    /// </summary>
    public const int SshConnectTimeoutMs = 60000;

    /// <summary>
    /// A scanner whose localizer prints the key followed by the arguments its text takes: the
    /// service, and for most details one more. A test of the scanner's own SSH timeout passes a short one.
    /// </summary>
    public static DefaultCredentialScanner Create(
        Heimdall.Core.Configuration.SshGatewayDto? gateway = null,
        int sshConnectTimeoutMs = SshConnectTimeoutMs)
        => new(gateway, hostKeyTrust: null, localize: key =>
            key is DefaultCredentialScanner.UnexpectedReplyDetailKey
                or DefaultCredentialScanner.UnexpectedDetailKey
                or DefaultCredentialScanner.GatewayTimedOutDetailKey
                or DefaultCredentialScanner.PasswordNotSentDetailKey
                ? key + "|{0}"
                : key + "|{0}|{1}")
        {
            VncExchangeTimeoutMs = VncExchangeTimeoutMs,
            TelnetExchangeTimeoutMs = VncExchangeTimeoutMs,
            SshConnectTimeoutMs = sshConnectTimeoutMs,
        };
}
