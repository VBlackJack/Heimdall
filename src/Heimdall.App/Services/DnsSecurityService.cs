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

using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;
using Renci.SshNet.Common;

namespace Heimdall.App.Services;

public interface IDnsSecurityService
{
    /// <summary>
    /// Runs all six DNS security checks for the supplied domain.
    /// </summary>
    Task<IReadOnlyList<DnsCheckResult>> RunAllChecksAsync(string domain, CancellationToken ct);

    /// <summary>
    /// Sets or clears the SSH gateway used for remote DNS queries.
    /// </summary>
    void SetGateway(SshGatewayDto? gateway);
}

/// <summary>
/// Stateless service that performs local or tunnel-based DNS security checks.
/// </summary>
public sealed class DnsSecurityService : IDnsSecurityService
{
    /// <summary>Executable that resolves DNS records locally.</summary>
    internal const string NslookupExecutableName = "nslookup.exe";

    private const int CannotExecuteExitStatus = 126;
    private const int CommandNotFoundExitStatus = 127;
    private const string DigAnsweredStatus = "status: NOERROR";
    private const string DigNoSuchNameStatus = "status: NXDOMAIN";
    private const string DigFlagsPrefix = ";; flags:";
    private const string DigNoRecursionWarning = "recursion requested but not available";
    // dig's own words for a silent server: the evaluator reads them as "not checked".
    private const string NoAnswerFromGateway = ";; connection timed out; no servers could be reached";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);
    private static readonly FrozenSet<string> AllowedRecordTypes =
        FrozenSet.ToFrozenSet(
        [
            "TXT",
            "CAA",
            "DNSKEY",
            "RRSIG",
            "MX"
        ],
        StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, string, CancellationToken, Task<string>> _localQuery;
    private readonly Func<SshGatewayDto, string, string, CancellationToken, Task<string>> _tunnelQuery;
    private SshGatewayDto? _gateway;

    public DnsSecurityService(SshGatewayDto? gateway = null)
        : this(gateway, QueryDnsLocalAsync, QueryDnsViaTunnelAsync)
    {
    }

    internal DnsSecurityService(
        SshGatewayDto? gateway,
        Func<string, string, CancellationToken, Task<string>> localQuery,
        Func<SshGatewayDto, string, string, CancellationToken, Task<string>> tunnelQuery)
    {
        _gateway = gateway;
        _localQuery = localQuery ?? throw new ArgumentNullException(nameof(localQuery));
        _tunnelQuery = tunnelQuery ?? throw new ArgumentNullException(nameof(tunnelQuery));
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gateway = gateway;
    }

    public async Task<IReadOnlyList<DnsCheckResult>> RunAllChecksAsync(string domain, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ct.ThrowIfCancellationRequested();

        var spf = CheckSpfAsync(domain, ct);
        var dkim = CheckDkimAsync(domain, ct);
        var dmarc = CheckDmarcAsync(domain, ct);
        var caa = CheckCaaAsync(domain, ct);
        var dnssec = CheckDnssecAsync(domain, ct);
        var mx = CheckMxAsync(domain, ct);

        await Task.WhenAll(spf, dkim, dmarc, caa, dnssec, mx).ConfigureAwait(false);

        return
        [
            await spf.ConfigureAwait(false),
            await dkim.ConfigureAwait(false),
            await dmarc.ConfigureAwait(false),
            await caa.ConfigureAwait(false),
            await dnssec.ConfigureAwait(false),
            await mx.ConfigureAwait(false),
        ];
    }

    private Task<string> QueryDnsAsync(string type, string domain, CancellationToken ct)
    {
        var validatedRecordType = ValidateRecordType(type);
        var validatedDomain = ValidateLookupDomain(domain);

        return _gateway is null
            ? _localQuery(validatedRecordType, validatedDomain, ct)
            : _tunnelQuery(_gateway, validatedRecordType, validatedDomain, ct);
    }

    private async Task<DnsCheckResult> CheckSpfAsync(string domain, CancellationToken ct)
    {
        try
        {
            var raw = await QueryDnsAsync("TXT", domain, ct).ConfigureAwait(false);
            return DnsSecurityEvaluationEngine.EvaluateSpf(raw);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DnsSecurityEvaluationEngine.BuildErrorResult(DnsCheckKind.Spf, ex.Message);
        }
    }

    private async Task<DnsCheckResult> CheckDkimAsync(string domain, CancellationToken ct)
    {
        try
        {
            DnsCheckResult? firstWarn = null;

            foreach (string selector in DnsSecurityEvaluationEngine.DefaultDkimSelectors)
            {
                string dkimDomain = $"{selector}._domainkey.{domain}";
                string raw = await QueryDnsAsync("TXT", dkimDomain, ct).ConfigureAwait(false);
                DnsCheckResult result = DnsSecurityEvaluationEngine.EvaluateDkim(selector, raw);
                if (result.Status == DnsCheckStatus.Pass)
                {
                    return result;
                }

                if (result.Status == DnsCheckStatus.Warn && firstWarn is null)
                {
                    firstWarn = result;
                }
            }

            return firstWarn ?? DnsSecurityEvaluationEngine.EvaluateDkim(null, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DnsSecurityEvaluationEngine.BuildErrorResult(DnsCheckKind.Dkim, ex.Message);
        }
    }

    private async Task<DnsCheckResult> CheckDmarcAsync(string domain, CancellationToken ct)
    {
        try
        {
            var raw = await QueryDnsAsync("TXT", $"_dmarc.{domain}", ct).ConfigureAwait(false);
            return DnsSecurityEvaluationEngine.EvaluateDmarc(raw);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DnsSecurityEvaluationEngine.BuildErrorResult(DnsCheckKind.Dmarc, ex.Message);
        }
    }

    private async Task<DnsCheckResult> CheckCaaAsync(string domain, CancellationToken ct)
    {
        try
        {
            var raw = await QueryDnsAsync("CAA", domain, ct).ConfigureAwait(false);
            return DnsSecurityEvaluationEngine.EvaluateCaa(raw);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DnsSecurityEvaluationEngine.BuildErrorResult(DnsCheckKind.Caa, ex.Message);
        }
    }

    private async Task<DnsCheckResult> CheckDnssecAsync(string domain, CancellationToken ct)
    {
        try
        {
            var dnskeyRaw = await QueryDnsAsync("DNSKEY", domain, ct).ConfigureAwait(false);
            string? rrsigRaw = null;
            if (!DnsSecurityEvaluationEngine.ContainsDnsRecords(dnskeyRaw, "DNSKEY"))
            {
                rrsigRaw = await QueryDnsAsync("RRSIG", domain, ct).ConfigureAwait(false);
            }

            return DnsSecurityEvaluationEngine.EvaluateDnssec(dnskeyRaw, rrsigRaw);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DnsSecurityEvaluationEngine.BuildErrorResult(DnsCheckKind.Dnssec, ex.Message);
        }
    }

    private async Task<DnsCheckResult> CheckMxAsync(string domain, CancellationToken ct)
    {
        try
        {
            var raw = await QueryDnsAsync("MX", domain, ct).ConfigureAwait(false);
            return DnsSecurityEvaluationEngine.EvaluateMx(raw);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DnsSecurityEvaluationEngine.BuildErrorResult(DnsCheckKind.Mx, ex.Message);
        }
    }

    internal static async Task<string> QueryDnsLocalAsync(string type, string domain, CancellationToken ct)
    {
        var psi = CreateNslookupStartInfo(domain, type);

        using var process = new Process { StartInfo = psi };
        process.Start();

        try
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);

            await process.WaitForExitAsync(ct).ConfigureAwait(false);

            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            // nslookup.exe says on stderr that it cannot ask for a DNSSEC type, and still writes
            // its server lines on stdout: both are needed to tell that from "no record".
            if (IsDnssecType(type))
            {
                return $"{output}\n{error}";
            }

            return string.IsNullOrWhiteSpace(output) ? error : output;
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill();
                }
                catch
                {
                    // Best effort cleanup.
                }
            }
        }
    }

    internal static ProcessStartInfo CreateNslookupStartInfo(string domain, string recordType)
    {
        var validatedDomain = ValidateLookupDomain(domain);
        var validatedRecordType = ValidateRecordType(recordType);

        var psi = new ProcessStartInfo
        {
            FileName = SystemExecutablePath.InSystemDirectory(NslookupExecutableName),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = SystemExecutablePath.SystemDirectory,
        };

        psi.ArgumentList.Add($"-type={validatedRecordType}");
        psi.ArgumentList.Add(validatedDomain);
        return psi;
    }

    private static async Task<string> QueryDnsViaTunnelAsync(
        SshGatewayDto gateway,
        string type,
        string domain,
        CancellationToken ct)
    {
        return await Task.Run(async () =>
        {
            using var client = await ToolGatewayConnector.ConnectAsync(gateway, ct).ConfigureAwait(false);

            try
            {
                return QueryTunnelRecord(type, domain, command =>
                {
                    using var sshCommand = client.CreateCommand(command);
                    sshCommand.CommandTimeout = CommandTimeout;
                    var output = sshCommand.Execute()?.Trim() ?? string.Empty;
                    return (output, sshCommand.ExitStatus);
                });
            }
            finally
            {
                try
                {
                    client.Disconnect();
                }
                catch
                {
                    // Best effort cleanup.
                }
            }
        }, ct).ConfigureAwait(false);
    }

    // Asks dig, then nslookup. The runner executes one command on the gateway.
    internal static string QueryTunnelRecord(
        string type,
        string domain,
        Func<string, (string Output, int? ExitStatus)> run)
    {
        if (IsDnssecType(type))
        {
            return QueryTunnelDnssecRecord(type, domain, run);
        }

        var dig = run(CreateDigTunnelCommand(type, domain));
        if (!string.IsNullOrWhiteSpace(dig.Output))
        {
            return dig.Output;
        }

        var nslookup = run(CreateNslookupTunnelCommand(type, domain));
        return ReadTunnelAnswer(dig.ExitStatus, nslookup.ExitStatus, nslookup.Output);
    }

    // A record or a clear "there is none" is passed on. Everything else must read as "not checked",
    // whatever words the gateway used.
    private static string QueryTunnelDnssecRecord(
        string type,
        string domain,
        Func<string, (string Output, int? ExitStatus)> run)
    {
        var dig = RunOrTimeOut(run, CreateDigTunnelCommand(type, domain));
        var digAnswer = ReadDigAnswer(dig.Output);
        if (DnsSecurityEvaluationEngine.ContainsDnsRecords(digAnswer, type))
        {
            return digAnswer;
        }

        // Short of a record, nslookup is still asked, as it goes on to the next resolver where dig
        // stops at the first one that fails.
        var nslookup = RunOrTimeOut(run, CreateNslookupTunnelCommand(type, domain));
        if (DnsSecurityEvaluationEngine.ContainsDnsRecords(nslookup.Output, type))
        {
            return nslookup.Output;
        }

        // An output kept whole is one the resolver did not answer: dig's answered reply stands.
        if (!string.Equals(digAnswer, dig.Output, StringComparison.Ordinal))
        {
            return digAnswer;
        }

        // For an alias whose target has no such record, BIND nslookup prints the alias line only.
        var nslookupSaysNone = nslookup.Output.Contains(": No answer", StringComparison.Ordinal)
            || nslookup.Output.Contains(": NXDOMAIN", StringComparison.Ordinal)
            || (nslookup.Output.Contains("canonical name = ", StringComparison.Ordinal)
                && !nslookup.Output.Contains("can't find", StringComparison.OrdinalIgnoreCase));
        // Nor does nslookup show whether a server that does not recurse was authoritative.
        if (nslookupSaysNone && !IsUnrecursedAnswer(dig.Output))
        {
            return DropCommentLines(nslookup.Output);
        }

        if (ReadsAsNotChecked(digAnswer))
        {
            return digAnswer;
        }

        if (string.IsNullOrWhiteSpace(dig.Output)
            && nslookup.ExitStatus is CannotExecuteExitStatus or CommandNotFoundExitStatus)
        {
            return ReadTunnelAnswer(dig.ExitStatus, nslookup.ExitStatus, nslookup.Output);
        }

        return ReadsAsNotChecked(nslookup.Output) ? nslookup.Output : NoAnswerFromGateway;
    }

    private static (string Output, int? ExitStatus) RunOrTimeOut(
        Func<string, (string Output, int? ExitStatus)> run,
        string command)
    {
        try
        {
            return run(command);
        }
        catch (SshOperationTimeoutException)
        {
            return (NoAnswerFromGateway, null);
        }
    }

    private static bool ReadsAsNotChecked(string answer) =>
        DnsSecurityEvaluationEngine.EvaluateDnssec(answer, null).DetailKey
            is DnsSecurityEvaluationEngine.DnssecNoAnswerDetailKey
            or DnsSecurityEvaluationEngine.DnssecNotTestedDetailKey;

    internal static string ReadTunnelAnswer(int? digExitStatus, int? nslookupExitStatus, string nslookupOutput)
    {
        if (nslookupExitStatus is not (CannotExecuteExitStatus or CommandNotFoundExitStatus))
        {
            return nslookupOutput;
        }

        // dig asked and found nothing: a missing fallback changes nothing. Otherwise nothing was
        // asked, whatever language the shell says it in.
        return digExitStatus == 0 ? string.Empty : DnsSecurityEvaluationEngine.ToolUnavailableAnswer;
    }

    private static bool IsDnssecType(string recordType) => recordType is "DNSKEY" or "RRSIG";

    // An answered query keeps its records only. Anything else (SERVFAIL, REFUSED, a timeout, no
    // record from a server that neither recurses nor holds the zone) is kept whole, so that the
    // evaluator sees that the resolver did not answer.
    internal static string ReadDigAnswer(string digOutput)
    {
        if (!digOutput.Contains(DigAnsweredStatus, StringComparison.Ordinal)
            && !digOutput.Contains(DigNoSuchNameStatus, StringComparison.Ordinal))
        {
            return digOutput;
        }

        var records = DropCommentLines(digOutput);
        return records.Length == 0 && IsUnrecursedAnswer(digOutput) ? digOutput : records;
    }

    private static bool IsUnrecursedAnswer(string digOutput) =>
        digOutput.Contains(DigAnsweredStatus, StringComparison.Ordinal)
        && digOutput.Contains(DigNoRecursionWarning, StringComparison.Ordinal)
        && !digOutput.Split('\n').Any(line =>
            line.StartsWith(DigFlagsPrefix, StringComparison.Ordinal)
            && line[DigFlagsPrefix.Length..].Split(';')[0].Split(' ').Contains("aa"));

    private static string DropCommentLines(string output) => string.Join(
        '\n',
        output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith(';')));

    internal static string CreateDigTunnelCommand(string recordType, string domain)
    {
        var validatedRecordType = ValidateRecordType(recordType);
        var escapedRecordType = InputValidator.EscapeShellArg(validatedRecordType);
        var escapedDomain = InputValidator.EscapeShellArg(ValidateLookupDomain(domain));
        // +short prints nothing on SERVFAIL or REFUSED, which would read as "no record".
        // A ~/.digrc on the gateway account survives +noall: +qr (a second status line), +short,
        // +multiline and +norecurse (NOERROR with nothing for an uncached name) are undone first.
        var outputOptions = IsDnssecType(validatedRecordType)
            ? "+noqr +noshort +nomultiline +recurse +noall +comments +answer"
            : "+short";
        return $"dig {escapedRecordType} {escapedDomain} {outputOptions} 2>/dev/null";
    }

    internal static string CreateNslookupTunnelCommand(string recordType, string domain)
    {
        var escapedRecordType = InputValidator.EscapeShellArg(ValidateRecordType(recordType));
        var escapedDomain = InputValidator.EscapeShellArg(ValidateLookupDomain(domain));
        return $"nslookup -type={escapedRecordType} {escapedDomain} 2>&1";
    }

    internal static string ValidateRecordType(string recordType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordType);

        var normalized = recordType.Trim().ToUpperInvariant();
        if (!AllowedRecordTypes.Contains(normalized))
        {
            throw new ArgumentException(
                $"Unsupported DNS record type '{recordType}'. Allowed values: {string.Join(", ", AllowedRecordTypes.Order(StringComparer.Ordinal))}.",
                nameof(recordType));
        }

        return normalized;
    }

    internal static string ValidateLookupDomain(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);

        var normalized = domain.Trim();
        if (normalized.IndexOf('\0') >= 0 || !IsValidLookupDomain(normalized))
        {
            throw new ArgumentException($"Invalid DNS lookup domain: {domain}", nameof(domain));
        }

        return normalized;
    }

    private static bool IsValidLookupDomain(string domain)
    {
        if (InputValidator.ValidateDomain(domain))
        {
            return true;
        }

        var trimmed = domain.Trim().TrimStart('*', '.');
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 255)
        {
            return false;
        }

        if (trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains(".-", StringComparison.Ordinal)
            || trimmed.Contains("-.", StringComparison.Ordinal))
        {
            return false;
        }

        var labels = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0)
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
            {
                return false;
            }

            if (label.StartsWith("-", StringComparison.Ordinal)
                || label.EndsWith("-", StringComparison.Ordinal))
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!char.IsLetterOrDigit(c) && c is not '-' and not '_')
                {
                    return false;
                }
            }
        }

        return true;
    }
}
