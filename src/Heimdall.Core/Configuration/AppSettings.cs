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

using System.Text.Json;
using System.Text.Json.Serialization;
using Heimdall.Core.Certificates;
using Heimdall.Core.Models;
using Heimdall.Core.Rdp;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Configuration;

/// <summary>
/// Strongly-typed application settings mapped to settings.json.
/// Default values match the legacy settings.default.json for backward compatibility.
/// </summary>
public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Theme applied when no theme is set: a fresh install, a settings file without
    /// <see cref="DefaultTheme"/>, or a name the theme engine does not know. An explicit choice
    /// is never rewritten to it.
    /// </summary>
    public const string FactoryDefaultTheme = "Magellan";

    /// <summary>
    /// Historical default of <see cref="PlinkPath"/>. A value equal to it means the user never
    /// chose a plink, so the bundled copy takes precedence over a PuTTY installed on the machine.
    /// </summary>
    public const string LegacyPlinkPath = @"C:\Program Files\PuTTY\plink.exe";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } =
        new(StringComparer.Ordinal);

    // Display
    [SettingRange(RdpDisplayLimits.MinimumSessionResolution, RdpDisplayLimits.MaximumSessionResolution)]
    public int DefaultResolutionWidth { get; set; } = 1920;
    [SettingRange(RdpDisplayLimits.MinimumSessionResolution, RdpDisplayLimits.MaximumSessionResolution)]
    public int DefaultResolutionHeight { get; set; } = 1080;
    public bool FullScreen { get; set; } = true;
    public bool AdminMode { get; set; } = true;
    public string DefaultLocale { get; set; } = "en";
    public string DefaultTheme { get; set; } = FactoryDefaultTheme;
    public string AccentTint { get; set; } = "Default";

    // Tools (legacy Plink paths, kept for import compatibility)
    public string PlinkPath { get; set; } = LegacyPlinkPath;
    public string? PuttyPath { get; set; }
    public string? PsftpPath { get; set; }
    public string OpenSshPath { get; set; } = string.Empty;

    // Updates
    public bool UpdateCheckEnabled { get; set; } = true;
    [SettingRange(1, 8760)]
    public int UpdateCheckIntervalHours { get; set; } = 24;
    public string? UpdateLastCheckUtc { get; set; } = null;   // ISO 8601 round-trip (UTC)
    public string? UpdateSkippedVersion { get; set; } = null;

    // Legacy migration offer
    public int LegacyMigrationDeclinedOfferVersion { get; set; }
    public string? LegacyMigrationDeclinedSourceFingerprint { get; set; }

    // Tunnels
    [SettingRange(0, 60000)]
    public int TunnelEstablishmentDelayMs { get; set; } = 2500;
    [SettingRange(0, 60000)]
    public int TunnelRetryDelayMs { get; set; } = 1500;
    [SettingRange(0, 60000)]
    public int ProcessKillTimeoutMs { get; set; } = 2000;
    [SettingRange(5000, 600000)]
    public int ExternalToolTimeoutMs { get; set; } = 60000;

    // Infrastructure timeouts (centralized from previously hardcoded values)
    [SettingRange(1000, 120000)]
    public int HostKeyProbeTimeoutMs { get; set; } = 8000;
    [SettingRange(1000, 120000)]
    public int TelnetConnectTimeoutMs { get; set; } = 15000;
    [SettingRange(1000, 120000)]
    public int CredentialProviderTimeoutMs { get; set; } = 10000;

    /// <summary>
    /// How long a Plink launch waits by default for the terminal page to report its size, in
    /// milliseconds.
    /// </summary>
    public const int DefaultPlinkInitialSizeWaitMs = 3000;

    /// <summary>
    /// How long a Plink launch waits for the terminal page's first size report before it falls
    /// back to 80x24. Plink cannot resize after start, so its PTY keeps the size it was launched
    /// with; a fresh tab's page usually reports within a second. 0 disables the wait.
    /// </summary>
    [SettingRange(500, 30000, ZeroMeansOff = true)]
    public int PlinkInitialSizeWaitMs { get; set; } = DefaultPlinkInitialSizeWaitMs;
    /// <summary>
    /// How long the credential autofill watcher searches for the remote logon prompt by default,
    /// in milliseconds. Restated here so the surfaces that fall back to it when no settings are
    /// reachable read the one value.
    /// </summary>
    public const int DefaultRdpCredentialAutofillTimeoutMs = 90000;

    /// <summary>
    /// How long a freshly connected session waits before its first dynamic resolution update
    /// by default, in milliseconds. Same reason as the autofill default above.
    /// </summary>
    public const int DefaultRdpResizeEnableDelayMs = 10000;

    [SettingRange(5000, 300000)]
    public int RdpCredentialAutofillTimeoutMs { get; set; } = DefaultRdpCredentialAutofillTimeoutMs;
    [SettingRange(1000, 60000)]
    public int RdpArtifactCleanupDelayMs { get; set; } = 10000;
    [SettingRange(1000, 60000, ZeroMeansOff = true)]
    public int RdpResizeEnableDelayMs { get; set; } = DefaultRdpResizeEnableDelayMs;
    [SettingRange(5000, 600000, ZeroMeansOff = true)]
    public int RdpConnectWatchdogTimeoutMs { get; set; } = 45000;
    public const int DefaultRdpAutoReconnectMaxAttempts = 20;
    [SettingRange(1, DefaultRdpAutoReconnectMaxAttempts)]
    public int RdpAutoReconnectMaxAttempts { get; set; } = DefaultRdpAutoReconnectMaxAttempts;
    [SettingRange(5000, 300000)]
    public int RdpKeepAliveIntervalMs { get; set; } = 60000;

    /// <summary>Idle RDP controls kept alive by default; the pool's own default, restated here.</summary>
    public const int DefaultRdpHostPoolCapacity = 2;

    /// <summary>Minutes an idle RDP control is kept by default; the pool's own default, restated here.</summary>
    public const int DefaultRdpHostPoolIdleExpiryMinutes = 5;

    /// <summary>
    /// How many Remote Desktop controls stay alive after their tabs close, so the next
    /// connection reuses one instead of paying a measured 66 kernel handles for a new one.
    /// </summary>
    /// <remarks>
    /// Each idle control holds about 300 MB of private commit. Zero creates a control per
    /// session, which is what Heimdall did before pooling existed.
    /// </remarks>
    [SettingRange(0, 8)]
    public int RdpHostPoolCapacity { get; set; } = DefaultRdpHostPoolCapacity;

    /// <summary>
    /// How long an idle Remote Desktop control is kept before it is released, in minutes.
    /// Zero keeps it until Heimdall exits.
    /// </summary>
    /// <remarks>
    /// Zero sits inside the range rather than being declared as the off sentinel: the loader's
    /// oracle diagnoses the value one below the minimum, and a minimum of one would put the
    /// sentinel exactly there. "Never" is a value like any other here, and the pool reads it.
    /// </remarks>
    [SettingRange(0, 1440)]
    public int RdpHostPoolIdleExpiryMinutes { get; set; } = DefaultRdpHostPoolIdleExpiryMinutes;
    public const int DefaultSshKeepAliveIntervalSeconds = 30;
    [SettingRange(5, 600)]
    public int SshKeepAliveIntervalSeconds { get; set; } = DefaultSshKeepAliveIntervalSeconds;
    public const int DefaultSshHealthMonitorIntervalSeconds = 15;
    [SettingRange(5, 300)]
    public int SshHealthMonitorIntervalSeconds { get; set; } = DefaultSshHealthMonitorIntervalSeconds;
    public const int DefaultSshAgentLookupTimeoutMs = 750;
    [SettingRange(250, 15000)]
    public int SshAgentLookupTimeoutMs { get; set; } = DefaultSshAgentLookupTimeoutMs;

    /// <summary>
    /// When true, prompts the user for interactive confirmation before an SSH agent signs a sign-in
    /// made by the built-in SSH client. Connections that run through plink (including the plink retry
    /// of a single SSH gateway), external PuTTY or Windows OpenSSH (ssh.exe) are signed by the agent
    /// without this confirmation.
    /// </summary>
    public bool SshConfirmAgentSigning { get; set; }

    /// <summary>
    /// When true, performs an advisory DNS SSHFP (RFC 4255) lookup on direct SSH host-key prompts.
    /// Disable in air-gapped or strictly split-horizon environments to avoid outbound port 53 lookups.
    /// </summary>
    public bool SshVerifyHostKeyDnsSshfp { get; set; } = true;

    /// <summary>
    /// Internal marker set once the user has modified <c>@cert-authority</c> or <c>@revoked</c>
    /// host-key policies inside Heimdall. It no longer gates the startup load: <c>@revoked</c> rules
    /// of the default known_hosts file are applied at every startup whatever its value (a revocation
    /// only narrows trust), and <c>@cert-authority</c> rules are never loaded without an explicit
    /// decision. A file-sourced revocation is lifted by deleting the rule from known_hosts and from
    /// the Trusted Host Keys list (it is reloaded at the next startup while the file still has it).
    /// </summary>
    public bool KnownHostsPoliciesManagedByHeimdall { get; set; }
    public const int DefaultPlinkPortCheckIntervalMs = 2000;
    [SettingRange(500, 30000)]
    public int PlinkPortCheckIntervalMs { get; set; } = DefaultPlinkPortCheckIntervalMs;
    public const int DefaultPlinkKillGracePeriodMs = 2000;
    [SettingRange(500, 30000)]
    public int PlinkKillGracePeriodMs { get; set; } = DefaultPlinkKillGracePeriodMs;
    [SettingRange(500, 30000)]
    public int SftpUploadDebounceMs { get; set; } = 2000;
    [SettingRange(500, 30000)]
    public int ServerShutdownTimeoutMs { get; set; } = 2000;
    [SettingRange(10, 600)]
    public int SleepPreventionIntervalSeconds { get; set; } = 60;
    [SettingRange(500, 30000)]
    public int FileLoggerFlushIntervalMs { get; set; } = 2000;
    [SettingRange(1, 65535)]
    public int DefaultRdpTunnelPort { get; set; } = DefaultPorts.RdpTunnel;
    [SettingRange(1, 65535)]
    public int DefaultSshTunnelPort { get; set; } = DefaultPorts.SshTunnel;
    [SettingRange(1, 65535)]
    public int EphemeralHttpPort { get; set; } = 8080;
    [SettingRange(1, 65535)]
    public int EphemeralTftpPort { get; set; } = 69;
    public bool FileShareEnableTftp { get; set; }

    // Logging
    public bool EnableLogging { get; set; } = true;
    public string LogFilePath { get; set; } = @"logs\heimdall.log";

    // Security
    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }

    /// <summary>Persisted count of consecutive failed PIN attempts, restored on startup
    /// so brute-force lockout survives an application restart.</summary>
    public int PinFailureCount { get; set; }

    /// <summary>Persisted absolute UTC instant until which the PIN is locked out, or null
    /// when not locked out. Restored on startup so lockout survives an application restart.</summary>
    public DateTime? PinLockoutUntilUtc { get; set; }

    public string? HmacKey { get; set; }
    public DateTime? HmacKeyCreatedAt { get; set; }
    public string? LastDpapiUser { get; set; }
    public bool RequireCredentialGuard { get; set; }

    // Terminal appearance
    public const string DefaultTerminalFontFamily = "Consolas";
    public const int DefaultTerminalFontSize = 14;
    public const int DefaultTerminalScrollbackLines = 10000;
    public const int MinTerminalScrollbackLines = 1000;
    public const int MaxTerminalScrollbackLines = 100000;
    public const string DefaultTerminalColorScheme = "Dracula";
    public string TerminalFontFamily { get; set; } = DefaultTerminalFontFamily;
    [SettingRange(8, 72)]
    public int TerminalFontSize { get; set; } = DefaultTerminalFontSize;
    [SettingRange(MinTerminalScrollbackLines, MaxTerminalScrollbackLines)]
    public int TerminalScrollbackLines { get; set; } = DefaultTerminalScrollbackLines;
    public bool TerminalHighlightsEnabled { get; set; }
    public List<TerminalHighlightRuleDto> TerminalHighlightRules { get; set; } = [];

    /// <summary>
    /// Set at each save when <see cref="TerminalHighlightRules"/> is empty: the user removed every
    /// rule. Read only while the list is empty.
    /// </summary>
    public bool TerminalHighlightRulesEmptied { get; set; }
    public bool TerminalAllowOsc52Clipboard { get; set; }

    /// <summary>
    /// When true, selecting text in the terminal copies it at once, right-click pastes and Ctrl+C
    /// always reaches the shell. When false (default), a visible selection is copied by right-click
    /// or Ctrl+C instead, and selecting alone copies nothing.
    /// </summary>
    public bool TerminalCopyOnSelect { get; set; }
    public string TerminalColorScheme { get; set; } = DefaultTerminalColorScheme;
    public string PowerShellExecutionPolicy { get; set; } = "Default";

    // SSH defaults
    public string SshDefaultMode { get; set; } = "Embedded";
    [JsonConverter(typeof(SshAgentPreferenceJsonConverter))]
    public SshAgentPreference SshAgentPreference { get; set; } = SshAgentPreference.AutoOpenSshFirst;
    [JsonConverter(typeof(SshCryptoPolicyJsonConverter))]
    public SshCryptoPolicy SshCryptoPolicy { get; set; } = SshCryptoPolicy.Standard;
    public bool SyncKnownHostsAtStartup { get; set; }
    [SettingRange(10, 3600, ZeroMeansOff = true)]
    public int AntiIdleIntervalSeconds { get; set; } = 60;
    public const int DefaultSshTmoutResetIntervalSeconds = 240;
    [SettingRange(0, 3600)]
    public int SshTmoutResetIntervalSeconds { get; set; } = DefaultSshTmoutResetIntervalSeconds;
    public const int DefaultSshAutoReconnectAttempts = 3;
    public const int MinSshAutoReconnectAttempts = 1;
    public const int MaxSshAutoReconnectAttempts = 10;
    public const int DefaultSshAutoReconnectFirstDelaySeconds = 2;
    public const int DefaultSshAutoReconnectSecondDelaySeconds = 5;
    public const int DefaultSshAutoReconnectSubsequentDelaySeconds = 15;
    public bool SshAutoReconnect { get; set; }
    [SettingRange(MinSshAutoReconnectAttempts, MaxSshAutoReconnectAttempts)]
    public int SshAutoReconnectAttempts { get; set; } = DefaultSshAutoReconnectAttempts;
    [SettingRange(1, 600)]
    public int SshAutoReconnectFirstDelaySeconds { get; set; } = DefaultSshAutoReconnectFirstDelaySeconds;
    [SettingRange(1, 600)]
    public int SshAutoReconnectSecondDelaySeconds { get; set; } = DefaultSshAutoReconnectSecondDelaySeconds;
    [SettingRange(1, 600)]
    public int SshAutoReconnectSubsequentDelaySeconds { get; set; } = DefaultSshAutoReconnectSubsequentDelaySeconds;
    [SettingRange(0, 600)]
    public int SshConnectTimeExitWindowSeconds { get; set; } = 15;
    [SettingRange(1, 20)]
    public int TunnelAutoReconnectMaxAttempts { get; set; } = 5;

    // RDP defaults
    public string RdpDefaultMode { get; set; } = "Embedded";
    public bool RdpDefaultRedirectClipboard { get; set; } = true;
    public bool RdpDefaultRedirectDrives { get; set; }
    public bool RdpDefaultRedirectPrinters { get; set; }
    public bool RdpDefaultRedirectComPorts { get; set; }
    public bool RdpDefaultRedirectSmartCards { get; set; }
    public bool RdpDefaultRedirectWebcam { get; set; }
    public bool RdpDefaultRedirectUsb { get; set; }
    public int RdpDefaultAudioMode { get; set; }
    public bool RdpDefaultAudioCapture { get; set; }
    public bool RdpDefaultMultiMonitor { get; set; }
    public bool RdpDefaultDynamicResolution { get; set; } = true;
    public bool RdpDefaultNla { get; set; } = true;
    public bool RdpDefaultStrictServerAuthentication { get; set; }
    [SettingRange(RdpDisplayLimits.MinimumColorDepth, RdpDisplayLimits.MaximumColorDepth)]
    public int RdpDefaultColorDepth { get; set; } = RdpDisplayLimits.MaximumColorDepth;
    public bool RdpDefaultBitmapCaching { get; set; } = true;
    public bool RdpDefaultCompression { get; set; } = true;

    /// <summary>
    /// Default for letting the RDP control decode and present through the graphics adapter.
    /// </summary>
    /// <remarks>
    /// Off by default: measured at 383 MB and 840 kernel handles saved across three
    /// concurrent 1920x1080 sessions (issue #161).
    /// </remarks>
    public bool RdpDefaultHardwareAcceleration { get; set; }
    public bool RdpDefaultAutoReconnect { get; set; } = true;
    public bool RdpDialogAdvancedDefault { get; set; }
    public bool RdpConfirmReconnectOnResize { get; set; }

    /// <summary>
    /// When true, the embedded RDP Disconnect button asks for confirmation before tearing down the session.
    /// </summary>
    public bool RdpConfirmDisconnect { get; set; } = true;

    /// <summary>
    /// When true, the embedded RDP toolbar displays every redirection indicator
    /// (clipboard, drives, printers, ...) regardless of whether the redirection
    /// is enabled. When false (default), disabled redirections are hidden and
    /// reachable through a discreet "+N" expander to keep the status area
    /// readable on profiles with most redirections turned off.
    /// </summary>
    public bool RdpRedirectionIndicatorsAlwaysExpanded { get; set; }

    /// <summary>
    /// User-configurable resolution presets shown in the embedded RDP session
    /// header's resolution menu. Values are formatted as "WIDTHxHEIGHT". Empty
    /// or null falls back to the built-in 10-preset set.
    /// </summary>
    public string[] RdpResolutionPresets { get; set; } = [.. DefaultRdpResolutionPresets];

    /// <summary>
    /// The built-in resolution presets: the factory value of <see cref="RdpResolutionPresets"/>,
    /// what the settings panel's reset puts back, and what the session menu falls back to.
    /// </summary>
    public static IReadOnlyList<string> DefaultRdpResolutionPresets { get; } =
    [
        "1920x1080", "1680x1050", "1600x900", "1440x900", "1366x768",
        "1280x1024", "1280x720", "1024x768", "2560x1440", "3840x2160"
    ];

    // Session
    public const int DefaultMaxEmbeddedSessions = 10;
    [SettingRange(1, 20)]
    public int MaxEmbeddedSessions { get; set; } = DefaultMaxEmbeddedSessions;
    public bool SftpBrowserEnabled { get; set; } = true;
    public bool SftpAutoOpenOnSsh { get; set; } = true;
    public const int DefaultSftpCompanionWidthPercent = 33;

    /// <summary>
    /// Width share, in percent, the SFTP companion pane takes beside its SSH terminal when an SSH
    /// session auto-opens it. The terminal takes the rest. Applies to new sessions only.
    /// </summary>
    [SettingRange(25, 80)]
    public int SftpCompanionWidthPercent { get; set; } = DefaultSftpCompanionWidthPercent;
    public bool SftpFollowSshDirectory { get; set; }

    /// <summary>
    /// Whether a file operation the SFTP browser was refused may be retried as root through
    /// sudo. Defaults to <see cref="SftpSudoFallbackMode.Ask"/> for everyone, upgrades included;
    /// an organisation cap can only make the effective value stricter.
    /// </summary>
    [JsonConverter(typeof(SftpSudoFallbackModeJsonConverter))]
    public SftpSudoFallbackMode SftpSudoFallback { get; set; } = SftpSudoFallbackMode.Ask;

    public string ExternalEditorPath { get; set; } = @"%windir%\system32\notepad.exe";
    public bool PreventSleepDuringSession { get; set; } = true;
    public bool SessionLoggingEnabled { get; set; }
    public string SessionLogDirectory { get; set; } = @"logs\sessions";

    /// <summary>
    /// Days a session transcript is kept after its last write; 0 keeps every transcript. Off by
    /// default: transcripts can be audit records, so deleting them is the user's choice to make.
    /// </summary>
    [SettingRange(7, 3650, ZeroMeansOff = true)]
    public int SessionLogRetentionDays { get; set; }

    /// <summary>
    /// Scope applied when broadcast (type-once, send-to-many) mode is active.
    /// Defaults to <see cref="BroadcastScope.CurrentTab"/> so input never reaches
    /// background tabs without an explicit, confirmed opt-in.
    /// </summary>
    [JsonConverter(typeof(BroadcastScopeJsonConverter))]
    public BroadcastScope BroadcastScope { get; set; } = BroadcastScope.CurrentTab;
    public string NotesDirectory { get; set; } = @"config\notes";
    public int NotesSidebarWidth { get; set; } = 300;

    // UI state
    /// <summary>
    /// Application default for the initial Tunnels panel state when a session has no per-profile override
    /// (<see cref="ServerProfileDto.TunnelsPanelExpanded"/> == null).
    /// true = panel starts collapsed; false = panel starts expanded.
    /// Per-profile manual choice always wins.
    /// </summary>
    public bool CollapseTunnelsPanelByDefault { get; set; } = true;

    public bool SidebarCollapsed { get; set; }
    [SettingRange(0, 1000)]
    public int SidebarWidth { get; set; } = 320;
    public bool ShowToolsPanel { get; set; }

    /// <summary>
    /// Whether session rows show the "via gateway" badge. A missing gateway always shows its
    /// badge regardless. Off is for the inventory that routes everything through one gateway,
    /// where the badge on every row says nothing.
    /// </summary>
    public bool ShowGatewayBadge { get; set; } = true;

    /// <summary>
    /// Whether the read-only properties of the selected session are docked under the session
    /// tree, where they stay readable while a session tab covers the detail pane. Off by default:
    /// it takes height from the tree.
    /// </summary>
    public bool ShowSessionPropertiesPanel { get; set; }

    /// <summary>
    /// Whether the rows of the session tree sit closer together, for an inventory long enough
    /// that the default spacing hides most of it. Off by default: the spacing nobody asked to
    /// change stays as it was.
    /// </summary>
    public bool CompactSessionTree { get; set; }

    /// <summary>
    /// Whether a single click on a session that already has an open tab brings that tab to the
    /// front, as in other connection managers. Off by default: a click only selects the row, and
    /// double click or Enter opens a new tab, which stays true either way.
    /// </summary>
    public bool ActivateOpenSessionOnTreeClick { get; set; }

    /// <summary>Height of the properties panel under the tree, in device-independent pixels.</summary>
    [SettingRange(120, 2000)]
    public int SessionPropertiesPanelHeight { get; set; } = 240;

    /// <summary>
    /// Whether the session tabs are grouped by the folder of their profile, behind a collapsible
    /// chip carrying the folder's name and colour. Off by default: turning it on reorders the
    /// strip, which nobody should find done to them.
    /// </summary>
    public bool GroupSessionTabsByFolder { get; set; }

    /// <summary>
    /// Whether, with the tabs arranged by folder, the folders sit on a row of their own above the
    /// strip and only the tabs of the folder being worked in are shown. Off by default: it hides
    /// tabs, which nobody should find done to them. Has no effect while
    /// <see cref="GroupSessionTabsByFolder"/> is off.
    /// </summary>
    public bool SessionTabGroupsOnOwnRow { get; set; }

    /// <summary>
    /// What a folder shows on the session tab strip: its own name, its name with the parents that
    /// tell it apart from another folder, or its whole path. A name given to a folder for the tabs
    /// always wins. Has no effect while <see cref="GroupSessionTabsByFolder"/> is off.
    /// </summary>
    [JsonConverter(typeof(SessionTabGroupNamingJsonConverter))]
    public SessionTabGroupNaming SessionTabGroupNaming { get; set; } = SessionTabGroupNaming.FolderName;
    public Dictionary<string, bool> SidebarExpandedCategories { get; set; } = new();
    public List<string> FavoriteToolIds { get; set; } = new();

    /// <summary>
    /// Names of the optional tool packs the user switched off (members of
    /// <see cref="Models.ToolPack"/>, for example "Audit"). Empty by default, so a settings file
    /// that predates the key disables nothing and a pack added by a later build is on until the
    /// user turns it off. <see cref="Models.ToolPack.Core"/> and names this build does not know are
    /// ignored when the list is read. An organisation policy can forbid a pack on top of this list.
    /// </summary>
    public List<string> DisabledToolPacks { get; set; } = new();

    /// <summary>
    /// Whether the one-time step that turns the Recipes pack off for an install that predates it
    /// has run (see <see cref="ToolPackMigration"/>). Additive on purpose: the schema version is not
    /// bumped, because a bump locks older builds out of writing settings. A build that does not know
    /// the key keeps it in its extension data and writes it back unchanged.
    /// </summary>
    public bool RecipesPackMigrated { get; set; }

    /// <summary>
    /// Folders, besides Windows and Program Files, that a recipe may run a program from. Empty by
    /// default, read each time a recipe runs, and flagged sensitive in the settings import preview:
    /// a settings file cannot widen where recipes may run programs without the user being told.
    /// Optional on purpose, like <see cref="RecipesPackMigrated"/>: the schema version is not bumped.
    /// </summary>
    public List<string> RecipeProgramFolders { get; set; } = new();
    public bool OnboardingCompleted { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public double WindowLeft { get; set; }
    public double WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public List<string> TreeExpandedNodes { get; set; } = new();
    public string? TunnelGridColumnWidths { get; set; }
    public bool ServerDialogAdvancedMode { get; set; }
    public string? LastUsedGatewayId { get; set; }

    /// <summary>
    /// The session selected in the tree when the application last saved its tree state, so the
    /// next start opens on it. Null when nothing was selected.
    /// </summary>
    public string? LastSelectedServerId { get; set; }

    // Collections
    public List<SshGatewayDto> SshGateways { get; set; } = new();
    public List<SavedTunnelPresetDto> SavedTunnelPresets { get; set; } = new();
    public List<ProjectDto> Projects { get; set; } = new();

    /// <summary>
    /// Group-level default settings for connection inheritance.
    /// Key: group path (e.g., "Production/Linux"). Servers in this group
    /// inherit these values when their own fields are null/empty.
    /// Hierarchical: "PROD/Linux" inherits from "PROD".
    /// </summary>
    public Dictionary<string, GroupDefaultsDto> GroupDefaults { get; set; } = new();

    /// <summary>
    /// Empty groups persisted so they remain visible in the TreeView even without servers.
    /// Each entry is a raw group path (the full folder path), e.g. "Infrastructure/Linux".
    /// </summary>
    public List<string> EmptyGroups { get; set; } = new();

    /// <summary>
    /// The manual order of local folders among their siblings: folder paths, in the order the
    /// user arranged them. A folder listed here ranks before every sibling that is not, and
    /// the unlisted siblings follow alphabetically; an empty list leaves every folder
    /// alphabetical.
    /// </summary>
    /// <remarks>
    /// One flat list rather than a number per folder: a folder has no profile of its own to
    /// carry a sort order, and the list is rewritten with the same path rewrite as
    /// <see cref="EmptyGroups"/> when a folder is renamed or moved. A path that no longer
    /// names a folder is ignored by the tree and dropped on the next write.
    /// </remarks>
    public List<string> FolderOrder { get; set; } = new();

    /// <summary>
    /// Values for the <c>[NAME]</c> variables MobaXterm session files carry in their login fields.
    /// Key: the variable name without brackets, matched case-insensitively. Value: the login,
    /// with environment variables such as <c>%USERNAME%</c> expanded when the file is read.
    /// </summary>
    /// <remarks>
    /// The default mirrors settings.default.json, so an installation whose settings were written
    /// before this field existed resolves the same variable as a new one.
    /// </remarks>
    public Dictionary<string, string> MobaXtermUserVariables { get; set; } = new()
    {
        ["DAS"] = "%USERNAME%",
    };

    /// <summary>
    /// MobaXterm session files read at startup as read-only sources of shared sessions. Their
    /// profiles and gateways are held in memory and never written to servers.json or to
    /// <see cref="SshGateways"/>.
    /// </summary>
    public List<SharedSessionSourceDto> SharedSessionSources { get; set; } = new();

    /// <summary>
    /// How long a shared source file must stay quiet after a change before it is read again. Sync
    /// clients and editors write a file in several steps; reading after the first one would read
    /// half a file.
    /// </summary>
    [SettingRange(250, 30000)]
    public int SharedSourceReloadDebounceMs { get; set; } = 1500;

    /// <summary>
    /// How many more times a changed shared source file is read when it is locked or cannot be
    /// read, before the previous version is kept.
    /// </summary>
    [SettingRange(0, 20)]
    public int SharedSourceReloadRetryCount { get; set; } = 5;

    /// <summary>The wait between two reads of a changed shared source file that failed.</summary>
    [SettingRange(100, 30000)]
    public int SharedSourceReloadRetryDelayMs { get; set; } = 1000;

    /// <summary>
    /// The share of a folder's sessions, in percent, that must go through one gateway for the
    /// shared import report to call it the folder's gateway and list the sessions that do not.
    /// </summary>
    [SettingRange(51, 100)]
    public int SharedReportGatewayMajorityPercent { get; set; } = 60;

    /// <summary>The fewest sessions a folder needs before the import report looks for a gateway outlier in it.</summary>
    [SettingRange(2, 1000)]
    public int SharedReportGatewayMinFolderSessions { get; set; } = 3;

    /// <summary>
    /// The post-connect commands of shared sessions the user allowed to run. Key: the shared
    /// profile identifier. Value: the <see cref="PostConnectFingerprint"/> of the commands that
    /// were allowed, so a change to them in the shared file asks again.
    /// </summary>
    /// <remarks>
    /// Kept here rather than as <see cref="ServerProfileDto.ExecutionConfirmed"/> on the profile:
    /// a shared profile is rebuilt from a file other people edit, and a flag on it would approve
    /// whatever that file says next.
    /// </remarks>
    public Dictionary<string, string> SharedPostConnectApprovals { get; set; } = new();

    // SSH host key trust store (TOFU - persisted across restarts)
    // Key: "host:port", Value: "SHA256:<base64-no-padding>"
    public Dictionary<string, string> TrustedHostKeys { get; set; } = new();

    // SSH host key trust store v2 with metadata.
    // Key: "host:port" or "[ipv6]:port"; Value: fingerprint + provenance.
    public Dictionary<string, HostKeyEntry> TrustedHostKeysV2 { get; set; } = new();

    // Additional SSH host key algorithms trusted for multi-key hosts (e.g. RSA + Ed25519).
    // Key: "host:port|canonicalAlgorithm"; Value: fingerprint + provenance.
    public Dictionary<string, HostKeyEntry> TrustedHostKeysAdditional { get; set; } = new();

    // Persisted OpenSSH @cert-authority rules (host patterns + CA SHA256 fingerprint).
    public List<KnownHostsPolicyRuleDto> TrustedCertAuthorities { get; set; } = new();

    // Persisted OpenSSH @revoked rules (host patterns + revoked key/CA SHA256 fingerprint).
    public List<KnownHostsPolicyRuleDto> RevokedHostKeys { get; set; } = new();

    // FTPS certificate trust store with metadata.
    // Key: "host:port" or "[ipv6]:port"; Value: certificate fingerprint + provenance.
    public Dictionary<string, FtpsCertificateEntry> TrustedFtpsCertificates { get; set; } = new();

    // Web console certificates the browser refused and the user trusted, same shape as FTPS.
    // Key: "host:port" or "[ipv6]:port"; Value: certificate fingerprint + provenance.
    public Dictionary<string, FtpsCertificateEntry> TrustedWebCertificates { get; set; } = new();

    // The zoom each web console was last left at. Key: profile id; Value: the browser's zoom
    // factor. The default zoom is not stored.
    public Dictionary<string, double> WebConsoleZoomByProfile { get; set; } = new();

    /// <summary>RDP certificates trusted per profile - a SET each, never one.</summary>
    /// <remarks>
    /// Keyed by profile identifier, and holding a LIST rather than a single value, because
    /// one name can front several machines: a pool of domain controllers each carrying its
    /// own self-signed certificate. Windows keeps one thumbprint per name and therefore
    /// re-asks forever; holding the set is the point of the feature.
    /// <para>
    /// Kept in settings rather than on the profile so that exporting a profile does not
    /// carry trust decisions to another machine.
    /// </para>
    /// </remarks>
    public Dictionary<string, List<RdpCertificateEntry>> TrustedRdpCertificates { get; set; } = new();

    /// <summary>
    /// RDP certificates approved for destinations typed by hand, keyed by the normalized host.
    /// </summary>
    /// <remarks>
    /// <para>A separate dictionary from <see cref="TrustedRdpCertificates"/> because a typed
    /// destination and a saved profile can share an identifier string, and one dictionary keyed
    /// by that string gave an approval two possible owners. A typed destination is a host and
    /// nothing else, so its approvals are keyed by the host - see
    /// <c>RdpTrustKey.ForTypedDestination</c> for the one spelling of it.</para>
    /// <para>Approvals written before this dictionary existed stay in
    /// <see cref="TrustedRdpCertificates"/> under the identifier the palette minted at the time.
    /// They are not moved: nothing on disk says which owner wrote them, and deciding by the
    /// identifier's shape is the mistake this dictionary ends. A typed destination is asked once
    /// more per host, and the settings screen still lists the old entries so they can be
    /// forgotten.</para>
    /// </remarks>
    public Dictionary<string, List<RdpCertificateEntry>> TrustedRdpCertificatesForTypedDestinations { get; set; } = new();

    // Scheduled connections
    public List<ScheduledTaskDto> ScheduledTasks { get; set; } = new();

    // External credential provider (KeePassXC, Bitwarden CLI, 1Password CLI, etc.)
    public bool UseExternalCredentialProvider { get; set; }

    // Which provider implementation to use when the external provider is enabled.
    [JsonConverter(typeof(CredentialProviderKindJsonConverter))]
    public CredentialProviderKind CredentialProviderType { get; set; } = CredentialProviderKind.Command;

    public string? CredentialProviderCommand { get; set; }
    public string? CredentialProviderDatabase { get; set; }

    // A file path (KeePassXC key file), not a secret -> plaintext. Mirrors CredentialProviderDatabase.
    public string? CredentialProviderKeyFile { get; set; }

    // Optional second command that retrieves the username from the vault. Run only when
    // the profile has no username. A command template, not a secret -> plaintext.
    public string? CredentialProviderUsernameCommand { get; set; }

    // When true, take only the first non-empty line of command output (for tools that
    // print the value on line 1 followed by status text, e.g. KeePass2 KPScript, pass).
    public bool CredentialProviderFirstLineOnly { get; set; }

    // DPAPI-encrypted unlock secret (database master password / GPG passphrase)
    // written to the provider command's stdin. Never stored in plaintext.
    public string? CredentialProviderUnlockSecretEncrypted { get; set; }

    // Windows Hello (biometric/PIN) gate evaluated at connect time, before stored
    // credentials are resolved or used. Fail-closed when enabled but unavailable.
    public bool RequireWindowsHelloOnConnect { get; set; }

    /// <summary>Default grace window (minutes) for a successful Windows Hello verification.</summary>
    public const int DefaultWindowsHelloGraceMinutes = 5;

    // Minutes a successful verification is remembered (in-memory, not persisted across
    // restarts) before the user is prompted again. 0 = always re-verify.
    [SettingRange(0, 1440)]
    public int WindowsHelloGraceMinutes { get; set; } = DefaultWindowsHelloGraceMinutes;

    // External tools (launched from server context menu)
    public List<ExternalToolDefinition> ExternalTools { get; set; } = new();

    // External tool provider paths (NirSoft / Sysinternals / NanaRun detection)
    public string? SysinternalsPath { get; set; }
    public string? NirSoftPath { get; set; }
    public string? NanaRunPath { get; set; }

    // Citrix Workspace overrides (SelfService executable path, cache directory, store prefix)
    public string? CitrixSelfServicePath { get; set; }
    public string? CitrixCacheDirectory { get; set; }
    public string? CitrixCacheStorePrefix { get; set; }

    // X11 forwarding
    public string? X11ServerPath { get; set; }
    public bool X11AutoStart { get; set; } = true;

    // Session health monitor (background reachability probe of the inventory)

    /// <summary>
    /// Off unless the user ticks it. It replaces the key "sessionHealthMonitorEnabled". Earlier
    /// versions saved that key as true by default even when nobody had chosen it, so a stored true
    /// proves nothing and the key is not read. It is not removed either: it stays in
    /// <see cref="ExtensionData"/> and is written back, so an older version on the same file keeps
    /// an explicit "off".
    /// </summary>
    public bool SessionHealthProbesEnabled { get; set; }

    [SettingRange(15, 3600)]
    public int SessionHealthCheckIntervalSeconds { get; set; } = 60;
    [SettingRange(250, 30000)]
    public int SessionHealthProbeTimeoutMs { get; set; } = 2000;
    [SettingRange(1, 50)]
    public int SessionHealthMaxConcurrent { get; set; } = 10;

    // Command Library Git Sync
    public bool CmdLibGitSyncEnabled { get; set; }
    public string? CmdLibGitSyncUrl { get; set; }
    public string? CmdLibGitSyncToken { get; set; }
    public const string DefaultCmdLibGitSyncBranch = "main";
    public const string DefaultCmdLibGitSyncAuthorName = "Heimdall User";
    public const string DefaultCmdLibGitSyncAuthorEmail = "heimdall@local";
    public string CmdLibGitSyncBranch { get; set; } = DefaultCmdLibGitSyncBranch;
    public string CmdLibGitSyncAuthorName { get; set; } = DefaultCmdLibGitSyncAuthorName;
    public string CmdLibGitSyncAuthorEmail { get; set; } = DefaultCmdLibGitSyncAuthorEmail;
    public bool CmdLibGitSyncOnStartup { get; set; }
    public bool CmdLibGitSyncAutoPush { get; set; } = true;

    /// <summary>
    /// Height, in pixels, the operator gave the Command Library's bottom panel (generator,
    /// history, runbooks) by dragging its grip; 0 keeps the automatic height. No range: a value
    /// of 0 or less is ignored on load, and the layout clamps one taller than the window.
    /// </summary>
    public int CmdLibBottomPanelHeight { get; set; }

    // Master-password vault (DEK/KEK + DPAPI). These are NOT bare secrets:
    // VaultWrappedDek is already double-protected (Argon2id KEK wrap + DPAPI).
    /// <summary>Whether the master-password vault is configured (the "vault enabled" flag).</summary>
    public bool VaultEnabled { get; set; }

    /// <summary>DPAPI-wrapped <c>VaultEnvelope</c> holding the DEK (output of
    /// <c>VaultKeyManager.WrapDek</c>). The Argon2id parameters live inside the envelope,
    /// so no separate parameter fields are needed.</summary>
    public string? VaultWrappedDek { get; set; }

    /// <summary>Resumable forward-migration state for the vault.</summary>
    [JsonConverter(typeof(VaultMigrationStateJsonConverter))]
    public VaultMigrationState VaultMigrationState { get; set; } = VaultMigrationState.None;

    /// <summary>UTC timestamp (ISO-8601) of when the vault was first enabled. Non-secret.</summary>
    public string? VaultCreatedAt { get; set; }

    /// <summary>Stable non-secret vault identifier bound into Windows Hello AAD.</summary>
    public string? VaultId { get; set; }

    /// <summary>Whether a Windows Hello-wrapped DEK copy is enrolled.</summary>
    public bool VaultHelloEnrolled { get; set; }

    /// <summary>DPAPI-wrapped Hello envelope holding the DEK copy.</summary>
    public string? VaultHelloWrappedDek { get; set; }

    /// <summary>Base64 challenge signed by the Windows Hello KeyCredential.</summary>
    public string? VaultHelloChallenge { get; set; }

    /// <summary>Base64 HKDF salt for the Windows Hello KEK derivation.</summary>
    public string? VaultHelloSalt { get; set; }

    /// <summary>Windows Hello KeyCredential name for this vault.</summary>
    public string? VaultHelloCredentialName { get; set; }

    /// <summary>SHA-256 hash of the enrolled Hello public key, encoded as uppercase hex.</summary>
    public string? VaultHelloPublicKeyHash { get; set; }

    /// <summary>
    /// Maximum days before requiring a master-password unlock instead of Hello.
    /// 0 disables the periodic re-authentication policy.
    /// </summary>
    [SettingRange(0, 3650)]
    public int VaultHelloMaxDaysBeforeMasterPassword { get; set; }

    /// <summary>
    /// UTC timestamp of the last successful master-password vault unlock.
    /// Hello unlocks do not update this value; it drives periodic master-password
    /// re-authentication for Windows Hello.
    /// </summary>
    public DateTimeOffset? VaultLastMasterUnlockUtc { get; set; }

    /// <summary>Persisted count of consecutive failed master-password unlock attempts,
    /// restored on startup so the unlock-gate lockout survives an application restart.
    /// Mirrors <see cref="PinFailureCount"/>.</summary>
    public int VaultUnlockFailureCount { get; set; }

    /// <summary>Persisted absolute UTC instant until which the unlock gate is locked out,
    /// or null when not locked out. Mirrors <see cref="PinLockoutUntilUtc"/>.</summary>
    public DateTime? VaultUnlockLockoutUntilUtc { get; set; }

    /// <summary>Idle auto-lock threshold in minutes for the master-password workspace.
    /// 0 disables idle auto-lock. Measured system-wide (GetLastInputInfo). Only active
    /// when the vault is enabled.</summary>
    [SettingRange(0, 1440)]
    public int AutoLockIdleMinutes { get; set; }

    /// <summary>When true, locking the workspace also disconnects every active session
    /// (D3 teardown). Default false = survive-and-mask (sessions keep running, hidden).</summary>
    public bool DisconnectOnLock { get; set; }
}
