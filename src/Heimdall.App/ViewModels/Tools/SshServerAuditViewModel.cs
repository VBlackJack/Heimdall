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

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh;
using Renci.SshNet;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// View-model backing the SSH Server Cryptographic Audit tool (<c>SSHSERVERAUDIT</c>).
/// Probes a target's RFC 4253 banner and <c>SSH_MSG_KEXINIT</c> algorithms directly or
/// through an SSH gateway chain, grades compliance, and generates exportable reports.
/// </summary>
public sealed partial class SshServerAuditViewModel : ObservableObject, IDisposable
{
    private readonly Func<string, int, SshGatewayDto?, CancellationToken, Task<SshKexInitSnapshot>> _probeRunner;
    private LocalizationManager? _localizer;
    private SshGatewayDto? _gateway;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public SshServerAuditViewModel()
        : this(ProbeWithOptionalGatewayAsync)
    {
    }

    internal SshServerAuditViewModel(
        Func<string, int, SshGatewayDto?, CancellationToken, Task<SshKexInitSnapshot>> probeRunner)
    {
        _probeRunner = probeRunner ?? throw new ArgumentNullException(nameof(probeRunner));
    }

    [ObservableProperty]
    private string _host = string.Empty;

    [ObservableProperty]
    private string _port = "22";

    [ObservableProperty]
    private bool _isAuditing;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _showError;

    [ObservableProperty]
    private bool _showEmptyState = true;

    [ObservableProperty]
    private bool _showResults;

    private const int MaxFleetAuditConcurrency = 4;

    [ObservableProperty]
    private SshServerAuditReport? _report;

    [ObservableProperty]
    private bool _showFleetResults;

    [ObservableProperty]
    private string _fleetSummaryText = string.Empty;

    [ObservableProperty]
    private SshFleetAuditDriftSummary? _lastFleetDrift;

    [ObservableProperty]
    private string _fleetDriftSummaryText = string.Empty;

    public ObservableCollection<SshFleetServerAuditEntry> FleetResults { get; } = [];

    /// <summary>
    /// Audits all saved SSH profiles concurrently (bounded to 4 simultaneous probes),
    /// automatically routing each server through its configured or inherited SSH gateway.
    /// </summary>
    public async Task RunFleetAuditAsync(
        IReadOnlyList<ServerProfileDto> servers,
        AppSettings settings,
        IReadOnlyList<SshFleetAuditBaselineEntry>? previousBaseline = null)
    {
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(settings);

        if (IsAuditing)
        {
            return;
        }

        var sshTargets = servers
            .Where(s => string.Equals(s.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(s.RemoteServer)
                && InputValidator.IsValidSshHost(s.RemoteServer.Trim()))
            .ToList();

        if (sshTargets.Count == 0)
        {
            ShowErrorMessage(L("ToolSshServerAuditFleetNoServers"));
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        IsAuditing = true;
        ShowError = false;
        ErrorMessage = string.Empty;
        FleetResults.Clear();
        LastFleetDrift = null;
        FleetDriftSummaryText = string.Empty;
        ShowFleetResults = true;
        ShowEmptyState = false;

        var gatewayLocks = new System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        var pooledGateways = new System.Collections.Concurrent.ConcurrentDictionary<string, SshClient>(StringComparer.OrdinalIgnoreCase);
        var retiredGateways = new System.Collections.Concurrent.ConcurrentBag<SshClient>();

        try
        {
            var gatewayLookup = settings.SshGateways
                .Where(g => !string.IsNullOrWhiteSpace(g.Id))
                .DistinctBy(g => g.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);

            bool usePooledRunner = _probeRunner == (Func<string, int, SshGatewayDto?, CancellationToken, Task<SshKexInitSnapshot>>)ProbeWithOptionalGatewayAsync;
            var ordered = new SshFleetServerAuditEntry?[sshTargets.Count];
            using var gate = new SemaphoreSlim(MaxFleetAuditConcurrency, MaxFleetAuditConcurrency);

            var tasks = sshTargets.Select(async (server, index) =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string host = server.RemoteServer.Trim();
                    int port = server.SshPort > 0 && InputValidator.ValidatePortRange(server.SshPort)
                        ? server.SshPort
                        : DefaultPorts.Ssh;
                    string displayName = string.IsNullOrWhiteSpace(server.DisplayName) ? host : server.DisplayName;
                    string? gatewayId = SshGatewayRoute.GatewayIdFor(server, settings.GroupDefaults);
                    SshGatewayDto? gw = gatewayId is not null && gatewayLookup.TryGetValue(gatewayId, out var resolved)
                        ? resolved
                        : null;
                    if (gatewayId is not null && gw is null)
                    {
                        string missingMsg = _localizer is not null
                            ? _localizer.Format("StatusTunnelPresetGatewayMissing", gatewayId)
                            : $"Gateway '{gatewayId}' not found.";
                        ordered[index] = new SshFleetServerAuditEntry(displayName, host, port, gatewayId, null, missingMsg, gatewayId);
                        return;
                    }

                    if (gw is null && server.SshProxyType != Heimdall.Core.Ssh.SshProxyType.None)
                    {
                        ordered[index] = new SshFleetServerAuditEntry(
                            displayName,
                            host,
                            port,
                            null,
                            null,
                            L(Heimdall.App.Localization.SshLocalizationKeys.ToolSshServerAuditProxyNotSupportedDirect));
                        return;
                    }

                    string? gwName = gw is null ? null : (string.IsNullOrWhiteSpace(gw.Name) ? gw.Host : gw.Name);

                    try
                    {
                        SshKexInitSnapshot snapshot = gw is not null && usePooledRunner
                            ? await ProbeThroughPooledGatewayAsync(host, port, gw, gatewayLocks, pooledGateways, retiredGateways, ct).ConfigureAwait(false)
                            : await _probeRunner(host, port, gw, ct).ConfigureAwait(false);
                        SshServerAuditReport report = SshServerAuditEngine.Evaluate(snapshot);
                        ordered[index] = new SshFleetServerAuditEntry(displayName, host, port, gwName, report, GatewayId: gw?.Id);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        FileLogger.Warn($"[SshServerAudit] fleet probe failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                        ordered[index] = new SshFleetServerAuditEntry(displayName, host, port, gwName, null, DescribeProbeFailure(ex), gw?.Id);
                    }
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks).ConfigureAwait(true);

            foreach (var entry in ordered)
            {
                if (entry is not null)
                {
                    FleetResults.Add(entry);
                }
            }

            int audited = FleetResults.Count(e => e.Report is not null);
            int anssiPass = FleetResults.Count(e => e.Report?.IsAnssiCompliant == true);
            int pqCount = FleetResults.Count(e => e.Report?.HasPostQuantumKex == true);
            int errors = FleetResults.Count - audited;
            FleetSummaryText = _localizer is not null
                ? _localizer.FormatCount(
                    FleetResults.Count,
                    "ToolSshServerAuditFleetSummaryOne",
                    "ToolSshServerAuditFleetSummary",
                    FleetResults.Count,
                    anssiPass,
                    pqCount,
                    errors)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    L("ToolSshServerAuditFleetSummary"),
                    FleetResults.Count,
                    anssiPass,
                    pqCount,
                    errors);

            var firstReport = FleetResults.FirstOrDefault(e => e.Report is not null)?.Report;
            if (firstReport is not null)
            {
                Report = firstReport;
                ShowResults = true;
            }

            if (previousBaseline is { Count: > 0 })
            {
                var drift = SshServerAuditEngine.CompareAgainstBaseline(FleetResults, previousBaseline);
                LastFleetDrift = drift;
                FleetDriftSummaryText = DescribeFleetDriftSummary(
                    _localizer, drift.Improved, drift.Regressed, drift.Unchanged, drift.NewHosts);
            }
        }
        catch (OperationCanceledException)
        {
            ShowErrorMessage(L("ToolSshServerAuditCancelled"));
        }
        finally
        {
            foreach (SshClient pooledClient in pooledGateways.Values.Concat(retiredGateways))
            {
                try { pooledClient.Dispose(); }
                catch (Exception) { }
            }

            foreach (SemaphoreSlim gwLock in gatewayLocks.Values)
            {
                gwLock.Dispose();
            }

            IsAuditing = false;
        }
    }

    public void Initialize(LocalizationManager? localizer)
    {
        _localizer = localizer;
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gateway = gateway;
    }

    [RelayCommand]
    private async Task RunAuditAsync()
    {
        if (IsAuditing)
        {
            return;
        }

        string trimmedHost = Host?.Trim() ?? string.Empty;
        if (!InputValidator.IsValidSshHost(trimmedHost))
        {
            ShowErrorMessage(L("ToolSshServerAuditErrInvalidHost"));
            return;
        }

        if (!int.TryParse(Port?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int portNum)
            || !InputValidator.ValidatePortRange(portNum))
        {
            ShowErrorMessage(L("ToolSshServerAuditErrInvalidPort"));
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        IsAuditing = true;
        ShowError = false;
        ErrorMessage = string.Empty;

        try
        {
            SshKexInitSnapshot snapshot = await _probeRunner(trimmedHost, portNum, _gateway, ct)
                .ConfigureAwait(true);

            Report = SshServerAuditEngine.Evaluate(snapshot);
            ShowEmptyState = false;
            ShowResults = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            ShowErrorMessage(L("ToolSshServerAuditCancelled"));
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[SshServerAudit] probe failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            ShowErrorMessage(DescribeProbeFailure(ex));
        }
        finally
        {
            IsAuditing = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
    }

    private void ShowErrorMessage(string message)
    {
        ErrorMessage = message;
        ShowError = !string.IsNullOrWhiteSpace(message);
    }

    private string L(string key) => _localizer?[key] ?? key;

    /// <summary>The drift of a fleet scan against the last one, each count worded by its number.</summary>
    internal static string DescribeFleetDriftSummary(
        LocalizationManager? localizer, int improved, int regressed, int unchanged, int newHosts)
    {
        if (localizer is null)
        {
            return "ToolSshServerAuditFleetDriftSummary";
        }

        return localizer.Format(
            "ToolSshServerAuditFleetDriftSummary",
            localizer.FormatCount(improved, "ToolSshServerAuditDriftCountImprovedOne", "ToolSshServerAuditDriftCountImproved", improved),
            localizer.FormatCount(regressed, "ToolSshServerAuditDriftCountRegressedOne", "ToolSshServerAuditDriftCountRegressed", regressed),
            localizer.FormatCount(unchanged, "ToolSshServerAuditDriftCountUnchangedOne", "ToolSshServerAuditDriftCountUnchanged", unchanged),
            localizer.FormatCount(newHosts, "ToolSshServerAuditDriftCountNewOne", "ToolSshServerAuditDriftCountNew", newHosts));
    }

    /// <summary>
    /// Maps a probe failure to a fixed localized sentence by kind. The exception text is never
    /// shown: it can carry library English, host names and gateway details.
    /// </summary>
    private string DescribeProbeFailure(Exception ex)
    {
        SshFailureCode code = ex is TimeoutException
            ? SshFailureCode.NetworkTimedOut
            : FailureClassifier.Classify(ex).Code;

        string key = code switch
        {
            SshFailureCode.NetworkTimedOut or SshFailureCode.AuthTimeout => "ToolSshServerAuditErrProbeTimeout",
            SshFailureCode.NetworkRefused => "ToolSshServerAuditErrProbeRefused",
            SshFailureCode.AuthRejected
                or SshFailureCode.KeyRejected
                or SshFailureCode.PasswordRejected
                or SshFailureCode.NoSupportedAuth
                or SshFailureCode.TooManyAuthFailures => "ToolSshServerAuditErrProbeAuth",
            _ => "ToolSshServerAuditErrProbeFailed"
        };

        return L(key);
    }

    private static async Task<SshKexInitSnapshot> ProbeWithOptionalGatewayAsync(
        string host,
        int port,
        SshGatewayDto? gateway,
        CancellationToken ct)
    {
        if (gateway is null)
        {
            return await SshKexInitProbe.ProbeAsync(host, port, host, port, cancellationToken: ct)
                .ConfigureAwait(false);
        }

        using var gatewayClient = await ToolGatewayConnector.ConnectAsync(gateway, ct)
            .ConfigureAwait(false);
        return await ProbeThroughGatewayClientAsync(gatewayClient, gatewayLock: null, host, port, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Probes through the fleet's shared connection to <paramref name="gateway"/>. The gateway lock
    /// covers the connection and every change to the client's forwarded port list; the probe itself
    /// runs outside the lock so servers behind the same gateway are still audited in parallel.
    /// A dropped pooled connection is replaced, not disposed, because other probes may still hold
    /// it: it is retired and disposed with the rest when the fleet audit ends.
    /// </summary>
    private static async Task<SshKexInitSnapshot> ProbeThroughPooledGatewayAsync(
        string host,
        int port,
        SshGatewayDto gateway,
        System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> gatewayLocks,
        System.Collections.Concurrent.ConcurrentDictionary<string, SshClient> pooledGateways,
        System.Collections.Concurrent.ConcurrentBag<SshClient> retiredGateways,
        CancellationToken ct)
    {
        SemaphoreSlim gwLock = gatewayLocks.GetOrAdd(gateway.Id, static _ => new SemaphoreSlim(1, 1));
        SshClient gatewayClient;
        await gwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!pooledGateways.TryGetValue(gateway.Id, out SshClient? existing) || !existing.IsConnected)
            {
                if (existing is not null)
                {
                    retiredGateways.Add(existing);
                }

                existing = await ToolGatewayConnector.ConnectAsync(gateway, ct).ConfigureAwait(false);
                pooledGateways[gateway.Id] = existing;
            }

            gatewayClient = existing;
        }
        finally
        {
            gwLock.Release();
        }

        return await ProbeThroughGatewayClientAsync(gatewayClient, gwLock, host, port, ct).ConfigureAwait(false);
    }

    private static Task<SshKexInitSnapshot> ProbeThroughGatewayClientAsync(
        SshClient gatewayClient,
        SemaphoreSlim? gatewayLock,
        string host,
        int port,
        CancellationToken ct)
    {
        var forward = new ForwardedPortLocal(LoopbackBinding.DefaultHost, 0, ForwardTargetHost.Unbracket(host), (uint)port);
        return ProbeThroughSharedForwardAsync(
            gatewayLock,
            attach: () =>
            {
                gatewayClient.AddForwardedPort(forward);
                forward.Start();
            },
            probe: () => SshKexInitProbe.ProbeAsync(
                LoopbackBinding.DefaultHost,
                (int)forward.BoundPort,
                host,
                port,
                cancellationToken: ct),
            detach: () =>
            {
                try
                {
                    if (forward.IsStarted)
                    {
                        forward.Stop();
                    }

                    gatewayClient.RemoveForwardedPort(forward);
                }
                finally
                {
                    forward.Dispose();
                }
            },
            ct);
    }

    /// <summary>
    /// Runs <paramref name="attach"/>, then <paramref name="probe"/>, then <paramref name="detach"/>.
    /// When <paramref name="gatewayLock"/> is given, attach and detach each run under it, because
    /// SSH.NET keeps a client's forwarded ports in a plain list that concurrent probes through the
    /// same client would otherwise change at once. The probe runs outside the lock. Detach always
    /// runs, even when attach or the probe failed or was cancelled, and its own failure is ignored.
    /// </summary>
    internal static async Task<T> ProbeThroughSharedForwardAsync<T>(
        SemaphoreSlim? gatewayLock,
        Action attach,
        Func<Task<T>> probe,
        Action detach,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(attach);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(detach);

        try
        {
            await RunUnderOptionalLockAsync(gatewayLock, attach, ct).ConfigureAwait(false);
            return await probe().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                // Cleanup must not be skipped because the audit was cancelled.
                await RunUnderOptionalLockAsync(gatewayLock, detach, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best-effort cleanup on probe close.
            }
        }
    }

    private static async Task RunUnderOptionalLockAsync(SemaphoreSlim? gatewayLock, Action action, CancellationToken ct)
    {
        if (gatewayLock is null)
        {
            ct.ThrowIfCancellationRequested();
            action();
            return;
        }

        await gatewayLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // A release that follows the cancel closely can still hand the lock to this wait.
            ct.ThrowIfCancellationRequested();
            action();
        }
        finally
        {
            gatewayLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
