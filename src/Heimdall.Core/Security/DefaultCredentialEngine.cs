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

using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.Core.Security;

/// <summary>
/// Credential test result status.
/// </summary>
public enum CredTestStatus
{
    /// <summary>Default or factory credential was accepted.</summary>
    Default,

    /// <summary>Credential was rejected or changed.</summary>
    Changed,

    /// <summary>Credential test failed due to an operational error.</summary>
    Error,

    /// <summary>
    /// The check cannot log in to this service from here, so nothing was tested. Neither a
    /// default credential nor a rejection.
    /// </summary>
    NotSupported
}

/// <summary>What a query run through the gateway says about a credential.</summary>
public enum TunnelQueryOutcome
{
    /// <summary>The client exited 0 and printed the query's result.</summary>
    Accepted,

    /// <summary>The client ran and did not log in.</summary>
    Rejected,

    /// <summary>The client did not run (missing, not executable, timed out): nothing was tested.</summary>
    NotRun
}

/// <summary>What a command run through the gateway as an exchange with a service came to.</summary>
public enum TunnelExchangeKind
{
    /// <summary>The command ran and exited 0, or printed something whatever its exit status.</summary>
    Completed,

    /// <summary>The command, or a tool it needs, is missing or not executable on the gateway (exit 126 or 127).</summary>
    ToolMissing,

    /// <summary>The command failed and printed nothing: the connection to the service was not made.</summary>
    ConnectFailed,

    /// <summary>The gateway did not finish the command in time.</summary>
    TimedOut,

    /// <summary>The output does not start with the exit status line: nothing can be read from it.</summary>
    Malformed
}

/// <summary>
/// What a gateway exchange printed, read by <see cref="DefaultCredentialEngine.ParseTunnelExchange"/>.
/// </summary>
/// <param name="Kind">What the exchange came to.</param>
/// <param name="Status">The exit status of the command, or 0 when none was read.</param>
/// <param name="Output">What the command wrote, after the exit status line.</param>
public readonly record struct TunnelExchange(TunnelExchangeKind Kind, int Status, string Output)
{
    /// <summary>An exchange the gateway did not finish in time.</summary>
    public static TunnelExchange TimedOut { get; } = new(TunnelExchangeKind.TimedOut, 0, string.Empty);
}

/// <summary>
/// Immutable result of a single default-credential test.
/// </summary>
public sealed class CredTestResultDto
{
    public required string Service { get; init; }

    public required int Port { get; init; }

    public required string Username { get; init; }

    public required string Password { get; init; }

    public required CredTestStatus Status { get; init; }

    private readonly string? _errorDetail;
    private readonly LocalizedText? _errorDetailRecipe;

    /// <summary>
    /// Why the check failed or did not run, in the current language when it was given as
    /// <see cref="ErrorDetailRecipe"/>.
    /// </summary>
    public string? ErrorDetail
    {
        get => _errorDetailRecipe?.Value ?? _errorDetail;
        init => _errorDetail = value;
    }

    /// <summary>
    /// How <see cref="ErrorDetail"/> is worded, so that a row already shown, copied or exported
    /// follows a language change. Null for a result without a detail.
    /// </summary>
    public Func<string>? ErrorDetailRecipe
    {
        init => _errorDetailRecipe = value is null ? null : new LocalizedText(value);
    }

    /// <summary>
    /// The SHA-256 fingerprint of the SSH host key the scan saw (or refused), when the check ran
    /// over SSH. Null for every other service.
    /// </summary>
    public string? HostKeyFingerprint { get; init; }

    /// <summary>
    /// True when the SSH check did not run because the host key was not accepted (refused, or the
    /// trust check itself failed): no credential was sent, so the service was not tested.
    /// </summary>
    public bool HostKeyRefused { get; init; }

    /// <summary>
    /// True when the check ended with status <see cref="CredTestStatus.Error"/>, or Not tested for a
    /// page that needs no authentication or a VNC server that asks for a password the check does not
    /// send, because the service could not be reached before any credential was sent (connection
    /// refused, unreachable, DNS, connect timeout, TLS handshake, no greeting) or answers without
    /// one: the credentials were not tested, and the remaining credentials of the port would fail
    /// the same way, so none is tried. A PostgreSQL password request and an SSH server without
    /// password login are Not tested too, but leave this false: the other pairs are still tried.
    /// </summary>
    public bool ConnectionFailed { get; init; }
}

/// <summary>
/// Pure helpers for default credential scanning.
/// </summary>
public static class DefaultCredentialEngine
{
    public const int ConnectTimeoutMs = 5000;
    public const int RateLimitDelayMs = 1000;
    public const int MaxConcurrentServices = 3;
    public const int PortProbeTimeoutMs = 2000;

    /// <summary>How long the gateway's nc waits for the connection and for the final read.</summary>
    public const int GatewayNcWaitSeconds = 5;

    /// <summary>What the gateway command is given beyond nc's own wait before it is called late.</summary>
    public const int GatewayCommandGraceSeconds = 3;

    /// <summary>The time a gateway exchange is given: nc's wait plus the grace.</summary>
    public const int GatewayExchangeTimeoutMs = (GatewayNcWaitSeconds + GatewayCommandGraceSeconds) * MillisecondsPerSecond;

    private const int MillisecondsPerSecond = 1000;

    /// <summary>
    /// The services whose login cannot be tested over a direct connection: MySQL and MSSQL are
    /// tested only through a gateway's own client. A greeting alone says nothing about a credential.
    /// </summary>
    private static readonly string[] DirectCheckUnsupportedServices = ["MySQL", "MSSQL"];

    /// <summary>
    /// The services whose login cannot be tested through a gateway: the VNC check there only
    /// probed the port, and an open port says nothing about a password.
    /// </summary>
    private static readonly string[] GatewayCheckUnsupportedServices = ["VNC"];

    private static readonly string[] GatewayNcServices = ["HTTP", "FTP", "Telnet", "Redis"];

    private const string HttpService = "HTTP";
    private const string HttpVersionPrefix = "HTTP/";
    private const int HttpStatusDigits = 3;
    private const int HttpFirstSuccessStatus = 200;
    private const int HttpFirstClientErrorStatus = 400;
    private const int HttpUnauthorizedStatus = 401;
    private const int HttpForbiddenStatus = 403;
    private const int HttpProxyAuthRequiredStatus = 407;
    private const int HttpFirstRedirectStatus = 300;

    private const string FtpLoginAcceptedCode = "230";
    private const int FtpReplyCodeLength = 3;
    private const int FtpServiceReadyCode = 220;
    private const int FtpLoginAcceptedStatus = 230;
    private const int FtpCommandSuperfluousStatus = 202;
    private const int FtpNotLoggedInStatus = 530;
    private const int FtpPasswordNeededStatus = 331;
    private const int FtpAccountNeededStatus = 332;
    private const int FtpTranscriptReplies = 3;

    /// <summary>The most bytes read for one FTP reply before it is called not an FTP reply.</summary>
    public const int FtpMaxReplyBytes = 4096;

    private const string RedisPongReply = "+PONG";
    private const string RedisErrorPrefix = "-";
    private static readonly string[] RedisCredentialErrors = ["NOAUTH", "WRONGPASS", "NOPERM", "DENIED"];

    private const byte PostgresErrorMessage = (byte)'E';
    private const byte PostgresSqlStateField = (byte)'C';
    private const int PostgresAuthenticationCleartext = 3;
    private const int PostgresAuthenticationMd5 = 5;
    private const int PostgresAuthenticationSasl = 10;
    private const string PostgresInvalidAuthorizationClass = "28";

    private const byte TelnetIac = 255;
    private const byte TelnetSubnegotiation = 250;
    private const byte TelnetSubnegotiationEnd = 240;
    private const byte TelnetWill = 251;
    private const byte TelnetDont = 254;
    private const byte TelnetFirstPrintable = 0x20;
    private const byte TelnetLastPrintable = 0x7E;

    private const byte PostgresAuthenticationMessage = (byte)'R';
    private const int PostgresAuthenticationMessageLength = 8;
    private const int PostgresAuthenticationOk = 0;
    private const int PostgresMinReplyBytes = 9;

    private const int VncBannerLength = 12;
    private const string VncBannerPrefix = "RFB ";
    private const int VncSupportedMajor = 3;
    private const int VncMajorStart = 4;
    private const int VncVersionDigits = 3;
    private const int VncDotIndex = 7;
    private const int VncMinorStart = 8;
    private const int VncFirstSecurityTypeListMinor = 7;
    private const int VncFirstVersion38Minor = 8;
    private const byte VncSecurityTypeInvalid = 0;
    private const byte VncSecurityTypeNone = 1;
    private const byte VncSecurityTypeVncAuth = 2;

    private const byte SnmpSequenceTag = 0x30;
    private const byte SnmpIntegerTag = 0x02;
    private const byte SnmpOctetStringTag = 0x04;
    private const byte SnmpNullTag = 0x05;
    private const byte SnmpOidTag = 0x06;
    private const byte SnmpGetRequestTag = 0xA0;
    private const byte SnmpVersion2c = 1;
    private const int SnmpMaxShortLength = 127;
    private const int SnmpRequestIdBytes = 4;
    private const byte SnmpRequestIdSignMask = 0x7F;
    private const int BitsPerByte = 8;

    /// <summary>The longest community the probe datagram carries, so every length stays one byte.</summary>
    public const int SnmpProbeMaxCommunityLength = 64;

    /// <summary>The sysDescr object identifier (1.3.6.1.2.1.1.1.0) in its encoded form.</summary>
    private static readonly byte[] SnmpSystemDescriptionOid = [0x2B, 0x06, 0x01, 0x02, 0x01, 0x01, 0x01, 0x00];

    private const string TunnelExitStatusPrefix = "RC=";
    private const string TunnelExitStatusSuccess = "RC=0";
    private const int ShellCommandNotExecutableStatus = 126;
    private const int ShellCommandNotFoundStatus = 127;

    private const string TunnelExchangeCausePrefix = "nc exit ";

    private static readonly char[] TelnetPromptCharacters = ['$', '#', '>'];
    private static readonly string[] TelnetRefusalMarkers = ["incorrect", "failed", "denied"];

    /// <summary>
    /// The shell script that runs <paramref name="command"/> on the gateway and prints its exit
    /// status on the first line (<c>RC=n</c>), then everything it wrote. Read back with
    /// <see cref="ClassifyTunnelQuery"/>: success is a positive marker, never the absence of an
    /// error word.
    /// </summary>
    /// <param name="command">The command line, with every argument already shell-escaped.</param>
    public static string BuildTunnelQueryScript(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return "out=$(" + command + " 2>&1); rc=$?; printf 'RC=%s\\n%s\\n' \"$rc\" \"$out\"";
    }

    /// <summary>
    /// The shell script that runs <paramref name="command"/> on the gateway as an exchange with a
    /// service and prints its exit status on the first line (<c>RC=n</c>), then what it wrote on
    /// standard output. Standard error is not merged: a message of the tool can carry the command
    /// line, and with it the credential. Read back with <see cref="ParseTunnelExchange"/>.
    /// </summary>
    /// <param name="command">The command line, with every argument already shell-escaped.</param>
    public static string BuildTunnelExchangeScript(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return "rc=0; out=$( " + command + " ) || rc=$?; printf 'RC=%s\\n%s\\n' \"$rc\" \"$out\"";
    }

    /// <summary>
    /// Reads the output of <see cref="BuildTunnelExchangeScript"/>. An output that does not start
    /// with the exit status line is malformed; exit 126 or 127 is a missing tool; any other
    /// failure that printed nothing is a connection that was not made; the rest is a completed
    /// exchange, whose output is read by the check of the service.
    /// </summary>
    /// <param name="scriptOutput">What the gateway printed.</param>
    public static TunnelExchange ParseTunnelExchange(string? scriptOutput)
    {
        var text = (scriptOutput ?? string.Empty).TrimStart();
        if (!text.StartsWith(TunnelExitStatusPrefix, StringComparison.Ordinal))
        {
            return new TunnelExchange(TunnelExchangeKind.Malformed, 0, string.Empty);
        }

        var lineEnd = text.IndexOf('\n', StringComparison.Ordinal);
        var statusText = (lineEnd < 0 ? text : text[..lineEnd]).Trim();
        if (!int.TryParse(
                statusText[TunnelExitStatusPrefix.Length..],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var status))
        {
            return new TunnelExchange(TunnelExchangeKind.Malformed, 0, string.Empty);
        }

        var output = lineEnd < 0 ? string.Empty : text[(lineEnd + 1)..];
        if (status is ShellCommandNotExecutableStatus or ShellCommandNotFoundStatus)
        {
            return new TunnelExchange(TunnelExchangeKind.ToolMissing, status, string.Empty);
        }

        return status != 0 && string.IsNullOrWhiteSpace(output)
            ? new TunnelExchange(TunnelExchangeKind.ConnectFailed, status, string.Empty)
            : new TunnelExchange(TunnelExchangeKind.Completed, status, output);
    }

    /// <summary>
    /// The verdict of a check that ran its exchange on the gateway. A completed exchange is read
    /// by <paramref name="classifyOutput"/>; a missing tool, a connection that was not made, a
    /// late command and an unreadable output are not tested, none of them a rejection. A missing
    /// tool stops the port (every other pair would run the same missing command); a late command
    /// carries the seconds it was given as its cause.
    /// </summary>
    /// <param name="exchange">What the exchange came to.</param>
    /// <param name="classifyOutput">The check of the service, applied to what the command wrote.</param>
    /// <param name="connectFailureStopsPort">
    /// Whether a connection that was not made stops the port: only when no credential was sent on this route.
    /// </param>
    public static CredCheckResult ClassifyTunnelExchange(
        TunnelExchange exchange,
        Func<string, CredCheckResult> classifyOutput,
        bool connectFailureStopsPort)
    {
        ArgumentNullException.ThrowIfNull(classifyOutput);

        return exchange.Kind switch
        {
            TunnelExchangeKind.Completed => classifyOutput(exchange.Output),
            TunnelExchangeKind.ToolMissing => CredCheckResult.NotTested(
                CredCheckNotTestedReason.GatewayToolMissing, null, stopsPort: true),
            TunnelExchangeKind.ConnectFailed => CredCheckResult.NotTested(
                CredCheckNotTestedReason.ConnectFailed,
                TunnelExchangeCausePrefix + exchange.Status.ToString(CultureInfo.InvariantCulture),
                connectFailureStopsPort),
            TunnelExchangeKind.TimedOut => CredCheckResult.NotTested(
                CredCheckNotTestedReason.TimedOut,
                (GatewayExchangeTimeoutMs / MillisecondsPerSecond).ToString(CultureInfo.InvariantCulture),
                stopsPort: false),
            _ => CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false),
        };
    }

    /// <summary>
    /// Reads the output of <see cref="BuildTunnelQueryScript"/>. A login is accepted only when the
    /// command exited 0 and printed <paramref name="expectedLine"/> as a line of its own, which is
    /// what the query it ran returns. A missing client (<c>command not found</c>, exit 126 or
    /// 127), empty output or output without the exit status line (a timeout) say nothing about the
    /// credential and are <see cref="TunnelQueryOutcome.NotRun"/>.
    /// </summary>
    /// <param name="output">What the gateway printed.</param>
    /// <param name="expectedLine">The result of the query, such as <c>1</c> for <c>SELECT 1</c>.</param>
    public static TunnelQueryOutcome ClassifyTunnelQuery(string? output, string expectedLine)
    {
        ArgumentNullException.ThrowIfNull(expectedLine);

        if (string.IsNullOrWhiteSpace(output))
        {
            return TunnelQueryOutcome.NotRun;
        }

        var lines = output.Split('\n').Select(static line => line.Trim()).ToArray();
        var statusLine = lines.FirstOrDefault(static line => line.Length > 0) ?? string.Empty;
        if (!statusLine.StartsWith(TunnelExitStatusPrefix, StringComparison.Ordinal))
        {
            return TunnelQueryOutcome.NotRun;
        }

        if (string.Equals(statusLine, TunnelExitStatusSuccess, StringComparison.Ordinal))
        {
            return lines.Skip(1).Contains(expectedLine, StringComparer.Ordinal)
                ? TunnelQueryOutcome.Accepted
                : TunnelQueryOutcome.Rejected;
        }

        if (!int.TryParse(
                statusLine[TunnelExitStatusPrefix.Length..],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var status))
        {
            return TunnelQueryOutcome.NotRun;
        }

        return status is ShellCommandNotExecutableStatus or ShellCommandNotFoundStatus
            ? TunnelQueryOutcome.NotRun
            : TunnelQueryOutcome.Rejected;
    }

    /// <summary>
    /// Whether what a Telnet service printed after the credentials is a shell or device prompt:
    /// a prompt character and none of the refusal words. A banner or a blank line is not a login.
    /// </summary>
    public static bool IsTelnetLoginAccepted(string? response)
    {
        if (string.IsNullOrEmpty(response))
        {
            return false;
        }

        return TelnetRefusalMarkers.All(marker => !response.Contains(marker, StringComparison.OrdinalIgnoreCase))
            && response.IndexOfAny(TelnetPromptCharacters) >= 0;
    }

    /// <summary>Whether a check of the service through a gateway has no login behind it.</summary>
    public static bool IsGatewayCheckUnsupported(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return GatewayCheckUnsupportedServices.Contains(service, StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether a check of the service on this port through a gateway has no login behind it: the
    /// services of <see cref="IsGatewayCheckUnsupported(string)"/>, and HTTP on a TLS port, which
    /// the gateway's nc cannot speak.
    /// </summary>
    public static bool IsGatewayCheckUnsupported(string service, int port)
    {
        ArgumentNullException.ThrowIfNull(service);
        return IsGatewayCheckUnsupported(service) || IsGatewayHttpTls(service, port);
    }

    /// <summary>
    /// Whether the check is HTTP on a TLS port: through a gateway it would need TLS from nc, which
    /// cannot, so it is not run there.
    /// </summary>
    public static bool IsGatewayHttpTls(string service, int port)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service == HttpService && IsHttpTlsPort(port);
    }

    /// <summary>
    /// Whether the check of the service through a gateway is an exchange run by the gateway's nc
    /// (HTTP, FTP, Telnet, Redis), read from its exit status and output.
    /// </summary>
    public static bool IsGatewayNcService(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return GatewayNcServices.Contains(service, StringComparer.Ordinal);
    }

    /// <summary>Whether an HTTP service on this port is spoken over TLS.</summary>
    public static bool IsHttpTlsPort(int port) => port is DefaultPorts.HttpsStd or DefaultPorts.HttpsAlt;

    /// <summary>
    /// The row status of a check's verdict. A check that could not run because the gateway has no
    /// nc is not supported on this route, a page that answers without authentication has no login
    /// to test, a server that asks for a password the check does not send (PostgreSQL, VNC) never
    /// saw the credential, and an SSH server that offers no password login never saw it either:
    /// all are shown as not tested. Any other check that reached no verdict is an error row.
    /// </summary>
    public static CredTestStatus ToTestStatus(CredCheckResult verdict) => verdict.Outcome switch
    {
        CredCheckOutcome.Accepted => CredTestStatus.Default,
        CredCheckOutcome.Rejected => CredTestStatus.Changed,
        _ when verdict.Reason is CredCheckNotTestedReason.GatewayToolMissing
            or CredCheckNotTestedReason.NoAuthenticationRequired
            or CredCheckNotTestedReason.PasswordNotSent
            or CredCheckNotTestedReason.AuthMethodNotOffered => CredTestStatus.NotSupported,
        _ => CredTestStatus.Error,
    };

    /// <summary>Whether a direct (no gateway) check of the service has no login behind it.</summary>
    public static bool IsDirectCheckUnsupported(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return DirectCheckUnsupportedServices.Contains(service, StringComparer.Ordinal);
    }

    /// <summary>
    /// Checks if an HTTP status line indicates successful authentication.
    /// </summary>
    /// <remarks>
    /// The text comes from the scanned host. Only a real status line counts: it starts with
    /// <c>HTTP/</c> and carries a three-digit code. Before, any line whose second word parsed as
    /// 200 to 399 passed, so an SSH or FTP banner reading <c>... 200 ...</c>, or a signed number,
    /// was reported as accepted credentials.
    /// </remarks>
    public static bool IsHttpSuccessResponse(string responseLine)
        => TryParseHttpStatus(responseLine, out var statusCode)
            && statusCode is >= HttpFirstSuccessStatus and < HttpFirstClientErrorStatus;

    /// <summary>
    /// Reads what a web server answered to a request that carried a credential. A success status is
    /// accepted; only 401, 403 and 407 say the credential was refused. Every other answer (400,
    /// 404, 408, 429, a 5xx, nothing at all, or text that is not an HTTP status line) says nothing
    /// about the credential: it is <see cref="CredCheckOutcome.NotTested"/>.
    /// </summary>
    /// <param name="response">The first bytes the server sent, or its status line.</param>
    public static CredCheckResult ClassifyHttpReply(string? response)
    {
        if (IsHttpSuccessResponse(response ?? string.Empty))
        {
            return CredCheckResult.Accepted;
        }

        return TryParseHttpStatus(response ?? string.Empty, out var statusCode)
            && statusCode is HttpUnauthorizedStatus or HttpForbiddenStatus or HttpProxyAuthRequiredStatus
                ? CredCheckResult.Rejected
                : CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);
    }

    /// <summary>
    /// Whether what a web server answered to a request that carried no credential is a success
    /// (a 2xx status line). A server that answers so needs no credential: a "success" to a
    /// request that carried one proves nothing about it.
    /// </summary>
    /// <param name="response">The first bytes the server sent, or its status line.</param>
    public static bool IsHttpUnauthenticatedSuccess(string? response)
        => TryParseHttpStatus(response ?? string.Empty, out var statusCode)
            && statusCode is >= HttpFirstSuccessStatus and < HttpFirstRedirectStatus;

    /// <summary>
    /// Whether what a web server answered to a request that carried no credential is a refusal
    /// (401, 403 or 407). Only that answer proves the port asks for a credential: a redirect, a
    /// 404, a 5xx, nothing at all or text that is not an HTTP status line says nothing about it.
    /// </summary>
    /// <param name="response">The first bytes the server sent, or its status line.</param>
    public static bool IsHttpUnauthenticatedRefusal(string? response)
        => TryParseHttpStatus(response ?? string.Empty, out var statusCode)
            && statusCode is HttpUnauthorizedStatus or HttpForbiddenStatus or HttpProxyAuthRequiredStatus;

    private static bool TryParseHttpStatus(string responseLine, out int statusCode)
    {
        statusCode = 0;
        if (string.IsNullOrEmpty(responseLine))
        {
            return false;
        }

        // A buffered read holds the status line, the headers and the start of the body.
        var lineEnd = responseLine.IndexOfAny(['\r', '\n']);
        var statusLine = lineEnd < 0 ? responseLine : responseLine[..lineEnd];
        if (!statusLine.StartsWith(HttpVersionPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = statusLine.Split(' ', 3);
        if (parts.Length < 2
            || parts[1].Length != HttpStatusDigits
            || !parts[1].All(char.IsAsciiDigit))
        {
            return false;
        }

        statusCode = int.Parse(parts[1], CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>
    /// Checks whether FTP output holds a "230" (user logged in) reply: a line that starts with the
    /// code and is followed by a space, a hyphen or the end of the line.
    /// </summary>
    /// <remarks>
    /// A substring search for "230" also matched a refusal that happened to contain the digits
    /// ("530 Login incorrect ... 2300").
    /// </remarks>
    public static bool IsFtpLoginAccepted(string reply)
    {
        if (string.IsNullOrEmpty(reply))
        {
            return false;
        }

        foreach (var rawLine in reply.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith(FtpLoginAcceptedCode, StringComparison.Ordinal)
                && (line.Length == FtpReplyCodeLength || line[FtpReplyCodeLength] is ' ' or '-'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks whether the first bytes a PostgreSQL server sent are an AuthenticationOk message:
    /// <c>R</c>, a length of 8 and an authentication code of 0.
    /// </summary>
    public static bool IsPostgresAuthenticationOk(byte[] reply, int length)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (length < PostgresMinReplyBytes || length > reply.Length || reply[0] != PostgresAuthenticationMessage)
        {
            return false;
        }

        var messageLength = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(1, sizeof(int)));
        var code = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(1 + sizeof(int), sizeof(int)));
        return messageLength == PostgresAuthenticationMessageLength && code == PostgresAuthenticationOk;
    }

    /// <summary>
    /// Reads a VNC protocol banner (<c>RFB 003.008</c> and a line feed). Only the first 12 bytes of
    /// the read are looked at; whatever follows is not part of the banner.
    /// </summary>
    /// <param name="reply">The bytes read from the server.</param>
    /// <param name="length">How many of them are valid.</param>
    /// <param name="minor">The minor version when the banner is valid.</param>
    public static bool TryParseVncBanner(byte[] reply, int length, out int minor)
    {
        ArgumentNullException.ThrowIfNull(reply);
        minor = 0;
        if (length < VncBannerLength || length > reply.Length)
        {
            return false;
        }

        var banner = Encoding.ASCII.GetString(reply, 0, VncBannerLength);
        if (!banner.StartsWith(VncBannerPrefix, StringComparison.Ordinal)
            || banner[VncDotIndex] != '.'
            || banner[VncBannerLength - 1] != '\n'
            || banner.AsSpan(VncMajorStart, VncVersionDigits).ContainsAnyExceptInRange('0', '9')
            || banner.AsSpan(VncMinorStart, VncVersionDigits).ContainsAnyExceptInRange('0', '9'))
        {
            return false;
        }

        var major = int.Parse(banner.AsSpan(VncMajorStart, VncVersionDigits), CultureInfo.InvariantCulture);
        if (major != VncSupportedMajor)
        {
            return false;
        }

        minor = int.Parse(banner.AsSpan(VncMinorStart, VncVersionDigits), CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>
    /// The version line a client answers with: the highest one this scanner speaks that the server
    /// offered, so a server announcing a version it has not been told about is still answered.
    /// </summary>
    public static byte[] BuildVncVersionReply(int serverMinor)
    {
        var minor = serverMinor >= VncFirstVersion38Minor
            ? VncFirstVersion38Minor
            : serverMinor >= VncFirstSecurityTypeListMinor ? VncFirstSecurityTypeListMinor : 3;
        return Encoding.ASCII.GetBytes($"{VncBannerPrefix}00{VncSupportedMajor}.00{minor}\n");
    }

    /// <summary>
    /// Checks whether the security handshake offers "None" (no password). From 3.7 the server sends a
    /// count and a list of types; 3.3 sends the single chosen type as four bytes.
    /// </summary>
    public static bool IsVncNoAuthOffered(byte[] reply, int length, int serverMinor)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (length < 1 || length > reply.Length)
        {
            return false;
        }

        if (serverMinor < VncFirstSecurityTypeListMinor)
        {
            return length >= sizeof(uint)
                && BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(0, sizeof(uint))) == VncSecurityTypeNone;
        }

        var count = reply[0];
        for (var index = 1; index <= count && index < length; index++)
        {
            if (reply[index] == VncSecurityTypeNone)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One complete FTP reply: its code, its whole text (every line) and where it ends in the input.</summary>
    /// <param name="Code">The three-digit reply code.</param>
    /// <param name="Text">The reply, from its first line to its final line.</param>
    /// <param name="End">The index just after the reply's last line in the parsed text.</param>
    public readonly record struct FtpReply(int Code, string Text, int End);

    /// <summary>What reading one FTP reply from a text found.</summary>
    public enum FtpReplyParse
    {
        /// <summary>A whole reply was read.</summary>
        Complete,

        /// <summary>The text ends inside a reply: more bytes could complete it.</summary>
        Incomplete,

        /// <summary>The text does not start with a reply line, so no byte can make it one.</summary>
        Invalid
    }

    /// <summary>
    /// Reads one FTP reply starting at <paramref name="start"/>. A reply is a line <c>ddd text</c>, or
    /// a first line <c>ddd-text</c> followed by any lines up to the final line <c>ddd text</c> that
    /// carries the same code.
    /// </summary>
    /// <param name="text">What the server sent so far.</param>
    /// <param name="start">Where the reply starts.</param>
    /// <param name="reply">The reply, when the result is <see cref="FtpReplyParse.Complete"/>.</param>
    public static FtpReplyParse TryParseFtpReply(string text, int start, out FtpReply reply)
    {
        ArgumentNullException.ThrowIfNull(text);
        reply = default;
        var code = -1;
        var position = start;
        while (position < text.Length)
        {
            var lineEnd = text.IndexOf('\n', position);
            if (lineEnd < 0)
            {
                return FtpReplyParse.Incomplete;
            }

            var line = text[position..lineEnd].TrimEnd('\r');
            var next = lineEnd + 1;
            var isReplyLine = TryReadFtpLineCode(line, out var lineCode, out var isFinal);
            if (code < 0)
            {
                if (!isReplyLine)
                {
                    return FtpReplyParse.Invalid;
                }

                code = lineCode;
            }

            if (isReplyLine && lineCode == code && isFinal)
            {
                reply = new FtpReply(code, text[start..next], next);
                return FtpReplyParse.Complete;
            }

            position = next;
        }

        return FtpReplyParse.Incomplete;
    }

    private static bool TryReadFtpLineCode(string line, out int code, out bool isFinal)
    {
        code = 0;
        isFinal = false;
        if (line.Length < FtpReplyCodeLength
            || line.AsSpan(0, FtpReplyCodeLength).ContainsAnyExceptInRange('0', '9'))
        {
            return false;
        }

        if (line.Length > FtpReplyCodeLength && line[FtpReplyCodeLength] is not (' ' or '-'))
        {
            return false;
        }

        code = int.Parse(line.AsSpan(0, FtpReplyCodeLength), NumberStyles.None, CultureInfo.InvariantCulture);
        isFinal = line.Length == FtpReplyCodeLength || line[FtpReplyCodeLength] == ' ';
        return true;
    }

    /// <summary>
    /// The verdict of the FTP greeting: it must be a 220, anything else is not an FTP server that is
    /// ready. Nothing has been sent yet, so the failure stops the port when the caller says so.
    /// </summary>
    /// <param name="greeting">The first reply the server sent.</param>
    /// <param name="stopsPort">Whether a bad greeting stops the port (no credential was sent).</param>
    /// <returns>Null when the greeting is a 220 and the login may go on.</returns>
    public static CredCheckResult? ClassifyFtpGreeting(FtpReply greeting, bool stopsPort)
        => greeting.Code == FtpServiceReadyCode
            ? null
            : CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort);

    /// <summary>
    /// The verdict of the reply to <c>USER</c>: 230 logs in without a password, 530 refuses, 331 and
    /// 332 ask for one, anything else says nothing about the credential.
    /// </summary>
    /// <returns>Null when the password must be sent.</returns>
    public static CredCheckResult? ClassifyFtpUserReply(FtpReply reply)
    {
        switch (reply.Code)
        {
            case FtpLoginAcceptedStatus when IsFtpLoginAccepted(reply.Text):
                return CredCheckResult.Accepted;
            case FtpNotLoggedInStatus:
                return CredCheckResult.Rejected;
            case FtpPasswordNeededStatus:
            case FtpAccountNeededStatus:
                return null;
            default:
                return CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);
        }
    }

    /// <summary>The verdict of the reply to <c>PASS</c>: 230 and 202 log in, 530 refuses, anything else is not tested.</summary>
    public static CredCheckResult ClassifyFtpPasswordReply(FtpReply reply)
        => reply.Code switch
        {
            FtpLoginAcceptedStatus when IsFtpLoginAccepted(reply.Text) => CredCheckResult.Accepted,
            FtpCommandSuperfluousStatus => CredCheckResult.Accepted,
            FtpNotLoggedInStatus => CredCheckResult.Rejected,
            _ => CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false),
        };

    /// <summary>
    /// The verdict of a whole FTP exchange read back as text: the greeting, the reply to
    /// <c>USER</c> and the reply to <c>PASS</c>. The direct check and the gateway check, whose
    /// <c>nc</c> output is the same transcript, both end here.
    /// </summary>
    /// <param name="transcript">What the server sent, in order.</param>
    /// <param name="greetingStopsPort">Whether a transcript with no valid greeting stops the port.</param>
    public static CredCheckResult ClassifyFtpTranscript(string? transcript, bool greetingStopsPort)
    {
        var replies = new List<FtpReply>();
        var position = 0;
        while (replies.Count < FtpTranscriptReplies
            && TryParseFtpReply(transcript ?? string.Empty, position, out var reply) == FtpReplyParse.Complete)
        {
            replies.Add(reply);
            position = reply.End;
        }

        if (replies.Count == 0)
        {
            return CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, greetingStopsPort);
        }

        if (ClassifyFtpGreeting(replies[0], greetingStopsPort) is { } badGreeting)
        {
            return badGreeting;
        }

        if (replies.Count < 2)
        {
            return CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);
        }

        if (ClassifyFtpUserReply(replies[1]) is { } userVerdict)
        {
            return userVerdict;
        }

        return replies.Count < FtpTranscriptReplies
            ? CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false)
            : ClassifyFtpPasswordReply(replies[2]);
    }

    /// <summary>
    /// The verdict of the first reply a Redis server gave to <c>PING</c>. <c>+PONG</c> is an open
    /// server; <c>-NOAUTH</c>, <c>-WRONGPASS</c>, <c>-NOPERM</c> and
    /// <c>-DENIED</c> say a credential is needed; every other error, a non-RESP text or nothing says
    /// nothing about it.
    /// </summary>
    /// <param name="reply">What the server sent.</param>
    /// <param name="stopsPort">Whether a reply that says nothing stops the port (no credential was sent).</param>
    public static CredCheckResult ClassifyRedisReply(string? reply, bool stopsPort)
    {
        var text = (reply ?? string.Empty).TrimStart();
        if (text.StartsWith(RedisPongReply, StringComparison.OrdinalIgnoreCase))
        {
            return CredCheckResult.Accepted;
        }

        if (text.StartsWith(RedisErrorPrefix, StringComparison.Ordinal))
        {
            var wordEnd = text.IndexOfAny([' ', '\r', '\n'], 1);
            var word = wordEnd < 0 ? text[1..] : text[1..wordEnd];
            if (RedisCredentialErrors.Contains(word, StringComparer.OrdinalIgnoreCase))
            {
                return CredCheckResult.Rejected;
            }
        }

        return CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort);
    }

    /// <summary>
    /// The verdict of the first message a PostgreSQL server answered to the startup message.
    /// AuthenticationOk is accepted; an ErrorResponse of SQLSTATE class 28 is a refusal. A request
    /// for a password (cleartext, MD5, SASL) is not a refusal: the check never sends the password,
    /// so it is not tested (<see cref="CredCheckNotTestedReason.PasswordNotSent"/>), and the port
    /// is not stopped because the user differs per pair. Any other message, nothing, or bytes that
    /// are not a PostgreSQL message are not tested.
    /// </summary>
    /// <param name="reply">The bytes read from the server.</param>
    /// <param name="length">How many of them are valid.</param>
    public static CredCheckResult ClassifyPostgresReply(byte[] reply, int length)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var notTested = CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);
        if (length < PostgresMinReplyBytes || length > reply.Length)
        {
            return notTested;
        }

        if (reply[0] == PostgresAuthenticationMessage)
        {
            if (IsPostgresAuthenticationOk(reply, length))
            {
                return CredCheckResult.Accepted;
            }

            var messageLength = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(1, sizeof(int)));
            var code = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(1 + sizeof(int), sizeof(int)));
            return messageLength >= PostgresAuthenticationMessageLength
                && code is PostgresAuthenticationCleartext or PostgresAuthenticationMd5 or PostgresAuthenticationSasl
                    ? CredCheckResult.NotTested(CredCheckNotTestedReason.PasswordNotSent, null, stopsPort: false)
                    : notTested;
        }

        return reply[0] == PostgresErrorMessage
            && PostgresSqlState(reply, length) is { } sqlState
            && sqlState.StartsWith(PostgresInvalidAuthorizationClass, StringComparison.Ordinal)
                ? CredCheckResult.Rejected
                : notTested;
    }

    /// <summary>The SQLSTATE (field <c>C</c>) of an ErrorResponse, or null when it carries none.</summary>
    private static string? PostgresSqlState(byte[] reply, int length)
    {
        var messageLength = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(1, sizeof(int)));
        var end = (int)Math.Min((long)length, 1L + Math.Max(messageLength, 0));
        var index = 1 + sizeof(int);
        while (index < end && reply[index] != 0)
        {
            var fieldType = reply[index];
            var valueStart = index + 1;
            var valueEnd = Array.IndexOf(reply, (byte)0, valueStart, end - valueStart);
            if (valueEnd < 0)
            {
                return null;
            }

            if (fieldType == PostgresSqlStateField)
            {
                return Encoding.ASCII.GetString(reply, valueStart, valueEnd - valueStart);
            }

            index = valueEnd + 1;
        }

        return null;
    }

    /// <summary>
    /// The verdict of the security handshake a VNC server answered to the version line. A list of
    /// zero types, or the single type 0 of 3.3, is a connection the server refused: it says nothing
    /// about a password. "None" offered is accepted. A server that requires VNC authentication
    /// (type 2) asks for a password the check never sends: it is not tested
    /// (<see cref="CredCheckNotTestedReason.PasswordNotSent"/>) and stops the port, since every
    /// pair would end the same. So does any other type (TLS, VeNCrypt, ARD, ...), which asks for an
    /// authentication the check does not speak.
    /// </summary>
    /// <param name="reply">The bytes read from the server.</param>
    /// <param name="length">How many of them are valid.</param>
    /// <param name="serverMinor">The minor version of the banner.</param>
    /// <param name="stopsPort">Whether a reply that says nothing stops the port (the check sends no password).</param>
    public static CredCheckResult ClassifyVncHandshake(byte[] reply, int length, int serverMinor, bool stopsPort)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var notTested = CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort);
        if (length < 1 || length > reply.Length)
        {
            return notTested;
        }

        if (serverMinor < VncFirstSecurityTypeListMinor)
        {
            // 3.3 sends one type: "None" (1) or VNC authentication (2); 0 is a refused connection.
            // Any other type is an authentication the check cannot answer and never sends a password to.
            if (length < sizeof(uint))
            {
                return notTested;
            }

            var type = BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(0, sizeof(uint)));
            if (type == VncSecurityTypeInvalid)
            {
                return notTested;
            }

            if (type is not (VncSecurityTypeNone or VncSecurityTypeVncAuth))
            {
                return VncPasswordNotSent();
            }
        }
        else if (reply[0] == 0 || length < 1 + reply[0])
        {
            // No type at all (a refused connection), or a list cut short.
            return notTested;
        }

        if (IsVncNoAuthOffered(reply, length, serverMinor))
        {
            return CredCheckResult.Accepted;
        }

        // A list that offers neither "None" nor VNC authentication (TLS, VeNCrypt, ARD, ...) asks for
        // an authentication the check cannot answer: the password is never sent, whatever it is.
        return VncPasswordNotSent();
    }

    private static CredCheckResult VncPasswordNotSent()
        => CredCheckResult.NotTested(CredCheckNotTestedReason.PasswordNotSent, null, stopsPort: true);

    /// <summary>
    /// Builds the SNMPv2c GET (sysDescr) the auto-detect probe sends to UDP 161. The community is
    /// random: the datagram only asks whether something listens, it is not a credential check.
    /// </summary>
    /// <param name="community">The community string, at most <see cref="SnmpProbeMaxCommunityLength"/> characters.</param>
    /// <param name="requestId">The request identifier; its sign bit is dropped.</param>
    public static byte[] BuildSnmpProbeDatagram(string community, int requestId)
    {
        ArgumentNullException.ThrowIfNull(community);
        var communityBytes = Encoding.ASCII.GetBytes(community);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(communityBytes.Length, SnmpProbeMaxCommunityLength);

        var oid = SnmpTlv(SnmpOidTag, SnmpSystemDescriptionOid);
        var nullValue = SnmpTlv(SnmpNullTag, []);
        var varbind = SnmpTlv(SnmpSequenceTag, [.. oid, .. nullValue]);
        var varbindList = SnmpTlv(SnmpSequenceTag, varbind);

        var id = new byte[SnmpRequestIdBytes];
        for (var index = 0; index < SnmpRequestIdBytes; index++)
        {
            id[index] = (byte)(requestId >> (BitsPerByte * (SnmpRequestIdBytes - 1 - index)));
        }

        id[0] &= SnmpRequestIdSignMask;
        var pdu = SnmpTlv(
            SnmpGetRequestTag,
            [.. SnmpTlv(SnmpIntegerTag, id), .. SnmpTlv(SnmpIntegerTag, [0]), .. SnmpTlv(SnmpIntegerTag, [0]), .. varbindList]);
        return SnmpTlv(
            SnmpSequenceTag,
            [.. SnmpTlv(SnmpIntegerTag, [SnmpVersion2c]), .. SnmpTlv(SnmpOctetStringTag, communityBytes), .. pdu]);
    }

    private static byte[] SnmpTlv(byte tag, byte[] value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, SnmpMaxShortLength);
        return [tag, (byte)value.Length, .. value];
    }

    /// <summary>
    /// Whether a socket error received after a UDP datagram was sent is the host answering that
    /// nothing listens (the ICMP unreachable that Windows reports as a reset). Silence is not
    /// such an error: a service that drops the datagram looks the same as one that ignores it.
    /// </summary>
    /// <param name="error">The error of the receive.</param>
    public static bool IsUdpPortUnreachable(SocketError error)
        => error is SocketError.ConnectionReset or SocketError.HostUnreachable or SocketError.NetworkReset;

    /// <summary>
    /// Takes the Telnet option negotiation out of what a server sent and keeps the text: printable
    /// ASCII and line breaks. An <c>IAC</c> command takes its option byte, a subnegotiation takes
    /// everything up to <c>IAC SE</c>.
    /// </summary>
    /// <param name="reply">The bytes read from the server.</param>
    /// <param name="length">How many of them are valid.</param>
    public static string StripTelnetNegotiation(byte[] reply, int length)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var count = Math.Clamp(length, 0, reply.Length);
        var text = new StringBuilder(count);
        for (var index = 0; index < count; index++)
        {
            var value = reply[index];
            if (value != TelnetIac)
            {
                if (value is (byte)'\r' or (byte)'\n' or (byte)'\t' or (>= TelnetFirstPrintable and <= TelnetLastPrintable))
                {
                    text.Append((char)value);
                }

                continue;
            }

            index++;
            if (index >= count)
            {
                break;
            }

            var command = reply[index];
            if (command is >= TelnetWill and <= TelnetDont)
            {
                index++;
            }
            else if (command == TelnetSubnegotiation)
            {
                while (index + 1 < count && !(reply[index] == TelnetIac && reply[index + 1] == TelnetSubnegotiationEnd))
                {
                    // IAC IAC inside the payload is a data byte, not the start of IAC SE.
                    index += reply[index] == TelnetIac && reply[index + 1] == TelnetIac ? 2 : 1;
                }

                index++;
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// The verdict of what a Telnet service printed after the credentials: the negotiation is taken
    /// out first, and a reply with no visible text left says nothing about the login. Otherwise a
    /// prompt (<see cref="IsTelnetLoginAccepted"/>) is accepted and any other text is a refusal.
    /// </summary>
    /// <param name="reply">The bytes read from the server.</param>
    /// <param name="length">How many of them are valid.</param>
    public static CredCheckResult ClassifyTelnetReply(byte[] reply, int length)
    {
        var text = StripTelnetNegotiation(reply, length);
        if (!text.Any(static character => character > ' '))
        {
            return CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);
        }

        return IsTelnetLoginAccepted(text) ? CredCheckResult.Accepted : CredCheckResult.Rejected;
    }

    /// <summary>
    /// The verdict of Telnet output a gateway printed as a hex dump (<c>od -An -tx1 -v</c>), so no
    /// byte is lost to a text decoding: the dump is read back into bytes, the negotiation is taken
    /// out, and the last line of text left is classified like <see cref="ClassifyTelnetReply(byte[], int)"/>.
    /// A dump that holds anything but hex pairs says nothing about the login.
    /// </summary>
    /// <param name="hexDump">The dump: pairs of hex digits separated by white space.</param>
    public static CredCheckResult ClassifyTelnetHexDump(string? hexDump)
    {
        var notTested = CredCheckResult.NotTested(CredCheckNotTestedReason.UnexpectedReply, null, stopsPort: false);
        var pairs = (hexDump ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte[pairs.Length];
        for (var index = 0; index < pairs.Length; index++)
        {
            if (pairs[index].Length != 2
                || !byte.TryParse(pairs[index], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[index]))
            {
                return notTested;
            }
        }

        var lastLine = StripTelnetNegotiation(bytes, bytes.Length)
            .Split('\n')
            .LastOrDefault(static line => line.Any(static character => character > ' '));
        return lastLine is null
            ? notTested
            : IsTelnetLoginAccepted(lastLine) ? CredCheckResult.Accepted : CredCheckResult.Rejected;
    }

    /// <summary>
    /// Builds a summary line for the current results.
    /// </summary>
    /// <param name="results">The scan results.</param>
    /// <param name="localize">Maps a key to its text; keys are returned as-is when omitted.</param>
    /// <param name="countLocalizer">
    /// Words the counts in the language of <paramref name="localize"/>; when omitted, through
    /// <paramref name="localize"/> under the English rule.
    /// </param>
    /// <param name="scanFinished">
    /// False while the scan is still running: no default found so far is then not a verdict, so
    /// the summary never says that the tested services appear secured.
    /// </param>
    public static string BuildSummaryText(
        IReadOnlyList<CredTestResultDto> results,
        Func<string, string>? localize = null,
        ICountLocalizer? countLocalizer = null,
        bool scanFinished = true)
    {
        ArgumentNullException.ThrowIfNull(results);

        var defaultCount = results.Count(r => r.Status == CredTestStatus.Default);
        var serviceCount = results
            .Where(r => r.Status == CredTestStatus.Default)
            .Select(r => $"{r.Service}:{r.Port}")
            .Distinct(StringComparer.Ordinal)
            .Count();

        bool anyNotTested = results.Any(r => r.Status == CredTestStatus.NotSupported);
        ICountLocalizer counts = countLocalizer ?? DelegateCountLocalizer.English(key => L(localize, key));
        var refusedPorts = results
            .Where(r => r.HostKeyRefused)
            .Select(r => r.Port)
            .Distinct()
            .Order()
            .ToList();
        // A refused port that still has a Default or Changed row was tested before the key changed:
        // it is only partly tested, which is not the same claim as "no credential was sent".
        var testedPorts = results
            .Where(r => r.Status is CredTestStatus.Default or CredTestStatus.Changed)
            .Select(r => r.Port)
            .ToHashSet();
        var untestedPorts = refusedPorts.Where(p => !testedPorts.Contains(p)).ToList();
        var partlyTestedPorts = refusedPorts.Where(testedPorts.Contains).ToList();
        // A check that ended with status Error (other than a refused host key, which has its own
        // sentences above) leaves its port not fully tested, so it must not read as secured.
        var errorPorts = results
            .Where(r => r.Status == CredTestStatus.Error && !r.HostKeyRefused)
            .Select(r => r.Port)
            .Where(p => !refusedPorts.Contains(p))
            .Distinct()
            .Order()
            .ToList();
        string hostKeySentence = string.Empty;
        if (untestedPorts.Count > 0)
        {
            hostKeySentence += " " + counts.FormatCount(
                untestedPorts.Count,
                "ToolDefCredSummaryHostKeyNotTestedOne",
                "ToolDefCredSummaryHostKeyNotTested",
                string.Join(", ", untestedPorts));
        }

        if (partlyTestedPorts.Count > 0)
        {
            hostKeySentence += " " + counts.FormatCount(
                partlyTestedPorts.Count,
                "ToolDefCredSummaryHostKeyPartlyTestedOne",
                "ToolDefCredSummaryHostKeyPartlyTested",
                string.Join(", ", partlyTestedPorts));
        }

        if (errorPorts.Count > 0)
        {
            hostKeySentence += " " + counts.FormatCount(
                errorPorts.Count,
                "ToolDefCredSummaryErrorPortsOne",
                "ToolDefCredSummaryErrorPorts",
                string.Join(", ", errorPorts));
        }

        if (defaultCount == 0)
        {
            // "No defaults" would claim more than was tested when some checks could not run, and
            // "all tested services appear secured" would say nothing of a host whose key was refused
            // or of a check that ended in an error.
            string head = anyNotTested
                ? L(localize, "ToolDefCredNoDefaultsPartial")
                : refusedPorts.Count > 0 || errorPorts.Count > 0
                    ? L(localize, "ToolDefCredNoDefaultsRefused")
                    : L(localize, scanFinished ? "ToolDefCredNoDefaults" : "ToolDefCredNoDefaultsYet");
            return head + hostKeySentence;
        }

        string summary = string.Format(
            L(localize, "ToolDefCredSummary"),
            counts.FormatCount(
                defaultCount,
                "ToolDefCredSummaryCredentialsOne",
                "ToolDefCredSummaryCredentials",
                defaultCount),
            counts.FormatCount(serviceCount, "ToolDefCredSummaryServicesOne", "ToolDefCredSummaryServices", serviceCount));
        return (anyNotTested ? summary + " " + L(localize, "ToolDefCredSummaryNotTested") : summary)
            + hostKeySentence;
    }

    /// <summary>
    /// Builds a plain-text tabular report for clipboard export.
    /// </summary>
    public static string BuildReportText(
        IReadOnlyList<CredTestResultDto> results,
        Func<string, string>? localize = null)
    {
        ArgumentNullException.ThrowIfNull(results);

        var builder = new StringBuilder();
        builder.AppendLine(string.Format(
            "{0,-12}{1,-8}{2,-16}{3,-16}{4,-12}{5}",
            L(localize, "ToolDefCredColService"),
            L(localize, "ToolDefCredColPort"),
            L(localize, "ToolDefCredColUser"),
            L(localize, "ToolDefCredColPass"),
            L(localize, "ToolDefCredColStatus"),
            L(localize, "ToolDefCredColDetail")));
        builder.AppendLine(new string('-', 80));

        foreach (var result in results)
        {
            var statusLabel = StatusToLabel(result.Status, localize);
            var detail = ResultDetail(result, localize);
            builder.AppendLine(string.Format(
                "{0,-12}{1,-8}{2,-16}{3,-16}{4,-12}{5}",
                result.Service,
                result.Port,
                result.Username,
                result.Password,
                statusLabel,
                detail));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Builds CSV content for export.
    /// </summary>
    public static string BuildCsvExport(
        IReadOnlyList<CredTestResultDto> results,
        Func<string, string>? localize = null)
    {
        ArgumentNullException.ThrowIfNull(results);

        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",",
            L(localize, "ToolDefCredColService"),
            L(localize, "ToolDefCredColPort"),
            L(localize, "ToolDefCredColUser"),
            L(localize, "ToolDefCredColPass"),
            L(localize, "ToolDefCredColStatus"),
            L(localize, "ToolDefCredColDetail"),
            L(localize, "ToolDefCredColHostKey")));

        foreach (var result in results)
        {
            var detail = ResultDetail(result, localize);

            builder.AppendLine(string.Join(",",
                EscapeCsv(result.Service),
                result.Port.ToString(),
                EscapeCsv(result.Username),
                EscapeCsv(result.Password),
                EscapeCsv(StatusToLabel(result.Status, localize)),
                EscapeCsv(detail),
                EscapeCsv(result.HostKeyFingerprint ?? string.Empty)));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Returns the localized label for a result status.
    /// </summary>
    public static string StatusToLabel(
        CredTestStatus status,
        Func<string, string>? localize = null)
    {
        return status switch
        {
            CredTestStatus.Default => L(localize, "ToolDefCredStatusDefault"),
            CredTestStatus.Changed => L(localize, "ToolDefCredStatusChanged"),
            CredTestStatus.Error => L(localize, "ToolDefCredStatusError"),
            CredTestStatus.NotSupported => L(localize, "ToolDefCredStatusNotSupported"),
            _ => status.ToString()
        };
    }

    /// <summary>
    /// Returns the localized detail text for a non-error status.
    /// </summary>
    public static string StatusToDetail(
        CredTestStatus status,
        string service,
        Func<string, string>? localize = null)
    {
        ArgumentNullException.ThrowIfNull(service);

        return status switch
        {
            CredTestStatus.Default => string.Format(
                L(localize, "ToolDefCredDetailAccepted"),
                service),
            CredTestStatus.Changed => string.Format(
                L(localize, "ToolDefCredDetailRejected"),
                service),
            CredTestStatus.NotSupported => string.Format(
                L(localize, "ToolDefCredDetailNotSupported"),
                service),
            _ => string.Empty
        };
    }

    /// <summary>
    /// The detail text of a result: its own detail when it has one for a row that was not tested
    /// (an error, or a check that could not run and says why), the generic text of its status otherwise.
    /// </summary>
    public static string ResultDetail(CredTestResultDto result, Func<string, string>? localize = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Status == CredTestStatus.Error
            || (result.Status == CredTestStatus.NotSupported && result.ErrorDetail is not null)
                ? result.ErrorDetail ?? string.Empty
                : StatusToDetail(result.Status, result.Service, localize);
    }

    private static string EscapeCsv(string value)
    {
        var sanitized = InputValidator.SanitizeCsvCell(value)
            .Replace("\"", "\"\"", StringComparison.Ordinal);
        return $"\"{sanitized}\"";
    }

    private static string L(Func<string, string>? localize, string key)
        => localize?.Invoke(key) ?? key;
}
