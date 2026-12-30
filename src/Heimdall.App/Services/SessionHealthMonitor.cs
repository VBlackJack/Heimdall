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
using System.Globalization;
using System.Net;
using Heimdall.App.Services.SharedSessions;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;
using Heimdall.Core.SessionHealth;

namespace Heimdall.App.Services;

/// <summary>
/// Background reachability monitor. Loads the server inventory from
/// <see cref="IConfigManager"/> on every cycle, runs a throttled batch of
/// <see cref="IHealthProbe"/> calls, and exposes the result both as a queryable
/// dictionary and as a per-server <see cref="StatusChanged"/> event the UI can
/// subscribe to.
/// </summary>
/// <remarks>
/// Gateway-fronted servers (<see cref="SshGatewayRoute.IsThroughGateway"/>)
/// and servers whose protocol exposes no probe port (Citrix, Local Shell) are
/// recorded as <see cref="HealthStatus.Unknown"/> without consuming a probe
/// slot - the MVP scope chose direct TCP only. A web console is asked for its page
/// through <see cref="IWebHealthProbe"/> when one is given: an open port says
/// nothing of a console that answers every request with an error.
/// <para>The organisation can forbid the probes through <see cref="SessionHealthMonitorPolicy"/>;
/// the monitor then behaves as switched off, whatever the user chose. One log line says whether
/// the probes run, who decided, how often and against how many targets; it is written again only
/// when one of those changes or once logging is back on, and never names a host or a session.</para>
/// </remarks>
public sealed class SessionHealthMonitor : IDisposable
{
    private readonly IConfigManager _configManager;
    private readonly IProfileLookup _profileLookup;
    private readonly IHealthProbe _probe;
    private readonly IWebHealthProbe? _webProbe;
    private readonly SessionHealthMonitorPolicy _policy;
    private readonly ConcurrentDictionary<string, HealthState> _states = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _stateGenerations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, object> _stateGates = new(StringComparer.Ordinal);
    private readonly object _lifecycleGate = new();

    private PeriodicTimer? _periodicTimer;
    private Task? _schedulerTask;
    private CancellationTokenSource? _cycleCts;
    private AppSettings? _currentSettings;
    private Schedule? _currentSchedule;
    private ReachabilityReport? _lastReport;
    private long _nextGeneration;
    private long _lifecycleVersion;
    private bool _disposed;

    public event Action<HealthStateChange>? StatusChanged;

    public SessionHealthMonitor(
        IConfigManager configManager,
        IHealthProbe probe,
        IWebHealthProbe? webProbe = null,
        IProfileLookup? profileLookup = null,
        SessionHealthMonitorPolicy? policy = null)
    {
        _configManager = configManager;
        _profileLookup = profileLookup ?? ProfileLookup.LocalOnly(configManager);
        _probe = probe;
        _webProbe = webProbe;
        _policy = policy ?? new SessionHealthMonitorPolicy();
        _configManager.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>Current per-server state snapshot. Safe to enumerate concurrently.</summary>
    public IReadOnlyDictionary<string, HealthState> States => _states;

    /// <summary>Returns the last known state for a server, or <see cref="HealthState.Initial"/> when never probed.</summary>
    public HealthState GetState(string serverId)
        => _states.TryGetValue(serverId, out var state) ? state : HealthState.Initial;

    internal long LifecycleVersion => Volatile.Read(ref _lifecycleVersion);

    /// <summary>Whether a scheduling cycle is armed, that is, probes can go out.</summary>
    internal bool IsArmed
    {
        get
        {
            lock (_lifecycleGate)
            {
                return _cycleCts is not null;
            }
        }
    }

    /// <summary>
    /// Boots the monitor with the given settings snapshot. Safe to call repeatedly;
    /// each call cancels the in-flight cycle and re-arms the sequential scheduler
    /// with the new interval. When <see cref="AppSettings.SessionHealthMonitorEnabled"/>
    /// is false, or the organisation forbids the probes, the scheduler stays stopped and existing
    /// state is cleared.
    /// </summary>
    public void Start(AppSettings settings) => Start(settings, armTimer: true);

    /// <summary>
    /// Internal seam used by unit tests to set up the throttle and settings without
    /// arming the background scheduler (which would race with manual
    /// <see cref="RunCycleAsync"/> calls).
    /// </summary>
    internal void Start(AppSettings settings, bool armTimer)
    {
        lock (_lifecycleGate)
        {
            if (_disposed) return;

            _currentSettings = settings;
            bool isOn = IsEffectivelyOn(settings);
            _currentSchedule = Schedule.Of(isOn, settings);
            StopUnsafe();
            long lifecycleVersion = Interlocked.Increment(ref _lifecycleVersion);

            if (!isOn)
            {
                ReportUnsafe(OffReport(settings));
                ResetPublishedStates();
                return;
            }

            _cycleCts = new CancellationTokenSource();
            if (armTimer)
            {
                int intervalSeconds = IntervalSecondsOf(settings);
                _periodicTimer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
                PeriodicTimer timer = _periodicTimer;
                CancellationToken token = _cycleCts.Token;
                _schedulerTask = Task.Run(
                    () => RunSequentialLoopAsync(
                        ct => timer.WaitForNextTickAsync(ct).AsTask(),
                        lifecycleVersion,
                        token),
                    CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Forgets every verdict and tells subscribers so. Clearing the dictionary alone left each row
    /// showing its last dot - a stale Up, or a Probing that never ends - once monitoring was off.
    /// </summary>
    /// <remarks>Runs under <see cref="_lifecycleGate"/>, after the lifecycle version moved on.</remarks>
    private void ResetPublishedStates()
    {
        List<HealthStateChange> resets = [];
        foreach (string serverId in _states.Keys.ToList())
        {
            object stateGate = _stateGates.GetOrAdd(serverId, static _ => new object());
            lock (stateGate)
            {
                long generation = Interlocked.Increment(ref _nextGeneration);
                _stateGenerations[serverId] = generation;
                if (_states.TryRemove(serverId, out _))
                {
                    resets.Add(new HealthStateChange(serverId, HealthState.Initial, generation));
                }
            }
        }

        foreach (HealthStateChange reset in resets)
        {
            StatusChanged?.Invoke(reset);
        }
    }

    /// <summary>Stops the timer and cancels any in-flight cycle.</summary>
    public void Stop()
    {
        lock (_lifecycleGate)
        {
            StopUnsafe();
        }
    }

    private void StopUnsafe()
    {
        _periodicTimer?.Dispose();
        _periodicTimer = null;
        _schedulerTask = null;

        // Cancel the in-flight cycle, but defer disposing the source: a running
        // cycle still holds this token and must observe cancellation (not an
        // ObjectDisposedException) before the source is reclaimed.
        var cts = _cycleCts;
        _cycleCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* Already disposed. */ }

            _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(
                _ => cts.Dispose(),
                TaskScheduler.Default);
        }
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            _configManager.SettingsChanged -= OnSettingsChanged;
            StopUnsafe();
        }
    }

    /// <summary>
    /// Restarts the monitor only when a setting it runs on changed. Every settings write raises
    /// the change, so restarting on each one cancelled the cycle in flight and pushed the next
    /// probe a whole interval away - a user saving often never saw a dot refresh.
    /// </summary>
    private void OnSettingsChanged(AppSettings settings)
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            bool isOn = IsEffectivelyOn(settings);
            if (_currentSchedule == Schedule.Of(isOn, settings))
            {
                _currentSettings = settings;

                // An "off" line dropped while logging was off is said now; a line already written
                // is not repeated. An "on" line is left to the next cycle.
                if (!isOn)
                {
                    ReportUnsafe(OffReport(settings));
                }

                return;
            }
        }

        Start(settings);
    }

    /// <summary>
    /// The settings the scheduler is armed with. The probe timeout and the concurrency cap are read
    /// at each cycle from the current settings, so they apply without a restart.
    /// </summary>
    private readonly record struct Schedule(bool Enabled, int IntervalSeconds)
    {
        public static Schedule Of(bool isOn, AppSettings settings) => new(
            isOn,
            settings.SessionHealthCheckIntervalSeconds);
    }

    /// <summary>The user's switch, unless the organisation forbids the probes.</summary>
    private bool IsEffectivelyOn(AppSettings settings)
        => settings.SessionHealthMonitorEnabled && !_policy.IsForbidden;

    private static int IntervalSecondsOf(AppSettings settings) => Math.Max(
        SettingRanges.Of(nameof(AppSettings.SessionHealthCheckIntervalSeconds)).Min,
        settings.SessionHealthCheckIntervalSeconds);

    /// <summary>What the last log line about the probes said.</summary>
    private readonly record struct ReachabilityReport(bool IsOn, bool IsByOrganisation, int IntervalSeconds, int Targets)
    {
        public string ToLogLine() => string.Create(
            CultureInfo.InvariantCulture,
            $"Background reachability probes: {(IsOn ? "on" : "off")}; set by: {(IsByOrganisation ? "organisation" : "user")}; interval: {IntervalSeconds} s; targets: {Targets}");
    }

    private ReachabilityReport OffReport(AppSettings settings)
        => new(false, _policy.IsForbidden, IntervalSecondsOf(settings), 0);

    /// <summary>Writes the report when it differs from the last one written.</summary>
    /// <remarks>Runs under <see cref="_lifecycleGate"/>.</remarks>
    private void ReportUnsafe(ReachabilityReport report)
    {
        // A line dropped because logging is off was never written, and must not count as such.
        if (!FileLogger.IsEnabled)
        {
            _lastReport = null;
            return;
        }

        if (_lastReport == report)
        {
            return;
        }

        _lastReport = report;
        FileLogger.Info(report.ToLogLine());
    }

    /// <summary>
    /// Says that the probes are on, unless the cycle that counted the targets has been superseded
    /// or stopped: an "on" line must never follow the "off" line of a later stop.
    /// </summary>
    private void ReportCycle(AppSettings settings, int targets, long lifecycleVersion)
    {
        lock (_lifecycleGate)
        {
            // Stop and Dispose disarm without advancing the version.
            if (_cycleCts is null || lifecycleVersion != Volatile.Read(ref _lifecycleVersion))
            {
                return;
            }

            ReportUnsafe(new ReachabilityReport(true, _policy.IsForbidden, IntervalSecondsOf(settings), targets));
        }
    }

    /// <summary>
    /// Executes a single probe cycle. Exposed as internal so unit tests can drive
    /// the scheduler deterministically without relying on the Timer.
    /// </summary>
    internal async Task RunCycleAsync(CancellationToken ct)
    {
        long lifecycleVersion = Volatile.Read(ref _lifecycleVersion);
        await RunCycleAsync(lifecycleVersion, ct).ConfigureAwait(false);
    }

    private async Task RunCycleAsync(long lifecycleVersion, CancellationToken ct)
    {
        var settings = _currentSettings;
        if (settings is null) return;

        long generation = Interlocked.Increment(ref _nextGeneration);
        var maxConcurrent = Math.Max(SettingRanges.Of(nameof(AppSettings.SessionHealthMaxConcurrent)).Min, settings.SessionHealthMaxConcurrent);
        // Shared profiles too: a shared session behind its gateway is left unprobed like a local
        // one, and a direct one gets its dot.
        var profiles = await _profileLookup.GetAllAsync().ConfigureAwait(false);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        // Said before any probe goes out, and only here: the count needs the inventory.
        ReportCycle(
            settings,
            profiles.Count(dto => IsTarget(dto, settings)),
            lifecycleVersion);

        // The throttle is scoped to this cycle: created and disposed here, so a
        // concurrent Stop()/Start() can never dispose a semaphore an in-flight
        // probe still holds.
        using var throttle = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        var tasks = new List<Task>(profiles.Count);
        foreach (var dto in profiles)
        {
            if (string.IsNullOrEmpty(dto.Id)) continue;
            seenIds.Add(dto.Id);
            tasks.Add(ProbeOneAsync(
                dto,
                settings,
                settings.SessionHealthProbeTimeoutMs,
                throttle,
                generation,
                lifecycleVersion,
                ct));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        // Drop state for servers removed from the inventory between cycles.
        foreach (var key in _states.Keys.ToList())
        {
            if (!seenIds.Contains(key))
            {
                PruneState(key, generation, lifecycleVersion);
            }
        }
    }

    internal async Task RunSequentialLoopAsync(
        Func<CancellationToken, Task<bool>> waitForNextTickAsync,
        CancellationToken ct)
    {
        long lifecycleVersion = Volatile.Read(ref _lifecycleVersion);
        await RunSequentialLoopAsync(
            waitForNextTickAsync,
            lifecycleVersion,
            ct).ConfigureAwait(false);
    }

    private async Task RunSequentialLoopAsync(
        Func<CancellationToken, Task<bool>> waitForNextTickAsync,
        long lifecycleVersion,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(waitForNextTickAsync);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunCycleAsync(lifecycleVersion, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                FileLogger.Warn("SessionHealthMonitor cycle failed", ex);
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            try
            {
                if (!await waitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                FileLogger.Warn("SessionHealthMonitor scheduler failed", ex);
                return;
            }
        }
    }

    /// <summary>
    /// Why a server is not probed directly, or null when it is.
    /// </summary>
    /// <remarks>
    /// A server reached through a gateway is not reachable from here by design. Dialling it
    /// directly marked it Down - a red dot for a session that connects fine - and sent a DNS query
    /// and a SYN to an internal name every interval. The SSH gateway answer is the one the
    /// connection itself acts on, through <see cref="SshGatewayRoute"/>: a profile marked for a direct
    /// connection, or whose protocol never tunnels, is probed even when it names a gateway.
    /// </remarks>
    internal static string? UnprobedReason(ServerProfileDto dto, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(settings);

        if (SshGatewayRoute.IsThroughGateway(dto, settings.GroupDefaults))
        {
            return "behind-gateway";
        }

        if (string.Equals(dto.ConnectionType, "RDP", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(dto.RdpGateway))
        {
            return "behind-rd-gateway";
        }

        return null;
    }

    /// <summary>
    /// Why a profile is not probed, or null when it is, with the port to probe. The one rule
    /// behind both the probe and the target count of the log line.
    /// </summary>
    private static string? ProbeRefusalOf(ServerProfileDto dto, AppSettings settings, out int port)
    {
        port = 0;
        if (UnprobedReason(dto, settings) is { } unprobed)
        {
            return unprobed;
        }

        int? resolved = ResolveProbePort(dto);
        if (!resolved.HasValue || resolved.Value <= 0 || resolved.Value > IPEndPoint.MaxPort)
        {
            return "no-port";
        }

        if (string.IsNullOrWhiteSpace(dto.RemoteServer))
        {
            return "no-host";
        }

        port = resolved.Value;
        return null;
    }

    /// <summary>Whether a profile counts as a target of the probes.</summary>
    private static bool IsTarget(ServerProfileDto dto, AppSettings settings)
    {
        if (string.IsNullOrEmpty(dto.Id))
        {
            return false;
        }

        try
        {
            return ProbeRefusalOf(dto, settings, out _) is null;
        }
        catch (Exception)
        {
            // Not swallowed for good: the profile's own task in ProbeOneAsync throws the same way,
            // and that failure reaches the "SessionHealthMonitor cycle failed" warning. Letting it
            // out here would stop every other probe.
            return false;
        }
    }

    private async Task ProbeOneAsync(
        ServerProfileDto dto,
        AppSettings settings,
        int timeoutMs,
        SemaphoreSlim throttle,
        long generation,
        long lifecycleVersion,
        CancellationToken ct)
    {
        // Gateway-fronted servers and protocols without a probe port short-circuit
        // before they queue against the throttle, leaving slots free for probes
        // that will actually hit the network.
        if (ProbeRefusalOf(dto, settings, out int port) is { } unprobed)
        {
            PublishState(
                dto.Id,
                new HealthState(HealthStatus.Unknown, DateTime.UtcNow, null, unprobed),
                generation,
                lifecycleVersion);
            return;
        }

        await throttle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ct.IsCancellationRequested) return;

            PublishState(
                dto.Id,
                new HealthState(HealthStatus.Probing, DateTime.UtcNow, null, null),
                generation,
                lifecycleVersion);
            var result = ResolveWebProbeAddress(dto) is { } address && _webProbe is not null
                ? await _webProbe.ProbeAsync(address, timeoutMs, ct).ConfigureAwait(false)
                : await _probe.ProbeAsync(dto.RemoteServer, port, timeoutMs, ct).ConfigureAwait(false);
            PublishState(dto.Id, result, generation, lifecycleVersion);
        }
        finally
        {
            throttle.Release();
        }
    }

    /// <summary>
    /// Maps a server profile to its probe port. SSH and SFTP share the SSH port;
    /// Citrix (StoreFront HTTP/HTTPS in this codebase) and Local Shell are
    /// intentionally non-probable in the MVP.
    /// </summary>
    internal static int? ResolveProbePort(ServerProfileDto dto)
    {
        return (dto.ConnectionType ?? string.Empty).ToUpperInvariant() switch
        {
            "RDP" => dto.RemotePort,
            "SSH" or "SFTP" => dto.SshPort,
            "VNC" => dto.VncPort,
            "WEB" => dto.WebPort,
            "FTP" => dto.FtpPort,
            "TELNET" => dto.TelnetPort,
            _ => null
        };
    }

    /// <summary>
    /// The page a web console is probed at: the root of the address its tab opens. Null for any
    /// other type, or for a web profile whose address cannot be formed, which keeps the TCP probe.
    /// </summary>
    /// <remarks>
    /// The root, not the configured path: any answer below 500 means the same there, and a deep
    /// link can carry a query or reach a page that acts when requested, every minute.
    /// </remarks>
    internal static Uri? ResolveWebProbeAddress(ServerProfileDto dto) =>
        string.Equals(dto.ConnectionType, "WEB", StringComparison.OrdinalIgnoreCase)
            && WebAddress.From(dto) is { } address
            ? new Uri(address.GetLeftPart(UriPartial.Authority) + "/")
            : null;

    internal bool PublishState(string serverId, HealthState state, long generation)
    {
        return PublishState(
            serverId,
            state,
            generation,
            Volatile.Read(ref _lifecycleVersion));
    }

    internal bool PublishState(
        string serverId,
        HealthState state,
        long generation,
        long lifecycleVersion)
    {
        if (lifecycleVersion != Volatile.Read(ref _lifecycleVersion))
        {
            return false;
        }

        object stateGate = _stateGates.GetOrAdd(serverId, static _ => new object());
        lock (stateGate)
        {
            if (lifecycleVersion != Volatile.Read(ref _lifecycleVersion))
            {
                return false;
            }

            if (_stateGenerations.TryGetValue(serverId, out long currentGeneration)
                && generation < currentGeneration)
            {
                return false;
            }

            _stateGenerations[serverId] = generation;
            _states[serverId] = state;
        }

        if (lifecycleVersion != Volatile.Read(ref _lifecycleVersion))
        {
            return false;
        }

        StatusChanged?.Invoke(new HealthStateChange(serverId, state, generation));
        return true;
    }

    private void PruneState(
        string serverId,
        long generation,
        long lifecycleVersion)
    {
        if (lifecycleVersion != Volatile.Read(ref _lifecycleVersion))
        {
            return;
        }

        object stateGate = _stateGates.GetOrAdd(serverId, static _ => new object());
        lock (stateGate)
        {
            if (lifecycleVersion != Volatile.Read(ref _lifecycleVersion))
            {
                return;
            }

            if (_stateGenerations.TryGetValue(serverId, out long currentGeneration)
                && currentGeneration > generation)
            {
                return;
            }

            _stateGenerations[serverId] = generation;
            // Keep the generation as a tombstone after removing the visible state.
            // A lingering older cycle must not be able to recreate a removed server.
            _states.TryRemove(serverId, out _);
        }
    }
}

public readonly record struct HealthStateChange(
    string ServerId,
    HealthState State,
    long Generation);
