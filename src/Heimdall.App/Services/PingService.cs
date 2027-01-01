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
using System.Net.NetworkInformation;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Renci.SshNet;

namespace Heimdall.App.Services;

public interface IPingService : IDisposable
{
    /// <summary>
    /// Sets the SSH gateway for tunnel-routed pings. Null = direct mode.
    /// Takes effect on the next session.
    /// </summary>
    void SetGateway(SshGatewayDto? gateway);

    /// <summary>
    /// Opens the SSH tunnel if a gateway was set, otherwise returns immediately.
    /// </summary>
    Task StartSessionAsync(CancellationToken ct);

    /// <summary>
    /// Fires a single ping and returns the probe result.
    /// </summary>
    Task<PingProbeResult> PingAsync(string host, int seq, int timeoutMs, CancellationToken ct);

    /// <summary>
    /// Closes the SSH tunnel if one is open.
    /// </summary>
    void EndSession();
}

/// <summary>
/// Spaces the reconnect attempts of a monitor that pings every few hundred milliseconds.
/// </summary>
internal sealed class GatewayReconnectBackoff
{
    internal static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan MaximumDelay = TimeSpan.FromMinutes(5);

    private TimeSpan _delay;
    private TimeSpan _notBefore;

    public bool CanAttempt(TimeSpan now) => now >= _notBefore;

    /// <summary>Doubles the wait after each failure; no further attempt when the user is needed.</summary>
    public void Failed(TimeSpan now, bool needsUser)
    {
        if (needsUser)
        {
            _notBefore = TimeSpan.MaxValue;
            return;
        }

        TimeSpan next = _delay == TimeSpan.Zero ? InitialDelay : _delay * 2;
        _delay = next > MaximumDelay ? MaximumDelay : next;
        _notBefore = now + _delay;
    }

    public void Reset()
    {
        _delay = TimeSpan.Zero;
        _notBefore = TimeSpan.Zero;
    }
}

/// <summary>
/// Stateful ping service for direct and tunnel-based probes.
/// </summary>
public sealed class PingService : IPingService
{
    private static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(10);

    internal const string GatewayNoAnswerKey = "ToolPingGatewayNoAnswer";
    internal const string GatewayNeedsApprovalKey = "ToolPingGatewayNeedsApproval";

    internal const string GatewayVaultLockedKey = "ToolPingGatewayVaultLocked";

    /// <summary>
    /// The text of a reconnect that failed: a locale key for what only Heimdall can word, else the
    /// exception's message. The connector localizes its refusals (host key, trust, agent, preflight,
    /// parent gateway); a raw transport or sign-in error of the last hop is shown as the library
    /// words it.
    /// </summary>
    internal static string DescribeReconnectFailure(Exception ex, BackgroundPromptRecorder recorder)
    {
        if (recorder.AnyNeeded || CutWhileSigning(ex, recorder))
        {
            return GatewayNeedsApprovalKey;
        }

        // The time limit, not the user: the caller rethrows a cancellation of its own.
        return ex switch
        {
            OperationCanceledException => GatewayNoAnswerKey,
            VaultLockedException => GatewayVaultLockedKey,
            _ => ex.Message
        };
    }

    /// <summary>
    /// Whether a failed reconnect must wait for the user: a question nobody could be asked, or a
    /// refusal (host key, credential, agent) that a new attempt cannot change and must not repeat.
    /// </summary>
    internal static bool NeedsUser(Exception ex, BackgroundPromptRecorder recorder)
    {
        if (recorder.AnyNeeded || CutWhileSigning(ex, recorder))
        {
            return true;
        }

        // The time limit: the gateway may answer next time.
        if (ex is OperationCanceledException)
        {
            return false;
        }

        SshFailureCode? code = null;
        for (Exception? cause = ex; cause is not null && code is null; cause = cause.InnerException)
        {
            code = (cause as GatewayFailureCodeException)?.Code;
        }

        // The last hop is dialled by the connector, which rethrows most of its failures unclassified.
        code ??= FailureClassifier.Classify(ex).Code;

        return !TunnelReconnectPolicy.ShouldRetry(ex, code);
    }

    // The time limit fired while the agent had not answered: it may still be asking its user,
    // and a new attempt would ask it to sign again.
    private static bool CutWhileSigning(Exception ex, BackgroundPromptRecorder recorder)
        => ex is OperationCanceledException && recorder.AgentSignaturePending;

    /// <summary>The time given to a reply whose time cannot be read.</summary>
    private const long UnreadLatencyMs = 0;

    private SshGatewayDto? _gateway;
    private SshClient? _sshClient;
    private readonly GatewayReconnectBackoff _backoff = new();
    private string _reconnectFailure = string.Empty;
    private bool _disposed;

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gateway = gateway;
    }

    public async Task StartSessionAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EndSession();
        _backoff.Reset();

        if (_gateway is not null)
        {
            _sshClient = await ToolGatewayConnector.ConnectAsync(_gateway, ct).ConfigureAwait(false);
        }

    }

    public async Task<PingProbeResult> PingAsync(string host, int seq, int timeoutMs, CancellationToken ct)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        // Checked before branching: a gateway session must never run an unvalidated host remotely.
        if (_gateway is not null)
        {
            EnsureValidTunnelHost(host);
        }

        if (_gateway is null)
        {
            return await PingDirectAsync(host, seq, timestamp, timeoutMs, ct).ConfigureAwait(false);
        }

        PingProbeResult Failed(string detail)
            => new(seq, timestamp, -1, PingStatus.Error, 0, detail, host);

        // A selected gateway is never replaced by the direct route: reconnect, or report the failure.
        if (_sshClient is null || !_sshClient.IsConnected)
        {
            if (!_backoff.CanAttempt(Now))
            {
                return Failed(_reconnectFailure);
            }

            var recorder = new BackgroundPromptRecorder();
            try
            {
                await ReconnectAsync(_gateway, recorder, ct).ConfigureAwait(false);
                _backoff.Reset();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _reconnectFailure = DescribeReconnectFailure(ex, recorder);
                _backoff.Failed(Now, NeedsUser(ex, recorder));
                return Failed(_reconnectFailure);
            }
        }

        return await PingViaTunnelAsync(host, seq, timestamp, timeoutMs, ct).ConfigureAwait(false);
    }

    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private async Task ReconnectAsync(
        SshGatewayDto gateway, BackgroundPromptRecorder recorder, CancellationToken ct)
    {
        EndSession();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ReconnectTimeout);
        var client = await ToolGatewayConnector.ConnectAsync(gateway, limit.Token, recorder).ConfigureAwait(false);

        // The session may have been stopped while connecting: nothing would dispose this client.
        if (ct.IsCancellationRequested || _disposed)
        {
            client.Dispose();
            ct.ThrowIfCancellationRequested();
            throw new ObjectDisposedException(nameof(PingService));
        }

        _sshClient = client;
    }

    public void EndSession()
    {
        if (_sshClient is null)
        {
            return;
        }

        try
        {
            if (_sshClient.IsConnected)
            {
                _sshClient.Disconnect();
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
        finally
        {
            _sshClient.Dispose();
            _sshClient = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        EndSession();
        GC.SuppressFinalize(this);
    }

    private static async Task<PingProbeResult> PingDirectAsync(
        string host,
        int seq,
        string timestamp,
        int timeoutMs,
        CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, timeoutMs).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (reply.Status == IPStatus.Success)
            {
                return new PingProbeResult(
                    seq,
                    timestamp,
                    reply.RoundtripTime,
                    PingStatus.Success,
                    reply.Options?.Ttl ?? 0,
                    "OK",
                    reply.Address?.ToString() ?? host);
            }

            return new PingProbeResult(
                seq,
                timestamp,
                -1,
                PingStatus.Timeout,
                0,
                reply.Status.ToString(),
                host);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PingException ex)
        {
            var message = ex.InnerException?.Message ?? ex.Message;
            return new PingProbeResult(seq, timestamp, -1, PingStatus.Error, 0, message, host);
        }
    }

    /// <summary>
    /// Refuses a host the remote shell command would read as an option, before anything is sent.
    /// </summary>
    internal static void EnsureValidTunnelHost(string host)
    {
        if (!InputValidator.IsValidDiagnosticHost(host))
        {
            throw new ArgumentException($"Invalid ping host: {host}", nameof(host));
        }
    }

    /// <summary>The command run on the gateway, its host already shell-escaped.</summary>
    internal static string BuildTunnelPingCommand(string escapedHost, int timeoutSec) =>
        $"env LC_ALL=C ping -c 1 -W {timeoutSec} {escapedHost}";

    /// <summary>
    /// The round-trip time of a reply, or null when the host did not answer. An exit status of 0
    /// is a reply even when no time can be read.
    /// </summary>
    internal static long? ReadTunnelPingLatency(string? output, int? exitStatus) =>
        PingStatsEngine.ParsePingLatency(output) ?? (exitStatus == 0 ? UnreadLatencyMs : null);

    private async Task<PingProbeResult> PingViaTunnelAsync(
        string host,
        int seq,
        string timestamp,
        int timeoutMs,
        CancellationToken ct)
    {
        EnsureValidTunnelHost(host);

        var timeoutSec = Math.Max(1, timeoutMs / 1000);
        var escapedHost = InputValidator.EscapeShellArg(host.Trim());
        var command = BuildTunnelPingCommand(escapedHost, timeoutSec);

        try
        {
            var (output, exitStatus) = await Task.Run(() =>
            {
                using var cmd = _sshClient!.CreateCommand(command);
                cmd.CommandTimeout = TimeSpan.FromMilliseconds(timeoutMs + 5000);
                cmd.Execute();
                return (cmd.Result, cmd.ExitStatus);
            }, ct).ConfigureAwait(false);

            if (ReadTunnelPingLatency(output, exitStatus) is long milliseconds)
            {
                return new PingProbeResult(seq, timestamp, milliseconds, PingStatus.Success, 0, "OK", host);
            }

            return new PingProbeResult(seq, timestamp, -1, PingStatus.Timeout, 0, "Timeout", host);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = ex.InnerException?.Message ?? ex.Message;
            return new PingProbeResult(seq, timestamp, -1, PingStatus.Error, 0, message, host);
        }
    }
}
