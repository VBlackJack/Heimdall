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

using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Discovery;
using Heimdall.Core.Models;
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

    /// <summary>
    /// What an HTTP port answers a request that carries no credential, by host and port. Kept for
    /// the scanner's life only, never shared between scans.
    /// </summary>
    private readonly ConcurrentDictionary<(string Host, int Port), UnauthenticatedHttpAnswer> _answersWithoutAuthentication = new();

    /// <summary>What an HTTP port answered a request that carried no credential.</summary>
    private enum UnauthenticatedHttpAnswer
    {
        /// <summary>A refusal (401, 403, 407): the port asks for a credential.</summary>
        Refused,

        /// <summary>A success (2xx): the port needs no credential.</summary>
        Succeeded,

        /// <summary>Any other answer: it says nothing about the credential.</summary>
        Other,
    }

    /// <summary>
    /// The hosts and ports that answered an SNMP datagram earlier in this scan (host name in lower case). An agent that
    /// answered one community and then stays silent drops the others on purpose. Kept for the
    /// scanner's life only, never shared between scans.
    /// </summary>
    private readonly ConcurrentDictionary<(string Host, int Port), bool> _snmpAnsweringHosts = new();

    private SshClient? _tunnelClient;
    private SemaphoreSlim? _commandLock;

    /// <summary>The result of the query the gateway SQL clients run: a login is proved by it.</summary>
    internal const string GatewaySqlExpectedLine = "1";

    /// <summary>The locale key of the detail reported for a host whose key was refused.</summary>
    internal const string HostKeyRefusedDetailKey = "ToolDefCredHostKeyMismatch";

    /// <summary>The locale key of the detail reported when the host key check itself failed.</summary>
    internal const string HostKeyCheckFailedDetailKey = "ToolDefCredHostKeyCheckFailed";

    /// <summary>The locale key of the detail for a service that could not be connected to.</summary>
    internal const string ConnectFailedDetailKey = "ToolDefCredDetailConnectFailed";

    /// <summary>The locale key of the detail for a service that did not answer in time.</summary>
    internal const string TimedOutDetailKey = "ToolDefCredDetailTimedOut";

    /// <summary>The locale key of the detail for a connection lost after a credential was sent.</summary>
    internal const string ConnectionLostDetailKey = "ToolDefCredDetailConnectionLost";

    /// <summary>The locale key of the detail for a reply that is not the service's.</summary>
    internal const string UnexpectedReplyDetailKey = "ToolDefCredDetailUnexpectedReply";

    /// <summary>The locale key of the detail for a server that offers no password authentication.</summary>
    internal const string AuthMethodNotOfferedDetailKey = "ToolDefCredDetailAuthMethodNotOffered";

    /// <summary>The locale key of the detail for a server that asked for a password the check does not send.</summary>
    internal const string PasswordNotSentDetailKey = "ToolDefCredDetailPasswordNotSent";

    /// <summary>The locale key of the detail for an HTTP port that answers without authentication.</summary>
    internal const string NoAuthenticationRequiredDetailKey = "ToolDefCredDetailNoAuthenticationRequired";

    /// <summary>The locale key of the detail for an SNMP agent that stayed silent.</summary>
    internal const string SnmpNoReplyDetailKey = "ToolDefCredDetailSnmpNoReply";

    /// <summary>The locale key of the detail for a check that failed for an unknown reason.</summary>
    internal const string UnexpectedDetailKey = "ToolDefCredDetailUnexpected";

    /// <summary>The locale key of the detail for a gateway command that did not finish in time.</summary>
    internal const string GatewayTimedOutDetailKey = "ToolDefCredDetailGatewayTimedOut";

    /// <summary>The locale key of the detail for a check that failed outside the service exchange.</summary>
    internal const string CheckFailedDetailKey = "ToolDefCredDetailCheckFailed";

    /// <summary>The locale key of the detail for a check that needs nc on a gateway that has none.</summary>
    internal const string GatewayToolMissingDetailKey = "ToolDefCredDetailGatewayToolMissing";

    /// <summary>The locale key of the detail for HTTPS, which a gateway check cannot test.</summary>
    internal const string GatewayTlsUnsupportedDetailKey = "ToolDefCredDetailGatewayTlsUnsupported";

    /// <summary>The sysDescr OID an SNMP agent answers for any valid community.</summary>
    private const string GatewaySnmpSystemDescriptionOid = "1.3.6.1.2.1.1.1.0";

    private const int MillisecondsPerSecond = 1000;

    private const int SnmpProbeCommunityBytes = 8;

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

    /// <summary>
    /// The limit on one whole VNC exchange, connect included. Tests lengthen it: their fake server
    /// answers from a pool thread, which a busy test host can hold back past the default.
    /// </summary>
    internal int VncExchangeTimeoutMs { get; init; } = DefaultCredentialEngine.ConnectTimeoutMs;

    /// <summary>
    /// The limit on one whole Telnet exchange, its three 500 ms pauses included. Tests lengthen it:
    /// their fake server answers from a pool thread, which a busy test host can hold back past the default.
    /// </summary>
    internal int TelnetExchangeTimeoutMs { get; init; } = DefaultCredentialEngine.ConnectTimeoutMs;

    /// <summary>
    /// The limit the SSH library puts on one connect and key exchange. Tests lengthen it: a refused
    /// connection to a closed loopback port can take seconds on Windows, longer than the default
    /// under load, and would then read as a timeout instead of a refusal.
    /// </summary>
    internal int SshConnectTimeoutMs { get; init; } = DefaultCredentialEngine.ConnectTimeoutMs;

    /// <summary>The message of the cancellation raised when a stop ended a check; never shown to the user.</summary>
    private const string StoppedDuringCheckMessage = "The scan was stopped while a check was running.";

    public async Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
    {
        // The SNMP port is UDP: it is probed with a datagram, never with a TCP connection.
        var isSnmp = port == DefaultPorts.Snmp;
        if (isSnmp && _gateway is not null)
        {
            // SNMP is UDP: a TCP probe of its port is always closed. Through a gateway nothing is
            // probed, the gateway's own snmpget decides when the community is tested.
            return true;
        }

        if (_gateway is not null)
        {
            await EnsureTunnelAsync(ct).ConfigureAwait(false);
            var safeHost = InputValidator.EscapeShellArg(host);
            var commandText =
                $"timeout 2 bash -c \"echo >/dev/tcp/{safeHost}/{port}\" 2>/dev/null && echo OPEN || echo CLOSED";
            var result = await ExecuteTunnelCommandAsync(commandText, 5000, ct).ConfigureAwait(false);
            return string.Equals(result.Trim(), "OPEN", StringComparison.OrdinalIgnoreCase);
        }

        return isSnmp
            ? await ProbeSnmpPortAsync(host, port, ct).ConfigureAwait(false)
            : await ProbePortDirectAsync(host, port, ct).ConfigureAwait(false);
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
            : DefaultCredentialEngine.IsGatewayCheckUnsupported(service, port))
        {
            return new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = CredTestStatus.NotSupported,
                ErrorDetailRecipe = _gateway is not null && DefaultCredentialEngine.IsGatewayHttpTls(service, port)
                    ? () => string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _localize(GatewayTlsUnsupportedDetailKey),
                        service,
                        port)
                    : null,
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
                // SNMP never sends its datagram from here when a gateway is selected: the
                // community is the credential, so the gateway's own client asks the host.
                string? gatewayCommand = service == "SNMP"
                    ? BuildGatewaySnmpCommand(host, user)
                    : BuildGatewaySqlCommand(service, host, port, user, pass);
                if (gatewayCommand is not null)
                {
                    CredTestStatus gatewayStatus = await TestGatewayCommandAsync(gatewayCommand, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return new CredTestResultDto
                    {
                        Service = service,
                        Port = port,
                        Username = user,
                        Password = pass,
                        Status = gatewayStatus,
                    };
                }
            }

            // A host whose key was refused earlier in this scan gets no further credential.
            if (service == "SSH" && _hostKeyPins.TryGetRefusal(host, port) is { } refusedBefore)
            {
                return HostKeyRefusedResult(port, user, pass, refusedBefore);
            }

            // The nc checks run on the gateway inside this try: a failure of the gateway channel
            // reaches the catch below and is reported without the exception message.
            CredCheckResult? check = _tunnelClient is not null && DefaultCredentialEngine.IsGatewayNcService(service)
                ? await TestGatewayNcAsync(host, port, service, user, pass, ct).ConfigureAwait(false)
                : null;
            check ??= service switch
            {
                "SSH" => await TestSshAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "Telnet" => await TestTelnetAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "HTTP" => await TestHttpBasicAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "FTP" => await TestFtpAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "SNMP" => await TestSnmpCommunityAsync(host, port, user, ct).ConfigureAwait(false),
                "PostgreSQL" => await TestPostgreSqlAsync(host, port, user, pass, ct).ConfigureAwait(false),
                "Redis" => await TestRedisAsync(host, port, ct).ConfigureAwait(false),
                "VNC" => await TestVncAsync(host, port, pass, ct).ConfigureAwait(false),
                _ => null,
            };

            // A scan that was cancelled never turns a half-finished check into a row.
            ct.ThrowIfCancellationRequested();

            if (check is not { } verdict)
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
                Status = DefaultCredentialEngine.ToTestStatus(verdict),
                ErrorDetailRecipe = verdict.Outcome == CredCheckOutcome.NotTested
                    ? () => NotTestedDetail(service, verdict, port)
                    : null,
                ConnectionFailed = verdict.Outcome == CredCheckOutcome.NotTested && verdict.StopsPort,
                HostKeyFingerprint = hostKeyFingerprint,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception stopped) when (ct.IsCancellationRequested)
        {
            // The user stopped the scan while a check was running: a library that ignores the token
            // (the SSH connect) fails with its own exception, which is the stop, not a failed scan.
            // The scanner's own timeouts never cancel the caller's token, so they are not caught here.
            // The original stays as the inner exception, so a programming error after a stop is kept.
            throw new OperationCanceledException(StoppedDuringCheckMessage, stopped, ct);
        }
        catch (Exception ex)
        {
            // Never the exception message: a library message can carry the whole command line,
            // and with it the credential being tested.
            return new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = CredTestStatus.Error,
                ErrorDetailRecipe = FailedCheckRecipe(ex, service, _localize),
            };
        }
    }

    /// <summary>
    /// The detail of a check that failed outside the service exchange: a fixed localized sentence
    /// chosen by the kind of exception, never its message, which can carry the command line.
    /// </summary>
    internal static string FailedCheckDetail(Exception ex, string service, Func<string, string> localize)
        => FailedCheckRecipe(ex, service, localize)();

    /// <summary>
    /// <see cref="FailedCheckDetail"/> as a recipe. It keeps the kind of the exception and not the
    /// exception, which the result would otherwise hold for as long as it is shown.
    /// </summary>
    private static Func<string> FailedCheckRecipe(Exception ex, string service, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(localize);
        bool timedOut = ex is Renci.SshNet.Common.SshOperationTimeoutException or TimeoutException;
        string typeName = ex.GetType().Name;
        return () => timedOut
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, localize(GatewayTimedOutDetailKey), service)
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, localize(CheckFailedDetailKey), service, typeName);
    }

    /// <summary>The localized text that says why a credential was not tested.</summary>
    internal string NotTestedDetail(string service, CredCheckResult check, int port = 0)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        return check.Reason switch
        {
            CredCheckNotTestedReason.TimedOut => string.Format(
                culture,
                _localize(TimedOutDetailKey),
                service,
                check.Cause ?? (DefaultCredentialEngine.ConnectTimeoutMs / MillisecondsPerSecond).ToString(culture)),
            CredCheckNotTestedReason.ConnectFailed => string.Format(
                culture, _localize(ConnectFailedDetailKey), service, check.Cause ?? string.Empty),
            CredCheckNotTestedReason.ConnectionLost => string.Format(
                culture, _localize(ConnectionLostDetailKey), service, check.Cause ?? string.Empty),
            CredCheckNotTestedReason.UnexpectedReply => string.Format(
                culture, _localize(UnexpectedReplyDetailKey), service),
            CredCheckNotTestedReason.AuthMethodNotOffered => string.Format(
                culture, _localize(AuthMethodNotOfferedDetailKey), service),
            CredCheckNotTestedReason.SnmpNoReply => string.Format(
                culture, _localize(SnmpNoReplyDetailKey), service),
            CredCheckNotTestedReason.PasswordNotSent => string.Format(
                culture, _localize(PasswordNotSentDetailKey), service),
            CredCheckNotTestedReason.GatewayToolMissing => string.Format(
                culture, _localize(GatewayToolMissingDetailKey), service),
            CredCheckNotTestedReason.NoAuthenticationRequired => string.Format(
                culture, _localize(NoAuthenticationRequiredDetailKey), service, port),
            _ => string.Format(culture, _localize(UnexpectedDetailKey), service),
        };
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
            ErrorDetailRecipe = () => refusal.Reason == ScanHostKeyRefusalReason.CheckFailed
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
    /// Probes the SNMP port over UDP: one SNMP GET with a random community. The host answering that
    /// nothing listens (the ICMP unreachable, a reset on receive) is closed; a reply or silence is
    /// open, since an agent that ignores an unknown community looks the same as no agent, and the
    /// community checks that follow decide.
    /// </summary>
    internal static async Task<bool> ProbeSnmpPortAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            var address = await ResolveUdpAddressAsync(host, ct).ConfigureAwait(false);
            if (address is null)
            {
                return false;
            }

            using var udp = new UdpClient(address.AddressFamily);
            udp.Connect(address, port);
            var community = Convert.ToHexString(RandomNumberGenerator.GetBytes(SnmpProbeCommunityBytes));
            var datagram = DefaultCredentialEngine.BuildSnmpProbeDatagram(community, RandomNumberGenerator.GetInt32(int.MaxValue));
            await udp.SendAsync(datagram, ct).ConfigureAwait(false);

            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.PortProbeTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                _ = await udp.ReceiveAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Silence: nothing says the port is closed.
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SocketException ex)
        {
            // Only the host's own ICMP answer says the port is closed; any other socket error says
            // nothing, so the community checks decide.
            return !DefaultCredentialEngine.IsUdpPortUnreachable(ex.SocketErrorCode);
        }
        catch (ArgumentException)
        {
            // An address or port the socket cannot use: nothing to test.
            return false;
        }
    }

    /// <summary>
    /// The address a UDP check talks to: the first IPv4 address of the host when there is one, else
    /// the first address, or null when the host has none.
    /// </summary>
    private static async Task<IPAddress?> ResolveUdpAddressAsync(string host, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            return null;
        }

        return Array.Find(addresses, static candidate => candidate.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses[0];
    }

    /// <summary>
    /// Tests SSH credentials using SSH.NET password authentication.
    /// </summary>
    private async Task<CredCheckResult> TestSshAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        // The host key arrives during key exchange, before any credential: a failure before it
        // stops the port, one after it does not.
        var hostKeyReceived = false;
        ForwardedPortLocal? forward = null;
        try
        {
            // Through a gateway the client dials a loopback forward that ends at the target; the
            // host key pin below stays keyed by the real target, never by the loopback endpoint.
            var connectHost = host;
            var connectPort = port;
            if (_tunnelClient is not null)
            {
                forward = await OpenForwardAsync(host, port, ct).ConfigureAwait(false);
                connectHost = LoopbackBinding.DefaultHost;
                connectPort = (int)forward.BoundPort;
            }

            var connInfo = new PasswordConnectionInfo(connectHost, connectPort, user, pass)
            {
                Timeout = TimeSpan.FromMilliseconds(SshConnectTimeoutMs),
            };

            using var client = new SshClient(connInfo);
            _hostKeyPins.Attach(client, host, port);
            client.HostKeyReceived += (_, _) => hostKeyReceived = true;
            await Task.Run(client.Connect, ct).ConfigureAwait(false);
            try
            {
                client.Disconnect();
            }
            catch (Exception)
            {
                // The login was accepted; a failed disconnect changes nothing.
            }

            return CredCheckResult.Accepted;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential: !hostKeyReceived);
        }
        finally
        {
            if (forward is not null)
            {
                await CloseForwardAsync(forward).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Opens a loopback forward on the gateway client that ends at the target. Adding and starting
    /// the forward is serialized with the gateway's other commands; the login that follows is not.
    /// </summary>
    private async Task<ForwardedPortLocal> OpenForwardAsync(string host, int port, CancellationToken ct)
    {
        var gatewayClient = _tunnelClient!;
        await _commandLock!.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var forward = new ForwardedPortLocal(LoopbackBinding.DefaultHost, 0, ForwardTargetHost.Unbracket(host), (uint)port);
            try
            {
                gatewayClient.AddForwardedPort(forward);
                forward.Start();
                return forward;
            }
            catch
            {
                forward.Dispose();
                throw;
            }
        }
        finally
        {
            _commandLock.Release();
        }
    }

    /// <summary>Stops and removes a forward opened by <see cref="OpenForwardAsync"/>; best effort.</summary>
    private async Task CloseForwardAsync(ForwardedPortLocal forward)
    {
        var gatewayClient = _tunnelClient;
        var gate = _commandLock;
        if (gatewayClient is null || gate is null)
        {
            forward.Dispose();
            return;
        }

        try
        {
            await gate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            forward.Dispose();
            return;
        }

        try
        {
            if (forward.IsStarted)
            {
                forward.Stop();
            }

            gatewayClient.RemoveForwardedPort(forward);
        }
        catch (Exception)
        {
            // Best-effort cleanup once the login attempt is over.
        }
        finally
        {
            forward.Dispose();
            gate.Release();
        }
    }

    /// <summary>
    /// Tests HTTP Basic Authentication by sending a request with an Authorization header. A success
    /// proves a credential only when the same port refuses a request that carries none: a port that
    /// answers a success to both needs no credential, so nothing was tested.
    /// </summary>
    internal async Task<CredCheckResult> TestHttpBasicAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        var beforeCredential = true;
        try
        {
            var credentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{pass}"));
            var reply = await ExchangeHttpAsync(host, port, credentials, () => beforeCredential = false, ct)
                .ConfigureAwait(false);
            var verdict = DefaultCredentialEngine.ClassifyHttpReply(reply);
            return verdict.Outcome == CredCheckOutcome.Accepted
                ? await ConfirmAuthenticationRequiredAsync(
                    host,
                    port,
                    verdict,
                    async probeCt => await ExchangeHttpAsync(host, port, credentials: null, onRequestSent: null, probeCt)
                        .ConfigureAwait(false),
                    ct).ConfigureAwait(false)
                : verdict;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential);
        }
    }

    /// <summary>
    /// Asks the port once, with no credential, what a success to a credential is worth. Only a
    /// refusal there (401, 403, 407) proves the port asks for a credential, so only then does the
    /// success stand. A 2xx means no credential is needed: every pair of the port would read the
    /// same, so the row is not tested and the port stops. Any other answer, or a probe that
    /// cannot be made, leaves the row not tested without stopping the port (the credential was
    /// sent). An answer received is kept for the scanner's life; a failed probe is not.
    /// </summary>
    private async Task<CredCheckResult> ConfirmAuthenticationRequiredAsync(
        string host,
        int port,
        CredCheckResult accepted,
        Func<CancellationToken, Task<string?>> probe,
        CancellationToken ct)
    {
        if (!_answersWithoutAuthentication.TryGetValue((host, port), out var answersWithout))
        {
            try
            {
                var reply = await probe(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(reply))
                {
                    return UnexpectedUnauthenticatedReply();
                }

                answersWithout = DefaultCredentialEngine.IsHttpUnauthenticatedSuccess(reply)
                    ? UnauthenticatedHttpAnswer.Succeeded
                    : DefaultCredentialEngine.IsHttpUnauthenticatedRefusal(reply)
                        ? UnauthenticatedHttpAnswer.Refused
                        : UnauthenticatedHttpAnswer.Other;
                _answersWithoutAuthentication[(host, port)] = answersWithout;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return UnexpectedUnauthenticatedReply();
            }
        }

        return answersWithout switch
        {
            UnauthenticatedHttpAnswer.Refused => accepted,
            UnauthenticatedHttpAnswer.Succeeded =>
                CredCheckResult.NotTested(CredCheckNotTestedReason.NoAuthenticationRequired, null, stopsPort: true),
            _ => UnexpectedUnauthenticatedReply(),
        };
    }

    /// <summary>The credential was sent and the port's answer without one proves nothing: not tested, port not stopped.</summary>
    private static CredCheckResult UnexpectedUnauthenticatedReply()
        => CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);

    /// <summary>
    /// Sends one HTTP request over a direct connection and returns the first bytes of the
    /// reply (empty when the peer closed without one). The request is the same with and without
    /// <paramref name="credentials"/>, which is the Basic value of the Authorization header.
    /// </summary>
    /// <param name="onRequestSent">Called just before the request is written, once any TLS handshake is done.</param>
    private async Task<string> ExchangeHttpAsync(
        string host,
        int port,
        string? credentials,
        Action? onRequestSent,
        CancellationToken ct)
    {
        var useTls = DefaultCredentialEngine.IsHttpTlsPort(port);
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

            var authorizationLine = credentials is null ? string.Empty : $"Authorization: Basic {credentials}\r\n";
            var request = $"GET / HTTP/1.0\r\nHost: {host}\r\n{authorizationLine}\r\n";
            onRequestSent?.Invoke();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), linked.Token).ConfigureAwait(false);

            var buffer = new byte[512];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            return read == 0 ? string.Empty : Encoding.ASCII.GetString(buffer, 0, read);
        }
        finally
        {
            if (ssl is not null)
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// A peer that closed the connection without a byte says nothing about the credential. It is
    /// not tested; it stops the port only when no credential had been sent yet.
    /// </summary>
    private static CredCheckResult EmptyReply(bool beforeCredential)
        => CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, beforeCredential);

    /// <summary>
    /// Tests one SNMP community over UDP. A parsed reply accepts it, any other datagram rejects it,
    /// the host's ICMP unreachable stops the port, and silence is not tested, unless this host
    /// already answered another community in this scan: an agent that answered once and is silent
    /// now is dropping a wrong community.
    /// </summary>
    private async Task<CredCheckResult> TestSnmpCommunityAsync(string host, int port, string community, CancellationToken ct)
    {
        var credentialSent = false;
        try
        {
            var address = await ResolveUdpAddressAsync(host, ct).ConfigureAwait(false);
            if (address is null)
            {
                return CredCheckResult.NotTested(CredCheckNotTestedReason.ConnectFailed, null, stopsPort: true);
            }

            credentialSent = true;
            var check = await UdpProbeEngine.QuerySnmpCommunityAsync(
                address,
                port,
                community,
                DefaultCredentialEngine.ConnectTimeoutMs,
                ct).ConfigureAwait(false);
            if (check.Outcome != CredCheckOutcome.NotTested)
            {
                // Any datagram back, a reply or not, says an agent is there.
                _snmpAnsweringHosts[(host.ToLowerInvariant(), port)] = true;
                return check;
            }

            return check.Reason == CredCheckNotTestedReason.SnmpNoReply && _snmpAnsweringHosts.ContainsKey((host.ToLowerInvariant(), port))
                ? CredCheckResult.Rejected
                : check;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The community is the credential and it is sent with the datagram.
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential: !credentialSent);
        }
    }

    /// <summary>
    /// Tests FTP credentials using USER/PASS commands.
    /// </summary>
    private async Task<CredCheckResult> TestFtpAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        var beforeCredential = true;
        try
        {
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var greeting = await ReadFtpReplyAsync(stream, linked.Token).ConfigureAwait(false);
            if (greeting.Reply is not { } greetingReply)
            {
                return greeting.Closed
                    ? EmptyReply(beforeCredential)
                    : CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, beforeCredential);
            }

            if (DefaultCredentialEngine.ClassifyFtpGreeting(greetingReply, stopsPort: beforeCredential) is { } badGreeting)
            {
                return badGreeting;
            }

            beforeCredential = false;
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"USER {user}\r\n"), linked.Token).ConfigureAwait(false);
            var userAnswer = await ReadFtpReplyAsync(stream, linked.Token).ConfigureAwait(false);
            if (userAnswer.Reply is not { } userReply)
            {
                return userAnswer.Closed
                    ? EmptyReply(beforeCredential)
                    : CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, beforeCredential);
            }

            if (DefaultCredentialEngine.ClassifyFtpUserReply(userReply) is { } userVerdict)
            {
                return userVerdict;
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"PASS {pass}\r\n"), linked.Token).ConfigureAwait(false);
            var passAnswer = await ReadFtpReplyAsync(stream, linked.Token).ConfigureAwait(false);
            return passAnswer.Reply is { } passReply
                ? DefaultCredentialEngine.ClassifyFtpPasswordReply(passReply)
                : passAnswer.Closed
                    ? EmptyReply(beforeCredential)
                    : CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, beforeCredential);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential);
        }
    }

    /// <summary>
    /// Reads one whole FTP reply: every line up to the final <c>ddd </c> line that carries the
    /// code of the first. The reply is null when the peer closed first (<c>Closed</c>), or when
    /// what it sent is not a reply or outgrew <see cref="DefaultCredentialEngine.FtpMaxReplyBytes"/>.
    /// </summary>
    private static async Task<(DefaultCredentialEngine.FtpReply? Reply, bool Closed)> ReadFtpReplyAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var buffer = new byte[DefaultCredentialEngine.FtpMaxReplyBytes];
        var received = new StringBuilder();
        while (received.Length < DefaultCredentialEngine.FtpMaxReplyBytes)
        {
            var read = await stream.ReadAsync(
                buffer.AsMemory(0, DefaultCredentialEngine.FtpMaxReplyBytes - received.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return (null, true);
            }

            received.Append(Encoding.ASCII.GetString(buffer, 0, read));
            switch (DefaultCredentialEngine.TryParseFtpReply(received.ToString(), 0, out var reply))
            {
                case DefaultCredentialEngine.FtpReplyParse.Complete:
                    return (reply, false);
                case DefaultCredentialEngine.FtpReplyParse.Invalid:
                    return (null, false);
            }
        }

        return (null, false);
    }

    /// <summary>
    /// Tests Telnet credentials by sending username and password after the initial prompt.
    /// </summary>
    private async Task<CredCheckResult> TestTelnetAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        var beforeCredential = true;
        try
        {
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(TelnetExchangeTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();
            var buffer = new byte[1024];

            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return EmptyReply(beforeCredential);
            }

            await Task.Delay(500, linked.Token).ConfigureAwait(false);
            if (stream.DataAvailable)
            {
                _ = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            }

            beforeCredential = false;
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{user}\r\n"), linked.Token).ConfigureAwait(false);
            await Task.Delay(500, linked.Token).ConfigureAwait(false);
            read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return EmptyReply(beforeCredential);
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{pass}\r\n"), linked.Token).ConfigureAwait(false);
            await Task.Delay(500, linked.Token).ConfigureAwait(false);
            read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return EmptyReply(beforeCredential);
            }

            return DefaultCredentialEngine.ClassifyTelnetReply(buffer, read);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential);
        }
    }

    /// <summary>
    /// Runs the check of an nc service on the gateway. The failures of the gateway channel are not
    /// caught here: they reach the catch of <see cref="TestCredentialAsync"/>, which reports them
    /// without the exception message.
    /// </summary>
    private async Task<CredCheckResult> TestGatewayNcAsync(
        string host,
        int port,
        string service,
        string user,
        string pass,
        CancellationToken ct)
    {
        return service switch
        {
            "HTTP" => await TestGatewayHttpAsync(host, port, user, pass, ct).ConfigureAwait(false),
            "FTP" => await TestGatewayFtpAsync(host, port, user, pass, ct).ConfigureAwait(false),
            "Telnet" => await TestGatewayTelnetAsync(host, port, user, pass, ct).ConfigureAwait(false),
            _ => await TestGatewayRedisAsync(host, port, ct).ConfigureAwait(false),
        };
    }

    /// <summary>
    /// Tests FTP credentials through the gateway: the whole login is piped at once, so a connection
    /// that is not made does not stop the port.
    /// </summary>
    private async Task<CredCheckResult> TestGatewayFtpAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        return await RunGatewayCheckAsync(
            BuildGatewayFtpCommand(host, port, user, pass),
            static output => string.IsNullOrWhiteSpace(output)
                ? EmptyReply(beforeCredential: false)
                : DefaultCredentialEngine.ClassifyFtpTranscript(output, greetingStopsPort: false),
            connectFailureStopsPort: false,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Tests Telnet credentials through the gateway: both lines are piped at once, so a connection
    /// that is not made does not stop the port.
    /// </summary>
    private async Task<CredCheckResult> TestGatewayTelnetAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        return await RunGatewayCheckAsync(
            BuildGatewayTelnetCommand(host, port, user, pass),
            static output => string.IsNullOrWhiteSpace(output)
                ? EmptyReply(beforeCredential: false)
                : DefaultCredentialEngine.ClassifyTelnetHexDump(output),
            connectFailureStopsPort: false,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Tests Redis through the gateway. No credential is sent, so a connection that is not made
    /// stops the port.
    /// </summary>
    private async Task<CredCheckResult> TestGatewayRedisAsync(string host, int port, CancellationToken ct)
    {
        return await RunGatewayCheckAsync(
            BuildGatewayRedisCommand(host, port),
            static output => string.IsNullOrWhiteSpace(output)
                ? EmptyReply(beforeCredential: false)
                : DefaultCredentialEngine.ClassifyRedisReply(output, stopsPort: false),
            connectFailureStopsPort: true,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Tests HTTP Basic Authentication through the gateway. As on a direct connection, a success
    /// proves a credential only when the same port refuses a request that carries none.
    /// </summary>
    private async Task<CredCheckResult> TestGatewayHttpAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        var credentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{pass}"));
        var verdict = await RunGatewayCheckAsync(
            BuildGatewayHttpCommand(host, port, credentials),
            static output => DefaultCredentialEngine.ClassifyHttpReply(output.Trim()),
            connectFailureStopsPort: false,
            ct).ConfigureAwait(false);
        if (verdict.Outcome != CredCheckOutcome.Accepted)
        {
            return verdict;
        }

        return await ConfirmAuthenticationRequiredAsync(
            host,
            port,
            verdict,
            async probeCt =>
            {
                var exchange = await RunGatewayExchangeAsync(
                    BuildGatewayHttpCommand(host, port, credentials: null),
                    probeCt).ConfigureAwait(false);
                return exchange.Kind == TunnelExchangeKind.Completed ? exchange.Output.Trim() : null;
            },
            ct).ConfigureAwait(false);
    }

    private async Task<CredCheckResult> RunGatewayCheckAsync(
        string command,
        Func<string, CredCheckResult> classifyOutput,
        bool connectFailureStopsPort,
        CancellationToken ct)
    {
        var exchange = await RunGatewayExchangeAsync(command, ct).ConfigureAwait(false);
        return DefaultCredentialEngine.ClassifyTunnelExchange(exchange, classifyOutput, connectFailureStopsPort);
    }

    /// <summary>
    /// Runs one exchange on the gateway and reads its exit status and output. A command the
    /// gateway did not finish in time is a late exchange, never a failure of the gateway channel.
    /// </summary>
    private async Task<TunnelExchange> RunGatewayExchangeAsync(string command, CancellationToken ct)
    {
        try
        {
            var output = await ExecuteTunnelCommandAsync(
                DefaultCredentialEngine.BuildTunnelExchangeScript(command),
                DefaultCredentialEngine.GatewayExchangeTimeoutMs,
                ct).ConfigureAwait(false);
            return DefaultCredentialEngine.ParseTunnelExchange(output);
        }
        catch (Renci.SshNet.Common.SshOperationTimeoutException) when (!ct.IsCancellationRequested)
        {
            return TunnelExchange.TimedOut;
        }
    }

    /// <summary>
    /// The command that runs the nc pipeline <paramref name="ncPipeline"/> on the gateway and pipes
    /// what it printed to <paramref name="reader"/>, and exits with the status of nc: a pipe after
    /// nc would otherwise hide that nc is missing or could not connect. The status of nc travels
    /// on a spare descriptor (4) while the reader writes to the saved standard output (3), so
    /// the bytes are never held in a shell variable (which drops NUL bytes) and the reader can
    /// stop reading early. POSIX shell only.
    /// </summary>
    private static string BuildGatewayNcCommand(string ncPipeline, string reader)
        => "exec 3>&1; nrc=$( { { " + ncPipeline + "; echo $? >&4; } | " + reader + " >&3; } 4>&1 ); exit ${nrc:-1}";

    private static string BuildGatewayNcPipeline(string feed, string host, int port)
        => $"{feed} | nc -w {DefaultCredentialEngine.GatewayNcWaitSeconds} {InputValidator.EscapeShellArg(host)} {port} 2>/dev/null";

    /// <summary>The gateway command of the HTTP check: one request, the first line of the reply.</summary>
    internal static string BuildGatewayHttpCommand(string host, int port, string? credentials)
    {
        ArgumentNullException.ThrowIfNull(host);
        var authorization = credentials is null ? string.Empty : $"Authorization: Basic {credentials}\\r\\n";
        var request =
            $"echo -e \"GET / HTTP/1.0\\r\\nHost: {InputValidator.EscapeForDoubleQuotedString(host)}\\r\\n{authorization}\\r\\n\"";
        return BuildGatewayNcCommand(BuildGatewayNcPipeline(request, host, port), "head -1");
    }

    /// <summary>The gateway command of the FTP check: the whole login, read back as a transcript.</summary>
    internal static string BuildGatewayFtpCommand(string host, int port, string user, string pass)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(pass);
        var login =
            $"echo -e \"USER {InputValidator.EscapeForDoubleQuotedString(user)}\\r\\nPASS {InputValidator.EscapeForDoubleQuotedString(pass)}\\r\\nQUIT\\r\\n\"";
        return BuildGatewayNcPipeline(login, host, port);
    }

    /// <summary>
    /// The gateway command of the Telnet check: user and password, the reply as a hex dump so no
    /// byte of the negotiation is lost to the text channel.
    /// </summary>
    internal static string BuildGatewayTelnetCommand(string host, int port, string user, string pass)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(pass);
        var login =
            $"echo -e \"{InputValidator.EscapeForDoubleQuotedString(user)}\\n{InputValidator.EscapeForDoubleQuotedString(pass)}\\n\"";
        return BuildGatewayNcCommand(BuildGatewayNcPipeline(login, host, port), "od -An -tx1 -v");
    }

    /// <summary>The gateway command of the Redis check: a PING, which carries no credential.</summary>
    internal static string BuildGatewayRedisCommand(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        return BuildGatewayNcPipeline("echo PING", host, port);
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
    /// The SNMP GET the gateway sends to the host with its own net-snmp client. The community is
    /// the credential and is shell-escaped like the host; options come before the positionals,
    /// and the command prints <see cref="GatewaySqlExpectedLine"/> only when the agent answered.
    /// </summary>
    internal static string BuildGatewaySnmpCommand(string host, string community)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(community);
        return $"snmpget -v2c -c {InputValidator.EscapeShellArg(community)} -t 2 -r 0 "
            + $"{InputValidator.EscapeShellArg(host)} {GatewaySnmpSystemDescriptionOid} >/dev/null 2>&1 && echo {GatewaySqlExpectedLine}";
    }

    /// <summary>
    /// Runs a gateway client (SQL or SNMP) and reads its exit status and result. Default
    /// credentials only when the client exited 0 and printed the expected line; a client that is
    /// not installed on the gateway, or printed nothing, is not tested rather than accepted or
    /// rejected. A timeout surfaces as an error through <see cref="TestCredentialAsync"/>.
    /// </summary>
    private async Task<CredTestStatus> TestGatewayCommandAsync(string command, CancellationToken ct)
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
    /// check is <see cref="TestGatewayCommandAsync"/>.
    /// </summary>
    private async Task<CredCheckResult> TestPostgreSqlAsync(
        string host,
        int port,
        string user,
        string pass,
        CancellationToken ct)
    {
        var beforeCredential = true;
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

            beforeCredential = false;
            await stream.WriteAsync(msg, linked.Token).ConfigureAwait(false);
            var buffer = new byte[1024];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);

            return read == 0
                ? EmptyReply(beforeCredential)
                : DefaultCredentialEngine.ClassifyPostgresReply(buffer, read);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential);
        }
    }

    /// <summary>
    /// Tests Redis connectivity.
    /// </summary>
    private async Task<CredCheckResult> TestRedisAsync(string host, int port, CancellationToken ct)
    {
        // No credential is ever sent: a PING is not one, so every failure is before a credential.
        var beforeCredential = true;
        try
        {
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultCredentialEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes("PING\r\n"), linked.Token).ConfigureAwait(false);
            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return EmptyReply(beforeCredential);
            }

            var response = Encoding.ASCII.GetString(buffer, 0, read);

            return DefaultCredentialEngine.ClassifyRedisReply(response, stopsPort: beforeCredential);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential);
        }
    }

    /// <summary>
    /// Tests VNC no-auth mode over a direct connection. Through a gateway the check is reported as
    /// not supported (see <see cref="TestCredentialAsync"/>).
    /// </summary>
    private async Task<CredCheckResult> TestVncAsync(string host, int port, string pass, CancellationToken ct)
    {
        _ = pass;

        try
        {
            // The gateway route never reaches here: TestCredentialAsync reports it as not supported.
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(VncExchangeTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return EmptyReply(beforeCredential: true);
            }

            if (!DefaultCredentialEngine.TryParseVncBanner(buffer, read, out var serverMinor))
            {
                // Not an RFB banner: the port is not a VNC server, whatever the password.
                return EmptyReply(beforeCredential: true);
            }

            await stream.WriteAsync(DefaultCredentialEngine.BuildVncVersionReply(serverMinor), linked.Token)
                .ConfigureAwait(false);
            read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            return read == 0
                ? EmptyReply(beforeCredential: true)
                : DefaultCredentialEngine.ClassifyVncHandshake(buffer, read, serverMinor, stopsPort: true);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The password is never sent, so every failure is before a credential.
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential: true);
        }
    }
}
