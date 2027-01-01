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

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;
using Heimdall.Core.Security;
using Heimdall.Ssh;
using Renci.SshNet;

namespace Heimdall.App.Services;

public sealed class FwProbeProgress
{
    public required int Completed { get; init; }
    public required int Total { get; init; }
    public FwProbeResult? LatestResult { get; init; }
}

/// <summary>Names that do not resolve, so the matrix they are part of was not probed.</summary>
public sealed class FirewallUnresolvedHostsException(IReadOnlyList<string> hosts)
    : Exception("A host name could not be resolved.")
{
    public IReadOnlyList<string> Hosts { get; } = hosts;
}

public interface IFirewallTesterService
{
    /// <summary>
    /// Probes every host x port combination, returning connectivity status
    /// for each cell of the matrix.
    /// </summary>
    Task<IReadOnlyList<FwProbeResult>> TestMatrixAsync(
        IReadOnlyList<string> hosts,
        IReadOnlyList<int> ports,
        Action<FwProbeProgress>? onProgress,
        CancellationToken ct);

    /// <summary>
    /// Sets the SSH gateway for tunnel mode. Null = direct.
    /// </summary>
    void SetGateway(SshGatewayDto? gateway);
}

/// <summary>
/// Service that performs direct and tunnel-based firewall probing.
/// </summary>
public sealed class FirewallTesterService : IFirewallTesterService
{
    private const int TunnelCommandTimeoutSeconds = 5;

    private SshGatewayDto? _gateway;

    public FirewallTesterService(SshGatewayDto? gateway = null)
    {
        _gateway = gateway;
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gateway = gateway;
    }

    public async Task<IReadOnlyList<FwProbeResult>> TestMatrixAsync(
        IReadOnlyList<string> hosts,
        IReadOnlyList<int> ports,
        Action<FwProbeProgress>? onProgress,
        CancellationToken ct)
    {
        var results = new List<FwProbeResult>();
        var completed = 0;
        var lockObject = new object();
        var total = hosts.Count * ports.Count;

        SshClient? tunnelClient = null;
        if (_gateway is not null)
        {
            tunnelClient = await ToolGatewayConnector.ConnectAsync(_gateway, ct).ConfigureAwait(false);
        }

        var concurrency = tunnelClient is not null
            ? FirewallProbeEngine.MaxConcurrentTunnel
            : FirewallProbeEngine.MaxConcurrentDirect;
        using var semaphore = new SemaphoreSlim(concurrency);

        try
        {
            await EnsureHostsResolveAsync(hosts, tunnelClient, semaphore, ct).ConfigureAwait(false);

            var tasks = new List<Task>(total);

            foreach (var host in hosts)
            {
                foreach (var port in ports)
                {
                    var capturedHost = host;
                    var capturedPort = port;

                    tasks.Add(Task.Run(async () =>
                    {
                        await semaphore.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            ct.ThrowIfCancellationRequested();

                            var probe = tunnelClient is not null
                                ? await ProbeViaTunnelAsync(tunnelClient, capturedHost, capturedPort, ct).ConfigureAwait(false)
                                : await ProbeDirectAsync(capturedHost, capturedPort, ct).ConfigureAwait(false);

                            int current;
                            lock (lockObject)
                            {
                                results.Add(probe);
                                current = ++completed;
                            }

                            onProgress?.Invoke(new FwProbeProgress
                            {
                                Completed = current,
                                Total = total,
                                LatestResult = probe,
                            });
                        }
                        finally
                        {
                            semaphore.Release();
                        }
                    }, ct));
                }
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Caller cancelled the matrix run.
            }
        }
        finally
        {
            if (tunnelClient is not null)
            {
                try
                {
                    tunnelClient.Disconnect();
                }
                catch
                {
                    // Best effort cleanup.
                }

                tunnelClient.Dispose();
            }
        }

        return results;
    }

    /// <summary>The state a failed direct connection says the port is in.</summary>
    internal static ProbeStatus ReadConnectError(SocketError error) =>
        error == SocketError.ConnectionRefused ? ProbeStatus.Closed : ProbeStatus.Timeout;

    // Before the matrix: a name that does not resolve has no port to be open or blocked.
    private static async Task EnsureHostsResolveAsync(
        IReadOnlyList<string> hosts, SshClient? tunnelClient, SemaphoreSlim tunnelSlots, CancellationToken ct)
    {
        var resolved = await Task.WhenAll(hosts.Select(async host =>
            tunnelClient is null
                ? await ResolvesLocallyAsync(host, ct).ConfigureAwait(false)
                : await ResolvesOnGatewayAsync(tunnelClient, host, tunnelSlots, ct).ConfigureAwait(false)))
            .ConfigureAwait(false);

        List<string> unresolved = [.. hosts.Where((_, index) => !resolved[index])];
        if (unresolved.Count > 0)
        {
            throw new FirewallUnresolvedHostsException(unresolved);
        }
    }

    private static async Task<bool> ResolvesLocallyAsync(string host, CancellationToken ct)
    {
        try
        {
            await HostResolver.ResolveFirstAsync(host, ct).ConfigureAwait(false);
            return true;
        }
        catch (HostResolutionException)
        {
            return false;
        }
    }

    // A lookup is a command like a probe: it takes one of the same slots on the gateway.
    private static async Task<bool> ResolvesOnGatewayAsync(
        SshClient sshClient, string host, SemaphoreSlim tunnelSlots, CancellationToken ct)
    {
        await tunnelSlots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ResolvesOnGateway(sshClient, host), ct).ConfigureAwait(false);
        }
        finally
        {
            tunnelSlots.Release();
        }
    }

    // A lookup that timed out or could not run says nothing about the name: it is not checked,
    // as on a gateway without getent, and the probes answer for themselves.
    private static bool ResolvesOnGateway(SshClient sshClient, string host)
    {
        if (IPAddress.TryParse(host, out _) || !InputValidator.Validate(host, "Address"))
        {
            return true;
        }

        try
        {
            using var command = sshClient.CreateCommand(TunnelProbeCommands.BuildResolveCommand(host));
            command.CommandTimeout = TimeSpan.FromSeconds(TunnelCommandTimeoutSeconds);
            command.Execute();
            return TunnelProbeCommands.ReadResolveResult(command.ExitStatus);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Core.Logging.FileLogger.Warn(
                $"Gateway name lookup not run: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return true;
        }
    }

    private static async Task<FwProbeResult> ProbeDirectAsync(string host, int port, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(FirewallProbeEngine.ConnectTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return new FwProbeResult(host, port, ProbeStatus.Open, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return new FwProbeResult(host, port, ProbeStatus.Timeout, stopwatch.ElapsedMilliseconds);
        }
        catch (SocketException ex)
        {
            stopwatch.Stop();
            return new FwProbeResult(host, port, ReadConnectError(ex.SocketErrorCode), stopwatch.ElapsedMilliseconds);
        }
        catch
        {
            stopwatch.Stop();
            return new FwProbeResult(host, port, ProbeStatus.Timeout, stopwatch.ElapsedMilliseconds);
        }
    }

    private static async Task<FwProbeResult> ProbeViaTunnelAsync(
        SshClient sshClient,
        string host,
        int port,
        CancellationToken ct)
    {
        if (!TunnelProbeCommands.IsProbeTargetValid(host, port))
        {
            return new FwProbeResult(host, port, ProbeStatus.Closed, 0);
        }

        var stopwatch = Stopwatch.StartNew();

        int? exitStatus;
        try
        {
            exitStatus = await Task.Run(() =>
            {
                using var command = sshClient.CreateCommand(TunnelProbeCommands.BuildFirewallProbeCommand(host, port));
                command.CommandTimeout = TimeSpan.FromSeconds(TunnelCommandTimeoutSeconds);
                command.Execute();
                return command.ExitStatus;
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            stopwatch.Stop();
            return new FwProbeResult(host, port, ProbeStatus.Timeout, stopwatch.ElapsedMilliseconds);
        }

        stopwatch.Stop();
        return new FwProbeResult(
            host, port, TunnelProbeCommands.ReadFirewallProbeStatus(exitStatus), stopwatch.ElapsedMilliseconds);
    }
}
