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

using System.Globalization;
using System.Net;
using System.Text;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh;

/// <summary>Target host parameters and optional async connection resolver for fleet <c>authorized_keys</c> operations.</summary>
public sealed record SshFleetAuthorizedKeysTarget(
    string ServerId,
    string DisplayName,
    SshConnectionParams ConnectionParams,
    Func<CancellationToken, Task<(SshConnectionParams ResolvedParams, IDisposable? Lease)>>? ResolveConnectionAsync = null);

/// <summary>Outcome of scanning a single host's <c>~/.ssh/authorized_keys</c> against a search query.</summary>
public sealed record SshFleetAuthorizedKeysHostResult(
    string ServerId,
    string DisplayName,
    string Host,
    int Port,
    IReadOnlyList<AuthorizedKeyEntry> MatchedEntries,
    int TotalKeyCount,
    bool Success,
    string? ErrorMessage = null,
    SshAuthorizedKeysErrorCode ErrorCode = SshAuthorizedKeysErrorCode.None)
{
    /// <summary>Files (relative to the remote home) that were inspected on this host.</summary>
    public IReadOnlyList<string> InspectedFiles { get; init; } = [AuthorizedKeysFileResolver.DefaultPrimaryPath];

    /// <summary>Where the inspected file list came from.</summary>
    public AuthorizedKeysFileSource FilesSource { get; init; } = AuthorizedKeysFileSource.Default;

    /// <summary>Files that exist but were not read (a symbolic link is never followed).</summary>
    public IReadOnlyList<string> NotInspected { get; init; } = [];

    /// <summary>Number of key lines per inspected file; empty when the scan did not count them.</summary>
    public IReadOnlyDictionary<string, int> KeyCountsByFile { get; init; } = new Dictionary<string, int>();
}

/// <summary>Outcome of revoking a specific key row on a specific fleet host.</summary>
public sealed record SshFleetKeyRevocationResult(
    string ServerId,
    string DisplayName,
    string Host,
    int Port,
    AuthorizedKeyEntry Entry,
    SshAuthorizedKeysMutationResult Mutation);

/// <summary>
/// Fleet-wide search and selective revocation workflow across SSH targets' <c>~/.ssh/authorized_keys</c>.
/// Enforces bounded concurrency, strict <c>exactRawLine</c> targeting, and symlink/last-key lockout protection.
/// </summary>
public static class SshFleetAuthorizedKeysService
{
    public const int DefaultMaxConcurrency = 4;

    /// <summary>Concurrency used while every agent signature waits for a human confirmation (prompts are serialized anyway).</summary>
    public const int ConfirmedAgentSigningConcurrency = 1;

    /// <summary>Returns the concurrency to use: one at a time when agent signatures need a confirmation prompt.</summary>
    public static int MaxConcurrencyFor(bool confirmAgentSigning)
        => confirmAgentSigning ? ConfirmedAgentSigningConcurrency : DefaultMaxConcurrency;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="entry"/> matches <paramref name="query"/>
    /// (case-insensitive substring match against fingerprint, comment, key type, options, or key blob).
    /// A blank query matches all entries for full fleet key inventory.
    /// </summary>
    public static bool MatchesQuery(AuthorizedKeyEntry entry, string? query)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string needle = query.Trim();
        return entry.Fingerprint.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || entry.Comment.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || entry.KeyType.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || entry.Options.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || entry.KeyBase64.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<IReadOnlyList<SshFleetAuthorizedKeysHostResult>> ScanFleetAsync(
        IReadOnlyList<SshFleetAuthorizedKeysTarget> targets,
        string? query,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        int maxConcurrency = DefaultMaxConcurrency,
        Func<SshFleetAuthorizedKeysTarget, CancellationToken, Task<SshAuthorizedKeysListResult>>? listRunner = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (targets.Count == 0)
        {
            return [];
        }

        int boundedConcurrency = Math.Clamp(maxConcurrency, 1, 16);
        var ordered = new SshFleetAuthorizedKeysHostResult[targets.Count];
        using var gate = new SemaphoreSlim(boundedConcurrency, boundedConcurrency);

        var tasks = targets.Select(async (target, index) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                string logicalHost = string.IsNullOrWhiteSpace(target.ConnectionParams.LogicalHost)
                    ? target.ConnectionParams.Host
                    : target.ConnectionParams.LogicalHost;
                int logicalPort = target.ConnectionParams.LogicalPort ?? target.ConnectionParams.Port;

                SshAuthorizedKeysListResult listResult;
                if (listRunner is not null)
                {
                    listResult = await listRunner(target, ct).ConfigureAwait(false);
                }
                else
                {
                    IDisposable? lease = null;
                    try
                    {
                        SshConnectionParams resolved = target.ConnectionParams;
                        if (target.ResolveConnectionAsync is not null)
                        {
                            (resolved, lease) = await target.ResolveConnectionAsync(ct).ConfigureAwait(false);
                        }

                        listResult = await SshAuthorizedKeysService
                            .ListAsync(resolved, hostKeyStore, verifier, ct)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        lease?.Dispose();
                    }
                }

                if (!listResult.Success)
                {
                    ordered[index] = new SshFleetAuthorizedKeysHostResult(
                        target.ServerId,
                        target.DisplayName,
                        logicalHost,
                        logicalPort,
                        [],
                        0,
                        Success: false,
                        ErrorMessage: null,
                        ErrorCode: listResult.ErrorCode)
                    {
                        InspectedFiles = [],
                        FilesSource = listResult.FilesSource
                    };
                    return;
                }

                var matched = listResult.Entries
                    .Where(e => MatchesQuery(e, query))
                    .ToList();

                ordered[index] = new SshFleetAuthorizedKeysHostResult(
                    target.ServerId,
                    target.DisplayName,
                    logicalHost,
                    logicalPort,
                    matched,
                    listResult.Entries.Count,
                    Success: true)
                {
                    InspectedFiles = listResult.InspectedFiles,
                    FilesSource = listResult.FilesSource,
                    NotInspected = listResult.NotInspected,
                    KeyCountsByFile = listResult.Entries
                        .GroupBy(static e => e.SourceFile, StringComparer.Ordinal)
                        .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.Ordinal)
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogUnexpectedFailure("scan", ex);
                ordered[index] = new SshFleetAuthorizedKeysHostResult(
                    target.ServerId,
                    target.DisplayName,
                    target.ConnectionParams.Host,
                    target.ConnectionParams.Port,
                    [],
                    0,
                    Success: false,
                    ErrorMessage: null,
                    ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
                {
                    InspectedFiles = []
                };
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return ordered;
    }

    public static async Task<IReadOnlyList<SshFleetKeyRevocationResult>> RevokeSelectedAsync(
        IReadOnlyList<(SshFleetAuthorizedKeysTarget Target, AuthorizedKeyEntry Entry)> selections,
        bool allowRemoveLastKey,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        int maxConcurrency = DefaultMaxConcurrency,
        Func<SshFleetAuthorizedKeysTarget, AuthorizedKeyEntry, bool, CancellationToken, Task<SshAuthorizedKeysMutationResult>>? revokeRunner = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selections);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (selections.Count == 0)
        {
            return [];
        }

        // Group mutations by the remote host they reach (normalized host and port, user left out) so rows on the
        // same host run sequentially against ~/.ssh/authorized_keys, even when several profiles point at it
        // (avoids concurrent tmp/mv races on one host while keeping cross-host execution parallel).
        // Only identical (profile, line) selections are executed once and share the outcome: another user or
        // another profile behind the same address is a different file or machine and runs its own removal.
        var orderedResults = new SshFleetKeyRevocationResult[selections.Count];
        var byHost = selections
            .Select((item, idx) => (item.Target, item.Entry, Index: idx, Key: HostGroupKey(item.Target)))
            .GroupBy(static x => x.Key, StringComparer.Ordinal)
            .ToList();

        int boundedConcurrency = Math.Clamp(maxConcurrency, 1, 16);
        using var gate = new SemaphoreSlim(boundedConcurrency, boundedConcurrency);

        var tasks = byHost.Select(async hostGroup =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var firstIndexBySelection = new Dictionary<(string ServerId, string RawLine, string SourceFile), int>();
                var duplicates = new List<(int Index, int FirstIndex)>();
                foreach (var (target, entry, index, _) in hostGroup)
                {
                    ct.ThrowIfCancellationRequested();
                    if (firstIndexBySelection.TryGetValue((target.ServerId, entry.RawLine, entry.SourceFile), out int firstIndex))
                    {
                        duplicates.Add((index, firstIndex));
                        continue;
                    }

                    firstIndexBySelection[(target.ServerId, entry.RawLine, entry.SourceFile)] = index;
                    (string logicalHost, int logicalPort) = LogicalEndpoint(target);

                    SshAuthorizedKeysMutationResult mutation;
                    try
                    {
                        if (revokeRunner is not null)
                        {
                            mutation = await revokeRunner(target, entry, allowRemoveLastKey, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            IDisposable? lease = null;
                            try
                            {
                                SshConnectionParams resolved = target.ConnectionParams;
                                if (target.ResolveConnectionAsync is not null)
                                {
                                    (resolved, lease) = await target.ResolveConnectionAsync(ct).ConfigureAwait(false);
                                }

                                mutation = await SshAuthorizedKeysService.RemoveKeyAsync(
                                    resolved,
                                    entry.KeyType,
                                    entry.KeyBase64,
                                    allowRemoveLastKey,
                                    hostKeyStore,
                                    verifier,
                                    ct,
                                    exactRawLine: entry.RawLine,
                                    authorizedKeysFile: entry.SourceFile).ConfigureAwait(false);
                            }
                            finally
                            {
                                lease?.Dispose();
                            }
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        LogUnexpectedFailure("revoke", ex);
                        mutation = new SshAuthorizedKeysMutationResult(
                            false,
                            ErrorMessage: null,
                            ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed);
                    }

                    orderedResults[index] = new SshFleetKeyRevocationResult(
                        target.ServerId,
                        target.DisplayName,
                        logicalHost,
                        logicalPort,
                        entry,
                        mutation);
                }

                foreach (var (index, firstIndex) in duplicates)
                {
                    var source = selections[index];
                    (string logicalHost, int logicalPort) = LogicalEndpoint(source.Target);
                    orderedResults[index] = new SshFleetKeyRevocationResult(
                        source.Target.ServerId,
                        source.Target.DisplayName,
                        logicalHost,
                        logicalPort,
                        source.Entry,
                        orderedResults[firstIndex].Mutation);
                }
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return orderedResults;
    }

    /// <summary>
    /// Builds the key that identifies the remote host a target reaches: normalized logical host (lowercase, no
    /// IPv6 brackets, no trailing dot, canonical IP text) plus port. The user is deliberately not part of it:
    /// two profiles that differ only by user still share one <c>authorized_keys</c> file or none, and either
    /// way they must not be revoked at the same time. DNS aliases and a name versus its IP are not detected.
    /// </summary>
    public static string HostGroupKey(SshFleetAuthorizedKeysTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        (string host, int port) = LogicalEndpoint(target);
        return HostGroupKey(host, port);
    }

    /// <summary>Builds the host-and-port identity used to serialize operations; see <see cref="HostGroupKey(SshFleetAuthorizedKeysTarget)"/>.</summary>
    public static string HostGroupKey(string host, int port)
    {
        string normalized = (host ?? string.Empty).Trim();
        if (normalized.Length >= 2 && normalized[0] == '[' && normalized[^1] == ']')
        {
            normalized = normalized[1..^1];
        }

        normalized = normalized.TrimEnd('.');
        if (IPAddress.TryParse(normalized, out IPAddress? address))
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            normalized = address.ToString();
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{normalized.ToLowerInvariant()}:{port}");
    }

    // Logs the exception type and HResult only: the message can name a host, a path or an account.
    private static void LogUnexpectedFailure(string operation, Exception ex)
        => Core.Logging.FileLogger.Warn(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Fleet authorized_keys {operation} failed: {ex.GetType().Name} (HResult 0x{ex.HResult:X8})"));

    private static (string Host, int Port) LogicalEndpoint(SshFleetAuthorizedKeysTarget target)
    {
        string host = string.IsNullOrWhiteSpace(target.ConnectionParams.LogicalHost)
            ? target.ConnectionParams.Host
            : target.ConnectionParams.LogicalHost;
        int port = target.ConnectionParams.LogicalPort ?? target.ConnectionParams.Port;
        return (host, port);
    }

    /// <summary>The status of a matched entry that was revoked after the scan.</summary>
    private const string RevokedStatus = "REVOKED";

    private const string ReportTimeFormat = "yyyy-MM-dd HH:mm:ss'Z'";

    /// <summary>The scan as CSV.</summary>
    /// <param name="isRevoked">Which matched entries were revoked since the scan.</param>
    /// <param name="scannedAt">When the scan ran; adds a last column carrying it.</param>
    public static string FormatCsvReport(
        IReadOnlyList<SshFleetAuthorizedKeysHostResult> results,
        string? query = null,
        Func<SshFleetAuthorizedKeysHostResult, AuthorizedKeyEntry, bool>? isRevoked = null,
        DateTimeOffset? scannedAt = null)
    {
        ArgumentNullException.ThrowIfNull(results);

        string timeCell = scannedAt is { } time
            ? "," + SshServerAuditEngine.SanitizeCsvCell(FormatReportTime(time))
            : string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("Server,Host,Port,Status,TotalKeys,Line,KeyType,Fingerprint,Options,Comment,Error,File,FilesInspected,FilesSource"
            + (scannedAt is null ? string.Empty : ",ScannedAtUtc"));
        foreach (var host in results)
        {
            if (!host.Success)
            {
                sb.AppendLine(string.Join(",",
                    SshServerAuditEngine.SanitizeCsvCell(host.DisplayName),
                    SshServerAuditEngine.SanitizeCsvCell(host.Host),
                    host.Port.ToString(CultureInfo.InvariantCulture),
                    SshServerAuditEngine.SanitizeCsvCell("ERROR"),
                    "0",
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    SshServerAuditEngine.SanitizeCsvCell(host.ErrorCode.ToString()),
                    string.Empty,
                    SshServerAuditEngine.SanitizeCsvCell(FormatInspectedFiles(host)),
                    SshServerAuditEngine.SanitizeCsvCell(host.FilesSource.ToString())) + timeCell);
                continue;
            }

            if (host.MatchedEntries.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(query))
                {
                    sb.AppendLine(string.Join(",",
                        SshServerAuditEngine.SanitizeCsvCell(host.DisplayName),
                        SshServerAuditEngine.SanitizeCsvCell(host.Host),
                        host.Port.ToString(CultureInfo.InvariantCulture),
                        SshServerAuditEngine.SanitizeCsvCell("EMPTY"),
                        host.TotalKeyCount.ToString(CultureInfo.InvariantCulture),
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        SshServerAuditEngine.SanitizeCsvCell(FormatInspectedFiles(host)),
                        SshServerAuditEngine.SanitizeCsvCell(host.FilesSource.ToString())) + timeCell);
                }

                continue;
            }

            foreach (var key in host.MatchedEntries)
            {
                sb.AppendLine(string.Join(",",
                    SshServerAuditEngine.SanitizeCsvCell(host.DisplayName),
                    SshServerAuditEngine.SanitizeCsvCell(host.Host),
                    host.Port.ToString(CultureInfo.InvariantCulture),
                    SshServerAuditEngine.SanitizeCsvCell(isRevoked?.Invoke(host, key) == true ? RevokedStatus : "MATCH"),
                    host.TotalKeyCount.ToString(CultureInfo.InvariantCulture),
                    key.LineNumber.ToString(CultureInfo.InvariantCulture),
                    SshServerAuditEngine.SanitizeCsvCell(key.KeyType),
                    SshServerAuditEngine.SanitizeCsvCell(key.Fingerprint),
                    SshServerAuditEngine.SanitizeCsvCell(key.Options),
                    SshServerAuditEngine.SanitizeCsvCell(key.Comment),
                    string.Empty,
                    SshServerAuditEngine.SanitizeCsvCell(key.DisplayFilePath),
                    SshServerAuditEngine.SanitizeCsvCell(FormatInspectedFiles(host)),
                    SshServerAuditEngine.SanitizeCsvCell(host.FilesSource.ToString())) + timeCell);
            }
        }

        return sb.ToString();
    }

    /// <summary>The scan as Markdown.</summary>
    /// <param name="isRevoked">Which matched entries were revoked since the scan.</param>
    /// <param name="scannedAt">When the scan ran.</param>
    public static string FormatMarkdownReport(
        IReadOnlyList<SshFleetAuthorizedKeysHostResult> results,
        string? query = null,
        Func<SshFleetAuthorizedKeysHostResult, AuthorizedKeyEntry, bool>? isRevoked = null,
        DateTimeOffset? scannedAt = null)
    {
        ArgumentNullException.ThrowIfNull(results);

        int succeeded = results.Count(r => r.Success);
        int matchedKeys = results.Sum(r => r.MatchedEntries.Count);
        int hostsWithMatches = results.Count(r => r.Success && r.MatchedEntries.Count > 0);
        int errors = results.Count(r => !r.Success);

        var sb = new StringBuilder();
        sb.AppendLine("# SSH Fleet Authorized Keys Audit");
        sb.AppendLine();
        sb.AppendLine(string.IsNullOrWhiteSpace(query)
            ? "- Query: (all keys)"
            : $"- Query: `{EscapeMarkdown(query.Trim())}`");
        if (scannedAt is { } time)
        {
            sb.AppendLine($"- Scanned (UTC): {FormatReportTime(time)}");
        }

        sb.AppendLine($"- Hosts scanned: {results.Count} (OK: {succeeded}, Errors: {errors})");
        sb.AppendLine($"- Matches found: {matchedKeys} across {hostsWithMatches} host(s)");
        sb.AppendLine();
        sb.AppendLine("Files inspected per host:");
        foreach (var host in results)
        {
            sb.AppendLine(
                $"- {EscapeMarkdown(host.DisplayName)} (`{EscapeMarkdown($"{host.Host}:{host.Port}")}`): {EscapeMarkdown(FormatInspectedFiles(host))} ({host.FilesSource})");
        }

        sb.AppendLine();
        sb.AppendLine("| Server | Endpoint | File | Line | Type | Fingerprint | Comment | Options |");
        sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");

        foreach (var host in results)
        {
            string endpoint = $"{host.Host}:{host.Port}";
            if (!host.Success)
            {
                sb.AppendLine(
                    $"| {EscapeMarkdown(host.DisplayName)} | `{EscapeMarkdown(endpoint)}` | - | - | ERROR | - | {EscapeMarkdown(host.ErrorCode.ToString())} | - |");
                continue;
            }

            foreach (var key in host.MatchedEntries)
            {
                string revokedMark = isRevoked?.Invoke(host, key) == true ? $" ({RevokedStatus})" : string.Empty;
                sb.AppendLine(
                    $"| {EscapeMarkdown(host.DisplayName)} | `{EscapeMarkdown(endpoint)}` | `{EscapeMarkdown(key.DisplayFilePath)}` | {key.LineNumber} | `{EscapeMarkdown(key.KeyType)}` | `{EscapeMarkdown(key.Fingerprint)}`{revokedMark} | {EscapeMarkdown(key.Comment)} | {EscapeMarkdown(key.Options)} |");
            }
        }

        return sb.ToString();
    }

    private static string FormatReportTime(DateTimeOffset time)
        => time.UtcDateTime.ToString(ReportTimeFormat, CultureInfo.InvariantCulture);

    private static string FormatInspectedFiles(SshFleetAuthorizedKeysHostResult host)
    {
        if (host.InspectedFiles.Count == 0)
        {
            return "-";
        }

        string text = string.Join("; ", host.InspectedFiles.Select(AuthorizedKeysFileResolver.FormatDisplayPath));
        return host.NotInspected.Count == 0
            ? text
            : text + " (not inspected: " + string.Join("; ", host.NotInspected.Select(AuthorizedKeysFileResolver.FormatDisplayPath)) + ")";
    }

    private static string EscapeMarkdown(string? value)
        => string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Replace("|", "\\|", StringComparison.Ordinal)
                   .Replace("\r", " ", StringComparison.Ordinal)
                   .Replace("\n", " ", StringComparison.Ordinal);
}
