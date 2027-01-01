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
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;

namespace Heimdall.App.ViewModels.Tunnels;

internal interface ITunnelsHost
{
    ConnectionViewModel Connection { get; }

    AppSettings? CurrentSettings { get; }

    /// <summary>
    /// The gateways of the shared session sources, which the canonical settings never hold; a
    /// shared session's route is named from them.
    /// </summary>
    IReadOnlyList<SshGatewayDto> SharedGateways => [];

    string StatusText { get; set; }

    /// <summary>
    /// Asks the user to confirm an action that disconnects sessions; true to go ahead.
    /// </summary>
    Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread: at once when already on it, queued
    /// otherwise.
    /// </summary>
    void RunOnUi(Action action) => action();
}

/// <summary>
/// View-model backing the Tunnels retractable panel and Tunnels tab
/// DataGrid. Owns the active tunnel list, close / copy / close-all
/// commands, and the tunnel-route resolver used by session tabs to
/// display "via GatewayA &#x2192; GatewayB" annotations.
/// </summary>
/// <remarks>
/// Composition: instantiated inside <see cref="MainViewModel"/>'s
/// constructor (<see cref="MainViewModel.Tunnels"/>) - no DI registration.
/// Subscribes to <see cref="TunnelManager.TunnelOpened"/> /
/// <see cref="TunnelManager.TunnelClosed"/> in its constructor and
/// unsubscribes in <see cref="Dispose"/> (which <see cref="MainViewModel.Dispose"/>
/// calls from its own cleanup path).
/// </remarks>
public sealed partial class TunnelsViewModel : ObservableObject, IDisposable
{
    private readonly ITunnelsHost _host;
    private readonly LocalizationManager _localizer;
    private readonly TunnelManager _tunnelManager;
    private readonly ConnectionStateMachine _connectionSm;
    private readonly HostKeyStore _hostKeyStore;
    private readonly IHostKeyVerifier _hostKeyVerifier;
    private readonly IConfigManager _configManager;
    private readonly Func<SshAgentPreference, SshAgentRegistry> _agentRegistryFactory;
    private readonly IDialogService? _dialogService;
    private static readonly TimeSpan InteractiveGatewayAuthTimeout = TimeSpan.FromMinutes(2);
    private readonly PropertyChangedEventHandler _connectionPropertyChangedHandler;
    private readonly NotifyCollectionChangedEventHandler _activeSessionsCollectionChangedHandler;
    private readonly PropertyChangedEventHandler _tabPropertyChangedHandler;
    private readonly HashSet<SessionTabViewModel> _trackedTabs = [];
    private readonly HashSet<EmbeddedSshView> _trackedSshViews = [];
    private readonly Dictionary<int, SupervisedTunnelEntry> _supervisedTunnels = new();
    private ObservableCollection<SessionTabViewModel>? _activeSessionsSubscription;

    private sealed class SupervisedTunnelEntry
    {
        public int TrackingKey { get; set; }
        public required string GatewayId { get; init; }
        public required string GatewayName { get; init; }
        public string? GatewayRoute { get; set; }
        public string LocalBindHost { get; set; } = LoopbackBinding.DefaultHost;
        public TunnelForwardMode Mode { get; init; }
        public required string RemoteHost { get; init; }
        public int RemotePort { get; init; }
        public int LocalPort { get; init; }
        public required string Label { get; init; }
        public CancellationTokenSource? ReconnectCts { get; set; }
        public TunnelLifecycleState State { get; set; } = TunnelLifecycleState.Active;
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public bool AwaitingUnlock { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    }
    private AppSettings? _settingsSnapshot;

    /// <summary>
    /// Wait before reconnect attempt <c>n</c> (1-based). A seam so a test need not sit through the
    /// real backoff; production keeps <see cref="TunnelReconnectPolicy.GetBackoffDelay"/>.
    /// </summary>
    internal Func<int, TimeSpan> ReconnectDelay { get; set; } = TunnelReconnectPolicy.GetBackoffDelay;

    private long _panelResolveVersion;
    private bool _disposed;

    /// <summary>
    /// Creates a tunnels VM bound to the shell and wires up the tunnel manager events.
    /// </summary>
    /// <remarks>
    /// Internal on purpose: production builds this through <see cref="ITunnelsViewModelFactory"/>,
    /// which owns the tunnelling collaborators. Leaving it public would let a caller assemble those
    /// dependencies itself and bypass the single composition path.
    /// </remarks>
    internal TunnelsViewModel(
        MainViewModel main,
        LocalizationManager localizer,
        TunnelManager tunnelManager,
        ConnectionStateMachine connectionSm,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        IConfigManager configManager)
        : this(
            (ITunnelsHost)main,
            localizer,
            tunnelManager,
            connectionSm,
            hostKeyStore,
            hostKeyVerifier,
            configManager)
    {
    }

    /// <param name="agentRegistryFactory">
    /// Builds the SSH agent registry the manual-tunnel command observes. Left
    /// null in production, where it resolves to the real Pageant and Windows
    /// OpenSSH probes; a test supplies its own so the composed refusal does not
    /// depend on what happens to be running on the machine.
    /// </param>
    internal TunnelsViewModel(
        ITunnelsHost host,
        LocalizationManager localizer,
        TunnelManager tunnelManager,
        ConnectionStateMachine connectionSm,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        IConfigManager configManager,
        Func<SshAgentPreference, SshAgentRegistry>? agentRegistryFactory = null,
        IDialogService? dialogService = null)
    {
        _host = host;
        _localizer = localizer;
        _tunnelManager = tunnelManager;
        _connectionSm = connectionSm;
        _hostKeyStore = hostKeyStore;
        _hostKeyVerifier = hostKeyVerifier;
        _configManager = configManager;
        _agentRegistryFactory = agentRegistryFactory ?? SshAgentRegistry.CreateDefault;
        _dialogService = dialogService;
        _settingsSnapshot = host.CurrentSettings;
        _connectionPropertyChangedHandler = OnConnectionPropertyChanged;
        _activeSessionsCollectionChangedHandler = OnActiveSessionsCollectionChanged;
        _tabPropertyChangedHandler = OnTabPropertyChanged;

        _tunnelManager.TunnelOpened += OnTunnelOpened;
        _tunnelManager.TunnelClosed += OnTunnelClosed;
        _tunnelManager.TunnelLossNoticed += OnTunnelLossNoticed;
        _localizer.LocaleChanged += OnLocaleChanged;
        _configManager.SettingsChanged += OnSettingsChanged;
        _host.Connection.PropertyChanged += _connectionPropertyChangedHandler;
        _host.Connection.DetachedSessionsChanged += RefreshList;
        SubscribeToActiveSessions(_host.Connection.ActiveSessions);
        SyncSavedPresets(_settingsSnapshot);
    }

    // ── Observable state ─────────────────────────────────────────────

    /// <summary>Whether the retractable tunnels panel in the status bar is expanded.</summary>
    [ObservableProperty]
    private bool _isPanelOpen;

    /// <summary>Live snapshot of active tunnels - bound by the DataGrid.</summary>
    [ObservableProperty]
    private ObservableCollection<TunnelInfo> _list = new();

    /// <summary>Saved tunnel favorites / presets persisted in settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedPresets))]
    private ObservableCollection<SavedTunnelPresetDto> _savedPresets = new();

    /// <summary>True when at least one tunnel preset is saved.</summary>
    public bool HasSavedPresets => SavedPresets.Count > 0;

    /// <summary>Row currently selected in the tunnels DataGrid.</summary>
    [ObservableProperty]
    private TunnelInfo? _selectedItem;

    /// <summary>
    /// Number of active tunnels - bound by the status-bar badge and the
    /// tunnels tab count indicator. Maintained alongside
    /// <see cref="List"/> on every refresh.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _count;

    /// <summary>The tunnel count on the status bar, worded by its number.</summary>
    public string CountText =>
        _localizer.FormatCount(Count, "StatusTunnelCountOne", "StatusTunnelCount", Count);

    /// <summary>True when there are no active tunnels.</summary>
    public bool HasNoTunnels => List.Count == 0;

    /// <summary>Localized tunnel panel header text before the live count.</summary>
    public string TunnelPanelHeaderPrefix
    {
        get
        {
            var header = _localizer["TunnelPanelHeader"];
            var idx = header.IndexOf("{0}", StringComparison.Ordinal);
            return idx >= 0 ? header[..idx] : header;
        }
    }

    /// <summary>Localized tunnel panel header text after the live count.</summary>
    public string TunnelPanelHeaderSuffix
    {
        get
        {
            var header = _localizer["TunnelPanelHeader"];
            var idx = header.IndexOf("{0}", StringComparison.Ordinal);
            return idx >= 0 ? header[(idx + 3)..] : string.Empty;
        }
    }

    /// <summary>
    /// Generated partial: refreshes the <see cref="HasNoTunnels"/>
    /// notification whenever the list collection is replaced.
    /// </summary>
    partial void OnListChanged(ObservableCollection<TunnelInfo> value)
    {
        OnPropertyChanged(nameof(HasNoTunnels));
    }

    // ── Commands ─────────────────────────────────────────────────────

    /// <summary>
    /// Toggles the retractable tunnels panel in the status bar. Bound to
    /// the tunnel icon button.
    /// </summary>
    [RelayCommand]
    private async Task TogglePanelAsync()
    {
        var newValue = !IsPanelOpen;
        var activeTab = _host.Connection.ActiveSession;

        if (activeTab is not null)
        {
            activeTab.TunnelsPanelManualOverride = newValue;
            await PersistPanelOverrideAsync(activeTab, newValue).ConfigureAwait(true);
        }

        IsPanelOpen = newValue;
    }

    internal async Task ResolveAndApplyPanelStateAsync()
    {
        var version = Interlocked.Increment(ref _panelResolveVersion);
        var resolved = await ResolvePanelStateAsync().ConfigureAwait(true);

        if (version == Volatile.Read(ref _panelResolveVersion))
        {
            IsPanelOpen = resolved;
        }
    }

    private async Task<bool> ResolvePanelStateAsync()
    {
        var defaultExpanded = GetApplicationDefaultExpanded();
        var activeTab = _host.Connection.ActiveSession;
        if (activeTab is null)
        {
            return defaultExpanded;
        }

        if (activeTab.TunnelsPanelManualOverride is bool manualOverride)
        {
            return manualOverride;
        }

        var profile = await LoadProfileForTabAsync(activeTab).ConfigureAwait(true);
        return profile?.TunnelsPanelExpanded ?? defaultExpanded;
    }

    private bool GetApplicationDefaultExpanded()
    {
        var settings = _settingsSnapshot ?? _host.CurrentSettings ?? new AppSettings();
        return !settings.CollapseTunnelsPanelByDefault;
    }

    private async Task<ServerProfileDto?> LoadProfileForTabAsync(SessionTabViewModel activeTab)
    {
        if (activeTab.IsAdHoc || string.IsNullOrWhiteSpace(activeTab.OriginalServerId))
        {
            return null;
        }

        try
        {
            var servers = await _configManager.LoadServersAsync().ConfigureAwait(true);
            return servers.FirstOrDefault(server =>
                string.Equals(server.Id, activeTab.OriginalServerId, StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] load profile panel state failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            return null;
        }
    }

    private async Task PersistPanelOverrideAsync(SessionTabViewModel activeTab, bool expanded)
    {
        if (activeTab.IsAdHoc || string.IsNullOrWhiteSpace(activeTab.OriginalServerId))
        {
            return;
        }

        try
        {
            bool updated = await _configManager.MutateServersAsync(servers =>
            {
                ServerProfileDto? profile = servers.FirstOrDefault(server =>
                    string.Equals(server.Id, activeTab.OriginalServerId, StringComparison.Ordinal));
                if (profile is null)
                {
                    return false;
                }

                profile.TunnelsPanelExpanded = expanded;
                return true;
            }).ConfigureAwait(true);

            if (!updated)
            {
                FileLogger.Warn(
                    $"[TunnelsViewModel] profile {LogIdentity.Profile(activeTab.OriginalServerId)} not found; using tab-local panel state only.");
                return;
            }

            FileLogger.Info(
                $"[TunnelsViewModel] persisted tunnels panel expanded={expanded} for profile {LogIdentity.Profile(activeTab.OriginalServerId)}.");
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] persist profile panel state failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Force-closes a single tunnel, refreshes the list and reports the
    /// result in the shell status bar.
    /// </summary>
    /// <remarks>
    /// Closing ignores how many sessions hold the tunnel, so a session still running through it
    /// loses its transport. That used to happen without a word; the user is now told how many
    /// sessions it disconnects and asked first.
    /// </remarks>
    [RelayCommand]
    private async Task CloseAsync(TunnelInfo? tunnel)
    {
        if (tunnel is null)
        {
            return;
        }

        if (tunnel.IsSessionBound)
        {
            if (string.IsNullOrWhiteSpace(tunnel.SessionForwardId))
            {
                return;
            }

            foreach (var tab in _host.Connection.AllOpenSessions)
            {
                foreach (var pane in SplitTreeHelper.EnumerateLeaves(tab.RootContent))
                {
                    if (pane.HostControl is EmbeddedSshView sshView
                        && sshView.TryRemoveSessionForward(tunnel.SessionForwardId))
                    {
                        RefreshList();
                        int portDisplay = tunnel.IsRemoteOnly && tunnel.RemoteBindPort > 0
                            ? tunnel.RemoteBindPort
                            : tunnel.LocalPort;
                        _host.StatusText = _localizer.Format("HotForwardStatusRemoved", portDisplay);
                        return;
                    }
                }
            }

            return;
        }

        int trackingKey = tunnel.EffectiveTrackingKey;
        int sessions = CountSessionsOnTunnel(trackingKey);
        if (sessions > 0
            && !await _host.ConfirmAsync(
                _localizer["ConfirmCloseTunnelInUseTitle"],
                _localizer.FormatCount(
                    sessions,
                    "ConfirmCloseTunnelInUseOne",
                    "ConfirmCloseTunnelInUseOther",
                    tunnel.LocalPort,
                    sessions)))
        {
            return;
        }

        // User-initiated close disables any opt-in auto-reconnect supervision for this tunnel.
        CancelAndRemoveSupervision(trackingKey);

        // The close event reports the result, teardown error included; writing the plain
        // message here as well used to hide that error.
        _tunnelManager.ForceCloseTunnel(trackingKey);
        RefreshList();
    }

    /// <summary>
    /// Closes every active tunnel, refreshes the list and reports the
    /// result in the shell status bar.
    /// </summary>
    [RelayCommand]
    private async Task CloseAllAsync()
    {
        int sessions = _tunnelManager.GetActiveTunnels().Sum(tunnel => CountSessionsOnTunnel(tunnel.LocalPort));
        if (sessions > 0
            && !await _host.ConfirmAsync(
                _localizer["ConfirmCloseTunnelInUseTitle"],
                _localizer.FormatCount(
                    sessions,
                    "ConfirmCloseAllTunnelsInUseOne",
                    "ConfirmCloseAllTunnelsInUseOther",
                    sessions)))
        {
            return;
        }

        CancelAllSupervisions();
        _tunnelManager.CloseAllTunnels();
        Count = 0;
        RefreshList();
        _host.StatusText = _localizer["StatusAllTunnelsClosed"];
    }

    /// <summary>
    /// Copies the local port of the given tunnel to the clipboard.
    /// Silent-warn on clipboard failures (common in RDP sessions).
    /// </summary>
    [RelayCommand]
    private void CopyPort(TunnelInfo? tunnel)
    {
        if (tunnel is null)
        {
            return;
        }

        try
        {
            int portToCopy = tunnel.IsRemoteOnly && tunnel.EffectiveRemoteLocalPort > 0
                ? tunnel.EffectiveRemoteLocalPort
                : tunnel.LocalPort;
            System.Windows.Clipboard.SetText(portToCopy.ToString());
            _host.StatusText = _localizer.Format("StatusPortCopied", portToCopy);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] clipboard copy: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Promotes an active tunnel to a persistent favorite: session-bound hot forwards are saved
    /// onto their owning local SSH server profile, while gateway tunnels are saved as reusable
    /// <see cref="SavedTunnelPresetDto"/> entries.
    /// </summary>
    [RelayCommand]
    private async Task SaveAsPresetAsync(TunnelInfo? tunnel)
    {
        if (tunnel is null)
        {
            return;
        }

        if (tunnel.IsSessionBound || !string.IsNullOrWhiteSpace(tunnel.SessionForwardId))
        {
            await SaveSessionForwardToProfileAsync(tunnel).ConfigureAwait(true);
            return;
        }

        var settings = _settingsSnapshot ?? _host.CurrentSettings;
        var preset = TryBuildPresetFromTunnel(tunnel, settings?.SshGateways ?? []);
        if (preset is null)
        {
            _host.StatusText = _localizer["StatusTunnelPromoteUnsupported"];
            return;
        }

        await SaveTunnelPresetAsync(preset).ConfigureAwait(true);
    }

    internal static SavedTunnelPresetDto? TryBuildPresetFromTunnel(
        TunnelInfo tunnel,
        IReadOnlyList<SshGatewayDto> gateways)
    {
        ArgumentNullException.ThrowIfNull(tunnel);
        ArgumentNullException.ThrowIfNull(gateways);

        if (tunnel.IsSessionBound || !string.IsNullOrWhiteSpace(tunnel.SessionForwardId)
            || gateways.Count == 0 || string.IsNullOrWhiteSpace(tunnel.ServerName))
        {
            return null;
        }

        var gateway = gateways.FirstOrDefault(g =>
            string.Equals(g.Name, tunnel.ServerName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(g.Host, tunnel.ServerName, StringComparison.OrdinalIgnoreCase));
        if (gateway is null)
        {
            return null;
        }

        var name = !string.IsNullOrWhiteSpace(tunnel.Label) ? tunnel.Label.Trim() : gateway.Name;

        if (tunnel.RemoteBindPort > 0
            && tunnel.SocksProxyPort <= 0
            && (string.IsNullOrEmpty(tunnel.RemoteHost) || tunnel.RemotePort <= 0))
        {
            int localTarget = tunnel.EffectiveRemoteLocalPort > 0 ? tunnel.EffectiveRemoteLocalPort : tunnel.LocalPort;
            if (localTarget <= 0)
            {
                return null;
            }

            return new SavedTunnelPresetDto
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                GatewayId = gateway.Id,
                Mode = SavedTunnelPresetDto.ModeRemote,
                LocalPort = localTarget,
                RemoteBindPort = tunnel.RemoteBindPort,
                RemoteLocalPort = localTarget
            };
        }

        if (tunnel.SocksProxyPort > 0)
        {
            return new SavedTunnelPresetDto
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                GatewayId = gateway.Id,
                Mode = SavedTunnelPresetDto.ModeDynamicSocks5,
                LocalPort = tunnel.SocksProxyPort
            };
        }

        if (tunnel.LocalPort > 0 && !string.IsNullOrWhiteSpace(tunnel.RemoteHost) && tunnel.RemotePort > 0)
        {
            return new SavedTunnelPresetDto
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                GatewayId = gateway.Id,
                Mode = SavedTunnelPresetDto.ModeLocal,
                LocalPort = tunnel.LocalPort,
                RemoteHost = tunnel.RemoteHost.Trim(),
                RemotePort = tunnel.RemotePort
            };
        }

        return null;
    }

    internal static bool ApplyTunnelToServerProfile(ServerProfileDto profile, TunnelInfo tunnel)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(tunnel);

        if (tunnel.RemoteBindPort > 0
            && tunnel.SocksProxyPort <= 0
            && (string.IsNullOrEmpty(tunnel.RemoteHost) || tunnel.RemotePort <= 0))
        {
            int localTarget = tunnel.EffectiveRemoteLocalPort > 0 ? tunnel.EffectiveRemoteLocalPort : tunnel.LocalPort;
            if (localTarget <= 0)
            {
                return false;
            }

            profile.RemoteBindPort = tunnel.RemoteBindPort;
            profile.RemoteLocalPort = localTarget;
            return true;
        }

        if (tunnel.SocksProxyPort > 0)
        {
            profile.SocksProxyPort = tunnel.SocksProxyPort;
            return true;
        }

        if (tunnel.LocalPort > 0 && !string.IsNullOrWhiteSpace(tunnel.RemoteHost) && tunnel.RemotePort > 0)
        {
            var spec = new SshLocalForwardSpec(SshLocalForwardSpec.NormalizeLoopbackBindAddress(tunnel.LocalBindHost), tunnel.LocalPort, tunnel.RemoteHost.Trim(), tunnel.RemotePort);
            var canonical = spec.ToCanonicalString();
            profile.SshLocalForwards ??= [];
            bool alreadyExists = profile.SshLocalForwards.Any(existing =>
                (SshLocalForwardSpec.TryParse(existing, out var parsed) && parsed is not null
                    && string.Equals(parsed.ToCanonicalString(), canonical, StringComparison.OrdinalIgnoreCase))
                || string.Equals(existing?.Trim(), canonical, StringComparison.OrdinalIgnoreCase));
            if (!alreadyExists)
            {
                profile.SshLocalForwards.Add(canonical);
            }

            return true;
        }

        return false;
    }

    private async Task SaveSessionForwardToProfileAsync(TunnelInfo tunnel)
    {
        string? profileId = null;
        foreach (var tab in _host.Connection.AllOpenSessions)
        {
            if (tab.IsAdHoc)
            {
                continue;
            }

            foreach (var pane in SplitTreeHelper.EnumerateLeaves(tab.RootContent))
            {
                if (pane.HostControl is EmbeddedSshView sshView
                    && sshView.GetActiveSessionForwards().Any(f =>
                        string.Equals(f.SessionForwardId, tunnel.SessionForwardId, StringComparison.Ordinal)))
                {
                    profileId = tab.ProfileLookupServerIdFor(pane);
                    break;
                }
            }

            if (!string.IsNullOrWhiteSpace(profileId))
            {
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(profileId))
        {
            _host.StatusText = _localizer["StatusTunnelPromoteUnsupported"];
            return;
        }

        try
        {
            string? savedDisplayName = await _configManager.MutateServersAsync(servers =>
            {
                var profile = servers.FirstOrDefault(s =>
                    string.Equals(s.Id, profileId, StringComparison.Ordinal));
                if (profile is null || !ApplyTunnelToServerProfile(profile, tunnel))
                {
                    return null;
                }

                return string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.RemoteServer : profile.DisplayName;
            }).ConfigureAwait(true);

            if (string.IsNullOrWhiteSpace(savedDisplayName))
            {
                _host.StatusText = _localizer["StatusTunnelPromoteUnsupported"];
                return;
            }

            _host.StatusText = _localizer.Format("StatusHotForwardSavedToProfile", savedDisplayName);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] promote hot forward to profile failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            _host.StatusText = _localizer["StatusTunnelPromoteUnsupported"];
        }
    }

    /// <summary>
    /// Opens a user-requested local-forward tunnel without creating a
    /// synthetic server profile.
    /// </summary>
    [RelayCommand]
    private async Task NewTunnelAsync()
    {
        var settings = _host.CurrentSettings;
        if (settings is null)
        {
            _host.StatusText = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _localizer["StatusManualTunnelFailed"],
                _localizer["NewTunnelSettingsUnavailable"]);
            return;
        }

        var gateways = settings.SshGateways;
        var activeTunnels = _tunnelManager.GetActiveTunnels();
        var activePorts = activeTunnels
            .Where(t => !t.IsRemoteOnly)
            .Select(t => t.LocalPort)
            .ToHashSet();
        var activeRemoteBinds = activeTunnels
            .Where(t => t.RemoteBindPort > 0)
            .Select(t => (t.ServerName, t.RemoteBindPort))
            .ToHashSet();
        var vm = new NewTunnelDialogViewModel(gateways, _localizer, activePorts, activeRemoteBinds);
        var dialog = new NewTunnelDialog
        {
            Owner = Application.Current?.MainWindow,
            DataContext = vm
        };

        if (dialog.ShowDialog() != true || vm.SelectedGateway is null)
        {
            return;
        }

        if (vm.SaveAsPreset)
        {
            await SaveTunnelPresetAsync(BuildPresetFromDialog(vm)).ConfigureAwait(true);
        }

        await LaunchManualTunnelViewModelAsync(vm, settings).ConfigureAwait(true);
    }

    internal static SavedTunnelPresetDto BuildPresetFromDialog(NewTunnelDialogViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        return new SavedTunnelPresetDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(vm.Label) ? vm.SelectedGateway?.Name ?? string.Empty : vm.Label.Trim(),
            GatewayId = vm.SelectedGateway?.Id ?? string.Empty,
            Mode = vm.ForwardMode switch
            {
                TunnelForwardMode.DynamicSocks5 => SavedTunnelPresetDto.ModeDynamicSocks5,
                TunnelForwardMode.Remote => SavedTunnelPresetDto.ModeRemote,
                _ => SavedTunnelPresetDto.ModeLocal
            },
            LocalPort = vm.LocalPort,
            RemoteHost = vm.ForwardMode == TunnelForwardMode.Local ? vm.RemoteHost.Trim() : string.Empty,
            RemotePort = vm.ForwardMode == TunnelForwardMode.Local ? vm.RemotePort : 0,
            RemoteBindPort = vm.ForwardMode == TunnelForwardMode.Remote ? vm.RemotePort : 0,
            RemoteLocalPort = vm.ForwardMode == TunnelForwardMode.Remote ? vm.LocalPort : 0,
            AutoReconnect = vm.AutoReconnect
        };
    }

    internal async Task SaveTunnelPresetAsync(SavedTunnelPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        try
        {
            await _configManager.MergeSettingAsync(s => s.SavedTunnelPresets.Add(preset))
                .ConfigureAwait(true);
            if (!SavedPresets.Any(p => string.Equals(p.Id, preset.Id, StringComparison.Ordinal)))
            {
                SavedPresets.Add(preset);
            }

            OnPropertyChanged(nameof(HasSavedPresets));
            _host.StatusText = _localizer.Format("StatusTunnelPresetSaved", preset.DisplayLabel);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] save preset failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    [RelayCommand]
    private async Task StartPresetAsync(SavedTunnelPresetDto? preset)
    {
        if (preset is null)
        {
            return;
        }

        var settings = _settingsSnapshot ?? _host.CurrentSettings;
        if (settings is null)
        {
            _host.StatusText = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _localizer["StatusManualTunnelFailed"],
                _localizer["NewTunnelSettingsUnavailable"]);
            return;
        }

        var gateway = settings.SshGateways.FirstOrDefault(
            g => string.Equals(g.Id, preset.GatewayId, StringComparison.OrdinalIgnoreCase));
        if (gateway is null)
        {
            _host.StatusText = _localizer.Format("StatusTunnelPresetGatewayMissing", preset.DisplayLabel);
            return;
        }

        var activeTunnels = _tunnelManager.GetActiveTunnels();
        var activePorts = activeTunnels
            .Where(t => !t.IsRemoteOnly)
            .Select(t => t.LocalPort)
            .ToHashSet();
        var activeRemoteBinds = activeTunnels
            .Where(t => t.RemoteBindPort > 0)
            .Select(t => (t.ServerName, t.RemoteBindPort))
            .ToHashSet();
        var vm = new NewTunnelDialogViewModel(settings.SshGateways, _localizer, activePorts, activeRemoteBinds)
        {
            SelectedGateway = gateway,
            ForwardMode = preset.Mode switch
            {
                SavedTunnelPresetDto.ModeDynamicSocks5 => TunnelForwardMode.DynamicSocks5,
                SavedTunnelPresetDto.ModeRemote => TunnelForwardMode.Remote,
                _ => TunnelForwardMode.Local
            },
            Label = preset.Name,
            AutoReconnect = preset.AutoReconnect
        };

        if (vm.ForwardMode == TunnelForwardMode.Remote)
        {
            vm.RemotePort = preset.RemoteBindPort;
            vm.LocalPort = preset.RemoteLocalPort > 0 ? preset.RemoteLocalPort : preset.LocalPort;
        }
        else if (vm.ForwardMode == TunnelForwardMode.DynamicSocks5)
        {
            vm.LocalPort = preset.LocalPort;
        }
        else
        {
            vm.RemoteHost = preset.RemoteHost;
            vm.RemotePort = preset.RemotePort;
            vm.LocalPort = preset.LocalPort;
        }

        await LaunchManualTunnelViewModelAsync(vm, settings).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task DeletePresetAsync(SavedTunnelPresetDto? preset)
    {
        if (preset is null)
        {
            return;
        }

        try
        {
            await _configManager.MergeSettingAsync(s =>
                s.SavedTunnelPresets.RemoveAll(p => string.Equals(p.Id, preset.Id, StringComparison.Ordinal)))
                .ConfigureAwait(true);
            SavedPresets.Remove(preset);
            OnPropertyChanged(nameof(HasSavedPresets));
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] delete preset failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    private void SyncSavedPresets(AppSettings? settings)
    {
        var items = settings?.SavedTunnelPresets ?? [];
        SavedPresets = new ObservableCollection<SavedTunnelPresetDto>(items);
    }

    private async Task LaunchManualTunnelViewModelAsync(NewTunnelDialogViewModel vm, AppSettings settings)
    {
        try
        {
            var result = await OpenManualTunnelAsync(vm, settings, CancellationToken.None)
                .ConfigureAwait(true);

            if (!result.Success)
            {
                _host.StatusText = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _localizer["StatusManualTunnelFailed"],
                    result.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed]);
                return;
            }

            if (vm.AutoReconnect && vm.SelectedGateway is not null && result.Tunnel is { } opened)
            {
                RegisterSupervision(vm, opened);
                RefreshList();
            }

            _host.StatusText = vm.ForwardMode switch
            {
                TunnelForwardMode.DynamicSocks5 => string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _localizer["StatusManualSocksTunnelOpened"],
                    vm.LocalPort),
                TunnelForwardMode.Remote => string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _localizer["StatusManualRemoteTunnelOpened"],
                    vm.RemotePort,
                    vm.LocalPort),
                _ => string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    _localizer["StatusManualTunnelOpened"],
                    vm.LocalPort,
                    vm.RemoteHost.Trim(),
                    vm.RemotePort)
            };
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] manual open: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            _host.StatusText = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                _localizer["StatusManualTunnelFailed"],
                TunnelFailureMessageResolver.DescribeException(ex, _localizer));
        }
    }

    /// <summary>
    /// Dials a manual local forward and composes what the user is shown when the
    /// gateway refuses the sign-in.
    /// </summary>
    /// <remarks>
    /// Internal rather than private so a test can drive the refusal path without
    /// the modal dialog <see cref="NewTunnelAsync"/> opens around it. The message
    /// this returns is the one the status bar shows, so it is the thing worth
    /// pinning.
    /// </remarks>
    /// <param name="vm">The tunnel to dial.</param>
    /// <param name="settings">Settings the gateway chain is resolved from.</param>
    /// <param name="ct">Cancels the dial.</param>
    /// <param name="hostKeyVerifier">
    /// Who is asked about a host key that is not already trusted. Null means the interactive
    /// verifier; a background reconnect passes one that never asks the user.
    /// </param>
    /// <param name="backgroundPrompts">
    /// Set by a background reconnect only. Every hop then answers no sign-in question and refuses
    /// every agent signature the confirmation setting guards, and says so here instead of opening
    /// a dialog nobody asked for. Null (a user-started open) keeps the dialogs.
    /// </param>
    internal async Task<TunnelResult> OpenManualTunnelAsync(
        NewTunnelDialogViewModel vm,
        AppSettings settings,
        CancellationToken ct,
        IHostKeyVerifier? hostKeyVerifier = null,
        BackgroundPromptRecorder? backgroundPrompts = null)
    {
        IHostKeyVerifier activeVerifier = hostKeyVerifier ?? _hostKeyVerifier;
        List<SshConnectionParams> chain;
        try
        {
            chain = GatewayChainResolver.ResolveChain(
                vm.SelectedGateway!.Id,
                settings.SshGateways,
                ConnectionHelpers.DecryptPassword,
                sshAgentPreference: settings.SshAgentPreference,
                sshCryptoPolicy: settings.SshCryptoPolicy);
            chain = chain.Select(hop => new SshConnectionParams
            {
                Host = hop.Host,
                Port = hop.Port,
                LogicalHost = hop.LogicalHost,
                LogicalPort = hop.LogicalPort,
                Username = hop.Username,
                KeyPath = hop.KeyPath,
                CertificatePath = hop.CertificatePath,
                Password = hop.Password,
                KeyPassphrase = hop.KeyPassphrase,
                UseLegacyPasswordAsKeyPassphrase = hop.UseLegacyPasswordAsKeyPassphrase,
                LegacyCredentialName = hop.LegacyCredentialName,
                ProfileId = hop.ProfileId,
                SshAgentPreference = hop.SshAgentPreference,
                AgentKeyFingerprint = hop.AgentKeyFingerprint,
                OnBeforeAgentSign = SshAgentSignConfirmHelper.BuildBeforeSignNotification(_localizer, reportStatus: null),
                ConfirmAgentSign = backgroundPrompts is not null
                    ? BackgroundPrompts.AgentConfirm(settings, backgroundPrompts)
                    : SshAgentSignConfirmHelper.BuildConfirmCallback(
                        settings,
                        hop.HostKeyVerificationHost,
                        hop.HostKeyVerificationPort,
                        _localizer,
                        ct),
                AgentForwarding = hop.AgentForwarding,
                Compression = hop.Compression,
                CryptoPolicy = hop.CryptoPolicy,
                ProxyType = hop.ProxyType,
                ProxyHost = hop.ProxyHost,
                ProxyPort = hop.ProxyPort,
                ProxyUsername = hop.ProxyUsername,
                ProxyPassword = hop.ProxyPassword,
                X11Forwarding = hop.X11Forwarding,
                ConnectTimeout = hop.ConnectTimeout,
                AuthenticationTimeout = _dialogService is not null && backgroundPrompts is null
                    ? InteractiveGatewayAuthTimeout
                    : hop.AuthenticationTimeout,
                KeepAliveIntervalSeconds = hop.KeepAliveIntervalSeconds,
                KeyboardInteractive = hop.KeyboardInteractive,
                AgentSigning = hop.AgentSigning,
                KeyboardInteractiveResponder = backgroundPrompts is not null
                    ? BackgroundPrompts.Responder(backgroundPrompts)
                : _dialogService is null
                    ? hop.KeyboardInteractiveResponder
                    : request =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return _dialogService.ShowPasswordInputAsync(
                            _localizer[SshLocalizationKeys.InteractivePromptTitle],
                            string.Format(
                                _localizer[SshLocalizationKeys.InteractivePromptMessage],
                                hop.HostKeyVerificationHost,
                                hop.Username,
                                ServerPromptText.Sanitize(request)),
                            ct).GetAwaiter().GetResult();
                    }
            }).ToList();
        }
        catch (VaultLockedException) when (backgroundPrompts is not null)
        {
            // A background reconnect waits for the unlock: a failed result would cost an attempt.
            throw;
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] gateway chain setup failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            return new TunnelResult(
                false,
                null,
                TunnelFailureMessageResolver.DescribeException(ex, _localizer),
                ex is GatewayChainException chainFailure ? chainFailure.Code : SshFailureCode.Unknown);
        }

        var agentRegistry = _agentRegistryFactory(settings.SshAgentPreference);
        if (chain.Any(hop => hop.AgentForwarding)
            && !agentRegistry.HasPlinkCompatibleAgent()
            && agentRegistry.HasAnyNonPlinkAgent())
        {
            var message = _localizer[SshLocalizationKeys.ErrorPlinkOpenSshAgentUnsupported];
            return new TunnelResult(false, null, message, SshFailureCode.PageantKeyUnavailable);
        }

        // Every hop, not just the root: a later hop with no usable sign-in
        // source fails the same way, and only after the chain has been dialled
        // up to it.
        var preflight = AuthPreflightChecker.CheckChain(chain, isTunnelMode: true, agentRegistry);
        if (!preflight.Result.Success)
        {
            return new TunnelResult(
                false,
                null,
                TunnelFailureMessageResolver.ResolvePreflightMessage(preflight.Result, _localizer),
                preflight.Result.FailureCode);
        }

        var remoteHost = vm.ForwardMode == TunnelForwardMode.Local ? vm.RemoteHost.Trim() : string.Empty;
        var remotePort = vm.ForwardMode == TunnelForwardMode.Local ? vm.RemotePort : 0;
        var localPort = vm.ForwardMode == TunnelForwardMode.Remote ? 0 : vm.LocalPort;
        var socksProxyPort = vm.ForwardMode == TunnelForwardMode.DynamicSocks5 ? vm.LocalPort : 0;
        var remoteBindPort = vm.ForwardMode == TunnelForwardMode.Remote ? vm.RemotePort : 0;
        var remoteLocalPort = vm.ForwardMode == TunnelForwardMode.Remote ? vm.LocalPort : 0;
        var label = string.IsNullOrWhiteSpace(vm.Label) ? null : vm.Label.Trim();

        // The chain this dial is about to make, named as the certificate question names it.
        //
        // Recorded because the record is the one place a tunnel's route lives, and the builder
        // requires it - not because a profile can reuse this tunnel today. It cannot: reuse
        // matches on the gateway chain KEY, which a manual open leaves empty and a profile always
        // computes non-empty, so the two never match. If that ever changes, the route is already
        // on the record and correct; leaving it null here would be a hole waiting for it.
        var gatewayRoute = Heimdall.App.Services.RdpTrustPromptRoute.Describe(
            useDirectConnection: false,
            vm.SelectedGateway!.Id,
            settings.SshGateways);

        // Read before the dial, for the same reason the tunnel service reads it
        // there: the sentence composed below states how many keys this dial
        // offered, and the agents keep changing while a refusal is in flight.
        var agentAtDial = agentRegistry.Observe();

        TunnelResult result;
        if (chain.Count == 1)
        {
            result = await _tunnelManager.OpenTunnelAsync(
                    chain[0],
                    remoteHost,
                    remotePort,
                    localPort,
                    hostKeyStore: _hostKeyStore,
                    verifier: activeVerifier,
                    cancellationToken: ct,
                    keepAliveIntervalSeconds: settings.SshKeepAliveIntervalSeconds,
                    socksProxyPort: socksProxyPort,
                    remoteBindPort: remoteBindPort,
                    remoteLocalPort: remoteLocalPort,
                    label: label,
                    gatewayRoute: gatewayRoute)
                .ConfigureAwait(false);
        }
        else
        {
            result = await _tunnelManager.OpenChainedTunnelAsync(
                    chain,
                    remoteHost,
                    remotePort,
                    localPort,
                    hostKeyStore: _hostKeyStore,
                    verifier: activeVerifier,
                    cancellationToken: ct,
                    socksProxyPort: socksProxyPort,
                    remoteBindPort: remoteBindPort,
                    remoteLocalPort: remoteLocalPort,
                    label: label,
                    gatewayRoute: gatewayRoute,
                    keepAliveIntervalSeconds: settings.SshKeepAliveIntervalSeconds)
                .ConfigureAwait(false);
        }

        // Sentences the manager composed itself travel as locale keys and are
        // formatted here, before the status bar reads the message.
        result = TunnelFailureMessageResolver.Localize(result, _localizer);

        // A manual tunnel used to hand the gateway's bare sentence to the status
        // bar and stop there, so the same refused sign-in told the owner less
        // here than it did from a server profile. It is the same composition,
        // through the same helper: the gateway's wording first, the agent
        // observation after it.
        if (!result.Success && SshAuthFailureDiagnoser.IsAuthRejection(result.FailureCode))
        {
            result = result with
            {
                ErrorMessage = SshAuthFailureMessageComposer.AppendAgentObservation(
                    _localizer,
                    result.ErrorMessage,
                    chain,
                    agentAtDial.OfferableIdentityCount)
            };
        }

        return result;
    }

    // ── Public helpers ───────────────────────────────────────────────

    /// <summary>
    /// Rebuilds <see cref="List"/> and <see cref="Count"/> from the
    /// tunnel manager's current active set. Called on startup
    /// (<see cref="MainViewModel.LoadAsync"/>), on tab switch to Tunnels,
    /// and after any tunnel-manager event.
    /// </summary>
    public void RefreshList()
    {
        var rawActive = _tunnelManager.GetActiveTunnels();
        var activeKeys = new HashSet<int>();
        var tunnels = new List<TunnelInfo>(rawActive.Count + _supervisedTunnels.Count);
        foreach (TunnelInfo t in rawActive)
        {
            int key = t.EffectiveTrackingKey;
            activeKeys.Add(key);
            if (_supervisedTunnels.TryGetValue(key, out var sup) && sup.State == TunnelLifecycleState.Active)
            {
                tunnels.Add(t with { AutoReconnect = true });
            }
            else
            {
                tunnels.Add(t);
            }
        }

        foreach (SupervisedTunnelEntry sup in _supervisedTunnels.Values)
        {
            if (activeKeys.Contains(sup.TrackingKey)
                || sup.State is not (TunnelLifecycleState.Reconnecting or TunnelLifecycleState.Degraded))
            {
                continue;
            }

            tunnels.Add(BuildSupervisedSnapshot(sup));
        }
        var liveSshViews = new HashSet<EmbeddedSshView>();
        foreach (var tab in _host.Connection.AllOpenSessions.Distinct())
        {
            foreach (var pane in SplitTreeHelper.EnumerateLeaves(tab.RootContent))
            {
                if (pane.HostControl is EmbeddedSshView sshView)
                {
                    liveSshViews.Add(sshView);
                    if (_trackedSshViews.Add(sshView))
                    {
                        sshView.SessionForwardsChanged += OnSessionViewForwardsChanged;
                    }

                    var sessionForwards = sshView.GetActiveSessionForwards();
                    if (sessionForwards.Count > 0)
                    {
                        tunnels.AddRange(sessionForwards);
                    }
                }
            }
        }

        foreach (var staleView in _trackedSshViews.Where(v => !liveSshViews.Contains(v)).ToList())
        {
            staleView.SessionForwardsChanged -= OnSessionViewForwardsChanged;
            _trackedSshViews.Remove(staleView);
        }

        List = new ObservableCollection<TunnelInfo>(tunnels);
        Count = tunnels.Count;
    }

    private void OnSessionViewForwardsChanged()
    {
        if (_disposed)
        {
            return;
        }

        _host.RunOnUi(() =>
        {
            if (!_disposed)
            {
                RefreshList();
            }
        });
    }

    /// <summary>
    /// Resolves the tunnel chain route for a server, returning a display
    /// string like <c>"via GatewayA"</c> or <c>"via GatewayA &#x2192; GatewayB"</c>
    /// for chained tunnels. Returns an empty string for direct connections
    /// or when the server has no active tunnel.
    /// </summary>
    /// <param name="serverId">The session identifier the state machine tracks.</param>
    /// <param name="profileId">
    /// The profile the session was opened from. A shared profile's gateways live in its source,
    /// not in the settings, so its route is named from the settings the connection itself used.
    /// </param>
    public string ResolveRoute(string serverId, string? profileId = null)
    {
        var canonical = _host.CurrentSettings;
        if (canonical is null) return string.Empty;

        AppSettings settings = SharedSessionIds.IsShared(profileId) || SharedSessionIds.IsShared(serverId)
            ? SharedSessionSettings.WithSharedGateways(canonical, _host.SharedGateways)
            : canonical;

        var stateData = _connectionSm.GetStateData(serverId);
        if (stateData?.TunnelLocalPort is null) return string.Empty;

        var tunnel = _tunnelManager.GetTunnel(stateData.TunnelLocalPort.Value);
        if (tunnel is null) return string.Empty;

        // The route the tunnel was dialled through is recorded on it. Guessing it from the
        // gateway host named the wrong chain whenever two gateways shared a host, with another
        // user, port or parent.
        if (!string.IsNullOrWhiteSpace(tunnel.GatewayRoute))
        {
            return _localizer.Format(SshLocalizationKeys.LabelTunnelRouteVia, tunnel.GatewayRoute);
        }

        // Find which gateway hosts this tunnel by matching the tunnel's ServerName

        var gatewayId = settings.SshGateways
            .FirstOrDefault(g => string.Equals(g.Host, tunnel.ServerName, StringComparison.OrdinalIgnoreCase))?.Id;

        if (string.IsNullOrEmpty(gatewayId))
            return _localizer.Format(SshLocalizationKeys.LabelTunnelRouteVia, tunnel.ServerName);

        // Walk the gateway chain to build the full route
        var names = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (!string.IsNullOrEmpty(gatewayId) && visited.Add(gatewayId))
        {
            var gw = settings.SshGateways.FirstOrDefault(
                g => string.Equals(g.Id, gatewayId, StringComparison.OrdinalIgnoreCase));
            if (gw is null) break;
            names.Add(string.IsNullOrWhiteSpace(gw.Name) ? gw.Host : gw.Name);
            gatewayId = gw.ParentGatewayId;
        }

        if (names.Count == 0) return string.Empty;
        names.Reverse();
        return _localizer.Format(SshLocalizationKeys.LabelTunnelRouteVia, string.Join(" \u2192 ", names));
    }

    // ── Event handlers ───────────────────────────────────────────────

    // The manager raises its events on whatever thread opened or closed the tunnel: an awaited
    // dial, the liveness sweep, an SSH client's message loop. Refreshing from there enumerated
    // the open tabs while the UI thread changed them, which threw and left the badges stale, and
    // a refresh racing a close on the UI thread could put a closed tunnel back in the list. Each
    // handler now runs on the UI thread, in the order the events were raised.
    private void OnTunnelOpened(TunnelInfo info)
    {
        _host.RunOnUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            RefreshList();
            RefreshAllTunnelBadgeStates();
            // Phase 3.1 intentionally leaves visibility to tab/default state; the tab badge surfaces new tunnels.
        });
    }

    private void OnTunnelClosed(int localPort, string? error)
    {
        _host.RunOnUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            RefreshList();
            RefreshAllTunnelBadgeStates();

            // The error argument is diagnostic only (an exception type name): the status bar shows a
            // fixed localized sentence, never the relayed text.
            _host.StatusText = string.IsNullOrEmpty(error)
                ? _localizer.Format("StatusTunnelClosed", localPort)
                : _localizer.Format("StatusTunnelClosedWithError", localPort);
        });
    }

    // Raised right after the close of the same tunnel, so this replaces its plain "closed".
    // Supervision is keyed by tracking key: the port shown to the user is not the key for a -R
    // tunnel, and a local tunnel may sit on the very port a -R tunnel is bound to remotely.
    private void OnTunnelLossNoticed(TunnelLossNotice notice)
    {
        _host.RunOnUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_supervisedTunnels.TryGetValue(notice.TrackingKey, out SupervisedTunnelEntry? entry))
            {
                if (_tunnelManager.HasTunnel(notice.TrackingKey))
                {
                    // The manager already holds a live tunnel under this key: not the one that was lost.
                    CancelAndRemoveSupervision(notice.TrackingKey);
                }
                else if (entry.State == TunnelLifecycleState.Active)
                {
                    _ = SuperviseReconnectAsync(entry);
                    return;
                }
            }

            _host.StatusText = _localizer.Format("StatusTunnelLost", notice.ReportedPort);
        });
    }

    // The port the user knows the tunnel by: the remote bind port of a -R tunnel, else the local port.
    private static int DisplayPort(SupervisedTunnelEntry entry)
        => entry.Mode == TunnelForwardMode.Remote ? entry.RemotePort : entry.LocalPort;

    // True when the failure is the host key not being trusted, however it reached us.
    private static bool IsHostKeyFailure(bool verifierWasAsked, SshFailureCode? code, Exception? exception)
    {
        if (verifierWasAsked
            || code is SshFailureCode.HostKeyMismatch
                or SshFailureCode.HostKeyRevoked
                or SshFailureCode.HostKeyUnavailable
                or SshFailureCode.HostCertificateInvalid)
        {
            return true;
        }

        for (int depth = 0; exception is not null && depth < 6; depth++, exception = exception.InnerException)
        {
            if (exception is HostKeyRejectedException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What a background reconnect asks about a host key: nothing. A key that is not already
    /// trusted is refused, and the fact that it was asked is kept, because an unknown key reaches
    /// the caller as a plain cancellation.
    /// </summary>
    private sealed class BackgroundReconnectHostKeyVerifier : IHostKeyVerifier
    {
        private volatile bool _wasAsked;

        public bool WasAsked => _wasAsked;

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            _wasAsked = true;
            return Task.FromResult(HostKeyDecision.Reject);
        }
    }

    internal int SupervisedTunnelCount => _supervisedTunnels.Count;

    /// <summary>
    /// Restarts the supervision of the tunnels whose reconnect waits for the vault. Called after
    /// a successful unlock.
    /// </summary>
    internal void ResumeReconnectsAwaitingUnlock()
    {
        if (_disposed)
        {
            return;
        }

        // A tunnel closed while it waited has left the supervised set, so it is not here.
        foreach (SupervisedTunnelEntry entry in _supervisedTunnels.Values.Where(e => e.AwaitingUnlock).ToList())
        {
            _ = SuperviseReconnectAsync(entry);
        }
    }

    internal void RegisterSupervision(NewTunnelDialogViewModel vm, TunnelInfo opened)
    {
        int key = opened.EffectiveTrackingKey;
        CancelAndRemoveSupervision(key);
        _supervisedTunnels[key] = new SupervisedTunnelEntry
        {
            TrackingKey = key,
            GatewayId = vm.SelectedGateway?.Id ?? string.Empty,
            GatewayName = vm.SelectedGateway?.Name ?? opened.ServerName,
            GatewayRoute = opened.GatewayRoute,
            LocalBindHost = opened.LocalBindHost,
            Mode = vm.ForwardMode,
            RemoteHost = vm.ForwardMode == TunnelForwardMode.Local ? vm.RemoteHost.Trim() : string.Empty,
            RemotePort = vm.RemotePort,
            LocalPort = vm.LocalPort,
            Label = vm.Label?.Trim() ?? string.Empty,
            State = TunnelLifecycleState.Active,
            StartedAt = opened.StartedAt
        };
    }

    private void CancelAndRemoveSupervision(int trackingKey)
    {
        if (_supervisedTunnels.Remove(trackingKey, out var entry))
        {
            try { entry.ReconnectCts?.Cancel(); }
            catch (ObjectDisposedException) { }
            entry.ReconnectCts?.Dispose();
            entry.ReconnectCts = null;
        }
    }

    private void CancelAllSupervisions()
    {
        foreach (SupervisedTunnelEntry entry in _supervisedTunnels.Values)
        {
            try { entry.ReconnectCts?.Cancel(); }
            catch (ObjectDisposedException) { }
            entry.ReconnectCts?.Dispose();
            entry.ReconnectCts = null;
        }

        _supervisedTunnels.Clear();
    }

    private static TunnelInfo BuildSupervisedSnapshot(SupervisedTunnelEntry sup)
        => new(
            sup.GatewayName,
            sup.LocalPort,
            sup.Mode == TunnelForwardMode.Local ? sup.RemoteHost : string.Empty,
            sup.RemotePort,
            sup.StartedAt,
            IsAlive: false)
        {
            TrackingKey = sup.TrackingKey,
            GatewayRoute = sup.GatewayRoute ?? sup.GatewayName,
            LocalBindHost = sup.LocalBindHost,
            Label = string.IsNullOrWhiteSpace(sup.Label) ? null : sup.Label,
            SocksProxyPort = sup.Mode == TunnelForwardMode.DynamicSocks5 ? sup.LocalPort : 0,
            RemoteBindPort = sup.Mode == TunnelForwardMode.Remote ? sup.RemotePort : 0,
            EffectiveRemoteLocalPort = sup.Mode == TunnelForwardMode.Remote ? sup.LocalPort : 0,
            State = sup.State,
            ReconnectAttempts = sup.Attempts,
            AutoReconnect = true,
            LastError = sup.LastError
        };

    private async Task SuperviseReconnectAsync(SupervisedTunnelEntry entry)
    {
        AppSettings? settings = _settingsSnapshot ?? _host.CurrentSettings;
        if (settings is null)
        {
            entry.State = TunnelLifecycleState.Degraded;
            RefreshList();
            return;
        }

        SshGatewayDto? gateway = settings.SshGateways.FirstOrDefault(
            g => string.Equals(g.Id, entry.GatewayId, StringComparison.OrdinalIgnoreCase));
        if (gateway is null)
        {
            entry.State = TunnelLifecycleState.Degraded;
            entry.LastError = _localizer["StatusTunnelPresetGatewayMissing"];
            RefreshList();
            return;
        }

        entry.ReconnectCts?.Cancel();
        entry.ReconnectCts?.Dispose();
        entry.ReconnectCts = new CancellationTokenSource();
        CancellationToken ct = entry.ReconnectCts.Token;
        entry.AwaitingUnlock = false;

        int maxAttempts = Math.Clamp(settings.TunnelAutoReconnectMaxAttempts, 1, 20);
        entry.State = TunnelLifecycleState.Reconnecting;
        entry.Attempts = 0;
        entry.LastError = null;
        RefreshList();

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (_disposed || ct.IsCancellationRequested || !_supervisedTunnels.ContainsKey(entry.TrackingKey))
            {
                return;
            }

            entry.Attempts = attempt;
            _host.StatusText = _localizer.Format("StatusTunnelReconnecting", DisplayPort(entry), attempt, maxAttempts);
            RefreshList();

            TimeSpan delay = ReconnectDelay(attempt);
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var vm = new NewTunnelDialogViewModel(settings.SshGateways, _localizer)
            {
                SelectedGateway = gateway,
                ForwardMode = entry.Mode,
                RemoteHost = entry.RemoteHost,
                RemotePort = entry.RemotePort,
                LocalPort = entry.LocalPort,
                Label = entry.Label,
                AutoReconnect = true
            };

            var reconnectVerifier = new BackgroundReconnectHostKeyVerifier();
            var backgroundPrompts = new BackgroundPromptRecorder();
            try
            {
                TunnelResult result = await OpenManualTunnelAsync(vm, settings, ct, reconnectVerifier, backgroundPrompts)
                    .ConfigureAwait(true);
                if (result.Success && result.Tunnel is { } reopened)
                {
                    ApplyReconnectSuccess(entry, reopened, ct);
                    return;
                }

                // A close made during the dial comes back as a cancelled result: say nothing about it.
                if (IsReconnectAbandoned(entry, entry.TrackingKey, ct))
                {
                    return;
                }

                entry.LastError = result.ErrorMessage;
                if (IsHostKeyFailure(reconnectVerifier.WasAsked, result.FailureCode, null))
                {
                    StopReconnectOnHostKey(entry);
                    return;
                }

                if (backgroundPrompts.AnyNeeded)
                {
                    StopReconnectNeedsUser(entry, backgroundPrompts);
                    return;
                }

                if (!TunnelReconnectPolicy.ShouldRetry(null, result.FailureCode))
                {
                    entry.State = TunnelLifecycleState.Degraded;
                    _host.StatusText = _localizer.Format(
                        "StatusTunnelReconnectAbortedSecurity",
                        DisplayPort(entry),
                        result.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed]);
                    RefreshList();
                    return;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (VaultLockedException)
            {
                // Says nothing about the network: the entry stays Reconnecting until the unlock.
                entry.AwaitingUnlock = true;
                entry.Attempts = 0;
                FileLogger.Info($"[TunnelsViewModel] Tunnel auto-reconnect deferred on port {DisplayPort(entry)}: vault locked");
                RefreshList();
                return;
            }
            catch (Exception ex)
            {
                if (IsReconnectAbandoned(entry, entry.TrackingKey, ct))
                {
                    return;
                }

                FileLogger.Warn($"[TunnelsViewModel] reconnect attempt failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
                string reconnectFailure = TunnelFailureMessageResolver.DescribeException(ex, _localizer);
                entry.LastError = reconnectFailure;
                if (IsHostKeyFailure(reconnectVerifier.WasAsked, null, ex))
                {
                    StopReconnectOnHostKey(entry);
                    return;
                }

                if (backgroundPrompts.AnyNeeded)
                {
                    StopReconnectNeedsUser(entry, backgroundPrompts);
                    return;
                }

                if (!TunnelReconnectPolicy.ShouldRetry(ex))
                {
                    entry.State = TunnelLifecycleState.Degraded;
                    _host.StatusText = _localizer.Format("StatusTunnelReconnectAbortedSecurity", DisplayPort(entry), reconnectFailure);
                    RefreshList();
                    return;
                }
            }
        }

        entry.State = TunnelLifecycleState.Degraded;
        _host.StatusText = _localizer.FormatCount(
            maxAttempts,
            "StatusTunnelReconnectExhaustedOne",
            "StatusTunnelReconnectExhausted",
            DisplayPort(entry),
            maxAttempts);
        RefreshList();
    }

    // True once nobody wants this reconnect any more: cancelled, the view model gone, or the
    // entry no longer the one supervised under the key.
    private bool IsReconnectAbandoned(SupervisedTunnelEntry entry, int trackingKey, CancellationToken ct)
        => ct.IsCancellationRequested
            || _disposed
            || !_supervisedTunnels.TryGetValue(trackingKey, out SupervisedTunnelEntry? current)
            || !ReferenceEquals(current, entry);

    /// <summary>The lifecycle state of the entry supervised under <paramref name="trackingKey"/>, if any.</summary>
    internal TunnelLifecycleState? GetSupervisedState(int trackingKey)
        => _supervisedTunnels.TryGetValue(trackingKey, out SupervisedTunnelEntry? entry) ? entry.State : null;

    private void StopReconnectOnHostKey(SupervisedTunnelEntry entry)
    {
        entry.State = TunnelLifecycleState.Degraded;
        FileLogger.Info($"[TunnelsViewModel] Tunnel auto-reconnect stopped on port {DisplayPort(entry)}: host key not trusted");
        _host.StatusText = _localizer.Format("StatusTunnelReconnectStoppedHostKey", DisplayPort(entry));
        RefreshList();
    }

    // A background attempt reached a question only the user can answer. No further attempt is made:
    // the tunnel waits as Degraded until the user asks for the reconnect, which is the one moment a
    // sign-in or confirmation dialog may open.
    private void StopReconnectNeedsUser(SupervisedTunnelEntry entry, BackgroundPromptRecorder recorder)
    {
        bool signIn = recorder.SignInNeeded;
        entry.State = TunnelLifecycleState.Degraded;
        entry.LastError = _localizer[signIn ? "TunnelReasonSignInNeeded" : "TunnelReasonAgentConfirmNeeded"];
        FileLogger.Info(
            $"[TunnelsViewModel] Tunnel auto-reconnect stopped on port {DisplayPort(entry)}: "
            + (signIn ? "sign-in needed" : "agent confirmation needed"));
        _host.StatusText = _localizer.Format(
            signIn ? "StatusTunnelReconnectNeedsSignIn" : "StatusTunnelReconnectNeedsAgentConfirm",
            DisplayPort(entry));
        RefreshList();
    }

    // The reconnect has opened the tunnel again: re-key the supervision to it and report it.
    private void ApplyReconnectSuccess(SupervisedTunnelEntry entry, TunnelInfo reopened, CancellationToken ct)
    {
        int oldKey = entry.TrackingKey;
        int newKey = reopened.EffectiveTrackingKey;

        // Closed or removed while the dial was in flight: the tunnel it opened is nobody's.
        if (IsReconnectAbandoned(entry, oldKey, ct))
        {
            _tunnelManager.ForceCloseTunnel(newKey);
            return;
        }

        if (newKey != oldKey)
        {
            _supervisedTunnels.Remove(oldKey);
            entry.TrackingKey = newKey;
            _supervisedTunnels[newKey] = entry;
        }

        entry.State = TunnelLifecycleState.Active;
        entry.LastError = null;
        entry.StartedAt = reopened.StartedAt;
        entry.LocalBindHost = reopened.LocalBindHost;
        entry.GatewayRoute = reopened.GatewayRoute ?? entry.GatewayRoute;
        _host.StatusText = _localizer.Format(
            "StatusTunnelReconnected",
            entry.Mode == TunnelForwardMode.Remote ? reopened.RemoteBindPort : reopened.LocalPort);
        RefreshList();
    }

    /// <summary>
    /// The user's own request to bring a Degraded supervised tunnel back. One attempt, made with the
    /// ordinary prompts (sign-in questions, agent confirmation, host-key question) because the user
    /// asked for it; a failure leaves the tunnel Degraded and does not restart the background loop.
    /// </summary>
    [RelayCommand]
    private async Task ReconnectAsync(TunnelInfo? tunnel)
    {
        if (tunnel is null
            || _disposed
            || !_supervisedTunnels.TryGetValue(tunnel.EffectiveTrackingKey, out SupervisedTunnelEntry? entry)
            || entry.State != TunnelLifecycleState.Degraded)
        {
            return;
        }

        AppSettings? settings = _settingsSnapshot ?? _host.CurrentSettings;
        if (settings is null)
        {
            return;
        }

        SshGatewayDto? gateway = settings.SshGateways.FirstOrDefault(
            g => string.Equals(g.Id, entry.GatewayId, StringComparison.OrdinalIgnoreCase));
        if (gateway is null)
        {
            entry.LastError = _localizer["StatusTunnelPresetGatewayMissing"];
            RefreshList();
            return;
        }

        entry.ReconnectCts?.Cancel();
        entry.ReconnectCts?.Dispose();
        entry.ReconnectCts = new CancellationTokenSource();
        CancellationToken ct = entry.ReconnectCts.Token;

        entry.State = TunnelLifecycleState.Reconnecting;
        entry.LastError = null;
        RefreshList();

        var vm = new NewTunnelDialogViewModel(settings.SshGateways, _localizer)
        {
            SelectedGateway = gateway,
            ForwardMode = entry.Mode,
            RemoteHost = entry.RemoteHost,
            RemotePort = entry.RemotePort,
            LocalPort = entry.LocalPort,
            Label = entry.Label,
            AutoReconnect = true
        };

        try
        {
            TunnelResult result = await OpenManualTunnelAsync(vm, settings, ct).ConfigureAwait(true);
            if (result.Success && result.Tunnel is { } reopened)
            {
                ApplyReconnectSuccess(entry, reopened, ct);
                return;
            }

            if (IsReconnectAbandoned(entry, entry.TrackingKey, ct))
            {
                return;
            }

            ApplyUserReconnectFailure(
                entry,
                result.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed]);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closed or removed during the attempt: nothing to report.
        }
        catch (Exception ex)
        {
            if (!IsReconnectAbandoned(entry, entry.TrackingKey, ct))
            {
                ApplyUserReconnectFailure(entry, TunnelFailureMessageResolver.DescribeException(ex, _localizer));
            }
        }
    }

    private void ApplyUserReconnectFailure(SupervisedTunnelEntry entry, string message)
    {
        entry.State = TunnelLifecycleState.Degraded;
        entry.LastError = message;
        _host.StatusText = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _localizer["StatusManualTunnelFailed"],
            message);
        RefreshList();
    }

    private void OnLocaleChanged(string _)
    {
        OnPropertyChanged(nameof(TunnelPanelHeaderPrefix));
        OnPropertyChanged(nameof(TunnelPanelHeaderSuffix));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>
    /// Re-resolves the panel only when its default changed. Every settings write raises the
    /// change, and each re-resolution read the server inventory from disk to settle a state
    /// that could not have moved.
    /// </summary>
    private void OnSettingsChanged(AppSettings settings)
    {
        AppSettings? previous = _settingsSnapshot;
        _settingsSnapshot = settings;
        _host.RunOnUi(() =>
        {
            if (!_disposed)
            {
                SyncSavedPresets(settings);
            }
        });
        if (previous is null || previous.CollapseTunnelsPanelByDefault != settings.CollapseTunnelsPanelByDefault)
        {
            QueueResolveAndApplyPanelState();
        }
    }

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.ActiveSession), StringComparison.Ordinal))
        {
            QueueResolveAndApplyPanelState();
            RefreshAllTunnelBadgeStates();
        }
        else if (string.Equals(e.PropertyName, nameof(ConnectionViewModel.ActiveSessions), StringComparison.Ordinal))
        {
            SubscribeToActiveSessions(_host.Connection.ActiveSessions);
        }
    }

    private void OnActiveSessionsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (var item in e.OldItems.OfType<SessionTabViewModel>())
            {
                UnsubscribeFromTab(item);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (var item in e.NewItems.OfType<SessionTabViewModel>())
            {
                SubscribeToTab(item);
                UpdateTunnelBadgeState(item);
            }
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            ReconcileTrackedTabsWithActiveSessions();
            RefreshAllTunnelBadgeStates();
        }

        RefreshList();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is SessionTabViewModel tab
            && string.Equals(e.PropertyName, nameof(SessionTabViewModel.RootContent), StringComparison.Ordinal))
        {
            UpdateTunnelBadgeState(tab);
            RefreshList();
        }
        else if (string.Equals(e.PropertyName, nameof(SessionTabViewModel.Status), StringComparison.Ordinal))
        {
            RefreshList();
        }
    }

    private void SubscribeToActiveSessions(ObservableCollection<SessionTabViewModel> activeSessions)
    {
        if (ReferenceEquals(_activeSessionsSubscription, activeSessions))
        {
            return;
        }

        UnsubscribeFromActiveSessions();
        _activeSessionsSubscription = activeSessions;
        _activeSessionsSubscription.CollectionChanged += _activeSessionsCollectionChangedHandler;

        foreach (var tab in _activeSessionsSubscription)
        {
            SubscribeToTab(tab);
        }

        RefreshAllTunnelBadgeStates();
    }

    private void UnsubscribeFromActiveSessions()
    {
        if (_activeSessionsSubscription is not null)
        {
            _activeSessionsSubscription.CollectionChanged -= _activeSessionsCollectionChangedHandler;
            _activeSessionsSubscription = null;
        }

        foreach (var tab in _trackedTabs.ToList())
        {
            UnsubscribeFromTab(tab);
        }

        foreach (var sshView in _trackedSshViews.ToList())
        {
            sshView.SessionForwardsChanged -= OnSessionViewForwardsChanged;
            _trackedSshViews.Remove(sshView);
        }
    }

    private void SubscribeToTab(SessionTabViewModel tab)
    {
        if (_trackedTabs.Add(tab))
        {
            tab.PropertyChanged += _tabPropertyChangedHandler;
        }
    }

    private void UnsubscribeFromTab(SessionTabViewModel tab)
    {
        if (_trackedTabs.Remove(tab))
        {
            tab.PropertyChanged -= _tabPropertyChangedHandler;
        }
    }

    private void ReconcileTrackedTabsWithActiveSessions()
    {
        var activeTabs = _host.Connection.ActiveSessions.ToHashSet();

        foreach (var trackedTab in _trackedTabs.ToList())
        {
            if (!activeTabs.Contains(trackedTab))
            {
                UnsubscribeFromTab(trackedTab);
            }
        }

        foreach (var activeTab in _host.Connection.ActiveSessions)
        {
            SubscribeToTab(activeTab);
        }
    }

    // The open panes whose connection runs through the tunnel on this port.
    private int CountSessionsOnTunnel(int localPort)
    {
        int count = 0;
        // A reattached tab is in both lists until its floating window closes: count it once.
        foreach (SessionTabViewModel tab in _host.Connection.AllOpenSessions.Distinct().ToList())
        {
            foreach (var pane in Heimdall.Core.Models.SplitTreeHelper.EnumerateLeaves(tab.RootContent))
            {
                // An ended or failed session keeps its reference recorded until its pane closes,
                // but nothing runs through the tunnel for it any more. A session that ended has
                // left another state behind; one not started yet has not.
                if (!string.IsNullOrWhiteSpace(pane.ServerId)
                    && _connectionSm.GetStateData(pane.ServerId) is { } state
                    && state.TunnelLocalPort == localPort
                    && state.CurrentState != ConnectionState.Error
                    && !(state.CurrentState == ConnectionState.Disconnected
                        && state.PreviousState != ConnectionState.Disconnected))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private void RefreshAllTunnelBadgeStates()
    {
        foreach (var tab in _host.Connection.ActiveSessions)
        {
            UpdateTunnelBadgeState(tab);
        }
    }

    private void UpdateTunnelBadgeState(SessionTabViewModel tab)
    {
        try
        {
            tab.TunnelBadgeState = TunnelBadgeStateResolver.Resolve(tab, _connectionSm, _tunnelManager);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] resolve tunnel badge state failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    private void QueueResolveAndApplyPanelState()
    {
        _ = ResolveAndApplyPanelStateSafelyAsync();
    }

    private async Task ResolveAndApplyPanelStateSafelyAsync()
    {
        try
        {
            await ResolveAndApplyPanelStateAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[TunnelsViewModel] resolve panel state failed: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    // ── IDisposable ──────────────────────────────────────────────────

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelAllSupervisions();
        _tunnelManager.TunnelOpened -= OnTunnelOpened;
        _tunnelManager.TunnelClosed -= OnTunnelClosed;
        _tunnelManager.TunnelLossNoticed -= OnTunnelLossNoticed;
        _localizer.LocaleChanged -= OnLocaleChanged;
        _configManager.SettingsChanged -= OnSettingsChanged;
        _host.Connection.PropertyChanged -= _connectionPropertyChangedHandler;
        _host.Connection.DetachedSessionsChanged -= RefreshList;
        UnsubscribeFromActiveSessions();
    }
}
