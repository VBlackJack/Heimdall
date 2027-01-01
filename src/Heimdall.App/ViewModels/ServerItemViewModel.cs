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
using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.SessionHealth;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel representing a single server item in the server list.
/// Maps from <see cref="ServerProfileDto"/> for UI binding.
/// </summary>
public partial class ServerItemViewModel : ObservableObject, IInlineRenameNode, IAccessibleItemViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShared))]
    [NotifyPropertyChangedFor(nameof(SharedReadOnlyText))]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    [NotifyPropertyChangedFor(nameof(RowTooltipText))]
    private string _id = "";

    /// <summary>
    /// Whether the row stands for a session read from a shared source. Such a row connects like any
    /// other and is never edited, renamed, moved, duplicated, deleted or marked favorite here.
    /// </summary>
    /// <remarks>
    /// Read from the identifier: the shared namespace is reserved, and no local profile can carry
    /// an identifier in it.
    /// </remarks>
    public bool IsShared => SharedSessionIds.IsShared(Id);

    /// <summary>The name of the shared source the session comes from, or empty for a local one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SharedReadOnlyText))]
    [NotifyPropertyChangedFor(nameof(RowTooltipText))]
    private string _sharedSourceName = "";

    /// <summary>The read-only notice the lock mark of a shared row shows, naming its source.</summary>
    public string SharedReadOnlyText => IsShared
        ? Format("SessionTreeSharedReadOnlyTooltip", SharedSourceName)
        : "";

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editName = "";

    [ObservableProperty]
    private string _remoteServer = "";

    [ObservableProperty]
    private int _remotePort;

    [ObservableProperty]
    private string _group = "";

    /// <summary>
    /// Section the command palette draws this row under instead of <see cref="Group"/>, for the
    /// current query only; null otherwise.
    /// </summary>
    public string? PaletteSectionOverride { get; set; }

    /// <summary>Section heading of this row in the command palette.</summary>
    public string PaletteGroup => PaletteSectionOverride ?? Group;

    [ObservableProperty]
    private string _connectionType = "RDP";

    [ObservableProperty]
    private string _connectionState = "Disconnected";

    [ObservableProperty]
    private string _environment = "";

    [ObservableProperty]
    private string _projectId = "";

    [ObservableProperty]
    private string _projectName = "";

    [ObservableProperty]
    private string _projectColor = "";

    [ObservableProperty]
    private string _username = "";

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private int _sortOrder;

    [ObservableProperty]
    private string _macAddress = "";

    [ObservableProperty]
    private string _tags = "";

    [ObservableProperty]
    private string _endpoint = "";

    [ObservableProperty]
    private string _gatewayName = "";

    [ObservableProperty]
    private bool _isGatewayBadgeVisible;

    [ObservableProperty]
    private bool _isGatewayMissing;

    /// <summary>Whether the session is routed through an SSH gateway, present or missing.</summary>
    /// <remarks>
    /// Distinct from <see cref="IsGatewayBadgeVisible"/> since the badge became optional: the
    /// filter facet and the tooltip need the fact, the row chrome needs the preference.
    /// </remarks>
    [ObservableProperty]
    private bool _hasGateway;

    /// <summary>
    /// Whether a resolved gateway shows its "via" badge on the row. A missing gateway keeps its
    /// badge whatever this says: that one is a warning, not decoration.
    /// </summary>
    /// <remarks>
    /// One gateway in front of every session is a common shape, and it painted the same badge on
    /// every row, which is noise rather than information. The list owner pushes the persisted
    /// preference here on every filter pass, so rows created by any path pick it up.
    /// </remarks>
    [ObservableProperty]
    private bool _showGatewayBadge = true;

    [ObservableProperty]
    private string _gatewayBadgeText = "";

    [ObservableProperty]
    private string _gatewayBadgeTooltip = "";

    [ObservableProperty]
    private string _gatewayDetailText = "";

    [ObservableProperty]
    private string _authSummary = "";

    /// <summary>
    /// Whether the external credential provider is switched on, so a password this profile does
    /// not store is fetched from it at connect time instead of being asked for.
    /// </summary>
    /// <remarks>
    /// An application setting, not a profile field: the list owner pushes it here with the other
    /// view preferences, the same way it pushes <see cref="ShowGatewayBadge"/>.
    /// </remarks>
    [ObservableProperty]
    private bool _usesCredentialProvider;

    /// <summary>
    /// Last known reachability state, fed externally by
    /// <see cref="SessionHealthMonitor"/>. The sidebar dot reads from this
    /// when the server is in a non-active connection state.
    /// </summary>
    [ObservableProperty]
    private HealthState _healthState = HealthState.Initial;

    /// <summary>Tooltip text for the sidebar health dot, recomputed on every <see cref="HealthState"/> change.</summary>
    public string HealthTooltipText => HealthReasonLocalizer.FormatTooltip(HealthState, _localizer);

    /// <summary>
    /// Whether the sidebar status dot is currently showing the session state rather than the health
    /// verdict.
    /// </summary>
    /// <remarks>
    /// Drives the fill of the dot only. The tooltip and the spoken row name follow
    /// <see cref="StatusDescribesConnectionState"/>, which adds the case where there is no verdict to
    /// report. Do not merge the two: the dot of a session that is not connected must stay a ring,
    /// while its tooltip and spoken name must not read as an unknown verdict.
    /// </remarks>
    public bool StatusShowsConnectionState =>
        ConnectionStateSets.StateOverridesHealth(ConnectionState);

    /// <summary>
    /// Whether the tooltip and the spoken name say the session state: when the dot is coloured for
    /// it, and when there is no verdict at all to report, the usual case with the probes off.
    /// </summary>
    private bool StatusDescribesConnectionState =>
        StatusShowsConnectionState || HealthState == HealthState.Initial;

    /// <summary>
    /// Tooltip for the sidebar status dot, describing whatever the dot is coloured for, or the
    /// session state when there is no verdict.
    /// </summary>
    /// <remarks>
    /// It used to describe reachability unconditionally, while the dot beside it was already
    /// coloured from the session state. A connected or failed session therefore showed a dot saying
    /// one thing and a tooltip saying another - and the spoken name, which had already been
    /// corrected to follow the dot, agreed with neither.
    /// </remarks>
    public string StatusTooltipText =>
        StatusDescribesConnectionState ? ConnectionStateTooltip : HealthTooltipText;

    /// <summary>
    /// When the profile was last opened, in UTC, from the connection history; null when it
    /// never was, or when the history no longer holds it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastOpenedText))]
    private DateTime? _lastOpenedUtc;

    /// <summary>
    /// <see cref="LastOpenedUtc"/> in local time, or empty: the properties panel hides an empty
    /// value with its label.
    /// </summary>
    public string LastOpenedText => LastOpenedUtc is { } utc
        ? utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : "";

    /// <summary>
    /// The latency of the last successful probe, or empty when the last probe did not succeed:
    /// a figure from before a failure would read as current.
    /// </summary>
    public string LatencyText => HealthState is { Status: HealthStatus.Up, LatencyMs: int latency }
        ? Format("PropertiesLatencyValue", latency)
        : "";

    /// <summary>
    /// The private key an SSH or SFTP profile signs in with, or empty. Other types are left
    /// out: a key kept from before the profile changed type is not used.
    /// </summary>
    public string SshKeyText =>
        ConnectionType?.ToUpperInvariant() is "SSH" or "SFTP" ? SshKeyPath : "";

    partial void OnHealthStateChanged(HealthState value)
    {
        OnPropertyChanged(nameof(LatencyText));
        OnPropertyChanged(nameof(HealthTooltipText));
        OnPropertyChanged(nameof(StatusTooltipText));
        OnPropertyChanged(nameof(AccessibleName));
    }

    /// <summary>
    /// Retained DTO reference for accessing protocol-specific properties
    /// (e.g. SshPort, FtpPort, SshKeyPath) that are not exposed as ViewModel fields.
    /// </summary>
    private ServerProfileDto? _sourceDto;
    private SessionGatewayContext? _gateways;

    private string _normalizedSearchText = "";
    private bool _searchTextCacheInvalid = true;

    /// <summary>
    /// Cached normalized projection of every searchable server field. Property
    /// callbacks invalidate it, and the next filter pass recomputes it once.
    /// </summary>
    public string NormalizedSearchText
    {
        get
        {
            if (_searchTextCacheInvalid)
            {
                _normalizedSearchText = NormalizeSearchTerm(string.Join(
                    "\u001F",
                    DisplayName,
                    RemoteServer,
                    Group,
                    Username,
                    ConnectionType,
                    Environment,
                    Tags,
                    ProjectName));
                _searchTextCacheInvalid = false;
            }

            return _normalizedSearchText;
        }
    }

    /// <summary>
    /// Returns the protocol-appropriate port for this server (SSH→SshPort, FTP→FtpPort, etc.)
    /// instead of the generic <see cref="RemotePort"/> which defaults to the RDP port.
    /// </summary>
    public int EffectivePort => _sourceDto is null ? RemotePort : EffectivePortOf(_sourceDto);

    /// <summary>
    /// The port of the protocol <paramref name="dto"/> connects with: the generic remote port
    /// (the RDP one) only for the protocols that have no port field of their own.
    /// </summary>
    internal static int EffectivePortOf(ServerProfileDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return dto.ConnectionType?.ToUpperInvariant() switch
        {
            "SSH" or "SFTP" => dto.SshPort,
            "WINRM" => dto.WinRmPort,
            "FTP" => dto.FtpPort,
            "VNC" => dto.VncPort,
            "WEB" => dto.WebPort,
            "TELNET" => dto.TelnetPort,
            _ => dto.RemotePort
        };
    }

    /// <summary>
    /// Path to the SSH private key file, if configured.
    /// </summary>
    public string SshKeyPath => _sourceDto?.SshKeyPath ?? "";

    /// <summary>
    /// The profile this row was built from, for the session facts a docked tool reads (host,
    /// user, protocol, declared operating system); null for a row built without one.
    /// </summary>
    internal ServerProfileDto? SourceProfile => _sourceDto;

    public bool IsActiveSession => ConnectionStateSets.IsConnected(ConnectionState);

    /// <summary>
    /// The session state as the product names it: the tooltip and the spoken row name read this.
    /// </summary>
    /// <remarks>
    /// Only three states used to be translated; every other one reached the tooltip and the screen
    /// reader as the enum member itself, "LaunchingSsh" or "EstablishingTunnel". The steps a
    /// connection walks through on its way up are one thing to a user, so they share the
    /// "connecting" wording.
    /// </remarks>
    public string ConnectionStateDisplayName =>
        Enum.TryParse(ConnectionState, ignoreCase: true, out Core.Models.ConnectionState state)
            ? state switch
            {
                Core.Models.ConnectionState.Connected => T("SessionStatusConnected"),
                Core.Models.ConnectionState.LaunchedExternalClient => T("StatusLaunchedExternalClient"),
                Core.Models.ConnectionState.RemoteSessionHandedOff => T("StatusRemoteSessionHandedOff"),
                Core.Models.ConnectionState.Disconnected => T("SessionStatusDisconnected"),
                Core.Models.ConnectionState.Disconnecting => T("SessionStatusDisconnecting"),
                Core.Models.ConnectionState.Error => T("SessionStatusError"),
                _ => T("SessionStatusConnecting"),
            }
            : ConnectionState;

    /// <summary>
    /// The protocol as the product names it - the same name the sidebar's protocol filter shows -
    /// rather than the persisted token.
    /// </summary>
    /// <remarks>
    /// The spoken name and the tooltip read out "WINRM", "LOCAL" or "TOOL:PING", tokens that
    /// appear nowhere on screen. The filter checklist was fixed the same way earlier; both now
    /// resolve through <see cref="ConnectionTypeCatalog.GetDisplayNameKey"/>.
    /// </remarks>
    public string ProtocolDisplayName =>
        ConnectionTypeCatalog.GetDisplayNameKey(ConnectionType) is { } key && _localizer?.HasKey(key) == true
            ? _localizer[key]
            : ConnectionTypeCatalog.IsToolConnectionType(ConnectionType)
                ? T("SessionTreeProtocolTool")
                : ConnectionType.ToUpperInvariant();

    public string ConnectionStateTooltip =>
        ConnectionState switch
        {
            { } state when string.Equals(state, "LaunchedExternalClient", StringComparison.OrdinalIgnoreCase)
                => T("StatusLaunchedExternalClientTooltip"),
            { } state when string.Equals(state, "RemoteSessionHandedOff", StringComparison.OrdinalIgnoreCase)
                => T("StatusRemoteSessionHandedOffTooltip"),
            _ => ConnectionStateDisplayName
        };

    public string SidebarDisplayName => SidebarDisplayNameFormatter.Format(DisplayName) ?? "";

    /// <summary>
    /// The second line a row shows under a search: where the session is filed and where it goes.
    /// </summary>
    /// <remarks>
    /// It was a StringFormat of "{0}  {1}" in the markup, which printed two leading spaces before
    /// the host of every session outside a folder, and hardcoded its separator. Either half is
    /// now left out when empty, and the separator comes from the locale.
    /// </remarks>
    public string SearchContextText =>
        (string.IsNullOrWhiteSpace(Group), string.IsNullOrWhiteSpace(RemoteServer)) switch
        {
            (false, false) => Format("SessionTreeSearchContext", Group, RemoteServer),
            (false, true) => Group,
            (true, false) => RemoteServer,
            _ => "",
        };

    /// <summary>
    /// Spoken description of the row. Its status half follows the SAME priority as the sidebar
    /// dot - connection state first, health only where the dot itself falls back to health and
    /// there is a verdict to report.
    /// </summary>
    /// <remarks>
    /// It used to key off <see cref="IsActiveSession"/>, which is a strictly narrower set: an
    /// <c>Error</c> or any transitional state left the dot coloured from the state while this
    /// name read out the reachability verdict, so the two contradicted each other precisely where
    /// a user most needs the status. <c>ServerStatusToColorConverter</c> is deliberately left
    /// untouched; its own priority is the correct behaviour, and a coherence test pins the two
    /// together so neither can drift alone.
    /// <para>
    /// A favorite says so, right after its name: the row marks it with a star glyph, which a
    /// screen reader does not read.
    /// </para>
    /// </remarks>
    public string AccessibleName
    {
        get
        {
            string spoken = SpokenName;

            // A saved entry of a tool that may not be used says so, with the reason, in the name a
            // screen reader reads: the dimmed look alone reaches nobody who cannot see it.
            return ToolUnavailableReason is { } reason
                && _localizer?.HasKey("SessionTreeServerAccessibleNameToolUnavailable") == true
                    ? Format("SessionTreeServerAccessibleNameToolUnavailable", spoken, reason)
                    : spoken;
        }
    }

    private string SpokenName
    {
        get
        {
            string key = IsShared ? "SessionTreeServerAccessibleNameShared"
                : IsFavorite ? "SessionTreeServerAccessibleNameFavorite"
                : "SessionTreeServerAccessibleName";

            // A screen reader must never be handed a locale key. Without the sentence to put the
            // name in, the row still has its own identity to announce.
            if (_localizer?.HasKey(key) != true)
            {
                return DisplayName;
            }

            return Format(
                key,
                DisplayName,
                ProtocolDisplayName,
                StatusDescribesConnectionState
                    ? ConnectionStateDisplayName
                    : HealthTooltipText,
                SharedSourceName);
        }
    }

    /// <summary>Localized keyboard guidance exposed to UI Automation clients.</summary>
    /// <remarks>
    /// It used to be null, on the reasoning that a session row does nothing a screen reader
    /// needs told in advance. The opposite is true: the row's multi-selection is not WPF's, so
    /// Ctrl+Space and Shift+Up/Down exist nowhere a screen reader could infer them from, and
    /// Enter, F2 and Shift+F10 are just as invisible. Folders announced their two gestures while
    /// the rows carrying the custom ones announced nothing.
    /// </remarks>
    public string? AccessibleHelpText =>
        _localizer?.HasKey("SessionTreeServerAccessibleHelp") == true
            ? _localizer["SessionTreeServerAccessibleHelp"]
            : null;

    /// <summary>
    /// Hover text for the row: its full name, then what the row does not print.
    /// </summary>
    /// <remarks>
    /// It used to be bound straight to <see cref="DisplayName"/> alone, and then to leave the name
    /// out altogether. Neither holds once the row trims a long name with an ellipsis to fit the
    /// sidebar: the hover is then the only place the whole name is read, so it leads, once. The
    /// lines after it are where the session actually goes: the host and port, who it signs in as,
    /// and which protocol the coloured icon stands for.
    ///
    /// <para>
    /// The health verdict is deliberately left out. The status dot carries its own tooltip and is
    /// the only place that verdict is spelled out; repeating it here would make the dot's tooltip
    /// redundant, and the row is the larger hover target, so the version people would actually see
    /// is the one attached to the wrong control. The verdict already reaches assistive technology
    /// through <see cref="AccessibleName"/>.
    /// </para>
    /// </remarks>
    public string? RowTooltipText
    {
        get
        {
            List<string> lines = [];

            if (!string.IsNullOrWhiteSpace(DisplayName))
            {
                lines.Add(DisplayName);
            }

            if (!string.IsNullOrWhiteSpace(Endpoint))
            {
                lines.Add(Format("SessionTreeRowTooltipHost", Endpoint));
            }

            if (!string.IsNullOrWhiteSpace(Username))
            {
                lines.Add(Format("SessionTreeRowTooltipUser", Username));
            }

            // A tool row has no protocol to name - its "connection type" is the tool id.
            if (!ConnectionTypeCatalog.IsToolConnectionType(ConnectionType))
            {
                lines.Add(Format(
                    "SessionTreeRowTooltipProtocol",
                    ProtocolDisplayName));
            }

            // Where the session routes, always: the badge that says it may be hidden by the
            // preference, cut short, or left out altogether by a narrow sidebar, which gives the
            // session name the width first (NameFirstPanel). A missing gateway is named by its id.
            if (HasGateway)
            {
                lines.Add(IsGatewayMissing
                    ? GatewayBadgeTooltip
                    : Format("SessionTreeRowTooltipGateway", GatewayName));
            }

            if (IsShared)
            {
                lines.Add(SharedReadOnlyText);
            }

            // Why a saved tool entry is dimmed: its pack is turned off or forbidden.
            if (ToolUnavailableReason is { } toolReason)
            {
                lines.Add(toolReason);
            }

            return lines.Count == 0
                ? null
                : string.Join(System.Environment.NewLine, lines);
        }
    }

    /// <summary>
    /// Says whether the tool a saved <c>TOOL:*</c> entry points at may be used. Wired by the list
    /// that owns the row; left unset, every tool is available, which is also the test-time default.
    /// </summary>
    internal Func<string, ToolAvailabilityState>? ToolStateResolver { get; set; }

    /// <summary>
    /// True for a saved tool entry whose tool is switched off or forbidden. The entry stays in the
    /// tree and in the saved file, so it is back as soon as the pack is.
    /// </summary>
    public bool IsToolUnavailable => ToolUnavailableReason is not null;

    /// <summary>
    /// The sentence that names why a saved tool entry cannot be used, or null when it can, or when
    /// the row is not a tool entry.
    /// </summary>
    /// <remarks>
    /// An id the registry does not know is not a refusal here: opening it shows the placeholder
    /// tab it always did, and nothing about it is dimmed.
    /// </remarks>
    public string? ToolUnavailableReason
    {
        get
        {
            if (ToolStateResolver is not { } resolve
                || !ConnectionTypeCatalog.IsToolConnectionType(ConnectionType))
            {
                return null;
            }

            ToolAvailabilityState state = resolve(ConnectionTypeCatalog.StripToolPrefix(ConnectionType));
            return ToolUnavailableException.IsRefusal(state)
                ? Format(ToolUnavailableException.MessageKeyFor(state), DisplayName)
                : null;
        }
    }

    /// <summary>Re-reads the tool state after the availability of the packs changed.</summary>
    internal void RefreshToolAvailability()
    {
        OnPropertyChanged(nameof(IsToolUnavailable));
        OnPropertyChanged(nameof(ToolUnavailableReason));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(RowTooltipText));
    }

    public string ConnectionTypeBadge => ConnectionType.ToUpperInvariant() switch
    {
        "RDP" => "RDP",
        "SSH" => "SSH",
        "WINRM" => "WINRM",
        "SFTP" => "SFTP",
        "FTP" => "FTP",
        "VNC" => "VNC",
        "WEB" => "WEB",
        "TELNET" => "TEL",
        "CITRIX" => "CTX",
        "LOCAL" => "SH",
        _ when ConnectionTypeCatalog.IsToolConnectionType(ConnectionType) => "TOOL",
        _ => ConnectionType.ToUpperInvariant()
    };

    /// <summary>
    /// Creates a <see cref="ServerItemViewModel"/> from a <see cref="ServerProfileDto"/>.
    /// </summary>
    public static ServerItemViewModel FromDto(
        ServerProfileDto dto,
        ProjectDto? project = null,
        string connectionState = "Disconnected",
        SessionGatewayContext? gateways = null,
        LocalizationManager? localizer = null)
    {
        var viewModel = new ServerItemViewModel
        {
            _sourceDto = dto,
            _gateways = gateways,
            _localizer = localizer,
            Id = dto.Id,
            DisplayName = dto.DisplayName,
            Origin = dto.Origin,
            RemoteServer = dto.RemoteServer,
            RemotePort = dto.RemotePort,
            Group = dto.Group ?? "",
            ConnectionType = dto.ConnectionType,
            ConnectionState = connectionState,
            Environment = dto.Environment ?? "",
            ProjectId = dto.ProjectId ?? "",
            ProjectName = project?.Name ?? "",
            ProjectColor = project?.Color ?? "",
            Username = GetUsername(dto),
            Tags = dto.Tags ?? "",
            Endpoint = FormatEndpoint(dto),
            IsFavorite = dto.IsFavorite,
            SortOrder = dto.SortOrder,
            MacAddress = dto.MacAddress ?? "",
        };
        viewModel.RefreshLocalizedState();
        return viewModel;
    }

    /// <summary>
    /// Applies updated values from a <see cref="ServerProfileDto"/> to this ViewModel.
    /// </summary>
    public void UpdateFromDto(
        ServerProfileDto dto,
        ProjectDto? project = null,
        SessionGatewayContext? gateways = null,
        LocalizationManager? localizer = null)
    {
        _sourceDto = dto;
        _gateways = gateways;
        _localizer = localizer ?? _localizer;
        DisplayName = dto.DisplayName;
        Origin = dto.Origin;
        RemoteServer = dto.RemoteServer;
        RemotePort = dto.RemotePort;
        Group = dto.Group ?? "";
        ConnectionType = dto.ConnectionType;
        Environment = dto.Environment ?? "";
        ProjectId = dto.ProjectId ?? "";
        ProjectName = project?.Name ?? "";
        ProjectColor = project?.Color ?? "";
        Username = GetUsername(dto);
        Tags = dto.Tags ?? "";
        Endpoint = FormatEndpoint(dto);
        IsFavorite = dto.IsFavorite;
        SortOrder = dto.SortOrder;
        MacAddress = dto.MacAddress ?? "";
        RefreshLocalizedState();
    }

    partial void OnConnectionTypeChanged(string value)
    {
        OnPropertyChanged(nameof(NeedsCredentialLookupConfirmation));
        OnPropertyChanged(nameof(SshKeyText));
        OnPropertyChanged(nameof(ConnectionTypeBadge));
        OnPropertyChanged(nameof(ProtocolDisplayName));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(RowTooltipText));
        InvalidateSearchTextCache();
    }

    partial void OnEndpointChanged(string value) => OnPropertyChanged(nameof(RowTooltipText));

    partial void OnIsFavoriteChanged(bool value) => OnPropertyChanged(nameof(AccessibleName));

    partial void OnSharedSourceNameChanged(string value) => OnPropertyChanged(nameof(AccessibleName));

    /// <summary>
    /// Takes a favorite flag the inventory has just persisted, keeping the retained DTO in step
    /// so a later reader of the profile sees the same answer as the row.
    /// </summary>
    internal void ApplyFavorite(bool isFavorite)
    {
        if (_sourceDto is not null)
        {
            _sourceDto.IsFavorite = isFavorite;
        }

        IsFavorite = isFavorite;
    }

    /// <summary>
    /// Whether this row is a local session whose credential lookup still waits for the user.
    /// A protocol with no lookup never waits: there is nothing to confirm.
    /// </summary>
    public bool NeedsCredentialLookupConfirmation
        => !IsShared
            && _sourceDto is { CredentialLookupConfirmed: false } source
            && CredentialLookupConfirmation.ProtocolHasLookup(source.ConnectionType);

    /// <summary>Takes a confirmation the inventory has just persisted.</summary>
    internal void ApplyCredentialLookupConfirmed()
    {
        if (_sourceDto is not null)
        {
            _sourceDto.CredentialLookupConfirmed = true;
        }

        OnPropertyChanged(nameof(NeedsCredentialLookupConfirmation));
    }

    partial void OnDisplayNameChanged(string value)
    {
        OnPropertyChanged(nameof(SidebarDisplayName));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(RowTooltipText));
        InvalidateSearchTextCache();
    }

    /// <inheritdoc />
    public void BeginInlineEdit()
    {
        EditName = DisplayName;
        IsEditing = true;
    }

    /// <inheritdoc />
    public void CancelInlineEdit()
    {
        EditName = DisplayName;
        IsEditing = false;
    }

    /// <inheritdoc />
    public void CompleteInlineEdit()
    {
        EditName = DisplayName;
        IsEditing = false;
    }

    partial void OnRemoteServerChanged(string value)
    {
        Endpoint = string.IsNullOrEmpty(value) ? "" : (RemotePort > 0 ? $"{value}:{RemotePort}" : value);
        OnPropertyChanged(nameof(SearchContextText));
        InvalidateSearchTextCache();
    }

    partial void OnGroupChanged(string value)
    {
        OnPropertyChanged(nameof(SearchContextText));
        InvalidateSearchTextCache();
    }

    partial void OnEnvironmentChanged(string value) => InvalidateSearchTextCache();

    partial void OnProjectNameChanged(string value) => InvalidateSearchTextCache();

    partial void OnUsernameChanged(string value)
    {
        OnPropertyChanged(nameof(RowTooltipText));
        InvalidateSearchTextCache();
    }

    partial void OnTagsChanged(string value) => InvalidateSearchTextCache();

    partial void OnConnectionStateChanged(string value)
    {
        OnPropertyChanged(nameof(IsActiveSession));
        OnPropertyChanged(nameof(ConnectionStateDisplayName));
        OnPropertyChanged(nameof(ConnectionStateTooltip));
        OnPropertyChanged(nameof(StatusShowsConnectionState));
        OnPropertyChanged(nameof(StatusTooltipText));
        OnPropertyChanged(nameof(AccessibleName));
    }

    internal void RefreshLocalizedState()
    {
        if (_sourceDto is not null)
        {
            AuthSummary = BuildAuthSummary(_sourceDto);
            ApplyGatewayState(_sourceDto);
        }

        // The key comes from the DTO and the other two are formatted for the current language.
        OnPropertyChanged(nameof(SshKeyText));
        OnPropertyChanged(nameof(LatencyText));
        OnPropertyChanged(nameof(LastOpenedText));
        OnPropertyChanged(nameof(OriginDisplayName));
        OnPropertyChanged(nameof(SharedReadOnlyText));
        OnPropertyChanged(nameof(AccessibleHelpText));
        OnPropertyChanged(nameof(HealthTooltipText));
        OnPropertyChanged(nameof(ConnectionStateDisplayName));
        OnPropertyChanged(nameof(ConnectionStateTooltip));
        OnPropertyChanged(nameof(StatusTooltipText));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(RowTooltipText));
        OnPropertyChanged(nameof(SearchContextText));
    }

    /// <summary>
    /// Re-resolves this row's gateway against a newer inventory.
    /// </summary>
    /// <remarks>
    /// The map handed in at construction is a snapshot, and everything the row shows about its
    /// gateway - the badge, its tooltip, the screen-reader name, the detail line - is resolved
    /// from it once and then cached in settable properties. Renaming a gateway changes the
    /// inventory and nothing else, so without this the row keeps the name the gateway had when
    /// the row was built. <see cref="RefreshLocalizedState" /> re-runs the same resolution but
    /// against the captured map, which is why it cannot serve here.
    /// </remarks>
    internal void RefreshGatewayState(SessionGatewayContext? gateways)
    {
        _gateways = gateways;
        if (_sourceDto is not null)
        {
            ApplyGatewayState(_sourceDto);
        }
    }

    internal static string FormatEndpoint(ServerProfileDto dto)
    {
        var type = dto.ConnectionType?.ToUpperInvariant();
        if (type is "LOCAL" or "CITRIX")
        {
            return "";
        }

        var host = dto.RemoteServer;
        if (string.IsNullOrEmpty(host)) return "";

        var port = EffectivePortOf(dto);

        return port > 0 ? $"{host}:{port}" : host;
    }

    /// <summary>
    /// Folds a search term or a searchable field to the form both sides are compared in: trimmed,
    /// upper-cased with the invariant culture, and stripped of its diacritics.
    /// </summary>
    /// <remarks>
    /// Without the fold a folder named with an accent could only be found by typing the accent,
    /// which a French keyboard makes awkward on capitals and an English one makes impossible. The
    /// fold decomposes each character (FormD) and drops the combining marks, so the accented and
    /// the plain spelling meet on the plain one, whichever side carries the accent.
    /// </remarks>
    internal static string NormalizeSearchTerm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        string decomposed = value.Trim().Normalize(System.Text.NormalizationForm.FormD);
        var folded = new System.Text.StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                folded.Append(character);
            }
        }

        return folded
            .ToString()
            .Normalize(System.Text.NormalizationForm.FormC)
            .ToUpperInvariant();
    }

    private void InvalidateSearchTextCache() => _searchTextCacheInvalid = true;

    /// <summary>The user name the profile authenticates with for its own protocol, or empty.</summary>
    internal static string GetUsername(ServerProfileDto dto)
    {
        return dto.ConnectionType?.ToUpperInvariant() switch
        {
            "SSH" or "SFTP" => dto.SshUsername ?? "",
            "RDP" => dto.RdpUsername ?? "",
            "WINRM" => dto.WinRmUsername ?? "",
            "FTP" => dto.FtpUsername ?? "",
            "WEB" => dto.WebUsername ?? "",
            _ => ""
        };
    }

    /// <summary>
    /// Resolves the badge, its tooltip and the detail line from the gateway the connection goes
    /// through, as <see cref="SshGatewayRoute"/> decides it: a gateway inherited from the folder
    /// shows, and one the profile names but bypasses with a direct connection does not.
    /// </summary>
    private void ApplyGatewayState(ServerProfileDto dto)
    {
        SessionGatewayContext? context = _gateways;
        if (context is null
            || SshGatewayRoute.GatewayIdFor(dto, context.GroupDefaults) is not { } gatewayId)
        {
            GatewayName = "";
            HasGateway = false;
            IsGatewayMissing = false;
            GatewayBadgeText = "";
            GatewayBadgeTooltip = "";
            GatewayDetailText = "";
            RefreshGatewayBadgeVisibility();
            return;
        }

        HasGateway = true;
        if (context.Gateways.TryGetValue(gatewayId, out var gateway))
        {
            var gatewayName = gateway.Name ?? "";
            GatewayName = gatewayName;
            IsGatewayMissing = false;
            GatewayBadgeText = Format("SessionGatewayBadgeVia", gatewayName);
            GatewayBadgeTooltip = Format("SessionGatewayBadgeTooltipVia", gatewayName);
            GatewayDetailText = gatewayName;
            RefreshGatewayBadgeVisibility();
            return;
        }

        GatewayName = "";
        IsGatewayMissing = true;
        GatewayBadgeText = T("SessionGatewayBadgeMissing");
        GatewayBadgeTooltip = Format("SessionGatewayBadgeTooltipMissing", gatewayId);
        GatewayDetailText = Format("SessionGatewayMissingDetail", gatewayId);
        RefreshGatewayBadgeVisibility();
    }

    partial void OnShowGatewayBadgeChanged(bool value) => RefreshGatewayBadgeVisibility();

    partial void OnUsesCredentialProviderChanged(bool value)
    {
        if (_sourceDto is not null)
        {
            AuthSummary = BuildAuthSummary(_sourceDto);
        }
    }

    /// <summary>
    /// The badge shows for a routed session unless the user hid it; a missing gateway always
    /// shows, because hiding it would hide a session that will not connect.
    /// </summary>
    private void RefreshGatewayBadgeVisibility()
    {
        IsGatewayBadgeVisible = HasGateway && (ShowGatewayBadge || IsGatewayMissing);
        OnPropertyChanged(nameof(RowTooltipText));
    }

    private string T(string key) => _localizer?.HasKey(key) == true ? _localizer[key] : key;

    private string Format(string key, params object[] args)
    {
        if (_localizer?.HasKey(key) == true)
        {
            return _localizer.Format(key, args);
        }

        return key;
    }

    private string BuildAuthSummary(ServerProfileDto dto)
    {
        var type = dto.ConnectionType?.ToUpperInvariant();
        var parts = new List<string>();

        switch (type)
        {
            case "SSH" or "SFTP":
                AddIfConfigured(parts, dto.SshUsername, "SessionAuthUsername");
                AddIfConfigured(parts, dto.SshKeyPath, "SessionAuthSshKey");
                AddIfConfigured(parts, dto.SshPasswordEncrypted, "SessionAuthPassword");

                // With neither a key nor a password the connection authenticates through
                // whatever agent is running; "no saved credentials" hid the one method used.
                if (string.IsNullOrWhiteSpace(dto.SshKeyPath)
                    && string.IsNullOrWhiteSpace(dto.SshPasswordEncrypted))
                {
                    // A chosen key is the more useful thing to say than "an agent": it is the
                    // one key this row will offer.
                    parts.Add(string.IsNullOrWhiteSpace(dto.SshAgentKeyFingerprint)
                        ? T("SessionAuthSshAgent")
                        : Format("SessionAuthSshAgentKey", dto.SshAgentKeyFingerprint));
                }

                break;

            case "RDP":
                AddIfConfigured(parts, dto.RdpUsername, "SessionAuthUsername");
                AddIfConfigured(parts, dto.RdpPasswordEncrypted, "SessionAuthPassword");
                break;

            case "WINRM":
                if (dto.WinRmIdentityMode == Core.Configuration.WinRmIdentityMode.CurrentUser)
                {
                    return T("SessionAuthCurrentUser");
                }

                AddIfConfigured(parts, dto.WinRmUsername, "SessionAuthUsername");
                AddIfConfigured(parts, dto.WinRmPasswordEncrypted, "SessionAuthPassword");
                break;

            case "FTP":
                AddIfConfigured(parts, dto.FtpUsername, "SessionAuthUsername");
                AddIfConfigured(parts, dto.FtpPasswordEncrypted, "SessionAuthPassword");
                break;

            case "VNC":
                AddIfConfigured(parts, dto.VncPassword, "SessionAuthPassword");
                break;

            case "WEB":
                AddIfConfigured(parts, dto.WebUsername, "SessionAuthUsername");
                AddIfConfigured(parts, dto.WebPasswordEncrypted, "SessionAuthPassword");
                break;

            default:
                return "";
        }

        // The same predicate the connect path uses to decide whether to ask the provider, so
        // the summary cannot announce a provider the connection will not consult, or the reverse.
        if (UsesCredentialProvider && ServerListViewModel.GetCredentialTarget(dto) is not null)
        {
            parts.Add(T("SessionAuthCredentialProvider"));
        }

        return parts.Count > 0
            ? string.Join(" + ", parts)
            : T("SessionAuthNoneSaved");
    }

    private void AddIfConfigured(List<string> parts, string? value, string localizationKey)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add(T(localizationKey));
        }
    }
}
