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

using System.Net;
using System.Net.Sockets;
using Heimdall.Core.Configuration;
using Heimdall.Core.Discovery;
using Heimdall.Core.Network;
using Heimdall.Core.Security;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

public sealed class SnmpWalkProgress
{
    public required int EntryCount { get; init; }
    public SnmpEntry? LatestEntry { get; init; }
}

public interface ISnmpWalkerService
{
    Task<IReadOnlyList<SnmpEntry>> WalkDirectAsync(
        string host,
        string community,
        string startOid,
        int timeoutMs,
        Action<SnmpWalkProgress>? onProgress,
        CancellationToken ct);

    Task<IReadOnlyList<SnmpEntry>> WalkViaTunnelAsync(
        string host,
        string community,
        string oid,
        Action<SnmpWalkProgress>? onProgress,
        CancellationToken ct);

    Task<IReadOnlyList<CommunityResult>> TestCommunitiesAsync(
        string host,
        Func<string, string>? localize,
        CancellationToken ct);

    void SetGateway(SshGatewayDto? gateway);
}

/// <summary>
/// The gateway's <c>snmpwalk</c> ended in failure. <see cref="Entries"/> holds what it printed
/// first, and <see cref="Detail"/> the line that gives the reason, empty when none does.
/// </summary>
public sealed class SnmpWalkFailedException(
    IReadOnlyList<SnmpEntry> entries, int exitStatus, string detail)
    : Exception(detail)
{
    public IReadOnlyList<SnmpEntry> Entries { get; } = entries;

    public int ExitStatus { get; } = exitStatus;

    public string Detail { get; } = detail;
}

/// <summary>
/// The communities could not be tried through the gateway: it was not reached, or it has no
/// <c>snmpget</c>. This says nothing about the device.
/// </summary>
public sealed class SnmpCommunityNotTestedException(Exception? innerException = null)
    : Exception("The communities were not tested.", innerException);

/// <summary>
/// SNMP walk service for direct UDP and tunnel-based execution.
/// </summary>
public sealed class SnmpWalkerService : ISnmpWalkerService
{
    /// <summary>How the lines net-snmp writes about its own failures begin.</summary>
    private static readonly string[] NetSnmpErrorPrefixes =
        ["Timeout:", "Error in packet", "Error:", "snmpwalk:"];

    /// <summary>Longest wait for one gateway snmpget, which itself gives up after two seconds.</summary>
    private static readonly TimeSpan GatewayCommunityCommandTimeout = TimeSpan.FromSeconds(10);

    private SshGatewayDto? _gateway;

    public SnmpWalkerService(SshGatewayDto? gateway = null)
    {
        _gateway = gateway;
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gateway = gateway;
    }

    public async Task<IReadOnlyList<SnmpEntry>> WalkDirectAsync(
        string host,
        string community,
        string startOid,
        int timeoutMs,
        Action<SnmpWalkProgress>? onProgress,
        CancellationToken ct)
    {
        // Agents answer without the leading dot net-snmp writes; the subtree test compares text.
        startOid = startOid.TrimStart('.');
        var currentOid = startOid;
        var prefix = startOid + ".";
        var entries = new List<SnmpEntry>();

        var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        var address = addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);
        var endpoint = new IPEndPoint(address, SnmpCodec.DefaultPort);

        using var udp = new UdpClient(address.AddressFamily);

        while (!ct.IsCancellationRequested && entries.Count < SnmpCodec.MaxWalkResults)
        {
            var oidComponents = SnmpCodec.ParseOidString(currentOid);
            if (oidComponents is null)
            {
                break;
            }

            var packet = SnmpCodec.BuildSnmpGetNextRequest(community, oidComponents);
            await udp.SendAsync(packet, packet.Length, endpoint).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Only the idle timeout fired: the agent stopped answering, which is not a user cancel.
                throw new SnmpWalkTimeoutException(entries);
            }

            var response = SnmpCodec.ParseSnmpGetNextResponse(result.Buffer);
            if (response.Oid is null)
            {
                break;
            }

            if (!response.Oid.StartsWith(prefix, StringComparison.Ordinal) &&
                !string.Equals(response.Oid, startOid, StringComparison.Ordinal))
            {
                break;
            }

            // An agent that answers with an OID that does not move forward would loop for ever.
            if (!IsStrictlyGreater(response.Oid, currentOid))
            {
                break;
            }

            if (string.Equals(response.Type, "endOfMibView", StringComparison.Ordinal) ||
                string.Equals(response.Type, "noSuchObject", StringComparison.Ordinal) ||
                string.Equals(response.Type, "noSuchInstance", StringComparison.Ordinal))
            {
                break;
            }

            var entry = new SnmpEntry
            {
                Oid = response.Oid,
                Name = SnmpCodec.ResolveOidName(response.Oid),
                Type = response.Type,
                Value = response.Value,
            };

            entries.Add(entry);
            onProgress?.Invoke(new SnmpWalkProgress
            {
                EntryCount = entries.Count,
                LatestEntry = entry,
            });

            currentOid = response.Oid;
        }

        return entries;
    }

    /// <summary>
    /// True when <paramref name="candidate"/> sorts strictly after <paramref name="reference"/> in OID
    /// order (component by component, a longer OID after its own prefix). An OID that cannot be parsed
    /// is never greater.
    /// </summary>
    internal static bool IsStrictlyGreater(string candidate, string reference)
    {
        var left = SnmpCodec.ParseOidString(candidate);
        var right = SnmpCodec.ParseOidString(reference);
        if (left is null || right is null)
        {
            return false;
        }

        var shared = Math.Min(left.Length, right.Length);
        for (var i = 0; i < shared; i++)
        {
            if (left[i] != right[i])
            {
                return left[i] > right[i];
            }
        }

        return left.Length > right.Length;
    }

    public async Task<IReadOnlyList<SnmpEntry>> WalkViaTunnelAsync(
        string host,
        string community,
        string oid,
        Action<SnmpWalkProgress>? onProgress,
        CancellationToken ct)
    {
        if (_gateway is null)
        {
            throw new InvalidOperationException("Tunnel walk requested without a configured gateway.");
        }

        if (!InputValidator.IsValidDiagnosticHost(host))
        {
            throw new ArgumentException($"Invalid SNMP host: {host}", nameof(host));
        }

        if (!InputValidator.Validate(oid, InputValidator.SnmpOidPatternName))
        {
            throw new ArgumentException($"Invalid SNMP OID: {oid}", nameof(oid));
        }

        return await Task.Run(async () =>
        {
            using var client = await ToolGatewayConnector.ConnectAsync(_gateway, ct).ConfigureAwait(false);
            try
            {
                var commandText =
                    $"snmpwalk -v2c -c {InputValidator.EscapeShellArg(community)} {InputValidator.EscapeShellArg(host)} {InputValidator.EscapeShellArg(oid)} 2>&1";
                using var cmd = client.CreateCommand(commandText);
                cmd.CommandTimeout = TimeSpan.FromSeconds(30);
                var output = cmd.Execute()?.Trim();

                return ReadWalkOutput(output, cmd.ExitStatus, onProgress, ct);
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

    /// <summary>Reads what the gateway's <c>snmpwalk</c> printed.</summary>
    internal static IReadOnlyList<SnmpEntry> ReadWalkOutput(
        string? output,
        int? exitStatus,
        Action<SnmpWalkProgress>? onProgress,
        CancellationToken ct)
    {
        var entries = new List<SnmpEntry>();
        var firstOtherLine = string.Empty;
        var errorLine = string.Empty;
        foreach (var line in (output ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            var parsed = SnmpCodec.ParseSnmpWalkLine(line.Trim());
            if (parsed is null)
            {
                var text = line.Trim();
                if (NetSnmpErrorPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal)))
                {
                    errorLine = text;
                }
                else if (firstOtherLine.Length == 0)
                {
                    firstOtherLine = text;
                }

                continue;
            }

            entries.Add(parsed);
            onProgress?.Invoke(new SnmpWalkProgress
            {
                EntryCount = entries.Count,
                LatestEntry = parsed,
            });
        }

        // Beside entries, an unknown line is most likely the rest of a value over several lines.
        var detail = errorLine.Length > 0 || entries.Count > 0 ? errorLine : firstOtherLine;

        return exitStatus is { } status && status != 0
            ? throw new SnmpWalkFailedException(entries, status, detail)
            : entries;
    }

    public async Task<IReadOnlyList<CommunityResult>> TestCommunitiesAsync(
        string host,
        Func<string, string>? localize,
        CancellationToken ct)
    {
        if (_gateway is not null)
        {
            return await TestCommunitiesViaGatewayAsync(_gateway, host, localize, ct).ConfigureAwait(false);
        }

        var results = new List<CommunityResult>();

        // Resolve the name once: the probe takes an address, and a name that does not resolve is an
        // error to report, not a host where no community was accepted.
        var resolved = await HostResolver.ResolveFirstAsync(host, ct).ConfigureAwait(false);
        if (resolved.AddressFamily != AddressFamily.InterNetwork)
        {
            // The community probe sends from an IPv4 socket: an IPv6-only host is not reachable
            // by it, which is an invalid target and not a host that accepted no community.
            throw new HostResolutionException("The host has no IPv4 address.");
        }

        var address = resolved.ToString();
        foreach (var community in NetworkToolPresets.SnmpCommonCommunities)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = await UdpProbeEngine.QuerySnmpAsync(address, community, 2000, ct).ConfigureAwait(false);
                if (info is null)
                {
                    continue;
                }

                results.Add(new CommunityResult
                {
                    Community = community,
                    Status = L(localize, "ToolSnmpCommunityAccepted"),
                    SysName = info.SysName ?? string.Empty,
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Rejected community or transient failure.
            }
        }

        return results;
    }

    /// <summary>
    /// Asks the device from the gateway, over one connection. The name is not resolved here and no
    /// datagram leaves this computer.
    /// </summary>
    private static async Task<IReadOnlyList<CommunityResult>> TestCommunitiesViaGatewayAsync(
        SshGatewayDto gateway,
        string host,
        Func<string, string>? localize,
        CancellationToken ct)
    {
        if (!InputValidator.IsValidDiagnosticHost(host))
        {
            throw new HostResolutionException("The host name is not valid.");
        }

        return await Task.Run(async () =>
        {
            try
            {
                using var client = await ToolGatewayConnector.ConnectAsync(gateway, ct).ConfigureAwait(false);
                return ReadGatewayCommunities(
                    host,
                    script =>
                    {
                        using var command = client.CreateCommand(script);
                        command.CommandTimeout = GatewayCommunityCommandTimeout;
                        return command.Execute();
                    },
                    localize,
                    ct);
            }
            catch (Exception ex) when (ex is not SnmpCommunityNotTestedException && !ct.IsCancellationRequested)
            {
                throw new SnmpCommunityNotTestedException(ex);
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the gateway query of each common community through <paramref name="execute"/> and keeps
    /// the accepted ones. A query that did not run ends the test as not tested.
    /// </summary>
    internal static IReadOnlyList<CommunityResult> ReadGatewayCommunities(
        string host,
        Func<string, string> execute,
        Func<string, string>? localize,
        CancellationToken ct)
    {
        var results = new List<CommunityResult>();
        foreach (var community in NetworkToolPresets.SnmpCommonCommunities)
        {
            ct.ThrowIfCancellationRequested();
            var script = DefaultCredentialEngine.BuildTunnelQueryScript(
                DefaultCredentialScanner.BuildGatewaySnmpCommand(host, community));
            switch (DefaultCredentialEngine.ClassifyTunnelQuery(
                execute(script), DefaultCredentialScanner.GatewaySqlExpectedLine))
            {
                case TunnelQueryOutcome.Accepted:
                    results.Add(new CommunityResult
                    {
                        Community = community,
                        Status = L(localize, "ToolSnmpCommunityAccepted"),
                        SysName = string.Empty,
                    });
                    break;
                case TunnelQueryOutcome.NotRun:
                    throw new SnmpCommunityNotTestedException();
            }
        }

        return results;
    }

    private static string L(Func<string, string>? localize, string key) => localize?.Invoke(key) ?? key;
}
