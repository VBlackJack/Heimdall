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
using System.Text;
using Heimdall.Core.Localization;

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

    public string? ErrorDetail { get; init; }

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
    /// True when the check ended with status <see cref="CredTestStatus.Error"/> because the service
    /// could not be reached before any credential was sent (connection refused, unreachable, DNS,
    /// connect timeout, TLS handshake, no greeting): the credentials were not tested, and the
    /// remaining credentials of the port would fail the same way, so none is tried.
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

    private const string HttpVersionPrefix = "HTTP/";
    private const int HttpStatusDigits = 3;
    private const int HttpFirstSuccessStatus = 200;
    private const int HttpFirstClientErrorStatus = 400;
    private const int HttpUnauthorizedStatus = 401;
    private const int HttpForbiddenStatus = 403;
    private const int HttpProxyAuthRequiredStatus = 407;

    private const string FtpLoginAcceptedCode = "230";
    private const int FtpReplyCodeLength = 3;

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
    private const byte VncSecurityTypeNone = 1;

    private const string TunnelExitStatusPrefix = "RC=";
    private const string TunnelExitStatusSuccess = "RC=0";
    private const int ShellCommandNotExecutableStatus = 126;
    private const int ShellCommandNotFoundStatus = 127;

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

    /// <summary>
    /// Builds a summary line for the current results.
    /// </summary>
    /// <param name="results">The scan results.</param>
    /// <param name="localize">Maps a key to its text; keys are returned as-is when omitted.</param>
    /// <param name="countLocalizer">
    /// Words the counts in the language of <paramref name="localize"/>; when omitted, through
    /// <paramref name="localize"/> under the English rule.
    /// </param>
    public static string BuildSummaryText(
        IReadOnlyList<CredTestResultDto> results,
        Func<string, string>? localize = null,
        ICountLocalizer? countLocalizer = null)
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
                    : L(localize, "ToolDefCredNoDefaults");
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
            var detail = result.Status == CredTestStatus.Error
                ? result.ErrorDetail ?? string.Empty
                : StatusToDetail(result.Status, result.Service, localize);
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
            var detail = result.Status == CredTestStatus.Error
                ? result.ErrorDetail ?? string.Empty
                : StatusToDetail(result.Status, result.Service, localize);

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

    private static string EscapeCsv(string value)
    {
        var sanitized = InputValidator.SanitizeCsvCell(value)
            .Replace("\"", "\"\"", StringComparison.Ordinal);
        return $"\"{sanitized}\"";
    }

    private static string L(Func<string, string>? localize, string key)
        => localize?.Invoke(key) ?? key;
}
