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
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;
using Renci.SshNet;

namespace Heimdall.App.Services;

/// <summary>
/// Abstraction for default credential testing.
/// </summary>
public interface ICredentialScanner
{
    /// <summary>
    /// Probes whether a port is open on the target host.
    /// </summary>
    Task<bool> ProbePortAsync(string host, int port, CancellationToken ct);

    /// <summary>
    /// Tests a single credential pair against a service.
    /// </summary>
    Task<CredTestResultDto> TestCredentialAsync(
        string host,
        int port,
        string service,
        string user,
        string pass,
        CancellationToken ct);

    /// <summary>
    /// Cleans up any shared resources.
    /// </summary>
    void Cleanup();
}

/// <summary>
/// Network scanner for default-credential tests.
/// </summary>
public sealed class DefaultCredentialScanner : ICredentialScanner
{
    private readonly SshGatewayDto? _gateway;
    private readonly ScanHostKeyPins _hostKeyPins;
    private readonly Func<string, string> _localize;
    private SshClient? _tunnelClient;
    private SemaphoreSlim? _commandLock;

    /// <summary>The result of the query the gateway SQL clients run: a login is proved by it.</summary>
    private const string GatewaySqlExpectedLine = "1";

    /// <summary>The locale key of the detail reported for a host whose key was refused.</summary>
    internal const string HostKeyRefusedDetailKey = "ToolDefCredHostKeyMismatch";

    /// <summary>The locale key of the detail reported when the host key check itself failed.</summary>
    internal const string HostKeyCheckFailedDetailKey = "ToolDefCredHostKeyCheckFailed";

    /// <param name="gateway">The gateway the scan goes through, if any.</param>
    /// <param name="hostKeyTrust">
    /// The trust store the SSH checks verify host keys against, read-only. When omitted the
    /// application's own store is used, if the application is running.
    /// </param>
    /// <param name="localize">Maps a locale key to its text; the key itself when omitted.</param>
    public DefaultCredentialScanner(
        SshGatewayDto? gateway = null,
        IHostKeyTrustService? hostKeyTrust = null,
        Func<string, string>? localize = null)
    {
        _gateway = gateway;
        _localize = localize ?? (key => key);
        // With an application, a missing trust service registration must throw rather than
        // silently drop the store check; only a run without an application (tests) has none.
        _hostKeyPins = new ScanHostKeyPins(
            hostKeyTrust ?? (System.Windows.Application.Current as App)?.Services?.GetRequiredService<IHostKeyTrustService>());
        if (gateway is not null)
        {
            _commandLock = new SemaphoreSlim(1, 1);
        }
    }

    public async Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
    {
        if (_gateway is not null)
        {
            await EnsureTunnelAsync(ct).ConfigureAwait(false);
            var safeHost = InputValidator.EscapeShellArg(host);
            var commandText =
                $"timeout 2 bash -c \"echo >/dev/tcp/{safeHost}/{port}\" 2>/dev/null && echo OPEN || echo CLOSED";
            var result = await ExecuteTunnelCommandAsync(commandText, 5000, ct).ConfigureAwait(false);
            return string.Equals(result.Trim(), "OPEN", StringComparison.OrdinalIgnoreCase);
        }

        return await ProbePortDirectAsync(host, port, ct).ConfigureAwait(false);
    }

    public async Task<CredTestResultDto> TestCredentialAsync(
        string host,
        int port,
        string service,
        string user,
        string pass,
        CancellationToken ct)
    {
        // A check with no login behind it on this route is reported as such, never as a rejection
        // and never from a greeting or an open port alone. Nothing is sent.
        if (_gateway is null
            ? DefaultCredentialEngine.IsDirectCheckUnsupported(service)
            : DefaultCredentialEngine.IsGatewayCheckUnsupported(service))
        {
            return new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = CredTestStatus.NotSupported,
            };
        }

        try
        {
            if (_gateway is not null)
            {
                await EnsureTunnelAsync(ct).ConfigureAwait(false);
            }

            if (_tunnelClient is not null)
            {
                string? gatewayCommand = BuildGatewaySqlCommand(service, host, port, user, pass);
                if (gatewayCommand is not null)
                {
                    return new CredTestResultDto
                    {
                        Service = service,
                        Port = port,
                        Username = user,
                        Password = pass,
                        Status = await TestGatewaySqlAsync(gatewayCommand, ct).ConfigureAwait(false),
                    };
                }
            }

            // A host whose key was refused earlier in this scan gets no further credential.
            if (service == "SSH" && _hostKeyPins.TryGetRefusal(host, port) is { } refusedBefore)
            {
                return HostKeyRefusedResult(port, user, pass, refusedBefore);
            }

            var accepted = service switch
            {
                "SSH" => await TestSshAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "Telnet" => await TestTelnetAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "HTTP" => await TestHttpBasicAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "FTP" => await TestFtpAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "SNMP" => await TestSnmpCommunityAsync(host, user, ct).ConfigureAwait(false),
                "PostgreSQL" => await TestPostgreSqlAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "Redis" => await TestRedisAsync(host, port, ct).ConfigureAwait(false),
                "VNC" => await TestVncAsync(host, port, pass, ct).ConfigureAwait(false),
                _ => false,
            };

            string? hostKeyFingerprint = null;
            if (service == "SSH")
            {
                // The refusal is taken in HostKeyReceived, before authentication: a failed connect
                // that left one behind is a refused host, never a rejected credential.
                if (_hostKeyPins.TryGetRefusal(host, port) is { } refused)
                {
                    return HostKeyRefusedResult(port, user, pass, refused);
                }

                hostKeyFingerprint = _hostKeyPins.Recorded(host, port)?.Fingerprint;
            }

            return new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = accepted ? CredTestStatus.Default : CredTestStatus.Changed,
                HostKeyFingerprint = hostKeyFingerprint,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = CredTestStatus.Error,
                ErrorDetail = ex.Message,
            };
        }
    }

    private CredTestResultDto HostKeyRefusedResult(int port, string user, string pass, ScanHostKeyRefusal refusal)
    {
        return new CredTestResultDto
        {
            Service = "SSH",
            Port = port,
            Username = user,
            Password = pass,
            Status = CredTestStatus.Error,
            HostKeyRefused = true,
            ErrorDetail = refusal.Reason == ScanHostKeyRefusalReason.CheckFailed
                ? _localize(HostKeyCheckFailedDetailKey)
                : string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _localize(HostKeyRefusedDetailKey),
                    refusal.Fingerprint),
            HostKeyFingerprint = refusal.Fingerprint,
        };
    }

    public void Cleanup()
    {
        if (_tunnelClient is not null)
        {
            try
            {
                _tunnelClient.Disconnect();
            }
            catch
            {
                // Best effort cleanup.
            }

            _tunnelClient.Dispose();
            _tunnelClient = null;
        }

        _commandLock?.Dispose();
        _commandLock = null;
    }

    private async Task EnsureTunnelAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _commandLock!.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _tunnelClient ??= await ToolGatewayConnector.ConnectAsync(_gateway!, ct).ConfigureAwait(false);
        }
        finally
        {
            _commandLock.Release();
        }
    }

    private async Task<string> ExecuteTunnelCommandAsync(
        string commandText,
        int timeoutMs,
        CancellationToken ct)
    {
        if (_tunnelClient is null || _commandLock is null)
        {
            throw new InvalidOperationException("Tunnel command requested without a tunnel.");
        }

        await _commandLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var cmd = _tunnelClient.CreateCommand(commandText);
                cmd.CommandTimeout = TimeSpan.FromMilliseconds(timeoutMs);
                cmd.Execute();
                return cmd.Result ?? string.Empty;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _commandLock.Release();
        }
    }

    private static async Task<bool> ProbePortDirectAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.PortProbeTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests SSH credentials using SSH.NET password authentication.
    /// </summary>
    private async Task<bool> TestSshAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        try
        {
            var connInfo = new PasswordConnectionInfo(host, port, user, pass)
            {
                Timeout = TimeSpan.FromSeconds(5),
            };

            using var client = new SshClient(connInfo);
            _hostKeyPins.Attach(client, host, port);
            await Task.Run(client.Connect, ct).ConfigureAwait(false);
            client.Disconnect();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests HTTP Basic Authentication by sending a request with an Authorization header.
    /// </summary>
    private async Task<bool> TestHttpBasicAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        try
        {
            var useTls = port is 443 or 8443;

            if (_tunnelClient is not null)
            {
                var credentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{pass}"));
                var hostInEcho = InputValidator.EscapeForDoubleQuotedString(host);
                var hostArg = InputValidator.EscapeShellArg(host);
                var httpCmd =
                    $"echo -e \"GET / HTTP/1.0\\r\\nHost: {hostInEcho}\\r\\nAuthorization: Basic {credentials}\\r\\n\\r\\n\" | nc -w 5 {hostArg} {port} 2>/dev/null | head -1";
                var result = await ExecuteTunnelCommandAsync(httpCmd, DefaultCredentialEngine.ConnectTimeoutMs, ct)
                    .ConfigureAwait(false);
                return DefaultCredentialEngine.IsHttpSuccessResponse(result.Trim());
            }

            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);

            Stream stream = tcp.GetStream();
            SslStream? ssl = null;

            try
            {
                if (useTls)
                {
                    ssl = new SslStream(stream, leaveInnerStreamOpen: true, (_, _, _, _) => true);
                    await ssl.AuthenticateAsClientAsync(
                        new SslClientAuthenticationOptions
                        {
                            TargetHost = host,
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        },
                        linked.Token).ConfigureAwait(false);
                    stream = ssl;
                }

                var credentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{pass}"));
                var request =
                    $"GET / HTTP/1.0\r\nHost: {host}\r\nAuthorization: Basic {credentials}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request), linked.Token).ConfigureAwait(false);

                var buffer = new byte[512];
                var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
                var response = Encoding.ASCII.GetString(buffer, 0, read);
                return DefaultCredentialEngine.IsHttpSuccessResponse(response);
            }
            finally
            {
                if (ssl is not null)
                {
                    await ssl.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests SNMP community strings using the UDP probe engine.
    /// </summary>
    private static async Task<bool> TestSnmpCommunityAsync(string host, string community, CancellationToken ct)
    {
        try
        {
            var info = await UdpProbeEngine.QuerySnmpAsync(
                host,
                community,
                DefaultCredentialEngine.ConnectTimeoutMs,
                ct).ConfigureAwait(false);
            return info is not null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests FTP credentials using USER/PASS commands.
    /// </summary>
    private async Task<bool> TestFtpAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        try
        {
            if (_tunnelClient is not null)
            {
                var ftpScript =
                    $"(echo -e \"USER {InputValidator.EscapeForDoubleQuotedString(user)}\\r\\nPASS {InputValidator.EscapeForDoubleQuotedString(pass)}\\r\\nQUIT\\r\\n\" | nc -w 5 {InputValidator.EscapeShellArg(host)} {port} 2>/dev/null)";
                var result = await ExecuteTunnelCommandAsync(ftpScript, DefaultCredentialEngine.ConnectTimeoutMs, ct)
                    .ConfigureAwait(false);
                return DefaultCredentialEngine.IsFtpLoginAccepted(result);
            }

            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var buffer = new byte[512];
            _ = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"USER {user}\r\n"), linked.Token).ConfigureAwait(false);
            _ = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"PASS {pass}\r\n"), linked.Token).ConfigureAwait(false);
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            var response = Encoding.ASCII.GetString(buffer, 0, read);

            return DefaultCredentialEngine.IsFtpLoginAccepted(response);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests Telnet credentials by sending username and password after the initial prompt.
    /// </summary>
    private async Task<bool> TestTelnetAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        try
        {
            if (_tunnelClient is not null)
            {
                var telnetScript =
                    $"(echo -e \"{InputValidator.EscapeForDoubleQuotedString(user)}\\n{InputValidator.EscapeForDoubleQuotedString(pass)}\\n\" | nc -w 5 {InputValidator.EscapeShellArg(host)} {port} 2>/dev/null) | tail -1";
                var result = await ExecuteTunnelCommandAsync(
                    telnetScript,
                    DefaultCredentialEngine.ConnectTimeoutMs,
                    ct).ConfigureAwait(false);

                return DefaultCredentialEngine.IsTelnetLoginAccepted(result);
            }

            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();
            var buffer = new byte[1024];

            _ = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            await Task.Delay(500, linked.Token).ConfigureAwait(false);
            if (stream.DataAvailable)
            {
                _ = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{user}\r\n"), linked.Token).ConfigureAwait(false);
            await Task.Delay(500, linked.Token).ConfigureAwait(false);
            _ = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{pass}\r\n"), linked.Token).ConfigureAwait(false);
            await Task.Delay(500, linked.Token).ConfigureAwait(false);
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            var response = Encoding.ASCII.GetString(buffer, 0, read);

            return DefaultCredentialEngine.IsTelnetLoginAccepted(response);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The client command that logs in to the service from the gateway and selects
    /// <see cref="GatewaySqlExpectedLine"/>, or null for a service tested another way.
    /// </summary>
    internal static string? BuildGatewaySqlCommand(string service, string host, int port, string user, string pass)
    {
        string safeHost = InputValidator.EscapeShellArg(host);
        string safeUser = InputValidator.EscapeShellArg(user);
        string safePass = InputValidator.EscapeShellArg(pass);
        return service switch
        {
            "MySQL" =>
                $"mysql -h {safeHost} -P {port} -u {safeUser} --password={safePass} -N -B -e \"SELECT {GatewaySqlExpectedLine}\"",
            "PostgreSQL" =>
                $"PGPASSWORD={safePass} psql -h {safeHost} -p {port} -U {safeUser} -tA -c \"SELECT {GatewaySqlExpectedLine}\"",
            "MSSQL" =>
                $"sqlcmd -S {InputValidator.EscapeShellArg(host + "," + port)} -U {safeUser} -P {safePass} -Q \"SET NOCOUNT ON; SELECT {GatewaySqlExpectedLine}\" -h -1 -W -t 5",
            _ => null,
        };
    }

    /// <summary>
    /// Runs a gateway SQL client and reads its exit status and result. Default credentials only
    /// when the client exited 0 and printed the query's result; a client that is not installed on
    /// the gateway, or printed nothing, is not tested rather than accepted or rejected. A timeout
    /// surfaces as an error through <see cref="TestCredentialAsync"/>.
    /// </summary>
    private async Task<CredTestStatus> TestGatewaySqlAsync(string command, CancellationToken ct)
    {
        string output = await ExecuteTunnelCommandAsync(
            DefaultCredentialEngine.BuildTunnelQueryScript(command),
            DefaultCredentialEngine.ConnectTimeoutMs,
            ct).ConfigureAwait(false);

        return DefaultCredentialEngine.ClassifyTunnelQuery(output, GatewaySqlExpectedLine) switch
        {
            TunnelQueryOutcome.Accepted => CredTestStatus.Default,
            TunnelQueryOutcome.Rejected => CredTestStatus.Changed,
            _ => CredTestStatus.NotSupported,
        };
    }

    /// <summary>
    /// Tests PostgreSQL credentials by sending a startup message. Through a gateway the
    /// check is <see cref="TestGatewaySqlAsync"/>.
    /// </summary>
    private async Task<bool> TestPostgreSqlAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var startupParams = $"user\0{user}\0database\0{user}\0\0";
            var paramBytes = Encoding.ASCII.GetBytes(startupParams);
            var msgLen = 4 + 4 + paramBytes.Length;
            var msg = new byte[msgLen];
            BitConverter.TryWriteBytes(msg.AsSpan(0, 4), System.Net.IPAddress.HostToNetworkOrder(msgLen));
            msg[4] = 0;
            msg[5] = 3;
            msg[6] = 0;
            msg[7] = 0;
            Array.Copy(paramBytes, 0, msg, 8, paramBytes.Length);

            await stream.WriteAsync(msg, linked.Token).ConfigureAwait(false);
            var buffer = new byte[1024];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);

            return DefaultCredentialEngine.IsPostgresAuthenticationOk(buffer, read);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests Redis connectivity.
    /// </summary>
    private async Task<bool> TestRedisAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            if (_tunnelClient is not null)
            {
                var redisCmd =
                    $"echo PING | nc -w 3 {InputValidator.EscapeShellArg(host)} {port} 2>/dev/null";
                var result = await ExecuteTunnelCommandAsync(
                    redisCmd,
                    DefaultCredentialEngine.ConnectTimeoutMs,
                    ct).ConfigureAwait(false);
                return result.Contains("+PONG", StringComparison.OrdinalIgnoreCase);
            }

            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes("PING\r\n"), linked.Token).ConfigureAwait(false);
            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            var response = Encoding.ASCII.GetString(buffer, 0, read);

            return response.Contains("+PONG", StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tests VNC no-auth mode over a direct connection. Through a gateway the check is reported as
    /// not supported (see <see cref="TestCredentialAsync"/>).
    /// </summary>
    private async Task<bool> TestVncAsync(string host, int port, string pass, CancellationToken ct)
    {
        _ = pass;

        try
        {
            // The gateway route never reaches here: TestCredentialAsync reports it as not supported.
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            if (!DefaultCredentialEngine.TryParseVncBanner(buffer, read, out var serverMinor))
            {
                return false;
            }

            await stream.WriteAsync(DefaultCredentialEngine.BuildVncVersionReply(serverMinor), linked.Token)
                .ConfigureAwait(false);
            read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            return DefaultCredentialEngine.IsVncNoAuthOffered(buffer, read, serverMinor);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
