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
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Extensions;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Rdp;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Updates;
using SftpSudoFallbackMode = Heimdall.Core.Models.SftpSudoFallbackMode;
using SshAgentPreferenceEnum = Heimdall.Core.Ssh.SshAgentPreference;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel for the application settings tab.
/// Tracks dirty state and delegates persistence to <see cref="IConfigManager"/>.
/// </summary>
public partial class SettingsViewModel : ObservableValidator, IDisposable
{
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                static typeInfo =>
                {
                    if (typeInfo.Type == typeof(ServerProfileDto))
                    {
                        RemoveJsonProperties(
                            typeInfo,
                            [
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.RdpPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.SshPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.WinRmPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.FtpPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.TelnetPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.WebPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.SshKeyPassphraseEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.SshProxyPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.VncPassword)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.CitrixLaunchCommandLine)),

                                // Not a secret: a choice made from this machine's agent, which means
                                // nothing on another one and must not travel in an export.
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(ServerProfileDto.SshAgentKeyFingerprint))
                            ]);
                        return;
                    }

                    if (typeInfo.Type == typeof(SshGatewayDto))
                    {
                        RemoveJsonProperties(
                            typeInfo,
                            [
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(SshGatewayDto.SshPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(SshGatewayDto.SshKeyPassphraseEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(SshGatewayDto.SshProxyPasswordEncrypted)),
                                JsonNamingPolicy.CamelCase.ConvertName(nameof(SshGatewayDto.SshAgentKeyFingerprint))
                            ]);
                    }
                }
            }
        }
    };

    private static readonly JsonSerializerOptions ImportJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IConfigManager _configManager;
    private readonly SftpSudoFallbackPolicy _sftpSudoFallbackPolicy;
    private readonly SessionHealthMonitorPolicy _sessionHealthMonitorPolicy;
    private readonly LocalizationManager _localizer;
    private readonly IDialogService _dialogService;
    private readonly PinManager _pinManager;
    private readonly VaultLifecycleService _vaultLifecycle;
    private readonly IUpdateService _updateService;
    private readonly IAppVersionProvider _appVersionProvider;
    private readonly IUpdateInstallFlow _installFlow;
    private readonly IBrowserLauncher _browserLauncher;
    private readonly IGitIdentityReader? _gitIdentityReader;

    // Read once per view model: the answer does not change while the panel is open, and a
    // missing git must not cost its timeout on every reload.
    private Task<GitIdentity?>? _gitIdentity;
    private readonly IProfileImportService? _profileImportService;
    private readonly ICredentialGuardService _credentialGuardService;

    // The update found by the last successful check; drives the download-and-install action.
    private UpdateInfo? _availableUpdate;
    private string _updateReleaseUrl = string.Empty;
    private bool _disposed;

    private int _mobaStoredCredentialCount;

    // The gateways the last MobaXterm parse synthesized, persisted before the profiles that
    // reference them. Empty for every other import format.
    private IReadOnlyList<SshGatewayDto> _mobaGateways = [];

    // Set only by the branch that parsed an mRemoteNG file: the sessions and folders it adds keep
    // the order of the file instead of showing alphabetically.
    private bool _importKeepsSourceOrder;

    // Every container path of the mRemoteNG file in document order, parents first, whether or not
    // it holds a session. Empty for every other import format.
    private IReadOnlyList<string> _importContainers = [];

    private string _originalTheme = "";
    private string _originalAccentTint = "Default";

    /// <summary>
    /// The language the interface was speaking when this panel was last seeded from settings.
    /// </summary>
    /// <remarks>
    /// The language box applies its pick straight away, like the theme box beside it, so the
    /// language is the only setting that can be seen before it is kept. That makes the way back
    /// the part that matters: every path that abandons the edits has to come back to this
    /// language, or the user is left reading a settings panel in a language they did not choose
    /// and may not be able to navigate out of.
    /// </remarks>
    private string _originalLocale = "en";

    /// <summary>Guards <see cref="_localeApplyChain"/>.</summary>
    private readonly object _localeApplyGate = new();

    /// <summary>
    /// Every language switch this panel has asked for, queued end to end.
    /// </summary>
    /// <remarks>
    /// A combo box that is arrowed through raises one selection change per key, and loading a
    /// locale file is asynchronous, so two switches started together can finish in the opposite
    /// order and leave the product speaking a language the box no longer names. Queueing also
    /// keeps concurrent callers off <see cref="LocalizationManager"/>, which replaces its whole
    /// string table on each load.
    /// </remarks>
    private Task _localeApplyChain = Task.CompletedTask;

    /// <summary>
    /// Set while the panel is putting the language box back to the language actually loaded, so
    /// that correction is not taken for a new pick.
    /// </summary>
    private bool _suppressLocaleApply;

    /// <summary>
    /// The external-tool verdict from the last save attempt, or null when there was none.
    /// </summary>
    /// <remarks>
    /// External tools are validated by hand rather than through data annotations, so this message
    /// is absent from the error set the summary is otherwise rebuilt from. Kept here so a refresh
    /// driven by an unrelated field cannot erase it.
    /// </remarks>
    private string? _externalToolsValidationError;

    // Set only for the length of the sweep inside a save, where the summary is recomputed once at
    // the end anyway and the per-property notifications would otherwise repeat it dozens of times.
    private bool _suppressValidationSummaryRefresh;

    // Working buffers (mutated by CRUD, flushed to disk on Save)
    private List<SshGatewayDto> _pendingGateways = new();

    /// <summary>
    /// Shared with the network tab of the server dialog: both create a gateway from outside
    /// this panel, and one copy of that sequence is the point.
    /// </summary>
    private IGatewayCreationService? _gatewayCreation;

    // Gateways removed before Save - all reverse references are cleared on flush
    private readonly HashSet<string> _deletedGatewayIds = new(StringComparer.OrdinalIgnoreCase);

    // Gateways added or edited in this panel before Save. Only these may replace what disk
    // holds: the rest of the buffer is a snapshot, and writing it back undid an edit made
    // meanwhile from the server dialog, password included.
    private readonly HashSet<string> _editedGatewayIds = new(StringComparer.OrdinalIgnoreCase);

    // --- General ---

    [ObservableProperty]
    private string _defaultLocale = "en";

    [ObservableProperty]
    private string _defaultTheme = AppSettings.FactoryDefaultTheme;

    [ObservableProperty]
    private string _accentTint = "Default";

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.MaxEmbeddedSessions))]
    private int _maxEmbeddedSessions = 10;

    /// <summary>Text of the field that edits <see cref="MaxEmbeddedSessions"/>.</summary>
    /// <remarks>
    /// The field on screen binds to this text, not to the number. Bound to the number, a text that
    /// does not convert was dropped by the binding before any setter ran, so the save guard, the
    /// validation banner and the tab badge never learned the user had typed anything: the save was
    /// reported as done while the old number was still what got written.
    /// </remarks>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _maxEmbeddedSessionsText = string.Empty;

    partial void OnMaxEmbeddedSessionsTextChanged(string value)
        => CommitNumericText(value, parsed => MaxEmbeddedSessions = parsed);

    [ObservableProperty]
    private bool _preventSleepDuringSession = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReofferLegacyMigrationNextStartupCommand))]
    private bool _legacyMigrationReofferAvailable;

    [ObservableProperty]
    private bool _collapseTunnelsPanelByDefault = true;

    [ObservableProperty]
    private string _externalEditorPath = "";

    // --- Updates ---

    [ObservableProperty]
    private bool _updateCheckEnabled = true;

    /// <summary>
    /// The version the banner's "Skip this version" persisted, or null. One click and no
    /// confirmation wrote it, and until now nothing displayed or undid it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSkippedVersion))]
    [NotifyPropertyChangedFor(nameof(SkippedVersionText))]
    [NotifyCanExecuteChangedFor(nameof(ClearSkippedVersionCommand))]
    private string? _updateSkippedVersion;

    /// <summary>True when a skipped version is on record.</summary>
    public bool HasSkippedVersion => !string.IsNullOrWhiteSpace(UpdateSkippedVersion);

    /// <summary>The localized "Skipped version: x" line.</summary>
    public string SkippedVersionText =>
        HasSkippedVersion ? _localizer.Format("SettingsUpdateSkippedVersion", UpdateSkippedVersion!) : string.Empty;

    /// <summary>Forgets the skipped version, so the next check offers it again.</summary>
    [RelayCommand(CanExecute = nameof(HasSkippedVersion))]
    private async Task ClearSkippedVersionAsync()
    {
        await _configManager.MergeSettingAsync(s => s.UpdateSkippedVersion = null);
        UpdateSkippedVersion = null;
    }

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.UpdateCheckIntervalHours))]
    private int _updateCheckIntervalHours = 24;

    /// <summary>Text of the field that edits <see cref="UpdateCheckIntervalHours"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _updateCheckIntervalHoursText = string.Empty;

    partial void OnUpdateCheckIntervalHoursTextChanged(string value)
        => CommitNumericText(value, parsed => UpdateCheckIntervalHours = parsed);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    private bool _isInstallingUpdate;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenUpdateReleaseCommand))]
    private bool _isUpdateReleaseAvailable;

    [ObservableProperty]
    private string _updateStatusText = string.Empty;

    /// <summary>The raw informational version for display (never raises PropertyChanged, so it stays out of dirty).</summary>
    public string CurrentVersionText => _appVersionProvider.InformationalVersion;

    // --- Terminal ---

    [ObservableProperty]
    private string _terminalFontFamily = "Consolas";

    private IReadOnlyList<string>? _installedFontFamilies;

    /// <summary>Lists the font families installed on this machine; replaceable for tests.</summary>
    internal Func<IReadOnlyList<string>> InstalledFontFamiliesProvider { get; set; } = ReadInstalledFontFamilies;

    /// <summary>
    /// The installed font families the terminal font box offers, read once, on first use.
    /// </summary>
    /// <remarks>
    /// The font was a free text box, so a misspelt family silently fell back to the terminal's
    /// default. The box offers what is installed and stays editable, so a font it does not list -
    /// one installed later, or a CSS fallback list - can still be typed.
    /// </remarks>
    public IReadOnlyList<string> InstalledFontFamilies => _installedFontFamilies ??= InstalledFontFamiliesProvider();

    private static IReadOnlyList<string> ReadInstalledFontFamilies() =>
        System.Windows.Media.Fonts.SystemFontFamilies
            .Select(family => family.Source)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.TerminalFontSize))]
    private int _terminalFontSize = 14;

    /// <summary>Text of the field that edits <see cref="TerminalFontSize"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _terminalFontSizeText = string.Empty;

    partial void OnTerminalFontSizeTextChanged(string value)
        => CommitNumericText(value, parsed => TerminalFontSize = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.TerminalScrollbackLines))]
    private int _terminalScrollbackLines = AppSettings.DefaultTerminalScrollbackLines;

    /// <summary>Text of the field that edits <see cref="TerminalScrollbackLines"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _terminalScrollbackLinesText = string.Empty;

    partial void OnTerminalScrollbackLinesTextChanged(string value)
        => CommitNumericText(value, parsed => TerminalScrollbackLines = parsed);

    [ObservableProperty]
    private string _terminalColorScheme = "Dracula";

    [ObservableProperty]
    private bool _terminalHighlightsEnabled;

    [ObservableProperty]
    private bool _terminalAllowOsc52Clipboard;

    [ObservableProperty]
    private bool _terminalCopyOnSelect;

    public ObservableCollection<TerminalHighlightRuleDto> TerminalHighlightRules { get; } = [];

    [ObservableProperty]
    private string _newHighlightRuleName = string.Empty;

    [ObservableProperty]
    private string _newHighlightRulePattern = string.Empty;

    [ObservableProperty]
    private string _newHighlightRuleColor = "cyan";

    [ObservableProperty]
    private string _highlightRuleValidationError = string.Empty;

    [RelayCommand]
    private void AddHighlightRule()
    {
        HighlightRuleValidationError = string.Empty;
        var pattern = NewHighlightRulePattern?.Trim() ?? string.Empty;
        if (!TerminalHighlightRuleDefaults.TryValidateRule(pattern, out TerminalHighlightRuleRefusal refusal, out string? syntaxError))
        {
            HighlightRuleValidationError = _localizer.Format(
                "SettingsTerminalHighlightInvalidRegex",
                DescribeHighlightRefusal(refusal, syntaxError));
            return;
        }

        if (TerminalHighlightRules.Count >= TerminalHighlightRuleDefaults.MaxRuleCount)
        {
            HighlightRuleValidationError = _localizer.Format(
                "SettingsTerminalHighlightMaxRules",
                TerminalHighlightRuleDefaults.MaxRuleCount);
            return;
        }

        var name = string.IsNullOrWhiteSpace(NewHighlightRuleName)
            ? pattern[..Math.Min(24, pattern.Length)]
            : NewHighlightRuleName.Trim();

        TerminalHighlightRules.Add(new TerminalHighlightRuleDto
        {
            Name = name,
            Pattern = pattern,
            Color = TerminalHighlightRuleDefaults.NormalizeColor(NewHighlightRuleColor),
            Enabled = true
        });
        NewHighlightRuleName = string.Empty;
        NewHighlightRulePattern = string.Empty;
        MarkEditTheComparisonCannotSee();
    }

    private string DescribeHighlightRefusal(TerminalHighlightRuleRefusal refusal, string? syntaxError) => refusal switch
    {
        TerminalHighlightRuleRefusal.Empty => _localizer["SettingsTerminalHighlightPatternRequired"],
        TerminalHighlightRuleRefusal.TooLong => _localizer.Format(
            "SettingsTerminalHighlightPatternTooLong",
            TerminalHighlightRuleDefaults.MaxPatternLength),
        TerminalHighlightRuleRefusal.Unsafe => _localizer["SettingsTerminalHighlightPatternUnsafe"],
        TerminalHighlightRuleRefusal.Timeout => _localizer["SettingsTerminalHighlightPatternTimeout"],
        _ => syntaxError ?? string.Empty
    };

    [RelayCommand]
    private void RemoveHighlightRule(TerminalHighlightRuleDto? rule)
    {
        if (rule is not null && TerminalHighlightRules.Remove(rule))
        {
            MarkEditTheComparisonCannotSee();
        }
    }

    [RelayCommand]
    private void ResetHighlightRulesToDefault()
    {
        HighlightRuleValidationError = string.Empty;
        TerminalHighlightRules.Clear();
        foreach (var rule in TerminalHighlightRuleDefaults.CreateDefaultRules())
        {
            TerminalHighlightRules.Add(rule);
        }

        MarkEditTheComparisonCannotSee();
    }

    [RelayCommand]
    private void MarkHighlightRulesDirty() => MarkEditTheComparisonCannotSee();

    [ObservableProperty]
    private string _powerShellExecutionPolicy = "Default";

    // --- SSH & SFTP ---

    [ObservableProperty]
    private string _plinkPath = "";

    [ObservableProperty]
    private string _puttyPath = "";

    [ObservableProperty]
    private string _openSshPath = "";

    [ObservableProperty]
    private string _sshDefaultMode = "Embedded";

    [ObservableProperty]
    private string _sshAgentPreference = "AutoOpenSshFirst";

    [ObservableProperty]
    private string _sshCryptoPolicy = "Standard";

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.AntiIdleIntervalSeconds))]
    private int _antiIdleInterval = 60;

    /// <summary>Text of the field that edits <see cref="AntiIdleInterval"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _antiIdleIntervalText = string.Empty;

    partial void OnAntiIdleIntervalTextChanged(string value)
        => CommitNumericText(value, parsed => AntiIdleInterval = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SshTmoutResetIntervalSeconds))]
    private int _sshTmoutResetInterval = 240;

    /// <summary>Text of the field that edits <see cref="SshTmoutResetInterval"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sshTmoutResetIntervalText = string.Empty;

    partial void OnSshTmoutResetIntervalTextChanged(string value)
        => CommitNumericText(value, parsed => SshTmoutResetInterval = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SshKeepAliveIntervalSeconds))]
    private int _sshKeepAliveIntervalSeconds = AppSettings.DefaultSshKeepAliveIntervalSeconds;

    /// <summary>Text of the field that edits <see cref="SshKeepAliveIntervalSeconds"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sshKeepAliveIntervalSecondsText = string.Empty;

    partial void OnSshKeepAliveIntervalSecondsTextChanged(string value)
        => CommitNumericText(value, parsed => SshKeepAliveIntervalSeconds = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SshHealthMonitorIntervalSeconds))]
    private int _sshHealthMonitorIntervalSeconds = AppSettings.DefaultSshHealthMonitorIntervalSeconds;

    /// <summary>Text of the field that edits <see cref="SshHealthMonitorIntervalSeconds"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sshHealthMonitorIntervalSecondsText = string.Empty;

    partial void OnSshHealthMonitorIntervalSecondsTextChanged(string value)
        => CommitNumericText(value, parsed => SshHealthMonitorIntervalSeconds = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SshAgentLookupTimeoutMs))]
    private int _sshAgentLookupTimeoutMs = AppSettings.DefaultSshAgentLookupTimeoutMs;

    /// <summary>Text of the field that edits <see cref="SshAgentLookupTimeoutMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sshAgentLookupTimeoutMsText = string.Empty;

    partial void OnSshAgentLookupTimeoutMsTextChanged(string value)
        => CommitNumericText(value, parsed => SshAgentLookupTimeoutMs = parsed);

    /// <summary>Whether Heimdall asks for confirmation before an SSH agent signs an auth challenge.</summary>
    [ObservableProperty]
    private bool _sshConfirmAgentSigning;

    /// <summary>Whether Heimdall performs advisory DNS SSHFP lookups on direct SSH host-key prompts.</summary>
    [ObservableProperty]
    private bool _sshVerifyHostKeyDnsSshfp = true;

    /// <summary>Whether Heimdall imports the OpenSSH known_hosts file each time it starts.</summary>
    [ObservableProperty]
    private bool _syncKnownHostsAtStartup;

    [ObservableProperty]
    private bool _sshAutoReconnect;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SshAutoReconnectAttempts))]
    private int _sshAutoReconnectAttempts = 3;

    /// <summary>Text of the field that edits <see cref="SshAutoReconnectAttempts"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sshAutoReconnectAttemptsText = string.Empty;

    partial void OnSshAutoReconnectAttemptsTextChanged(string value)
        => CommitNumericText(value, parsed => SshAutoReconnectAttempts = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.TunnelAutoReconnectMaxAttempts))]
    private int _tunnelAutoReconnectMaxAttempts = 5;

    /// <summary>Text of the field that edits <see cref="TunnelAutoReconnectMaxAttempts"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _tunnelAutoReconnectMaxAttemptsText = string.Empty;

    partial void OnTunnelAutoReconnectMaxAttemptsTextChanged(string value)
        => CommitNumericText(value, parsed => TunnelAutoReconnectMaxAttempts = parsed);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSftpCompanionWidthEditable))]
    private bool _sftpBrowserEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSftpCompanionWidthEditable))]
    private bool _sftpAutoOpenOnSsh = true;

    /// <summary>Whether the SFTP companion width field applies: the companion must be able to open.</summary>
    public bool IsSftpCompanionWidthEditable => SftpBrowserEnabled && SftpAutoOpenOnSsh;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SftpCompanionWidthPercent))]
    private int _sftpCompanionWidthPercent = AppSettings.DefaultSftpCompanionWidthPercent;

    /// <summary>Text of the field that edits <see cref="SftpCompanionWidthPercent"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sftpCompanionWidthPercentText = string.Empty;

    partial void OnSftpCompanionWidthPercentTextChanged(string value)
        => CommitNumericText(value, parsed => SftpCompanionWidthPercent = parsed);

    [ObservableProperty]
    private bool _sftpFollowSshDirectory;

    /// <summary>The user's choice, as the name of a <see cref="SftpSudoFallbackMode"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SftpSudoFallbackCapText))]
    private string _sftpSudoFallback = nameof(SftpSudoFallbackMode.Ask);

    [ObservableProperty]
    private string _x11ServerPath = "";

    [ObservableProperty]
    private bool _x11AutoStart = true;

    // --- External tool provider paths ---

    [ObservableProperty]
    private string _sysinternalsPath = "";

    [ObservableProperty]
    private string _nirSoftPath = "";

    [ObservableProperty]
    private string _nanaRunPath = "";

    [ObservableProperty]
    private string _citrixSelfServicePath = "";

    [ObservableProperty]
    private string _citrixCacheDirectory = "";

    [ObservableProperty]
    private string _citrixCacheStorePrefix = "";

    /// <summary>Checks a file path; replaceable so the "not found" hints can be exercised without a disk.</summary>
    internal Func<string, bool> FileExists { get; set; } = File.Exists;

    /// <summary>Checks a folder path; replaceable for the same reason as <see cref="FileExists"/>.</summary>
    internal Func<string, bool> DirectoryExists { get; set; } = Directory.Exists;

    /// <summary>True when a Plink path is typed and no file is there.</summary>
    /// <remarks>
    /// The six tool paths were accepted as typed and failed only at use: a mistyped Plink path
    /// surfaced as a connection that fell back or failed, far from the field that caused it.
    /// </remarks>
    public bool IsPlinkPathMissing =>
        !IsLegacyPlinkDefault(PlinkPath) && IsFileMissing(PlinkPath);

    /// <summary>True when a PuTTY path is typed and no file is there.</summary>
    public bool IsPuttyPathMissing => IsFileMissing(PuttyPath);

    /// <summary>True when an OpenSSH executable path is typed and no file is there.</summary>
    public bool IsOpenSshPathMissing => IsFileMissing(OpenSshPath);

    /// <summary>True when an external editor path is typed and no file is there.</summary>
    public bool IsExternalEditorPathMissing => IsFileMissing(ExternalEditorPath);

    /// <summary>True when a Sysinternals folder is typed and does not exist.</summary>
    public bool IsSysinternalsPathMissing => IsFolderMissing(SysinternalsPath);

    /// <summary>True when a NirSoft folder is typed and does not exist.</summary>
    public bool IsNirSoftPathMissing => IsFolderMissing(NirSoftPath);

    /// <summary>True when a NanaRun folder is typed and does not exist.</summary>
    public bool IsNanaRunPathMissing => IsFolderMissing(NanaRunPath);

    /// <summary>True when a Citrix SelfService.exe path is typed and no file is there.</summary>
    public bool IsCitrixSelfServicePathMissing => IsFileMissing(CitrixSelfServicePath);

    /// <summary>True when a Citrix cache folder is typed and does not exist.</summary>
    public bool IsCitrixCacheDirectoryMissing => IsFolderMissing(CitrixCacheDirectory);

    // The legacy default means "use the bundled Plink", so it is never reported as a missing file.
    private static bool IsLegacyPlinkDefault(string? path) =>
        !string.IsNullOrWhiteSpace(path) && ConnectionHelpers.IsSamePath(path, AppSettings.LegacyPlinkPath);

    private bool IsFileMissing(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        return !ImportedPathPolicy.IsNetworkOrDevicePath(expanded) && !FileExists(expanded);
    }

    private bool IsFolderMissing(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        return !ImportedPathPolicy.IsNetworkOrDevicePath(expanded) && !DirectoryExists(expanded);
    }

    partial void OnPlinkPathChanged(string value) => OnPropertyChanged(nameof(IsPlinkPathMissing));

    partial void OnPuttyPathChanged(string value) => OnPropertyChanged(nameof(IsPuttyPathMissing));

    partial void OnOpenSshPathChanged(string value) => OnPropertyChanged(nameof(IsOpenSshPathMissing));

    partial void OnExternalEditorPathChanged(string value) => OnPropertyChanged(nameof(IsExternalEditorPathMissing));

    partial void OnSysinternalsPathChanged(string value) => OnPropertyChanged(nameof(IsSysinternalsPathMissing));

    partial void OnNirSoftPathChanged(string value) => OnPropertyChanged(nameof(IsNirSoftPathMissing));

    partial void OnNanaRunPathChanged(string value) => OnPropertyChanged(nameof(IsNanaRunPathMissing));

    partial void OnCitrixSelfServicePathChanged(string value) => OnPropertyChanged(nameof(IsCitrixSelfServicePathMissing));

    partial void OnCitrixCacheDirectoryChanged(string value) => OnPropertyChanged(nameof(IsCitrixCacheDirectoryMissing));

    // --- Command Library Git Sync ---

    [ObservableProperty]
    private bool _cmdLibGitSyncEnabled;

    [ObservableProperty]
    private string _cmdLibGitSyncUrl = "";

    [ObservableProperty]
    private string _cmdLibGitSyncBranch = AppSettings.DefaultCmdLibGitSyncBranch;

    [ObservableProperty]
    private string _cmdLibGitSyncAuthorName = AppSettings.DefaultCmdLibGitSyncAuthorName;

    [ObservableProperty]
    private string _cmdLibGitSyncAuthorEmail = AppSettings.DefaultCmdLibGitSyncAuthorEmail;

    [ObservableProperty]
    private bool _cmdLibGitSyncOnStartup;

    [ObservableProperty]
    private bool _cmdLibGitSyncAutoPush = true;

    /// <summary>
    /// Tests a typed repository URL and branch; supplied by the window, which owns the sync service.
    /// </summary>
    internal Func<string, string?, Task<TwinShell.Core.Interfaces.GitOperationResult>>? GitConnectionTester { get; set; }

    /// <summary>The outcome of the last connection test, with its reason, or empty.</summary>
    [ObservableProperty]
    private string _gitSyncTestStatusText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestGitSyncConnectionCommand))]
    private bool _isTestingGitSyncConnection;

    private bool CanTestGitSyncConnection() => !IsTestingGitSyncConnection;

    /// <summary>
    /// Tests the repository URL and branch as typed, and reports the outcome and its reason in a
    /// status line.
    /// </summary>
    /// <remarks>
    /// The button used to test the saved configuration - so a corrected URL failed until Save and
    /// a mistyped one passed when the saved one was good - and it replaced its own label with
    /// "Connection OK" or "Connection failed" for the rest of the session, without saying why.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanTestGitSyncConnection))]
    private async Task TestGitSyncConnectionAsync()
    {
        if (GitConnectionTester is null)
        {
            return;
        }

        IsTestingGitSyncConnection = true;
        GitSyncTestStatusText = _localizer["SettingsCmdLibSyncTestRunning"];
        try
        {
            TwinShell.Core.Interfaces.GitOperationResult result = await GitConnectionTester(
                CmdLibGitSyncUrl.Trim(),
                string.IsNullOrWhiteSpace(CmdLibGitSyncBranch) ? null : CmdLibGitSyncBranch.Trim());
            GitSyncTestStatusText = DescribeGitTest(result);
        }
        catch (Exception ex)
        {
            FileLogger.Warn("[GitSync] Test connection failed", ex);
            GitSyncTestStatusText = _localizer.Format(
                "SettingsCmdLibSyncTestFailedReason",
                _localizer["SettingsCmdLibSyncTestReasonOther"]);
        }
        finally
        {
            IsTestingGitSyncConnection = false;
        }
    }

    private string DescribeGitTest(TwinShell.Core.Interfaces.GitOperationResult result)
    {
        if (result.Success)
        {
            return _localizer["SettingsCmdLibSyncTestSuccess"];
        }

        string reasonKey = result.ErrorCode switch
        {
            TwinShell.Core.Interfaces.GitSyncErrorCode.NetworkError => "SettingsCmdLibSyncTestReasonNetwork",
            TwinShell.Core.Interfaces.GitSyncErrorCode.AuthenticationFailed => "SettingsCmdLibSyncTestReasonAuth",
            TwinShell.Core.Interfaces.GitSyncErrorCode.RepositoryNotFound => "SettingsCmdLibSyncTestReasonNotFound",
            TwinShell.Core.Interfaces.GitSyncErrorCode.BranchNotFound => "SettingsCmdLibSyncTestReasonBranch",
            TwinShell.Core.Interfaces.GitSyncErrorCode.InvalidConfiguration => "SettingsCmdLibSyncTestReasonConfig",
            TwinShell.Core.Interfaces.GitSyncErrorCode.Timeout => "SettingsCmdLibSyncTestReasonTimeout",
            _ => "SettingsCmdLibSyncTestReasonOther",
        };

        string reason = result.ErrorCode == TwinShell.Core.Interfaces.GitSyncErrorCode.BranchNotFound
            ? _localizer.Format(reasonKey, result.ErrorDetails ?? CmdLibGitSyncBranch)
            : _localizer[reasonKey];
        return _localizer.Format("SettingsCmdLibSyncTestFailedReason", reason);
    }

    // --- RDP defaults ---

    // The bounds are the ones SchemaValidator already enforces on these two settings. A width this
    // screen accepted and the schema refused would be written here and rejected on the next load.
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.DefaultResolutionWidth))]
    private int _defaultResolutionWidth = 1920;

    /// <summary>Text of the field that edits <see cref="DefaultResolutionWidth"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _defaultResolutionWidthText = string.Empty;

    partial void OnDefaultResolutionWidthTextChanged(string value)
        => CommitNumericText(value, parsed => DefaultResolutionWidth = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.DefaultResolutionHeight))]
    private int _defaultResolutionHeight = 1080;

    /// <summary>Text of the field that edits <see cref="DefaultResolutionHeight"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _defaultResolutionHeightText = string.Empty;

    partial void OnDefaultResolutionHeightTextChanged(string value)
        => CommitNumericText(value, parsed => DefaultResolutionHeight = parsed);

    [ObservableProperty]
    private string _rdpDefaultMode = "Embedded";

    [ObservableProperty]
    private bool _rdpDefaultNla = true;

    [ObservableProperty]
    private bool _rdpDefaultStrictServerAuthentication;

    [ObservableProperty]
    private int _rdpDefaultColorDepth = 32;

    [ObservableProperty]
    private bool _rdpDefaultDynamicResolution = true;

    [ObservableProperty]
    private bool _rdpDefaultMultiMonitor;

    [ObservableProperty]
    private bool _rdpDefaultRedirectClipboard = true;

    [ObservableProperty]
    private bool _rdpDefaultRedirectDrives;

    [ObservableProperty]
    private bool _rdpDefaultRedirectPrinters;

    [ObservableProperty]
    private bool _rdpDefaultRedirectComPorts;

    [ObservableProperty]
    private bool _rdpDefaultRedirectSmartCards;

    [ObservableProperty]
    private bool _rdpDefaultRedirectWebcam;

    [ObservableProperty]
    private bool _rdpDefaultRedirectUsb;

    [ObservableProperty]
    private bool _rdpDefaultAudioCapture;

    [ObservableProperty]
    private bool _rdpDefaultAutoReconnect = true;

    [ObservableProperty]
    private bool _rdpDefaultBitmapCaching = true;

    [ObservableProperty]
    private bool _rdpDefaultCompression = true;

    [ObservableProperty]
    private bool _rdpDefaultHardwareAcceleration;

    [ObservableProperty]
    private int _rdpDefaultAudioMode;

    [ObservableProperty]
    private string[] _rdpResolutionPresets = [];

    [ObservableProperty]
    private bool _rdpDialogAdvancedDefault;

    /// <summary>
    /// Multi-line text of <see cref="RdpResolutionPresets"/> for the Settings UI: one preset per
    /// line, format <c>WIDTHxHEIGHT</c>.
    /// </summary>
    /// <remarks>
    /// The box commits when it loses focus and the text is validated as a whole. It used to commit
    /// on every keystroke through a setter that dropped any line it could not parse, so typing
    /// "1920x" removed the line under the caret and a mistyped preset vanished without a word; the
    /// bounds were not checked at all, so "99999x1" was offered to every RDP session menu.
    /// </remarks>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateResolutionPresetsText))]
    private string _rdpResolutionPresetsText = string.Empty;

    /// <summary>Set while the text is being rewritten from the preset list, so it is not parsed back.</summary>
    private bool _syncingResolutionPresetsText;

    /// <summary>Prefix of the error <see cref="ValidateResolutionPresetsText"/> raises; the bad lines follow it.</summary>
    /// <summary>The file name the settings export dialog proposes.</summary>
    private const string SettingsExportDefaultFileName = "heimdall-settings.json";

    /// <summary>The file name the server list export dialog proposes.</summary>
    private const string ServersExportDefaultFileName = "servers.json";

    /// <summary>How many warning lines an import summary quotes before the count stands alone.</summary>
    private const int MaxImportWarningLines = 10;

    /// <summary>Maximum number of distinct localized Citrix scan issue lines appended to the success summary.</summary>
    private const int CitrixImportIssueLineLimit = 5;

    /// <summary>The argument template a new external tool starts with: the host it is run against.</summary>
    private const string NewExternalToolArguments = "{Host}";

    private const string ResolutionPresetsErrorPrefix = "RdpResolutionPresetsInvalid:";

    /// <summary>Separator between the bad lines quoted in the preset error.</summary>
    private const string ResolutionPresetsErrorSeparator = ", ";

    partial void OnRdpResolutionPresetsTextChanged(string value)
    {
        if (_syncingResolutionPresetsText)
        {
            return;
        }

        string[] parsed = ParseResolutionPresets(value, out List<string> invalid);
        if (invalid.Count == 0 && !parsed.SequenceEqual(RdpResolutionPresets))
        {
            RdpResolutionPresets = parsed;
        }
    }

    [RelayCommand]
    private void ResetRdpResolutionPresets()
    {
        RdpResolutionPresets = [.. AppSettings.DefaultRdpResolutionPresets];
    }

    partial void OnRdpResolutionPresetsChanged(string[] value)
    {
        string text = string.Join(Environment.NewLine, value);
        if (string.Equals(text, RdpResolutionPresetsText, StringComparison.Ordinal))
        {
            return;
        }

        _syncingResolutionPresetsText = true;
        try
        {
            RdpResolutionPresetsText = text;
        }
        finally
        {
            _syncingResolutionPresetsText = false;
        }
    }

    /// <summary>
    /// Validates the preset box: every non-blank line must be <c>WIDTHxHEIGHT</c> within the fixed
    /// desktop bounds an RDP session accepts.
    /// </summary>
    public static System.ComponentModel.DataAnnotations.ValidationResult? ValidateResolutionPresetsText(
        string? value,
        ValidationContext context)
    {
        _ = context;
        _ = ParseResolutionPresets(value, out List<string> invalid);
        return invalid.Count == 0
            ? System.ComponentModel.DataAnnotations.ValidationResult.Success
            : new System.ComponentModel.DataAnnotations.ValidationResult(
                ResolutionPresetsErrorPrefix + string.Join(ResolutionPresetsErrorSeparator, invalid));
    }

    /// <summary>Parses the preset box, returning the valid presets and collecting the lines that are not.</summary>
    internal static string[] ParseResolutionPresets(string? text, out List<string> invalid)
    {
        invalid = [];
        List<string> presets = [];
        foreach (string raw in (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            string[] parts = line.Split(['x', 'X', '\u00D7'], 2);
            if (parts.Length == 2
                && int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int width)
                && int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int height)
                && width >= RdpDisplayLimits.MinimumFixedDimension
                && width <= RdpDisplayLimits.MaximumFixedWidth
                && height >= RdpDisplayLimits.MinimumFixedDimension
                && height <= RdpDisplayLimits.MaximumFixedHeight)
            {
                presets.Add(string.Create(CultureInfo.InvariantCulture, $"{width}x{height}"));
            }
            else
            {
                invalid.Add(line);
            }
        }

        return [.. presets];
    }

    // --- Security ---

    [ObservableProperty]
    private bool _useExternalCredentialProvider;

    public string CredProvHelpText => UseExternalCredentialProvider
        ? ""
        : _localizer["SettingsCredProvDisabledHint"];

    partial void OnUseExternalCredentialProviderChanged(bool value)
    {
        OnPropertyChanged(nameof(CredProvHelpText));
    }

    [ObservableProperty]
    private CredentialProviderKind _credentialProviderType = CredentialProviderKind.Command;

    /// <summary>True when the command-based provider is selected (controls field visibility).</summary>
    public bool IsCommandProvider
    {
        get => CredentialProviderType == CredentialProviderKind.Command;
        set { if (value) CredentialProviderType = CredentialProviderKind.Command; }
    }

    /// <summary>True when the Windows Credential Manager provider is selected.</summary>
    public bool IsWindowsCredentialManagerProvider
    {
        get => CredentialProviderType == CredentialProviderKind.WindowsCredentialManager;
        set { if (value) CredentialProviderType = CredentialProviderKind.WindowsCredentialManager; }
    }

    partial void OnCredentialProviderTypeChanged(CredentialProviderKind value)
    {
        OnPropertyChanged(nameof(IsCommandProvider));
        OnPropertyChanged(nameof(IsWindowsCredentialManagerProvider));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsKpScriptHint))]
    private string _credentialProviderCommand = "";

    /// <summary>
    /// Whether the KeePass2 hint is shown: only for a KPScript command. Shown for every setup, it
    /// warned KeePassXC users about a tool they do not use, under the very field they had filled.
    /// </summary>
    public bool ShowsKpScriptHint =>
        CredentialProviderCommand.Contains(KpScriptExecutableName, StringComparison.OrdinalIgnoreCase);

    private const string KpScriptExecutableName = "kpscript";

    [ObservableProperty]
    private string _credentialProviderDatabase = "";

    // Path to the KeePassXC key file (replaces {KeyFile}). A file path, not a secret.
    [ObservableProperty]
    private string _credentialProviderKeyFile = "";

    // Optional command that retrieves the username from the vault (plaintext template).
    [ObservableProperty]
    private string _credentialProviderUsernameCommand = "";

    // Take only the first non-empty line of command output (KeePass2 KPScript, pass, etc.).
    [ObservableProperty]
    private bool _credentialProviderFirstLineOnly;

    // Plaintext unlock secret held only in the view-model; persisted DPAPI-encrypted.
    [ObservableProperty]
    private string _credentialProviderUnlockSecret = "";

    private string? _unlockSecretCiphertext;

    // True while the stored secret cannot be read (locked vault, unavailable key, foreign blob):
    // a save then leaves the stored value alone, until the user types a new value.
    private bool _unlockSecretWithheld;

    partial void OnCredentialProviderUnlockSecretChanged(string value)
    {
        if (!_loadingPanel)
        {
            _unlockSecretWithheld = false;
        }
    }

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.CredentialProviderTimeoutMs))]
    private int _credentialProviderTimeoutMs = 10000;

    /// <summary>Text of the field that edits <see cref="CredentialProviderTimeoutMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _credentialProviderTimeoutMsText = string.Empty;

    partial void OnCredentialProviderTimeoutMsTextChanged(string value)
        => CommitNumericText(value, parsed => CredentialProviderTimeoutMs = parsed);

    /// <summary>
    /// Days a Windows Hello unlock stays accepted before the master password is asked again; 0
    /// never asks.
    /// </summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.VaultHelloMaxDaysBeforeMasterPassword))]
    private int _vaultHelloMaxDaysBeforeMasterPassword;

    /// <summary>Text of the field that edits <see cref="VaultHelloMaxDaysBeforeMasterPassword"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _vaultHelloMaxDaysBeforeMasterPasswordText = string.Empty;

    partial void OnVaultHelloMaxDaysBeforeMasterPasswordTextChanged(string value)
        => CommitNumericText(value, parsed => VaultHelloMaxDaysBeforeMasterPassword = parsed);

    [ObservableProperty]
    private bool _requireCredentialGuard;

    [ObservableProperty]
    private string _credentialGuardStatusText = string.Empty;

    partial void OnRequireCredentialGuardChanged(bool value)
    {
        if (!value)
        {
            CredentialGuardStatusText = string.Empty;
            return;
        }

        RefreshCredentialGuardStatusAsync().SafeFireAndForget();
    }

    private async Task RefreshCredentialGuardStatusAsync()
    {
        CredentialGuardStatus status = await _credentialGuardService.GetStatusAsync();
        CredentialGuardStatusText = status.State is CredentialGuardState.Active
            ? _localizer["CredentialGuardEnabled"]
            : _localizer["CredentialGuardDisabled"];

        if (status.State is CredentialGuardState.Indeterminate)
        {
            FileLogger.Warn(
                _localizer.Format(
                    "LogCredentialGuardCheckFailed",
                    status.FailureReason ?? "unknown error"));
        }
    }

    [ObservableProperty]
    private bool _requireWindowsHelloOnConnect;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.WindowsHelloGraceMinutes))]
    private int _windowsHelloGraceMinutes = AppSettings.DefaultWindowsHelloGraceMinutes;

    /// <summary>Text of the field that edits <see cref="WindowsHelloGraceMinutes"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _windowsHelloGraceMinutesText = string.Empty;

    partial void OnWindowsHelloGraceMinutesTextChanged(string value)
        => CommitNumericText(value, parsed => WindowsHelloGraceMinutes = parsed);

    /// <summary>Idle auto-lock threshold (minutes) for the vault workspace; 0 disables it.</summary>
    /// <remarks>
    /// Bounded because it is a security control the user cannot verify by looking: a threshold that
    /// never reached the setting leaves the workspace unlocked exactly as if none had been asked for.
    /// </remarks>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.AutoLockIdleMinutes))]
    private int _autoLockIdleMinutes;

    /// <summary>Text of the field that edits <see cref="AutoLockIdleMinutes"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _autoLockIdleMinutesText = string.Empty;

    partial void OnAutoLockIdleMinutesTextChanged(string value)
        => CommitNumericText(value, parsed => AutoLockIdleMinutes = parsed);

    /// <summary>Whether locking the workspace also disconnects active sessions (D3).</summary>
    [ObservableProperty]
    private bool _disconnectOnLock;

    [ObservableProperty]
    private bool _isPinConfigured;

    partial void OnIsPinConfiguredChanged(bool value) => OnPropertyChanged(nameof(PinStatusText));

    public string PinStatusText => IsPinConfigured
        ? _localizer["SettingsPinStatusEnabled"]
        : _localizer["SettingsPinStatusDisabled"];

    [ObservableProperty]
    private bool _isVaultEnabled;

    partial void OnIsVaultEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(VaultStatusText));
        OnPropertyChanged(nameof(AutoLockAvailabilityHint));
        OnPropertyChanged(nameof(SftpSudoFallbackCapText));
        OnPropertyChanged(nameof(VaultDisabledActionsVisible));
        OnPropertyChanged(nameof(VaultEnabledActionsVisible));
        RefreshVaultHelloUiState();
    }

    public string VaultStatusText => IsVaultDisableIncomplete
        ? _localizer["SettingsVaultStatusPending"]
        : IsVaultEnabled
            ? _localizer["SettingsVaultStatusEnabled"]
            : _localizer["SettingsVaultStatusDisabled"];

    /// <summary>
    /// Why the auto-lock controls are disabled, for the accessible help text of their group; empty
    /// when they are available.
    /// </summary>
    public string AutoLockAvailabilityHint => IsVaultEnabled
        ? string.Empty
        : _localizer["SettingsAutoLockRequiresVault"];

    /// <summary>Visibility flag for the "Enable" action (vault not yet configured).</summary>
    public bool VaultDisabledActionsVisible => !IsVaultEnabled && !IsVaultDisableIncomplete;

    /// <summary>Visibility flag for the "Change" / "Disable" actions (vault configured).</summary>
    public bool VaultEnabledActionsVisible => IsVaultEnabled;

    [ObservableProperty]
    private bool _isVaultHelloAvailable;

    partial void OnIsVaultHelloAvailableChanged(bool value) => RefreshVaultHelloUiState();

    [ObservableProperty]
    private bool _isVaultHelloEnrolled;

    partial void OnIsVaultHelloEnrolledChanged(bool value) => RefreshVaultHelloUiState();

    [ObservableProperty]
    private bool _isVaultHelloBusy;

    partial void OnIsVaultHelloBusyChanged(bool value) => RefreshVaultHelloUiState();

    [ObservableProperty]
    private string _vaultHelloStatusText = "";

    public bool VaultHelloSectionVisible => IsVaultEnabled;

    public bool VaultHelloEnrollVisible => IsVaultEnabled && IsVaultHelloAvailable && !IsVaultHelloEnrolled;

    public bool VaultHelloDisableVisible => IsVaultEnabled && IsVaultHelloAvailable && IsVaultHelloEnrolled;

    public bool VaultHelloUnavailableVisible => IsVaultEnabled && !IsVaultHelloAvailable;

    public bool CanEnableVaultHello => VaultHelloEnrollVisible && !IsVaultHelloBusy;

    public bool CanDisableVaultHello => VaultHelloDisableVisible && !IsVaultHelloBusy;

    // --- UI state (persisted but not exposed in Settings tab) ---

    [ObservableProperty]
    private bool _showToolsPanel;

    // --- Advanced / File sharing ---

    [ObservableProperty]
    private bool _fileShareEnableTftp;

    /// <summary>The TFTP choice as it stands on disk, so Save knows whether it is being turned on.</summary>
    private bool _savedFileShareEnableTftp;

    /// <summary>
    /// Raised after a save that changed whether the file share serves TFTP, so a running share
    /// can be restarted with the saved choice.
    /// </summary>
    /// <remarks>
    /// The checkbox used to write to disk and restart the share the moment it was ticked, so it
    /// was the one setting on the panel that Revert could not undo.
    /// </remarks>
    public event Action<bool>? FileShareTftpSaved;

    // --- Advanced / Logging ---

    [ObservableProperty]
    private bool _enableLogging = true;

    [ObservableProperty]
    private bool _sessionLoggingEnabled;

    /// <summary>The session transcript choice as it stands on disk, so Save knows whether it is being turned on.</summary>
    private bool _savedSessionLoggingEnabled;

    [ObservableProperty]
    private string _sessionLogDirectory = @"logs\sessions";

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SessionLogRetentionDays))]
    private int _sessionLogRetentionDays;

    /// <summary>Text of the field that edits <see cref="SessionLogRetentionDays"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sessionLogRetentionDaysText = string.Empty;

    partial void OnSessionLogRetentionDaysTextChanged(string value)
        => CommitNumericText(value, parsed => SessionLogRetentionDays = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.TunnelEstablishmentDelayMs))]
    private int _tunnelEstablishmentDelayMs = 2500;

    /// <summary>Text of the field that edits <see cref="TunnelEstablishmentDelayMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _tunnelEstablishmentDelayMsText = string.Empty;

    partial void OnTunnelEstablishmentDelayMsTextChanged(string value)
        => CommitNumericText(value, parsed => TunnelEstablishmentDelayMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpConnectWatchdogTimeoutMs))]
    private int _rdpConnectWatchdogTimeoutMs = 45000;

    /// <summary>Text of the field that edits <see cref="RdpConnectWatchdogTimeoutMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpConnectWatchdogTimeoutMsText = string.Empty;

    partial void OnRdpConnectWatchdogTimeoutMsTextChanged(string value)
        => CommitNumericText(value, parsed => RdpConnectWatchdogTimeoutMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.ExternalToolTimeoutMs))]
    private int _externalToolTimeoutMs = 60000;

    /// <summary>Text of the field that edits <see cref="ExternalToolTimeoutMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _externalToolTimeoutMsText = string.Empty;

    partial void OnExternalToolTimeoutMsTextChanged(string value)
        => CommitNumericText(value, parsed => ExternalToolTimeoutMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpResizeEnableDelayMs))]
    private int _rdpResizeEnableDelayMs = 10000;

    /// <summary>Text of the field that edits <see cref="RdpResizeEnableDelayMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpResizeEnableDelayMsText = string.Empty;

    partial void OnRdpResizeEnableDelayMsTextChanged(string value)
        => CommitNumericText(value, parsed => RdpResizeEnableDelayMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpArtifactCleanupDelayMs))]
    private int _rdpArtifactCleanupDelayMs = 10000;

    /// <summary>Text of the field that edits <see cref="RdpArtifactCleanupDelayMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpArtifactCleanupDelayMsText = string.Empty;

    partial void OnRdpArtifactCleanupDelayMsTextChanged(string value)
        => CommitNumericText(value, parsed => RdpArtifactCleanupDelayMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpCredentialAutofillTimeoutMs))]
    private int _rdpCredentialAutofillTimeoutMs = AppSettings.DefaultRdpCredentialAutofillTimeoutMs;

    /// <summary>Text of the field that edits <see cref="RdpCredentialAutofillTimeoutMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpCredentialAutofillTimeoutMsText = string.Empty;

    partial void OnRdpCredentialAutofillTimeoutMsTextChanged(string value)
        => CommitNumericText(value, parsed => RdpCredentialAutofillTimeoutMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpAutoReconnectMaxAttempts))]
    private int _rdpAutoReconnectMaxAttempts = AppSettings.DefaultRdpAutoReconnectMaxAttempts;

    /// <summary>Text of the field that edits <see cref="RdpAutoReconnectMaxAttempts"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpAutoReconnectMaxAttemptsText = string.Empty;

    partial void OnRdpAutoReconnectMaxAttemptsTextChanged(string value)
        => CommitNumericText(value, parsed => RdpAutoReconnectMaxAttempts = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpHostPoolCapacity))]
    private int _rdpHostPoolCapacity = AppSettings.DefaultRdpHostPoolCapacity;

    /// <summary>Text of the field that edits <see cref="RdpHostPoolCapacity"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpHostPoolCapacityText = string.Empty;

    partial void OnRdpHostPoolCapacityTextChanged(string value)
        => CommitNumericText(value, parsed => RdpHostPoolCapacity = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpHostPoolIdleExpiryMinutes))]
    private int _rdpHostPoolIdleExpiryMinutes = AppSettings.DefaultRdpHostPoolIdleExpiryMinutes;

    /// <summary>Text of the field that edits <see cref="RdpHostPoolIdleExpiryMinutes"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpHostPoolIdleExpiryMinutesText = string.Empty;

    partial void OnRdpHostPoolIdleExpiryMinutesTextChanged(string value)
        => CommitNumericText(value, parsed => RdpHostPoolIdleExpiryMinutes = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.RdpKeepAliveIntervalMs))]
    private int _rdpKeepAliveIntervalMs = 60000;

    /// <summary>Text of the field that edits <see cref="RdpKeepAliveIntervalMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _rdpKeepAliveIntervalMsText = string.Empty;

    partial void OnRdpKeepAliveIntervalMsTextChanged(string value)
        => CommitNumericText(value, parsed => RdpKeepAliveIntervalMs = parsed);

    // --- Session Health Monitor ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SessionHealthMonitorSwitch))]
    private bool _sessionHealthProbesEnabled;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SessionHealthCheckIntervalSeconds))]
    private int _sessionHealthCheckIntervalSeconds = 60;

    /// <summary>Text of the field that edits <see cref="SessionHealthCheckIntervalSeconds"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sessionHealthCheckIntervalSecondsText = string.Empty;

    partial void OnSessionHealthCheckIntervalSecondsTextChanged(string value)
        => CommitNumericText(value, parsed => SessionHealthCheckIntervalSeconds = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SessionHealthProbeTimeoutMs))]
    private int _sessionHealthProbeTimeoutMs = 2000;

    /// <summary>Text of the field that edits <see cref="SessionHealthProbeTimeoutMs"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sessionHealthProbeTimeoutMsText = string.Empty;

    partial void OnSessionHealthProbeTimeoutMsTextChanged(string value)
        => CommitNumericText(value, parsed => SessionHealthProbeTimeoutMs = parsed);

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [SettingRangeOf(nameof(AppSettings.SessionHealthMaxConcurrent))]
    private int _sessionHealthMaxConcurrent = 10;

    /// <summary>Text of the field that edits <see cref="SessionHealthMaxConcurrent"/>.</summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(SettingsViewModel), nameof(ValidateWholeNumberText))]
    private string _sessionHealthMaxConcurrentText = string.Empty;

    partial void OnSessionHealthMaxConcurrentTextChanged(string value)
        => CommitNumericText(value, parsed => SessionHealthMaxConcurrent = parsed);

    // --- Collections ---

    [ObservableProperty]
    private ObservableCollection<ExternalToolItemViewModel> _externalTools = new();

    [ObservableProperty]
    private ExternalToolItemViewModel? _selectedExternalTool;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RevertChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isDirty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private ObservableCollection<GatewayItemViewModel> _gateways = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditGatewayCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteGatewayCommand))]
    private GatewayItemViewModel? _selectedGateway;

    /// <summary>
    /// Raised after this panel saved its pending values, so the shell reloads the settings, the
    /// session list and the panel itself from disk.
    /// </summary>
    /// <remarks>
    /// Only a save may raise it: the reload reseeds this panel, which is right when nothing is
    /// pending and destroys every unsaved edit otherwise. A write that changed saved sessions
    /// raises <see cref="ServerInventoryChanged"/> instead.
    /// </remarks>
    public event Action? ConfigurationChanged;

    /// <summary>
    /// Raised when the user changes the theme selection so the shell can
    /// swap the active <see cref="System.Windows.ResourceDictionary"/> at runtime.
    /// </summary>
    public event Action<string>? ThemeChanged;

    public event Action<string>? AccentTintChanged;

    /// <summary>
    /// Raised at the end of every <see cref="LoadFromSettings"/>, so fields the view fills by hand
    /// rather than through a binding can follow.
    /// </summary>
    /// <remarks>
    /// A PasswordBox cannot be bound. The credential provider unlock secret was pushed into its box
    /// only when the window was built and when the language changed - before the first load, so the
    /// box was empty after startup, and never after a revert or a reset, so it then showed a secret
    /// that was no longer the pending one.
    /// </remarks>
    public event Action? SettingsLoaded;

    /// <summary>
    /// Raised when a workspace lock or unlock resets <see cref="CredentialProviderUnlockSecret"/>,
    /// so the view keeps its unbound PasswordBox aligned with the view-model.
    /// </summary>
    public event Action? CredentialProviderUnlockSecretReset;

    /// <summary>
    /// Raised when the user asks to see the welcome tour again.
    /// </summary>
    /// <remarks>
    /// The overlay lives in the shell, not here, so this panel asks rather than shows. Before
    /// this there was no way back into the tour at all: Skip and Escape both persist
    /// OnboardingCompleted, and that flag had exactly one reader - the first-launch check - so a
    /// single reflex keystroke ended the only orientation the product offers, permanently.
    /// </remarks>
    public event Action? ReplayOnboardingRequested;

    [RelayCommand]
    private void ReplayOnboarding() => ReplayOnboardingRequested?.Invoke();

    public SettingsViewModel(
        IConfigManager configManager,
        LocalizationManager localizer,
        IDialogService dialogService,
        TrustedHostKeysSettingsViewModel trustedHostKeys,
        TrustedRdpCertificatesSettingsViewModel trustedRdpCertificates,
        PinManager pinManager,
        VaultLifecycleService vaultLifecycle,
        IUpdateService updateService,
        IAppVersionProvider appVersionProvider,
        IUpdateInstallFlow installFlow,
        IBrowserLauncher browserLauncher,
        IProfileImportService? profileImportService = null,
        ICredentialGuardService? credentialGuardService = null,
        TrustedWebCertificatesSettingsViewModel? trustedWebCertificates = null,
        Services.SharedSessions.ISharedSessionProvider? sharedSessions = null,
        Services.SharedSessions.SharedSessionSecretStore? sharedSecrets = null,
        IGitIdentityReader? gitIdentityReader = null,
        SftpSudoFallbackPolicy? sftpSudoFallbackPolicy = null,
        IToolAvailability? toolAvailability = null,
        ToolRegistry? toolRegistry = null,
        RecipeSettingsViewModel? recipes = null,
        IRecipeFileDialogs? recipeFileDialogs = null,
        IUiDispatcher? uiDispatcher = null,
        SessionHealthMonitorPolicy? sessionHealthMonitorPolicy = null,
        TrustedFtpsCertificatesSettingsViewModel? trustedFtpsCertificates = null)
    {
        _toolPackUiDispatcher = uiDispatcher;
        _sftpSudoFallbackPolicy = sftpSudoFallbackPolicy ?? new SftpSudoFallbackPolicy();
        _sessionHealthMonitorPolicy = sessionHealthMonitorPolicy ?? new SessionHealthMonitorPolicy();
        _toolAvailability = toolAvailability;
        _toolRegistry = toolRegistry ?? new ToolRegistry();
        _toolRegistry.RecipeToolsChanged += OnRecipeToolsChanged;
        _configManager = configManager;
        _gitIdentityReader = gitIdentityReader;
        _sharedSessions = sharedSessions;
        _sharedSecrets = sharedSecrets;
        _localizer = localizer;
        _dialogService = dialogService;
        _pinManager = pinManager;
        _vaultLifecycle = vaultLifecycle;
        _updateService = updateService;
        _appVersionProvider = appVersionProvider;
        _installFlow = installFlow;
        _browserLauncher = browserLauncher;
        _profileImportService = profileImportService;
        _credentialGuardService = credentialGuardService ?? new CredentialGuardService();
        TrustedHostKeys = trustedHostKeys;
        TrustedRdpCertificates = trustedRdpCertificates;
        TrustedWebCertificates = trustedWebCertificates;
        TrustedFtpsCertificates = trustedFtpsCertificates;
        AttachRecipes(recipes, recipeFileDialogs);

        // The banner and the tab badges are derived from the error set, so they have to follow it
        // rather than hold the shape it had when Save was last pressed.
        ErrorsChanged += OnValidationErrorsChanged;

        // A view model that is constructed and never loaded still has to show its numbers.
        SyncNumericTexts();
        IsDirty = false;

        // The markers and the posture card are worded, so they follow the interface language.
        _localizer.LocaleChanged += OnPanelLocaleChanged;
        SubscribeToSharedSessionProvider();
        RefreshSecurityPosture();
    }

    private void OnPanelLocaleChanged(string locale)
    {
        RefreshAllDefaultMarkers();
        RefreshSecurityPosture();
        RefreshPackAndRecipeTextsOnUiThread();

        // Worded from the localizer and otherwise raised only when their own state moves.
        OnPropertyChanged(nameof(SkippedVersionText));
        OnPropertyChanged(nameof(CredProvHelpText));
        OnPropertyChanged(nameof(PinStatusText));
        OnPropertyChanged(nameof(VaultStatusText));
        OnPropertyChanged(nameof(AutoLockAvailabilityHint));
        OnPropertyChanged(nameof(SessionHealthMonitorPolicyText));

        // The row errors are worded once, when the rows are validated.
        RevalidateMobaXtermVariables();
        RevalidateSharedSessionSources();
        RefreshSharedSessionSourceStatuses();
    }

    /// <summary>
    /// Keeps the validation banner and the tab error badges on the live error set.
    /// </summary>
    /// <remarks>
    /// The refresh is deliberately not unconditional. Raising the banner from a keystroke would
    /// flash it over a box the user is halfway through emptying, and the box already reports its
    /// own error through the adorner; the aggregate indicators are a consequence of pressing Save.
    /// Once they are on screen, though, they have to track what they claim, or correcting the very
    /// field the banner names leaves the banner asserting an error that is gone.
    /// </remarks>
    private void OnValidationErrorsChanged(
        object? sender,
        System.ComponentModel.DataErrorsChangedEventArgs e)
    {
        if (_suppressValidationSummaryRefresh || !HasValidationErrors)
        {
            return;
        }

        RefreshValidationSummary();
    }

    private bool CanCheckNow() => !IsCheckingUpdate && !IsInstallingUpdate;

    /// <summary>
    /// Runs a one-shot update check against the configured repository and reports
    /// the outcome in <see cref="UpdateStatusText"/>. Never marks settings dirty.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCheckNow))]
    private async Task CheckNowAsync(CancellationToken cancellationToken)
    {
        IsCheckingUpdate = true;
        UpdateStatusText = _localizer.Format("SettingsUpdateStatusChecking");
        ClearUpdateActions();
        try
        {
            var current = _appVersionProvider.Current;
            if (current is null)
            {
                UpdateStatusText = _localizer.Format("SettingsUpdateStatusUnknownVersion");
                return;
            }

            // The source is pinned, never read from settings: see UpdateSource.
            var result = await _updateService.CheckForUpdatesAsync(
                current.Value,
                UpdateSource.RepositoryOwner,
                UpdateSource.RepositoryName,
                cancellationToken);
            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                _availableUpdate = result.Update;
                _updateReleaseUrl = result.Update!.ReleaseUrl;
                IsUpdateAvailable = true;
                IsUpdateReleaseAvailable = true;
            }
            else if (result.Status == UpdateCheckStatus.UpdateNotInstallable)
            {
                _updateReleaseUrl = result.Release!.HtmlUrl;
                IsUpdateReleaseAvailable = true;
            }

            UpdateStatusText = result.Status switch
            {
                UpdateCheckStatus.UpToDate => _localizer.Format("SettingsUpdateStatusUpToDate"),
                UpdateCheckStatus.UpdateAvailable => _localizer.Format("SettingsUpdateStatusAvailable", result.Update!.Version.ToString()),
                UpdateCheckStatus.UpdateNotInstallable => _localizer.Format("SettingsUpdateStatusNotInstallable", result.Release!.Version.ToString()),
                _ => DescribeFailedCheck(result),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            UpdateStatusText = string.Empty;
        }
        catch (Exception ex)
        {
            // The startup check catches everything; this command used to catch nothing, so
            // the same fault crashed the application from one button and was logged from
            // the other. An AsyncRelayCommand rethrows on the UI context.
            FileLogger.WarnDetailed("[Updates] manual check failed", ex);

            // Deliberately the generic wording: a throw that got past the service is not one
            // of the causes the service classified, and guessing at one here would put a
            // confident sentence in front of the user on the one path nobody understood.
            UpdateStatusText = _localizer.Format(UpdateCheckFailureText.UnknownCauseKey);
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    /// <summary>
    /// The sentence for a check that failed, naming the cause when one is known.
    /// </summary>
    /// <remarks>
    /// The waiting time is shown only when the source volunteered one. Inventing a duration
    /// would be worse than saying nothing: a number that turns out to be wrong teaches the
    /// user to ignore every number the application shows afterwards.
    /// </remarks>
    private string DescribeFailedCheck(UpdateCheckResult result)
    {
        var hintKey = UpdateCheckFailureText.RetryHintKey(result.Failure, result.RetryAfter);
        if (hintKey is not null && result.RetryAfter is { } wait)
        {
            return _localizer.Format(
                hintKey,
                UpdateCheckFailureText.WholeMinutesToWait(wait).ToString(CultureInfo.InvariantCulture));
        }

        return _localizer.Format(UpdateCheckFailureText.StatusKey(result.Failure));
    }

    private void ClearUpdateActions()
    {
        _availableUpdate = null;
        _updateReleaseUrl = string.Empty;
        IsUpdateAvailable = false;
        IsUpdateReleaseAvailable = false;
    }

    private bool CanOpenUpdateRelease() =>
        IsUpdateReleaseAvailable && !string.IsNullOrWhiteSpace(_updateReleaseUrl);

    [RelayCommand(CanExecute = nameof(CanOpenUpdateRelease))]
    private void OpenUpdateRelease() => _browserLauncher.Open(_updateReleaseUrl);

    private bool CanDownloadAndInstall() =>
        IsUpdateAvailable && !IsCheckingUpdate && !IsInstallingUpdate;

    /// <summary>
    /// Downloads the verified installer for the available update, launches the detached
    /// relauncher, and shuts the app down so the installer can replace it. The app stays
    /// running on any failure.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall), IncludeCancelCommand = true)]
    private async Task DownloadAndInstallAsync(CancellationToken cancellationToken)
    {
        var update = _availableUpdate;
        if (update is null)
        {
            return;
        }

        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsUpdateConfirmTitle"],
            _localizer.Format("SettingsUpdateConfirmMessage", update.Version.ToString()));
        if (!confirmed)
        {
            return;
        }

        IsInstallingUpdate = true;
        DownloadProgress = 0;
        try
        {
            UpdateStatusText = _localizer.Format("SettingsUpdateStatusDownloading");
            var progress = new Progress<double>(p => DownloadProgress = p);
            var outcome = await _installFlow.RunAsync(update, progress, cancellationToken);
            var key = UpdateInstallOutcomeText.StatusKey(outcome);
            if (key is not null)
            {
                UpdateStatusText = _localizer.Format(key);
            }
        }
        finally
        {
            IsInstallingUpdate = false;
        }
    }

    public TrustedHostKeysSettingsViewModel TrustedHostKeys { get; }

    /// <summary>The RDP certificate trust decisions this profile inventory carries.</summary>
    public TrustedRdpCertificatesSettingsViewModel TrustedRdpCertificates { get; }

    /// <summary>The web console certificates panel; null where no trust store was supplied (tests).</summary>
    public TrustedWebCertificatesSettingsViewModel? TrustedWebCertificates { get; }

    /// <summary>The pinned FTPS certificates; null where the panel was not composed.</summary>
    public TrustedFtpsCertificatesSettingsViewModel? TrustedFtpsCertificates { get; }

    internal Func<string?>? ImportFilePathProvider { get; set; }

    internal Func<CitrixScanResult>? CitrixScanProvider { get; set; }

    internal Func<GatewayOverviewMutationRequest, CancellationToken, Task<int>>? GatewayReferenceMutationHandler { get; set; }

    /// <summary>The connection type whose saved sessions carry <see cref="ServerProfileDto.SshMode"/>.</summary>
    private const string SshConnectionType = "SSH";

    /// <summary>The connection type whose saved sessions carry <see cref="ServerProfileDto.RdpMode"/>.</summary>
    private const string RdpConnectionType = "RDP";

    /// <summary>
    /// Raised after a write that changed saved sessions but none of the settings this panel edits
    /// as pending values: the "apply to all" buttons and every import.
    /// </summary>
    /// <remarks>
    /// <see cref="ConfigurationChanged"/> reloads this panel from disk, which is wrong here: these
    /// commands sit in the middle of an editing visit, and a reload threw away every other pending
    /// edit, dropped the dirty flag, and put back a language or theme the user was still
    /// previewing. A setting such a command does write is merged field by field, and a gateway an
    /// import creates reaches the panel through <see cref="AbsorbExternallyCreatedGateways"/>.
    /// </remarks>
    public event Action? ServerInventoryChanged;

    /// <summary>
    /// Makes the current <see cref="SshDefaultMode"/> the saved default and rewrites it into every
    /// saved SSH session.
    /// </summary>
    [RelayCommand]
    private Task ApplySshModeToAllAsync()
        => ApplyModeToAllAsync(
            SshConnectionType,
            SshDefaultMode,
            _localizer[SshModeDisplayKey(SshDefaultMode)],
            server => server.SshMode,
            (server, mode) => server.SshMode = mode,
            (settings, mode) => settings.SshDefaultMode = mode,
            "ConfirmApplyAllTitle",
            "ConfirmApplySshModeMessage");

    /// <summary>
    /// Makes the current <see cref="RdpDefaultMode"/> the saved default and rewrites it into every
    /// saved RDP session.
    /// </summary>
    [RelayCommand]
    private Task ApplyRdpModeToAllAsync()
        => ApplyModeToAllAsync(
            RdpConnectionType,
            RdpDefaultMode,
            _localizer[RdpModeDisplayKey(RdpDefaultMode)],
            server => server.RdpMode,
            (server, mode) => server.RdpMode = mode,
            (settings, mode) => settings.RdpDefaultMode = mode,
            "SettingsApplyModeToAllConfirmTitle",
            "SettingsApplyModeToAllConfirmBody");

    private static string SshModeDisplayKey(string mode) => mode switch
    {
        "External" => "SettingsSshModeExternal",
        "OpenSsh" => "SettingsSshModeOpenSsh",
        _ => "SettingsSshModeEmbedded"
    };

    private static string RdpModeDisplayKey(string mode) =>
        string.Equals(mode, "External", StringComparison.Ordinal)
            ? "SettingsRdpModeExternal"
            : "SettingsRdpModeEmbedded";

    /// <summary>
    /// Rewrites one mode into every saved session of one connection type, and saves that mode as
    /// the default in the same gesture.
    /// </summary>
    /// <remarks>
    /// The confirmation counts the sessions that will change, not the sessions of the type: the
    /// user is agreeing to a rewrite, and the number they read is the size of it. Only the mode
    /// field of the settings is written, so every other pending edit on the panel stays pending.
    /// </remarks>
    private async Task ApplyModeToAllAsync(
        string connectionType,
        string mode,
        string modeDisplayName,
        Func<ServerProfileDto, string?> readMode,
        Action<ServerProfileDto, string> writeMode,
        Action<AppSettings, string> writeDefault,
        string titleKey,
        string bodyKey)
    {
        List<ServerProfileDto> servers = await _configManager.LoadServersAsync();
        List<ServerProfileDto> ofType = servers
            .Where(server => string.Equals(server.ConnectionType, connectionType, StringComparison.OrdinalIgnoreCase))
            .ToList();
        int changeCount = ofType.Count(server => !string.Equals(readMode(server), mode, StringComparison.Ordinal));

        if (changeCount == 0)
        {
            FileLogger.Info($"ApplyModeToAll {connectionType}: no changes needed.");
            return;
        }

        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer[titleKey],
            _localizer.Format(bodyKey, modeDisplayName, changeCount, ofType.Count),
            "danger");

        if (!confirmed) return;

        var update = await _configManager.MutateServersAsync(currentServers =>
        {
            int updatedCount = 0;
            int totalCount = 0;
            foreach (ServerProfileDto server in currentServers)
            {
                if (!string.Equals(server.ConnectionType, connectionType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                totalCount++;
                if (!string.Equals(readMode(server), mode, StringComparison.Ordinal))
                {
                    writeMode(server, mode);
                    updatedCount++;
                }
            }

            return (UpdatedCount: updatedCount, TotalCount: totalCount);
        });
        await _configManager.MergeSettingAsync(settings => writeDefault(settings, mode));

        // The default mode is on disk now: the comparison must know it, or the panel kept
        // offering to save a value that was already saved.
        if (_savedSettings is not null)
        {
            writeDefault(_savedSettings, mode);
            IsDirty = PendingDiffersFromSaved(nameof(SshDefaultMode));
        }

        ServerInventoryChanged?.Invoke();
        FileLogger.Info(
            $"Applied {connectionType} mode '{mode}' to {update.UpdatedCount}/{update.TotalCount} saved sessions.");
    }

    /// <summary>
    /// Populates ViewModel properties from the loaded <see cref="AppSettings"/>.
    /// Does not mark the ViewModel as dirty.
    /// </summary>
    public void LoadFromSettings(AppSettings settings)
    {
        // A load is not an edit: nothing assigned below counts as one the comparison cannot see.
        _loadingPanel = true;
        try
        {
            // General. The language on screen is read before the box is reseeded, because reseeding
            // the box is itself capable of changing it.
            _originalLocale = _localizer.CurrentLocale;
            DefaultLocale = settings.DefaultLocale;
            DefaultTheme = settings.DefaultTheme;
            AccentTint = settings.AccentTint;
            _originalTheme = settings.DefaultTheme;
            _originalAccentTint = settings.AccentTint;
            MaxEmbeddedSessions = settings.MaxEmbeddedSessions;
            PreventSleepDuringSession = settings.PreventSleepDuringSession;
            CollapseTunnelsPanelByDefault = settings.CollapseTunnelsPanelByDefault;
            ExternalEditorPath = settings.ExternalEditorPath;
            DisabledToolPacks = settings.DisabledToolPacks?.ToArray() ?? [];
            LoadRecipesPackMarker(settings);
            RecipeProgramFolders = settings.RecipeProgramFolders?.ToArray() ?? [];

            // Updates
            UpdateCheckEnabled = settings.UpdateCheckEnabled;
            UpdateCheckIntervalHours = settings.UpdateCheckIntervalHours;
            UpdateSkippedVersion = settings.UpdateSkippedVersion;
            LegacyMigrationReofferAvailable =
                LegacyMigrationDecisionPolicy.HasDeclineMarker(settings);

            // UI state
            ShowToolsPanel = settings.ShowToolsPanel;

            // Advanced / File sharing
            FileShareEnableTftp = settings.FileShareEnableTftp;
            _savedFileShareEnableTftp = settings.FileShareEnableTftp;

            // Terminal
            TerminalFontFamily = settings.TerminalFontFamily;
            TerminalFontSize = settings.TerminalFontSize;
            TerminalScrollbackLines = settings.TerminalScrollbackLines;
            TerminalHighlightsEnabled = settings.TerminalHighlightsEnabled;
            TerminalAllowOsc52Clipboard = settings.TerminalAllowOsc52Clipboard;
            TerminalCopyOnSelect = settings.TerminalCopyOnSelect;
            TerminalHighlightRules.Clear();
            var rulesToLoad = TerminalHighlightRuleDefaults.ConfiguredOrDefault(
                settings.TerminalHighlightRules,
                settings.TerminalHighlightRulesEmptied);
            foreach (var rule in rulesToLoad)
            {
                if (rule is null) continue;
                TerminalHighlightRules.Add(new TerminalHighlightRuleDto
                {
                    Name = rule.Name,
                    Pattern = rule.Pattern,
                    Color = TerminalHighlightRuleDefaults.NormalizeColor(rule.Color),
                    Enabled = rule.Enabled
                });
            }
            HighlightRuleValidationError = string.Empty;
            TerminalColorScheme = settings.TerminalColorScheme;
            PowerShellExecutionPolicy = settings.PowerShellExecutionPolicy;

            // SSH & SFTP
            PlinkPath = settings.PlinkPath;
            PuttyPath = settings.PuttyPath ?? "";
            OpenSshPath = settings.OpenSshPath ?? "";
            SshDefaultMode = settings.SshDefaultMode;
            SshAgentPreference = settings.SshAgentPreference.ToString();
            SshCryptoPolicy = settings.SshCryptoPolicy.ToString();
            AntiIdleInterval = settings.AntiIdleIntervalSeconds;
            SshTmoutResetInterval = settings.SshTmoutResetIntervalSeconds;
            SshKeepAliveIntervalSeconds = settings.SshKeepAliveIntervalSeconds;
            SshHealthMonitorIntervalSeconds = settings.SshHealthMonitorIntervalSeconds;
            SshAgentLookupTimeoutMs = settings.SshAgentLookupTimeoutMs;
            SshConfirmAgentSigning = settings.SshConfirmAgentSigning;
            SshVerifyHostKeyDnsSshfp = settings.SshVerifyHostKeyDnsSshfp;
            SyncKnownHostsAtStartup = settings.SyncKnownHostsAtStartup;
            SshAutoReconnect = settings.SshAutoReconnect;
            SshAutoReconnectAttempts = settings.SshAutoReconnectAttempts;
            TunnelAutoReconnectMaxAttempts = settings.TunnelAutoReconnectMaxAttempts;
            SftpBrowserEnabled = settings.SftpBrowserEnabled;
            SftpAutoOpenOnSsh = settings.SftpAutoOpenOnSsh;
            SftpCompanionWidthPercent = settings.SftpCompanionWidthPercent;
            SftpFollowSshDirectory = settings.SftpFollowSshDirectory;
            SftpSudoFallback = settings.SftpSudoFallback.ToString();
            X11ServerPath = settings.X11ServerPath ?? "";
            X11AutoStart = settings.X11AutoStart;
            SysinternalsPath = settings.SysinternalsPath ?? "";
            NirSoftPath = settings.NirSoftPath ?? "";
            NanaRunPath = settings.NanaRunPath ?? "";
            CitrixSelfServicePath = settings.CitrixSelfServicePath ?? "";
            CitrixCacheDirectory = settings.CitrixCacheDirectory ?? "";
            CitrixCacheStorePrefix = settings.CitrixCacheStorePrefix ?? "";

            // Command Library Git Sync
            CmdLibGitSyncEnabled = settings.CmdLibGitSyncEnabled;
            CmdLibGitSyncUrl = settings.CmdLibGitSyncUrl ?? "";
            CmdLibGitSyncBranch = settings.CmdLibGitSyncBranch;
            CmdLibGitSyncAuthorName = settings.CmdLibGitSyncAuthorName;
            CmdLibGitSyncAuthorEmail = settings.CmdLibGitSyncAuthorEmail;
            CmdLibGitSyncOnStartup = settings.CmdLibGitSyncOnStartup;
            CmdLibGitSyncAutoPush = settings.CmdLibGitSyncAutoPush;

            // Session Health Monitor
            SessionHealthProbesEnabled = settings.SessionHealthProbesEnabled;
            SessionHealthCheckIntervalSeconds = settings.SessionHealthCheckIntervalSeconds;
            SessionHealthProbeTimeoutMs = settings.SessionHealthProbeTimeoutMs;
            SessionHealthMaxConcurrent = settings.SessionHealthMaxConcurrent;

            // RDP defaults
            DefaultResolutionWidth = settings.DefaultResolutionWidth;
            DefaultResolutionHeight = settings.DefaultResolutionHeight;
            RdpDefaultMode = settings.RdpDefaultMode;
            RdpDefaultNla = settings.RdpDefaultNla;
            RdpDefaultStrictServerAuthentication = settings.RdpDefaultStrictServerAuthentication;
            RdpDefaultColorDepth = settings.RdpDefaultColorDepth;
            RdpDefaultDynamicResolution = settings.RdpDefaultDynamicResolution;
            RdpDefaultMultiMonitor = settings.RdpDefaultMultiMonitor;
            RdpDefaultRedirectClipboard = settings.RdpDefaultRedirectClipboard;
            RdpDefaultRedirectDrives = settings.RdpDefaultRedirectDrives;
            RdpDefaultRedirectPrinters = settings.RdpDefaultRedirectPrinters;
            RdpDefaultRedirectComPorts = settings.RdpDefaultRedirectComPorts;
            RdpDefaultRedirectSmartCards = settings.RdpDefaultRedirectSmartCards;
            RdpDefaultRedirectWebcam = settings.RdpDefaultRedirectWebcam;
            RdpDefaultRedirectUsb = settings.RdpDefaultRedirectUsb;
            RdpDefaultAudioCapture = settings.RdpDefaultAudioCapture;
            RdpDefaultAutoReconnect = settings.RdpDefaultAutoReconnect;
            RdpDefaultBitmapCaching = settings.RdpDefaultBitmapCaching;
            RdpDefaultCompression = settings.RdpDefaultCompression;
            RdpDefaultHardwareAcceleration = settings.RdpDefaultHardwareAcceleration;
            RdpDefaultAudioMode = settings.RdpDefaultAudioMode;
            RdpResolutionPresets = settings.RdpResolutionPresets ?? [];
            RdpDialogAdvancedDefault = settings.RdpDialogAdvancedDefault;

            // Security
            UseExternalCredentialProvider = settings.UseExternalCredentialProvider;
            CredentialProviderType = settings.CredentialProviderType;
            CredentialProviderCommand = settings.CredentialProviderCommand ?? "";
            CredentialProviderDatabase = settings.CredentialProviderDatabase ?? "";
            CredentialProviderKeyFile = settings.CredentialProviderKeyFile ?? "";
            CredentialProviderUsernameCommand = settings.CredentialProviderUsernameCommand ?? "";
            CredentialProviderFirstLineOnly = settings.CredentialProviderFirstLineOnly;
            _unlockSecretCiphertext = settings.CredentialProviderUnlockSecretEncrypted;
            if (string.IsNullOrEmpty(_unlockSecretCiphertext))
            {
                CredentialProviderUnlockSecret = "";
                _unlockSecretWithheld = false;
            }
            else
            {
                try
                {
                    string? unlockSecret = CredentialProtector.Unprotect(_unlockSecretCiphertext);
                    CredentialProviderUnlockSecret = unlockSecret ?? "";
                    _unlockSecretWithheld = unlockSecret is null;
                }
                catch (Exception ex) when (ex is VaultLockedException
                    or System.Security.Cryptography.CryptographicException)
                {
                    CredentialProviderUnlockSecret = "";
                    _unlockSecretWithheld = true;
                }
            }
            CredentialProviderTimeoutMs = settings.CredentialProviderTimeoutMs;
            VaultHelloMaxDaysBeforeMasterPassword = settings.VaultHelloMaxDaysBeforeMasterPassword;
            RequireCredentialGuard = settings.RequireCredentialGuard;
            RequireWindowsHelloOnConnect = settings.RequireWindowsHelloOnConnect;
            WindowsHelloGraceMinutes = settings.WindowsHelloGraceMinutes;
            AutoLockIdleMinutes = settings.AutoLockIdleMinutes;
            DisconnectOnLock = settings.DisconnectOnLock;
            IsPinConfigured = !string.IsNullOrEmpty(settings.PinHash) && !string.IsNullOrEmpty(settings.PinSalt);
            IsVaultEnabled = settings.VaultEnabled;
            IsVaultHelloEnrolled = settings.VaultHelloEnrolled;
            IsVaultHelloAvailable = false;
            RefreshVaultHelloUiState();

            // Advanced / Logging
            EnableLogging = settings.EnableLogging;
            SessionLoggingEnabled = settings.SessionLoggingEnabled;
            _savedSessionLoggingEnabled = settings.SessionLoggingEnabled;
            SessionLogDirectory = settings.SessionLogDirectory;
            SessionLogRetentionDays = settings.SessionLogRetentionDays;
            TunnelEstablishmentDelayMs = settings.TunnelEstablishmentDelayMs;
            RdpConnectWatchdogTimeoutMs = settings.RdpConnectWatchdogTimeoutMs;
            ExternalToolTimeoutMs = settings.ExternalToolTimeoutMs;
            RdpResizeEnableDelayMs = settings.RdpResizeEnableDelayMs;
            RdpArtifactCleanupDelayMs = settings.RdpArtifactCleanupDelayMs;
            RdpCredentialAutofillTimeoutMs = settings.RdpCredentialAutofillTimeoutMs;
            RdpAutoReconnectMaxAttempts = settings.RdpAutoReconnectMaxAttempts;
            RdpKeepAliveIntervalMs = settings.RdpKeepAliveIntervalMs;
            RdpHostPoolCapacity = settings.RdpHostPoolCapacity;
            RdpHostPoolIdleExpiryMinutes = settings.RdpHostPoolIdleExpiryMinutes;

            UnsubscribeExternalToolTracking();

            ExternalTools = new ObservableCollection<ExternalToolItemViewModel>(
                (settings.ExternalTools ?? []).Where(t => t is not null).Select(t => new ExternalToolItemViewModel
                {
                    Name = t.Name,
                    ExecutablePath = t.ExecutablePath,
                    Arguments = t.Arguments,
                    WorkingDirectory = t.WorkingDirectory,
                    RunAsAdministrator = t.RunAsAdministrator,
                    RunHidden = t.RunHidden
                }));

            SubscribeExternalToolTracking();

            LoadMobaXtermUserVariables(settings);
            LoadSharedSessionSources(settings);

            Gateways = new ObservableCollection<GatewayItemViewModel>(
                settings.SshGateways.Select(g => new GatewayItemViewModel
                {
                    Id = g.Id,
                    Name = g.Name,
                    Host = g.Host,
                    Port = g.Port,
                    User = g.User,
                    HasKey = !string.IsNullOrEmpty(g.KeyPath),
                    HasPassword = !string.IsNullOrEmpty(g.SshPasswordEncrypted),
                    ParentGatewayId = g.ParentGatewayId
                }));

            // Seed working buffers from loaded settings
            _pendingGateways = settings.SshGateways.Select(CloneGateway).ToList();
            _deletedGatewayIds.Clear();
            _editedGatewayIds.Clear();

            SyncNumericTexts();

            TrustedHostKeys.Refresh();

            // The RDP list reads the server inventory from disk, so its refresh is asynchronous
            // while this reload is not. Started through its command rather than awaited: the
            // command owns the failure, and the panel is not on screen when settings load.
            TrustedRdpCertificates.RefreshCommand.Execute(null);
            TrustedWebCertificates?.RefreshCommand.Execute(null);
            TrustedFtpsCertificates?.RefreshCommand.Execute(null);
        }
        finally
        {
            // Even when a load throws part way: a flag left set made every later edit the
            // comparison cannot see go unnoticed, so typing an unlock secret never enabled Save.
            _loadingPanel = false;
        }

        IsDirty = false;
        ClearExternalToolsValidationError();
        ReloadSavedSettings();
        SettingsLoaded?.Invoke();

        GitAuthorPrefill = PrefillGitAuthorAsync();
    }

    /// <summary>
    /// The prefill started by the last <see cref="LoadFromSettings"/>, for a caller that has to
    /// wait for it. Completed when there was nothing to do.
    /// </summary>
    internal Task GitAuthorPrefill { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Fills the Git sync author fields from <c>git config --global</c> while they still hold
    /// the shipped placeholders, so the sync's commits carry a person rather than
    /// "Heimdall User".
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each field is filled only if it still holds its placeholder when the answer arrives, so
    /// a value the operator typed meanwhile is never overwritten.
    /// </para>
    /// <para>
    /// The filled values are part of the loaded state, not an edit: they join the baseline the
    /// panel compares against, so opening the panel leaves it clean and closing it asks
    /// nothing. They reach the disk with the next save, like any other field.
    /// </para>
    /// </remarks>
    private async Task PrefillGitAuthorAsync()
    {
        if (_gitIdentityReader is null || !IsGitAuthorPlaceholder())
        {
            return;
        }

        GitIdentity? identity;
        try
        {
            identity = await (_gitIdentity ??= _gitIdentityReader.ReadGlobalIdentityAsync());

            // The baseline read the load started has to be in place before the prefill joins
            // it, or that read would land afterwards and put the placeholders back.
            await _savedSettingsLoad;
        }
        catch (Exception ex)
        {
            FileLogger.Warn("[Settings] Git identity prefill failed", ex);
            return;
        }

        if (identity is null)
        {
            return;
        }

        var name = !string.IsNullOrWhiteSpace(identity.Name)
            && string.Equals(CmdLibGitSyncAuthorName, AppSettings.DefaultCmdLibGitSyncAuthorName, StringComparison.Ordinal)
            ? identity.Name
            : null;
        var email = !string.IsNullOrWhiteSpace(identity.Email)
            && string.Equals(CmdLibGitSyncAuthorEmail, AppSettings.DefaultCmdLibGitSyncAuthorEmail, StringComparison.Ordinal)
            ? identity.Email
            : null;
        if (name is null && email is null)
        {
            return;
        }

        if (_savedSettings is not null)
        {
            // A copy: the snapshot may be the configuration manager's own instance.
            var baseline = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_savedSettings))!;
            baseline.CmdLibGitSyncAuthorName = name ?? baseline.CmdLibGitSyncAuthorName;
            baseline.CmdLibGitSyncAuthorEmail = email ?? baseline.CmdLibGitSyncAuthorEmail;
            _savedSettings = baseline;
        }

        _loadingPanel = true;
        try
        {
            CmdLibGitSyncAuthorName = name ?? CmdLibGitSyncAuthorName;
            CmdLibGitSyncAuthorEmail = email ?? CmdLibGitSyncAuthorEmail;
        }
        finally
        {
            _loadingPanel = false;
        }
    }

    private bool IsGitAuthorPlaceholder() =>
        string.Equals(CmdLibGitSyncAuthorName, AppSettings.DefaultCmdLibGitSyncAuthorName, StringComparison.Ordinal)
        || string.Equals(CmdLibGitSyncAuthorEmail, AppSettings.DefaultCmdLibGitSyncAuthorEmail, StringComparison.Ordinal);

    /// <summary>
    /// Seeds the text of every number field from the number that field edits.
    /// </summary>
    /// <remarks>
    /// There is no handler going the other way. Rewriting a box from its number on every change
    /// would move the caret while the user is still typing, so the text follows the number only
    /// where the number is assigned from outside the fields: the load, which the factory reset
    /// routes through, and the constructor.
    /// </remarks>
    private void SyncNumericTexts()
    {
        MaxEmbeddedSessionsText = MaxEmbeddedSessions.ToString(CultureInfo.InvariantCulture);
        UpdateCheckIntervalHoursText = UpdateCheckIntervalHours.ToString(CultureInfo.InvariantCulture);
        TerminalFontSizeText = TerminalFontSize.ToString(CultureInfo.InvariantCulture);
        TerminalScrollbackLinesText = TerminalScrollbackLines.ToString(CultureInfo.InvariantCulture);
        AntiIdleIntervalText = AntiIdleInterval.ToString(CultureInfo.InvariantCulture);
        SshTmoutResetIntervalText = SshTmoutResetInterval.ToString(CultureInfo.InvariantCulture);
        SshAutoReconnectAttemptsText = SshAutoReconnectAttempts.ToString(CultureInfo.InvariantCulture);
        TunnelAutoReconnectMaxAttemptsText = TunnelAutoReconnectMaxAttempts.ToString(CultureInfo.InvariantCulture);
        SshKeepAliveIntervalSecondsText = SshKeepAliveIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        SshHealthMonitorIntervalSecondsText = SshHealthMonitorIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        SshAgentLookupTimeoutMsText = SshAgentLookupTimeoutMs.ToString(CultureInfo.InvariantCulture);
        SftpCompanionWidthPercentText = SftpCompanionWidthPercent.ToString(CultureInfo.InvariantCulture);
        CredentialProviderTimeoutMsText = CredentialProviderTimeoutMs.ToString(CultureInfo.InvariantCulture);
        VaultHelloMaxDaysBeforeMasterPasswordText = VaultHelloMaxDaysBeforeMasterPassword.ToString(CultureInfo.InvariantCulture);
        TunnelEstablishmentDelayMsText = TunnelEstablishmentDelayMs.ToString(CultureInfo.InvariantCulture);
        RdpConnectWatchdogTimeoutMsText = RdpConnectWatchdogTimeoutMs.ToString(CultureInfo.InvariantCulture);
        ExternalToolTimeoutMsText = ExternalToolTimeoutMs.ToString(CultureInfo.InvariantCulture);
        RdpResizeEnableDelayMsText = RdpResizeEnableDelayMs.ToString(CultureInfo.InvariantCulture);
        RdpArtifactCleanupDelayMsText = RdpArtifactCleanupDelayMs.ToString(CultureInfo.InvariantCulture);
        RdpCredentialAutofillTimeoutMsText = RdpCredentialAutofillTimeoutMs.ToString(CultureInfo.InvariantCulture);
        RdpAutoReconnectMaxAttemptsText = RdpAutoReconnectMaxAttempts.ToString(CultureInfo.InvariantCulture);
        RdpKeepAliveIntervalMsText = RdpKeepAliveIntervalMs.ToString(CultureInfo.InvariantCulture);
        RdpHostPoolCapacityText = RdpHostPoolCapacity.ToString(CultureInfo.InvariantCulture);
        RdpHostPoolIdleExpiryMinutesText = RdpHostPoolIdleExpiryMinutes.ToString(CultureInfo.InvariantCulture);
        SessionHealthCheckIntervalSecondsText = SessionHealthCheckIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        SessionLogRetentionDaysText = SessionLogRetentionDays.ToString(CultureInfo.InvariantCulture);
        SessionHealthProbeTimeoutMsText = SessionHealthProbeTimeoutMs.ToString(CultureInfo.InvariantCulture);
        SessionHealthMaxConcurrentText = SessionHealthMaxConcurrent.ToString(CultureInfo.InvariantCulture);
        DefaultResolutionWidthText = DefaultResolutionWidth.ToString(CultureInfo.InvariantCulture);
        DefaultResolutionHeightText = DefaultResolutionHeight.ToString(CultureInfo.InvariantCulture);
        WindowsHelloGraceMinutesText = WindowsHelloGraceMinutes.ToString(CultureInfo.InvariantCulture);
        AutoLockIdleMinutesText = AutoLockIdleMinutes.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A short confirmation after a successful Save, announced through a live region; empty
    /// otherwise, and cleared by the next edit.
    /// </summary>
    /// <remarks>
    /// Save used to answer with nothing but a button going grey, which a screen reader does not
    /// report and a sighted user can miss.
    /// </remarks>
    [ObservableProperty]
    private string _saveStatusText = string.Empty;

    partial void OnIsDirtyChanged(bool value)
    {
        if (value)
        {
            SaveStatusText = string.Empty;
        }
    }

    /// <summary>
    /// Save is offered only when there is something to save. It was always enabled, so pressing it
    /// on a clean panel looked like it did something, and nothing distinguished a panel with edits
    /// pending from one without. Ctrl+S goes through the same gate.
    /// </summary>
    private bool CanSave() => IsDirty;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        // Turning on a share that answers anyone on the network without a password, or a
        // transcript that keeps what is typed into every session, is asked about once, here. Only
        // the explicit Save asks: the leave-tab and close paths have just put a Save / Discard /
        // Cancel question in front of the user, and the close path runs inside a Closing handler,
        // where a second modal is a shape this repository avoids.
        if (FileShareEnableTftp && !_savedFileShareEnableTftp
            && !await _dialogService.ShowConfirmAsync(
                _localizer["SettingsTftpEnableConfirmTitle"],
                _localizer["SettingsTftpEnableConfirmBody"],
                "warning"))
        {
            return;
        }

        if (SessionLoggingEnabled && !_savedSessionLoggingEnabled
            && !await _dialogService.ShowConfirmAsync(
                _localizer["SettingsSessionLoggingEnableConfirmTitle"],
                _localizer["SettingsSessionLoggingEnableConfirmBody"],
                "warning"))
        {
            return;
        }

        if (await TrySaveAsync(cancellationToken))
        {
            SaveStatusText = _localizer["SettingsSavedAnnouncement"];
            return;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // Pressing Save and getting nothing back is the worst of the outcomes:
        // a validation failure at least raises a tab badge, while a persistence
        // failure was written to the log and nowhere else.
        _dialogService.ShowWarning(
            _localizer["SettingsCloseSaveFailedTitle"],
            _localizer["SettingsCloseSaveFailedMessage"]);
    }

    /// <summary>
    /// Validates and persists the current settings.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> only after persistence completes and the view model
    /// is no longer dirty; otherwise <see langword="false"/>.
    /// </returns>
    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken = default)
    {
        _suppressValidationSummaryRefresh = true;
        try
        {
            ValidateAllProperties();
        }
        finally
        {
            _suppressValidationSummaryRefresh = false;
        }

        // Dropped before the tools are measured again, so a fixed tool stops being reported.
        _externalToolsValidationError = null;
        _mobaXtermVariablesValidationError = null;
        _sharedSessionSourcesValidationError = null;
        RefreshValidationSummary();

        if (HasErrors)
        {
            if (FirstInvalidFieldProperty() is { } firstInvalid)
            {
                InvalidFieldFocusRequested?.Invoke(firstInvalid);
            }

            return false;
        }

        // Validate external tools before persisting
        string? extToolError = ValidateExternalTools();
        if (extToolError is not null)
        {
            _externalToolsValidationError = extToolError;
            RefreshValidationSummary();
            return false;
        }

        string? mobaXtermVariablesError = ValidateMobaXtermVariables();
        if (mobaXtermVariablesError is not null)
        {
            _mobaXtermVariablesValidationError = mobaXtermVariablesError;
            RefreshValidationSummary();
            return false;
        }

        string? sharedSourcesError = ValidateSharedSessionSources();
        if (sharedSourcesError is not null)
        {
            _sharedSessionSourcesValidationError = sharedSourcesError;
            RefreshValidationSummary();
            return false;
        }

        try
        {
            await PersistValidatedSettingsAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            FileLogger.Error("Settings save failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Writes every value this panel edits into <paramref name="settings"/>, and nothing else.
    /// </summary>
    /// <remarks>
    /// Save runs it inside the merge; the settings import runs it to build what the panel holds
    /// before an imported file is laid over it.
    /// </remarks>
    private void WritePanelInto(AppSettings settings)
    {
        SshAgentPreferenceEnum parsedSshAgentPreference = Enum.TryParse<SshAgentPreferenceEnum>(
                SshAgentPreference,
                ignoreCase: false,
                out SshAgentPreferenceEnum sshAgentPreference)
                ? sshAgentPreference
                : SshAgentPreferenceEnum.AutoOpenSshFirst;
        Heimdall.Core.Ssh.SshCryptoPolicy parsedSshCryptoPolicy = Enum.TryParse<Heimdall.Core.Ssh.SshCryptoPolicy>(
                SshCryptoPolicy,
                ignoreCase: false,
                out Heimdall.Core.Ssh.SshCryptoPolicy sshCryptoPolicy)
                ? sshCryptoPolicy
                : Heimdall.Core.Ssh.SshCryptoPolicy.Standard;
        List<ExternalToolDefinition> externalTools = ExternalTools.Select(tool => new ExternalToolDefinition
        {
            Name = tool.Name.Trim(),
            ExecutablePath = tool.ExecutablePath.Trim(),
            Arguments = tool.Arguments,
            WorkingDirectory = tool.WorkingDirectory,
            RunAsAdministrator = tool.RunAsAdministrator,
            RunHidden = tool.RunHidden
        }).ToList();

        // General
        settings.DefaultLocale = DefaultLocale;
        settings.DefaultTheme = DefaultTheme;
        settings.AccentTint = AccentTint;
        settings.MaxEmbeddedSessions = MaxEmbeddedSessions;
        settings.PreventSleepDuringSession = PreventSleepDuringSession;
        settings.CollapseTunnelsPanelByDefault = CollapseTunnelsPanelByDefault;
        settings.ExternalEditorPath = ExternalEditorPath;
        settings.DisabledToolPacks = [.. DisabledToolPacks];
        if (_recipesPackMigrated)
        {
            ToolPackMigration.RecordRecipesPackChoice(settings);
        }

        settings.RecipeProgramFolders = [.. RecipeProgramFolders];
        settings.UpdateCheckEnabled = UpdateCheckEnabled;
        settings.UpdateCheckIntervalHours = UpdateCheckIntervalHours;

        // Terminal
        settings.TerminalFontFamily = TerminalFontFamily;
        settings.TerminalFontSize = TerminalFontSize;
        settings.TerminalScrollbackLines = TerminalScrollbackLines;
        settings.TerminalHighlightsEnabled = TerminalHighlightsEnabled;
        settings.TerminalAllowOsc52Clipboard = TerminalAllowOsc52Clipboard;
        settings.TerminalCopyOnSelect = TerminalCopyOnSelect;
        settings.TerminalHighlightRules = TerminalHighlightRules
            .Select(static rule => new TerminalHighlightRuleDto
            {
                Name = rule.Name,
                Pattern = rule.Pattern,
                Color = TerminalHighlightRuleDefaults.NormalizeColor(rule.Color),
                Enabled = rule.Enabled
            })
            .ToList();
        settings.TerminalHighlightRulesEmptied = settings.TerminalHighlightRules.Count == 0;
        settings.TerminalColorScheme = TerminalColorScheme;
        settings.PowerShellExecutionPolicy = PowerShellExecutionPolicy;

        // SSH & SFTP
        settings.PlinkPath = PlinkPath;
        settings.PuttyPath = string.IsNullOrWhiteSpace(PuttyPath) ? null : PuttyPath;
        settings.OpenSshPath = OpenSshPath?.Trim() ?? string.Empty;
        settings.SshDefaultMode = SshDefaultMode;
        settings.SshAgentPreference = parsedSshAgentPreference;
        settings.SshCryptoPolicy = parsedSshCryptoPolicy;
        settings.AntiIdleIntervalSeconds = AntiIdleInterval;
        settings.SshTmoutResetIntervalSeconds = SshTmoutResetInterval;
        settings.SshKeepAliveIntervalSeconds = SshKeepAliveIntervalSeconds;
        settings.SshHealthMonitorIntervalSeconds = SshHealthMonitorIntervalSeconds;
        settings.SshAgentLookupTimeoutMs = SshAgentLookupTimeoutMs;
        settings.SshConfirmAgentSigning = SshConfirmAgentSigning;
        settings.SshVerifyHostKeyDnsSshfp = SshVerifyHostKeyDnsSshfp;
        settings.SyncKnownHostsAtStartup = SyncKnownHostsAtStartup;
        settings.SshAutoReconnect = SshAutoReconnect;
        settings.SshAutoReconnectAttempts = SshAutoReconnectAttempts;
        settings.TunnelAutoReconnectMaxAttempts = TunnelAutoReconnectMaxAttempts;
        settings.SftpBrowserEnabled = SftpBrowserEnabled;
        settings.SftpAutoOpenOnSsh = SftpAutoOpenOnSsh;
        settings.SftpCompanionWidthPercent = SftpCompanionWidthPercent;
        settings.SftpFollowSshDirectory = SftpFollowSshDirectory;
        settings.SftpSudoFallback = ParseSftpSudoFallback(SftpSudoFallback);
        settings.X11ServerPath = string.IsNullOrWhiteSpace(X11ServerPath) ? null : X11ServerPath;
        settings.X11AutoStart = X11AutoStart;
        settings.SysinternalsPath = string.IsNullOrWhiteSpace(SysinternalsPath) ? null : SysinternalsPath;
        settings.NirSoftPath = string.IsNullOrWhiteSpace(NirSoftPath) ? null : NirSoftPath;
        settings.NanaRunPath = string.IsNullOrWhiteSpace(NanaRunPath) ? null : NanaRunPath;
        settings.CitrixSelfServicePath = string.IsNullOrWhiteSpace(CitrixSelfServicePath) ? null : CitrixSelfServicePath;
        settings.CitrixCacheDirectory = string.IsNullOrWhiteSpace(CitrixCacheDirectory) ? null : CitrixCacheDirectory;
        settings.CitrixCacheStorePrefix = CitrixCacheScanner.NormalizeStorePrefix(CitrixCacheStorePrefix);

        // Command Library Git Sync
        settings.CmdLibGitSyncEnabled = CmdLibGitSyncEnabled;
        // Saved as the connection test sends them: a pasted space is invisible and fails every sync.
        settings.CmdLibGitSyncUrl = string.IsNullOrWhiteSpace(CmdLibGitSyncUrl) ? null : CmdLibGitSyncUrl.Trim();
        settings.CmdLibGitSyncBranch = string.IsNullOrWhiteSpace(CmdLibGitSyncBranch)
            ? AppSettings.DefaultCmdLibGitSyncBranch
            : CmdLibGitSyncBranch.Trim();
        settings.CmdLibGitSyncAuthorName = CmdLibGitSyncAuthorName;
        settings.CmdLibGitSyncAuthorEmail = CmdLibGitSyncAuthorEmail;
        settings.CmdLibGitSyncOnStartup = CmdLibGitSyncOnStartup;
        settings.CmdLibGitSyncAutoPush = CmdLibGitSyncAutoPush;

        // Session Health Monitor
        settings.SessionHealthProbesEnabled = SessionHealthProbesEnabled;
        settings.SessionHealthCheckIntervalSeconds = SessionHealthCheckIntervalSeconds;
        settings.SessionHealthProbeTimeoutMs = SessionHealthProbeTimeoutMs;
        settings.SessionHealthMaxConcurrent = SessionHealthMaxConcurrent;

        // RDP defaults
        settings.DefaultResolutionWidth = DefaultResolutionWidth;
        settings.DefaultResolutionHeight = DefaultResolutionHeight;
        settings.RdpDefaultMode = RdpDefaultMode;
        settings.RdpDefaultNla = RdpDefaultNla;
        settings.RdpDefaultStrictServerAuthentication = RdpDefaultStrictServerAuthentication;
        settings.RdpDefaultColorDepth = RdpDefaultColorDepth;
        settings.RdpDefaultDynamicResolution = RdpDefaultDynamicResolution;
        settings.RdpDefaultMultiMonitor = RdpDefaultMultiMonitor;
        settings.RdpDefaultRedirectClipboard = RdpDefaultRedirectClipboard;
        settings.RdpDefaultRedirectDrives = RdpDefaultRedirectDrives;
        settings.RdpDefaultRedirectPrinters = RdpDefaultRedirectPrinters;
        settings.RdpDefaultRedirectComPorts = RdpDefaultRedirectComPorts;
        settings.RdpDefaultRedirectSmartCards = RdpDefaultRedirectSmartCards;
        settings.RdpDefaultRedirectWebcam = RdpDefaultRedirectWebcam;
        settings.RdpDefaultRedirectUsb = RdpDefaultRedirectUsb;
        settings.RdpDefaultAudioCapture = RdpDefaultAudioCapture;
        settings.RdpDefaultAutoReconnect = RdpDefaultAutoReconnect;
        settings.RdpDefaultBitmapCaching = RdpDefaultBitmapCaching;
        settings.RdpDefaultCompression = RdpDefaultCompression;
        settings.RdpDefaultHardwareAcceleration = RdpDefaultHardwareAcceleration;
        settings.RdpDefaultAudioMode = RdpDefaultAudioMode;
        settings.RdpResolutionPresets = RdpResolutionPresets;
        settings.RdpDialogAdvancedDefault = RdpDialogAdvancedDefault;

        // Security
        settings.UseExternalCredentialProvider = UseExternalCredentialProvider;
        settings.CredentialProviderType = CredentialProviderType;
        settings.CredentialProviderCommand = CredentialProviderCommand;
        settings.CredentialProviderDatabase = CredentialProviderDatabase;
        settings.CredentialProviderKeyFile =
            string.IsNullOrWhiteSpace(CredentialProviderKeyFile)
                ? null
                : CredentialProviderKeyFile.Trim();
        settings.CredentialProviderUsernameCommand = CredentialProviderUsernameCommand;
        settings.CredentialProviderFirstLineOnly = CredentialProviderFirstLineOnly;
        // A withheld secret is not the panel's to write. The copy it loaded can be out of date:
        // turning the vault off removes an unreadable entry, and writing it back would leave a
        // secret nothing can open.
        if (!_unlockSecretWithheld)
        {
            settings.CredentialProviderUnlockSecretEncrypted =
                string.IsNullOrEmpty(CredentialProviderUnlockSecret)
                    ? null
                    : CredentialProtector.Protect(CredentialProviderUnlockSecret);
        }
        settings.CredentialProviderTimeoutMs = CredentialProviderTimeoutMs;
        settings.VaultHelloMaxDaysBeforeMasterPassword = VaultHelloMaxDaysBeforeMasterPassword;
        settings.RequireCredentialGuard = RequireCredentialGuard;
        settings.RequireWindowsHelloOnConnect = RequireWindowsHelloOnConnect;
        settings.WindowsHelloGraceMinutes = WindowsHelloGraceMinutes;
        settings.AutoLockIdleMinutes = AutoLockIdleMinutes;
        settings.DisconnectOnLock = DisconnectOnLock;

        // Advanced / Logging
        settings.EnableLogging = EnableLogging;
        settings.SessionLoggingEnabled = SessionLoggingEnabled;
        settings.SessionLogDirectory = SessionLogDirectory;
        settings.SessionLogRetentionDays = SessionLogRetentionDays;
        settings.TunnelEstablishmentDelayMs = TunnelEstablishmentDelayMs;
        settings.RdpConnectWatchdogTimeoutMs = RdpConnectWatchdogTimeoutMs;
        settings.ExternalToolTimeoutMs = ExternalToolTimeoutMs;
        settings.RdpResizeEnableDelayMs = RdpResizeEnableDelayMs;
        settings.RdpArtifactCleanupDelayMs = RdpArtifactCleanupDelayMs;
        settings.RdpCredentialAutofillTimeoutMs = RdpCredentialAutofillTimeoutMs;
        settings.RdpAutoReconnectMaxAttempts = RdpAutoReconnectMaxAttempts;
        settings.RdpKeepAliveIntervalMs = RdpKeepAliveIntervalMs;
        settings.RdpHostPoolCapacity = RdpHostPoolCapacity;
        settings.RdpHostPoolIdleExpiryMinutes = RdpHostPoolIdleExpiryMinutes;

        // UI state

        // Advanced / File sharing
        settings.FileShareEnableTftp = FileShareEnableTftp;
        settings.ExternalTools = externalTools;

        // Import
        settings.MobaXtermUserVariables = BuildMobaXtermUserVariables();
        settings.SharedSessionSources = BuildSharedSessionSources();
    }

    private async Task PersistValidatedSettingsAsync(CancellationToken cancellationToken)
    {
        List<SshGatewayDto> sshGateways = _pendingGateways.Select(CloneGateway).ToList();
        HashSet<string> deletedGatewayIds = new(_deletedGatewayIds, StringComparer.OrdinalIgnoreCase);
        HashSet<string> editedGatewayIds = new(_editedGatewayIds, StringComparer.OrdinalIgnoreCase);

        // Clear inventory references first. If the following settings commit is interrupted,
        // the gateway still exists and can be reassigned; the inverse order leaves dangling IDs.
        if (deletedGatewayIds.Count > 0)
        {
            await _configManager.MutateServersAsync(servers =>
            {
                int changedCount = 0;
                foreach (ServerProfileDto server in servers)
                {
                    if (server.SshGatewayId is not null && deletedGatewayIds.Contains(server.SshGatewayId))
                    {
                        server.SshGatewayId = null;
                        changedCount++;
                    }
                }

                return changedCount;
            });
        }

        AppSettings? written = null;
        IReadOnlyList<SshGatewayDto> parentChangesRefused = [];
        bool clearSharedApprovals = _clearSharedApprovalsOnSave;
        await _configManager.MergeSettingAsync((AppSettings settings) =>
        {
            // Not a panel value, so WritePanelInto never touches it: only the save that follows a
            // factory reset clears the approvals, and nothing else writes them from here.
            if (clearSharedApprovals)
            {
                settings.SharedPostConnectApprovals = new();
            }

            if (deletedGatewayIds.Count > 0)
            {
                foreach (GroupDefaultsDto defaults in settings.GroupDefaults.Values)
                {
                    if (defaults.SshGatewayId is not null &&
                        deletedGatewayIds.Contains(defaults.SshGatewayId))
                    {
                        defaults.SshGatewayId = null;
                    }
                }
            }

            WritePanelInto(settings);
            written = settings;

            // Flush buffered gateways. They RECONCILE against what was just read from disk
            // instead of replacing it: the buffer is a snapshot taken at LoadFromSettings,
            // nothing reseeds it afterwards, and assigning it wholesale erased every gateway
            // another surface had persisted meanwhile. Projects are not edited here any more
            // and are left as they are on disk.
            List<SshGatewayDto> persistedGateways = settings.SshGateways;
            settings.SshGateways = ReconcileGateways(
                persistedGateways,
                sshGateways,
                editedGatewayIds,
                deletedGatewayIds);

            // The parent pickers were safe against the panel's snapshot only. Checked again
            // against disk, a parent another window made unsafe meanwhile is put back.
            parentChangesRefused = GatewayParentEligibility.RevertIneligibleParentChanges(
                settings.SshGateways,
                persistedGateways,
                editedGatewayIds);
        });

        _deletedGatewayIds.Clear();
        _editedGatewayIds.Clear();
        if (clearSharedApprovals)
        {
            _clearSharedApprovalsOnSave = false;
        }

        if (parentChangesRefused.Count > 0 && written is not null)
        {
            // Nothing is marked edited any more, so this brings the rows put back in line
            // with what was written.
            AbsorbExternallyCreatedGateways(written);
            _dialogService.ShowWarning(
                _localizer["GatewayParentChangeRefusedTitle"],
                _localizer.Format(
                    "GatewayParentChangeRefusedMessage",
                    string.Join(", ", parentChangesRefused.Select(gateway => gateway.Name))));
        }

        _originalTheme = DefaultTheme;
        _originalAccentTint = AccentTint;
        bool tftpChanged = FileShareEnableTftp != _savedFileShareEnableTftp;
        _savedFileShareEnableTftp = FileShareEnableTftp;
        _savedSessionLoggingEnabled = SessionLoggingEnabled;
        if (written is not null)
        {
            _unlockSecretCiphertext = written.CredentialProviderUnlockSecretEncrypted;
        }

        CaptureSavedSettings(written);

        // The saved language is already on screen - it was applied when it was picked. What
        // saving adds is that it becomes the language a later discard has to come back to.
        // Silent, because this runs inside the window close guard as well, and a blocking
        // modal raised from a Closing handler is a shape this repository has been bitten by.
        await QueueLocaleApplyAsync(DefaultLocale, announceFailure: false);
        _originalLocale = _localizer.CurrentLocale;

        _hasEditsTheComparisonCannotSee = false;
        IsDirty = false;
        try
        {
            ConfigurationChanged?.Invoke();
            if (tftpChanged)
            {
                FileShareTftpSaved?.Invoke(FileShareEnableTftp);
            }
        }
        catch (Exception ex)
        {
            FileLogger.Error("Settings change notification failed", ex);
        }
    }

    private bool CanRevertChanges() => IsDirty;

    /// <summary>
    /// Abandons the pending edits and reloads the panel from the persisted settings.
    /// </summary>
    /// <remarks>
    /// Until this existed the only visible way out of an unwanted edit was Reset Defaults, which
    /// loads the factory values over all six tabs - a far larger act than the one being asked for.
    /// The confirmation is not ceremony: this button stands one place away from that one, and it
    /// is the only one of the two whose effect cannot be undone by declining to save.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanRevertChanges))]
    private async Task RevertChangesAsync()
    {
        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsRevertChangesConfirmTitle"],
            _localizer["SettingsRevertChangesConfirmBody"],
            "warning");

        if (!confirmed) return;

        await DiscardChangesAsync();
    }

    [RelayCommand]
    private async Task ResetToDefaultsAsync(CancellationToken cancellationToken)
    {
        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsResetDefaultsConfirmTitle"],
            _localizer["SettingsResetDefaultsConfirmBody"],
            "warning");

        if (!confirmed) return;

        // Gateways are inventory, not preferences. A gateway carries a stored password and
        // passphrase that the interface only ever reports as booleans, so wiping one destroys
        // a secret no user can read back, and the servers this reset leaves alone hold
        // references to it. Carry them across the reload, together with the deletions still
        // pending: LoadFromSettings clears that set, and losing it would orphan the references
        // that the save path cleans up. Projects are not written by Save, so the reset leaves
        // them on disk as they are.
        List<SshGatewayDto> keptGateways = _pendingGateways.Select(CloneGateway).ToList();
        List<string> keptDeletedGatewayIds = _deletedGatewayIds.ToList();
        List<string> keptEditedGatewayIds = _editedGatewayIds.ToList();

        // The language the user can still get back to. LoadFromSettings reseeds the restore
        // point from whatever is on screen, and by this point that may be a language the user
        // only previewed - so a reset between the preview and a discard would make the
        // abandoned language the one Discard returns to. This is the parked risk of applying
        // the locale live, arriving through the one path that reloads without leaving.
        string localeToReturnTo = _originalLocale;
        string themeToReturnTo = _originalTheme;
        string accentToReturnTo = _originalAccentTint;

        var defaults = await LoadFactoryDefaultsAsync(cancellationToken);
        defaults.SshGateways = keptGateways;

        // A pack the organization policy forbids is not the user's to change, so the reset leaves its
        // entry as it stands and lifting the policy gives the user's own choice back.
        defaults.DisabledToolPacks = [.. WithPolicyPacksKept(defaults.DisabledToolPacks)];
        defaults.SessionHealthProbesEnabled = ProbeChoiceKept(defaults.SessionHealthProbesEnabled);

        // The language and the theme are kept. A reset that switches the interface into English
        // under a user who reads French leaves them in front of a panel they cannot read, the one
        // place from which they would have to find their way back; the confirmation says so.
        defaults.DefaultLocale = DefaultLocale;
        defaults.DefaultTheme = DefaultTheme;
        defaults.AccentTint = AccentTint;

        // The PIN, the vault and the Windows Hello enrolment are state, not preferences: they are
        // written the moment they are set up and no reset puts them back. Loaded from the factory
        // file, the Security tab showed the vault disabled and hid its lock controls while the
        // vault stayed on, so they are carried across from what is on disk.
        AppSettings persisted = await _configManager.LoadSettingsAsync();
        defaults.PinHash = persisted.PinHash;
        defaults.PinSalt = persisted.PinSalt;
        defaults.VaultEnabled = persisted.VaultEnabled;
        defaults.VaultHelloEnrolled = persisted.VaultHelloEnrolled;

        // Kept for the same reason as the per-setting reset leaves them out: the external tools are
        // the user's own entries and the unlock secret is a secret, and the factory file would have
        // deleted both at the next Save without the confirmation saying so. The skipped update, the
        // migration decline and the sidebar choice are state no Save writes, so a factory value
        // here only hid what is still on disk.
        defaults.ExternalTools = persisted.ExternalTools;
        defaults.MobaXtermUserVariables = persisted.MobaXtermUserVariables;

        // The sources are the user's own entries too. The approvals given to shared post-connect
        // commands are trust, and a reset is how trust is withdrawn: they go at the next save.
        defaults.SharedSessionSources = persisted.SharedSessionSources;
        defaults.CredentialProviderUnlockSecretEncrypted = persisted.CredentialProviderUnlockSecretEncrypted;
        defaults.UpdateSkippedVersion = persisted.UpdateSkippedVersion;
        defaults.LegacyMigrationDeclinedOfferVersion = persisted.LegacyMigrationDeclinedOfferVersion;
        defaults.LegacyMigrationDeclinedSourceFingerprint = persisted.LegacyMigrationDeclinedSourceFingerprint;
        defaults.ShowToolsPanel = persisted.ShowToolsPanel;

        // What is on disk, not what the factory says: Save compares against these to decide
        // whether the TFTP share must be restarted and whether turning transcripts on is new.
        bool savedTftp = _savedFileShareEnableTftp;
        bool savedTranscripts = _savedSessionLoggingEnabled;

        LoadFromSettings(defaults);
        _clearSharedApprovalsOnSave = true;
        _originalLocale = localeToReturnTo;
        _originalTheme = themeToReturnTo;
        _originalAccentTint = accentToReturnTo;
        _savedFileShareEnableTftp = savedTftp;
        _savedSessionLoggingEnabled = savedTranscripts;
        await RefreshVaultStatusAsync();

        foreach (string gatewayId in keptDeletedGatewayIds)
        {
            _deletedGatewayIds.Add(gatewayId);
        }

        foreach (string gatewayId in keptEditedGatewayIds)
        {
            _editedGatewayIds.Add(gatewayId);
        }

        // A reload from anywhere but disk is an edit as a whole, including the parts the value
        // comparison cannot read (tools, unlock secret, gateway buffer). Plain IsDirty let the next
        // unrelated toggle recompute the flag to false and lose them.
        MarkEditTheComparisonCannotSee();
    }

    private bool CanReofferLegacyMigrationNextStartup() =>
        LegacyMigrationReofferAvailable;

    [RelayCommand(CanExecute = nameof(CanReofferLegacyMigrationNextStartup))]
    private async Task ReofferLegacyMigrationNextStartupAsync()
    {
        try
        {
            await LegacyMigrationDecisionPolicy.ClearDeclineAsync(_configManager);
        }
        catch (Exception ex)
        {
            FileLogger.Error("Failed to clear the declined legacy migration offer.", ex);
            _dialogService.ShowError(
                _localizer["SettingsSectionLegacyMigration"],
                _localizer["SettingsLegacyMigrationReofferFailed"]);
            return;
        }

        LegacyMigrationReofferAvailable = false;
        _dialogService.ShowInfo(
            _localizer["SettingsSectionLegacyMigration"],
            _localizer["SettingsLegacyMigrationReofferScheduled"]);
    }

    [RelayCommand]
    private async Task ResetRdpDefaultsAsync(CancellationToken cancellationToken)
    {
        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsResetRdpDefaultsConfirmTitle"],
            _localizer["SettingsResetRdpDefaultsConfirmBody"],
            "warning");

        if (!confirmed) return;

        var defaults = await LoadFactoryDefaultsAsync(cancellationToken);
        ApplyRdpDefaults(defaults);
        IsDirty = true;
    }

    /// <summary>Picks where a settings file is written; replaceable for tests.</summary>
    internal Func<string?>? SettingsExportPathProvider { get; set; }

    /// <summary>Picks the settings file to read; replaceable for tests.</summary>
    internal Func<string?>? SettingsImportPathProvider { get; set; }

    /// <summary>The user's profile folder, whose paths stay behind unless the user asks.</summary>
    internal string UserProfileFolder { get; set; } =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// Writes the saved preferences to a JSON file another Heimdall can import.
    /// </summary>
    /// <remarks>
    /// The saved values, not the pending ones: an export is a copy of the configuration, and
    /// exporting an edit the user may still discard would hand on a state that never existed.
    /// Secrets and machine-specific values are left out; see <see cref="SettingsTransfer"/>.
    /// </remarks>
    [RelayCommand]
    private async Task ExportSettingsAsync(CancellationToken cancellationToken)
    {
        string? path = SettingsExportPathProvider is not null
            ? SettingsExportPathProvider()
            : PickSettingsFile(save: true);
        if (path is null)
        {
            return;
        }

        try
        {
            AppSettings saved = await _configManager.LoadSettingsAsync();
            System.Text.Json.Nodes.JsonObject probe = SettingsTransfer.Export(saved, includeUserPaths: false, UserProfileFolder, out int heldBack);
            bool includeUserPaths = heldBack > 0
                && await _dialogService.ShowConfirmAsync(
                    _localizer["SettingsExportTitle"],
                    _localizer.Format("SettingsExportIncludeUserPaths", heldBack));
            System.Text.Json.Nodes.JsonObject document = includeUserPaths
                ? SettingsTransfer.Export(saved, includeUserPaths: true, UserProfileFolder, out _)
                : probe;

            await File.WriteAllTextAsync(
                path,
                document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false),
                cancellationToken);
            FileLogger.Info("Settings exported.");
            _dialogService.ShowInfo(_localizer["SettingsExportTitle"], _localizer["SettingsExportDone"]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            FileLogger.Error("Settings export failed", ex);
            _dialogService.ShowError(_localizer["SettingsExportTitle"], _localizer.Format("SettingsExportFailed", ex.Message));
        }
    }

    /// <summary>
    /// Reads a settings file into the panel as pending edits, after showing what it changes.
    /// </summary>
    /// <remarks>
    /// Nothing is written: the imported values go through the panel's own validation and are
    /// kept only when the user saves, so a file with an out-of-range number is reported like a
    /// typed one, and Discard undoes the whole import. The PIN, the vault and Windows Hello
    /// enrolment, the gateways and the restore points of the language and theme are held across
    /// the reload the way a factory reset holds them.
    /// </remarks>
    [RelayCommand]
    private async Task ImportSettingsAsync(CancellationToken cancellationToken)
    {
        string? path = SettingsImportPathProvider is not null
            ? SettingsImportPathProvider()
            : PickSettingsFile(save: false);
        if (path is null)
        {
            return;
        }

        AppSettings merged;
        IReadOnlyList<SettingsTransferChange> changed;
        try
        {
            string json = await File.ReadAllTextAsync(path, cancellationToken);
            AppSettings current = await _configManager.LoadSettingsAsync();
            WritePanelInto(current);
            (merged, changed) = SettingsTransfer.Import(
                current,
                System.Text.Json.Nodes.JsonNode.Parse(json),
                IsToolPackForbiddenByPolicy(Heimdall.Core.Models.ToolPack.Recipes));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn("Settings import refused", ex);
            _dialogService.ShowError(_localizer["SettingsImportTitle"], _localizer["SettingsImportInvalid"]);
            return;
        }

        changed = WithoutPinnedProbeChange(changed);
        if (changed.Count == 0)
        {
            _dialogService.ShowInfo(_localizer["SettingsImportTitle"], _localizer["SettingsImportNothingToChange"]);
            return;
        }

        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsImportTitle"],
            SettingsImportPreview.Compose(_localizer, changed));
        if (!confirmed)
        {
            return;
        }

        List<SshGatewayDto> keptGateways = _pendingGateways.Select(CloneGateway).ToList();
        List<string> keptDeletedGatewayIds = _deletedGatewayIds.ToList();
        List<string> keptEditedGatewayIds = _editedGatewayIds.ToList();
        string localeToReturnTo = _originalLocale;
        string themeToReturnTo = _originalTheme;
        string accentToReturnTo = _originalAccentTint;
        bool savedTftp = _savedFileShareEnableTftp;
        bool savedTranscripts = _savedSessionLoggingEnabled;
        merged.SshGateways = keptGateways;

        // A pack the organisation policy forbids is not the user's to change, so the file leaves
        // the user's own choice for it alone, the way the resets do.
        merged.DisabledToolPacks = [.. WithPolicyPacksKept(merged.DisabledToolPacks)];
        merged.SessionHealthProbesEnabled = ProbeChoiceKept(merged.SessionHealthProbesEnabled);

        LoadFromSettings(merged);
        _originalLocale = localeToReturnTo;
        _originalTheme = themeToReturnTo;
        _originalAccentTint = accentToReturnTo;
        _savedFileShareEnableTftp = savedTftp;
        _savedSessionLoggingEnabled = savedTranscripts;
        foreach (string gatewayId in keptDeletedGatewayIds)
        {
            _deletedGatewayIds.Add(gatewayId);
        }

        foreach (string gatewayId in keptEditedGatewayIds)
        {
            _editedGatewayIds.Add(gatewayId);
        }

        await RefreshVaultStatusAsync();
        MarkEditTheComparisonCannotSee();
        ValidateAllProperties();
        RefreshValidationSummary();
    }

    private string? PickSettingsFile(bool save)
    {
        Microsoft.Win32.FileDialog dialog = save
            ? new Microsoft.Win32.SaveFileDialog { FileName = SettingsExportDefaultFileName, DefaultExt = ".json" }
            : new Microsoft.Win32.OpenFileDialog();
        dialog.Title = _localizer[save ? "SettingsExportTitle" : "SettingsImportTitle"];
        dialog.Filter = _localizer["SettingsFileDialogFilter"];
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void ApplyRdpDefaults(AppSettings defaults)
    {
        DefaultResolutionWidth = defaults.DefaultResolutionWidth;
        DefaultResolutionHeight = defaults.DefaultResolutionHeight;
        RdpDefaultMode = defaults.RdpDefaultMode;
        RdpDefaultNla = defaults.RdpDefaultNla;
        RdpDefaultStrictServerAuthentication = defaults.RdpDefaultStrictServerAuthentication;
        RdpDefaultColorDepth = defaults.RdpDefaultColorDepth;
        RdpDefaultDynamicResolution = defaults.RdpDefaultDynamicResolution;
        RdpDefaultMultiMonitor = defaults.RdpDefaultMultiMonitor;
        RdpDefaultRedirectClipboard = defaults.RdpDefaultRedirectClipboard;
        RdpDefaultRedirectDrives = defaults.RdpDefaultRedirectDrives;
        RdpDefaultRedirectPrinters = defaults.RdpDefaultRedirectPrinters;
        RdpDefaultRedirectComPorts = defaults.RdpDefaultRedirectComPorts;
        RdpDefaultRedirectSmartCards = defaults.RdpDefaultRedirectSmartCards;
        RdpDefaultRedirectWebcam = defaults.RdpDefaultRedirectWebcam;
        RdpDefaultRedirectUsb = defaults.RdpDefaultRedirectUsb;
        RdpDefaultAudioCapture = defaults.RdpDefaultAudioCapture;
        RdpDefaultAutoReconnect = defaults.RdpDefaultAutoReconnect;
        RdpDefaultBitmapCaching = defaults.RdpDefaultBitmapCaching;
        RdpDefaultCompression = defaults.RdpDefaultCompression;
        RdpDefaultHardwareAcceleration = defaults.RdpDefaultHardwareAcceleration;
        RdpDefaultAudioMode = defaults.RdpDefaultAudioMode;
        RdpResizeEnableDelayMs = defaults.RdpResizeEnableDelayMs;
        RdpArtifactCleanupDelayMs = defaults.RdpArtifactCleanupDelayMs;
        RdpCredentialAutofillTimeoutMs = defaults.RdpCredentialAutofillTimeoutMs;
        RdpAutoReconnectMaxAttempts = defaults.RdpAutoReconnectMaxAttempts;
        RdpKeepAliveIntervalMs = defaults.RdpKeepAliveIntervalMs;
        RdpHostPoolCapacity = defaults.RdpHostPoolCapacity;
        RdpHostPoolIdleExpiryMinutes = defaults.RdpHostPoolIdleExpiryMinutes;
        RdpDialogAdvancedDefault = defaults.RdpDialogAdvancedDefault;
        RdpResolutionPresets = defaults.RdpResolutionPresets;

        // RdpConnectWatchdogTimeoutMs is deliberately not here: it is edited on Advanced >
        // Diagnostics, and this button promises to leave everything outside the RDP tab alone.

        // The factory reset routes through LoadFromSettings, which reseeds every box. This one does
        // not, and the boxes are bound to the text: without the line below they would go on showing
        // the values being reset away from, Save would write numbers the screen never displayed, and
        // the next keystroke in any of them would commit that stale text back over the default.
        SyncRdpDefaultNumericTexts();
    }

    /// <summary>Seeds the text of every number field <see cref="ApplyRdpDefaults"/> assigns.</summary>
    private void SyncRdpDefaultNumericTexts()
    {
        DefaultResolutionWidthText = DefaultResolutionWidth.ToString(CultureInfo.InvariantCulture);
        DefaultResolutionHeightText = DefaultResolutionHeight.ToString(CultureInfo.InvariantCulture);
        RdpResizeEnableDelayMsText = RdpResizeEnableDelayMs.ToString(CultureInfo.InvariantCulture);
        RdpArtifactCleanupDelayMsText = RdpArtifactCleanupDelayMs.ToString(CultureInfo.InvariantCulture);
        RdpCredentialAutofillTimeoutMsText = RdpCredentialAutofillTimeoutMs.ToString(CultureInfo.InvariantCulture);
        RdpAutoReconnectMaxAttemptsText = RdpAutoReconnectMaxAttempts.ToString(CultureInfo.InvariantCulture);
        RdpKeepAliveIntervalMsText = RdpKeepAliveIntervalMs.ToString(CultureInfo.InvariantCulture);
        RdpHostPoolCapacityText = RdpHostPoolCapacity.ToString(CultureInfo.InvariantCulture);
        RdpHostPoolIdleExpiryMinutesText = RdpHostPoolIdleExpiryMinutes.ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private async Task ExportConfigAsync(CancellationToken cancellationToken)
    {
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = _localizer["ExportDialogTitle"],
                Filter = _localizer["ExportDialogFilter"],
                DefaultExt = ".json",
                FileName = ServersExportDefaultFileName
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var servers = await _configManager.LoadServersAsync();
            var settings = await _configManager.LoadSettingsAsync();
            var exportDocument = BuildExportConfigDocument(servers, settings);
            var json = JsonSerializer.Serialize(exportDocument, ExportJsonOptions);
            await File.WriteAllTextAsync(dialog.FileName, json, new System.Text.UTF8Encoding(false), cancellationToken);

            var count = servers.Count;
            FileLogger.Info($"Exported {count} server(s) to {dialog.FileName}");
            string message = _localizer.FormatCount(count, "StatusExportSuccessOne", "StatusExportSuccess", count)
                + "\n\n" + _localizer["StatusExportCredentialsExcluded"];
            _dialogService.ShowInfo(
                _localizer["ExportDialogTitle"],
                message);
        }
        catch (Exception ex)
        {
            FileLogger.Error("Export failed", ex);
            _dialogService.ShowError(
                _localizer["ExportDialogTitle"],
                _localizer.Format("StatusExportFailed", ex.Message));
        }
    }

    internal static ProfileConfigDocument BuildExportConfigDocument(
        IReadOnlyList<ServerProfileDto> servers,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(settings);

        return new ProfileConfigDocument
        {
            SchemaVersion = ProfileConfigDocument.CurrentSchemaVersion,
            Servers = servers.ToList(),
            Gateways = settings.SshGateways.ToList()
        };
    }

    private static void RemoveJsonProperties(JsonTypeInfo typeInfo, IReadOnlyCollection<string> propertyNames)
    {
        for (int index = typeInfo.Properties.Count - 1; index >= 0; index--)
        {
            JsonPropertyInfo property = typeInfo.Properties[index];
            if (propertyNames.Contains(property.Name))
            {
                typeInfo.Properties.RemoveAt(index);
            }
        }
    }

    [RelayCommand]
    private async Task ImportConfigAsync(CancellationToken cancellationToken)
    {
        try
        {
            var filePath = PickImportFilePath();
            if (filePath is null)
            {
                return;
            }

            IsBusy = true;
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext is ".rdp" or ".json")
            {
                var importService = GetProfileImportService();
                var result = await importService.ImportFromPathAsync(filePath, cancellationToken);
                if (result.IsFailure)
                {
                    _dialogService.ShowError(
                        _localizer["ImportDialogTitle"],
                        result.ErrorMessage ?? _localizer["StatusImportFailed"]);
                    return;
                }

                if (result.HasChanges)
                {
                    ServerInventoryChanged?.Invoke();
                }

                return;
            }

            if (ext is not ".mxtsessions" and not ".ini" and not ".mobaconf" and not ".rdg" and not ".xml")
            {
                var importService = GetProfileImportService();
                var result = await importService.ImportFromPathAsync(filePath, cancellationToken);
                if (result.IsFailure)
                {
                    _dialogService.ShowError(
                        _localizer["ImportDialogTitle"],
                        result.ErrorMessage ?? _localizer["StatusImportFailed"]);
                    return;
                }

                if (result.HasChanges)
                {
                    ServerInventoryChanged?.Invoke();
                }

                return;
            }

            _mobaStoredCredentialCount = 0;
            _mobaGateways = [];
            _importKeepsSourceOrder = false;
            _importContainers = [];
            bool isMobaXterm = ext is ".mxtsessions" or ".ini" or ".mobaconf";
            string warningsOneKey = isMobaXterm ? "ImportMobaXtermIssuesOne" : "ImportMobaXtermWarningsOne";
            string warningsKey = isMobaXterm ? "ImportMobaXtermIssues" : "ImportMobaXtermWarnings";
            var (imported, importWarnings) = ext switch
            {
                ".mxtsessions" or ".ini" or ".mobaconf" => await ImportMobaXtermAsync(filePath, cancellationToken),
                ".rdg" => await ImportRdcManAsync(filePath, cancellationToken),
                ".xml" => await ImportXmlAsync(filePath, cancellationToken),
                _ => throw new InvalidOperationException($"Unsupported import extension reached legacy parser: {ext}")
            };

            if (imported.Count == 0 && _importContainers.Count == 0)
            {
                ShowImportWarningsOrNothingFound(importWarnings, warningsOneKey, warningsKey);
                return;
            }

            ImportedProfileSanitizationReport sanitization = ImportedProfileSanitizer.Sanitize(imported);
            IReadOnlyList<string> sanitizationWarnings = ImportSummaryText.SanitizationWarnings(_localizer, sanitization);
            if (sanitizationWarnings.Count > 0)
            {
                importWarnings ??= new List<string>();
                importWarnings.AddRange(sanitizationWarnings);
            }

            (List<ServerProfileDto> validImported, List<string> validationFailures) =
                ImportedProfileValidator.FilterValid(imported, ProfileImportService.SupportedConnectionTypes);
            imported = validImported;
            if (validationFailures.Count > 0)
            {
                importWarnings ??= new List<string>();
                importWarnings.AddRange(validationFailures);
            }

            // A file that holds no session can still hold folders to create. They are worked out
            // here, against what Heimdall has now, because the confirmation question counts them.
            List<string?> existingGroups = [];
            IReadOnlyList<string> pendingFolders = [];
            if (imported.Count == 0 && _importContainers.Count > 0)
            {
                List<ServerProfileDto> existingServers = await _configManager.LoadServersAsync();
                AppSettings existingSettings = await _configManager.LoadSettingsAsync();
                existingGroups = existingServers.Select(candidate => candidate.Group).ToList();
                pendingFolders = ImportSourceOrder.EmptyFoldersToCreate(
                    _importContainers,
                    ImportSourceOrder.FolderPathsOf(existingGroups.Concat(existingSettings.EmptyGroups)));
            }

            if (imported.Count == 0 && pendingFolders.Count == 0)
            {
                ShowImportWarningsOrNothingFound(importWarnings, warningsOneKey, warningsKey);
                return;
            }

            bool foldersOnly = imported.Count == 0;
            var confirmMessage = foldersOnly
                ? _localizer.FormatCount(
                    pendingFolders.Count,
                    "ConfirmImportEmptyFoldersMessageOne",
                    "ConfirmImportEmptyFoldersMessage",
                    pendingFolders.Count)
                : ext is ".mxtsessions" or ".ini" or ".mobaconf"
                ? _localizer.FormatCount(
                    imported.Count,
                    "ConfirmImportMobaXtermMessageOne",
                    "ConfirmImportMobaXtermMessage",
                    imported.Count)
                : _localizer.FormatCount(
                    imported.Count,
                    "ConfirmImportMessageOne",
                    "ConfirmImportMessage",
                    imported.Count);

            var confirmed = await _dialogService.ShowConfirmAsync(
                _localizer["ConfirmImportTitle"],
                confirmMessage);

            if (!confirmed)
            {
                if (foldersOnly && importWarnings is { Count: > 0 })
                {
                    // The sessions of the file were all refused: say why, since the user is
                    // about to leave without importing anything.
                    ShowImportWarningsOrNothingFound(importWarnings, warningsOneKey, warningsKey);
                }

                return;
            }

            if (_mobaGateways.Count > 0)
            {
                await PersistImportedGatewaysAsync(imported, _mobaGateways);
            }

            bool keepSourceOrder = _importKeepsSourceOrder;
            List<string?> groupsBefore = existingGroups;
            List<ServerProfileDto> added = [];
            (int NewCount, int UpdatedCount) importResult = foldersOnly
                ? (0, 0)
                : await _configManager.MutateServersAsync(existing =>
            {
                added.Clear();
                groupsBefore = keepSourceOrder ? existing.Select(candidate => candidate.Group).ToList() : [];
                foreach (ServerProfileDto server in imported)
                {
                    if (SharedSessionIds.IsShared(server.Id))
                    {
                        FileLogger.Warn(SharedSessionIds.DescribeRemint(server.Id));
                        server.Id = string.Empty;
                    }

                    if (string.IsNullOrEmpty(server.Id))
                    {
                        server.Id = Guid.NewGuid().ToString();
                    }
                }

                // Safe for .rdg and .xml too: those importers mint a fresh GUID per row, so every row appends.
                MobaXtermImportMergeResult mergeResult = MobaXtermImportMerger.Merge(existing, imported);
                added.AddRange(mergeResult.Added);
                int newCount = mergeResult.Added.Count;
                int updatedCount = mergeResult.Updated;

                if (keepSourceOrder)
                {
                    // Excluding the added rows by reference is sound because the mRemoteNG parser
                    // mints a fresh id per row, so MobaXtermImportMerger.Merge never matches existing
                    // profiles for it. For a format whose ids can match, an updated row stays
                    // existing, and a duplicate id inside the file would leave an orphan in "added".
                    ImportSourceOrder.ArrangeSessions(existing, added);
                }

                return (NewCount: newCount, UpdatedCount: updatedCount);
            });

            int createdFolders = 0;
            if (keepSourceOrder)
            {
                // With sessions, the folders are a refinement of an import that is already saved:
                // a failure only leaves them out. Without any, the folders are the whole import.
                createdFolders = await PersistImportedFoldersAsync(
                    groupsBefore,
                    added.Select(server => server.Group).ToList(),
                    _importContainers,
                    failureIsFatal: foldersOnly) ?? 0;
            }

            if (foldersOnly && createdFolders == 0)
            {
                ShowImportWarningsOrNothingFound(importWarnings, warningsOneKey, warningsKey);
                return;
            }

            int totalImported = importResult.NewCount + importResult.UpdatedCount;
            FileLogger.Info(
                $"Imported {totalImported} server(s) and {createdFolders} empty folder(s) from {filePath} "
                + $"({importResult.NewCount} new, {importResult.UpdatedCount} updated)");

            var statusMessage = foldersOnly
                ? string.Empty
                : _localizer.Format(
                    "StatusImportBreakdown",
                    totalImported,
                    importResult.NewCount,
                    importResult.UpdatedCount);

            if (createdFolders > 0)
            {
                string foldersLine = _localizer.FormatCount(
                    createdFolders,
                    "ImportEmptyFoldersCreatedOne",
                    "ImportEmptyFoldersCreated",
                    createdFolders);
                statusMessage = statusMessage.Length == 0 ? foldersLine : statusMessage + "\n" + foldersLine;
            }

            if (importWarnings is { Count: > 0 })
            {
                string warningsBlock = FormatImportWarnings(importWarnings, warningsOneKey, warningsKey);
                statusMessage = statusMessage.Length == 0 ? warningsBlock : statusMessage + "\n\n" + warningsBlock;
            }

            if (ext is ".mxtsessions" or ".ini" or ".mobaconf")
            {
                string passwordNotice = _mobaStoredCredentialCount > 0
                    ? _localizer.FormatCount(
                        _mobaStoredCredentialCount,
                        "ImportMobaXtermPasswordNoticeDetectedOne",
                        "ImportMobaXtermPasswordNoticeDetected",
                        _mobaStoredCredentialCount)
                    : _localizer["ImportMobaXtermPasswordNotice"];
                statusMessage += "\n\n" + passwordNotice;
                _dialogService.ShowWarning(_localizer["ImportDialogTitle"], statusMessage);
            }
            else
            {
                _dialogService.ShowInfo(_localizer["ImportDialogTitle"], statusMessage);
            }

            ServerInventoryChanged?.Invoke();
        }
        catch (JsonException ex)
        {
            FileLogger.Error("Import failed: invalid JSON", ex);
            _dialogService.ShowError(
                _localizer["ImportDialogTitle"],
                _localizer.Format("StatusImportFailed", ex.Message));
        }
        catch (Exception ex)
        {
            FileLogger.Error("Import failed", ex);
            _dialogService.ShowError(
                _localizer["ImportDialogTitle"],
                _localizer.Format("StatusImportFailed", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string? PickImportFilePath()
    {
        if (ImportFilePathProvider is not null)
        {
            return ImportFilePathProvider();
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = _localizer["ImportDialogTitle"],
            Filter = _localizer["ImportDialogFilterAll"]
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private IProfileImportService GetProfileImportService() =>
        _profileImportService ?? new ProfileImportService(
            _configManager,
            _localizer,
            _dialogService,
            new RdpImportService(_configManager, _localizer));

    private async Task<(List<ServerProfileDto> Servers, List<string>? Warnings)> ImportMobaXtermAsync(
        string filePath, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken);
        string content = MobaXtermFileDecoder.Decode(bytes);
        AppSettings settings = await _configManager.LoadSettingsAsync();
        var options = new MobaXtermImportOptions
        {
            IdPrefix = MobaXtermImporter.DefaultIdPrefix,
            VariableResolver = MobaXtermVariableResolver.FromVariables(settings.MobaXtermUserVariables),
        };
        MobaXtermImportResult mobaResult = MobaXtermImporter.Parse(content, options);
        _mobaStoredCredentialCount = mobaResult.StoredCredentialCount;
        _mobaGateways = mobaResult.Gateways;
        return (mobaResult.Servers, mobaResult.Warnings.Select(FormatMobaXtermWarning).ToList());
    }

    private string FormatMobaXtermWarning(MobaXtermImportWarning warning)
    {
        string key = warning.Kind switch
        {
            MobaXtermImportWarningKind.MalformedSessionLine => "ImportMobaXtermWarningMalformedLine",
            MobaXtermImportWarningKind.UnsupportedSessionType => MobaXtermImporter.ClassifySkippedType(warning.Detail) switch
            {
                MobaXtermSkippedType.Wsl => "ImportMobaXtermWarningWslType",
                MobaXtermSkippedType.Ftp => "ImportMobaXtermWarningFtpType",
                _ => "ImportMobaXtermWarningUnsupportedType",
            },
            MobaXtermImportWarningKind.JumpHostNotSupported => "ImportMobaXtermWarningJumpHost",
            MobaXtermImportWarningKind.ProxyNotSupported => warning.Detail.Length == 0
                ? "ImportMobaXtermWarningProxyNoHost"
                : "ImportMobaXtermWarningProxy",
            MobaXtermImportWarningKind.RdGatewayNotSupported => "ImportMobaXtermWarningRdGateway",
            MobaXtermImportWarningKind.MissingHost => "ImportMobaXtermWarningMissingHost",
            MobaXtermImportWarningKind.InvalidGatewayHost => "ImportMobaXtermWarningInvalidGatewayHost",
            MobaXtermImportWarningKind.DuplicateSession => "ImportMobaXtermWarningDuplicateSession",
            MobaXtermImportWarningKind.UnresolvedVariable => "ImportMobaXtermWarningUnresolvedVariable",
            _ => "ImportMobaXtermWarningParseError",
        };

        return _localizer.Format(key, warning.Section, warning.SessionName, warning.Detail);
    }

    /// <summary>
    /// The warning block of an import summary: the count, then the first few lines.
    /// </summary>
    private string FormatImportWarnings(IReadOnlyList<string> warnings, string oneKey, string otherKey) =>
        _localizer.FormatCount(warnings.Count, oneKey, otherKey, warnings.Count)
        + "\n"
        + string.Join("\n", warnings.Take(MaxImportWarningLines));

    /// <summary>
    /// Ends an import that produced nothing to persist. When lines were skipped the user is told
    /// which and why; only an import that skipped nothing says that no session was found.
    /// </summary>
    private void ShowImportWarningsOrNothingFound(
        IReadOnlyList<string>? warnings,
        string oneKey,
        string otherKey)
    {
        if (warnings is { Count: > 0 })
        {
            _dialogService.ShowWarning(
                _localizer["ImportDialogTitle"],
                FormatImportWarnings(warnings, oneKey, otherKey));
            return;
        }

        _dialogService.ShowInfo(_localizer["ImportDialogTitle"], _localizer["ImportNoSessionsFound"]);
    }

    /// <summary>
    /// Persists the gateways the imported profiles reference, before the profiles themselves,
    /// and points each profile at the gateway that was kept.
    /// </summary>
    /// <remarks>
    /// Reconciled inside the settings write, against the gateways on disk at that instant: a
    /// local gateway with the same host, port and user is reused rather than duplicated, and only
    /// the gateways that are new are added. Writing the gateways first means an interrupted
    /// import leaves an unused gateway, never a profile pointing at one that was not saved.
    /// </remarks>
    private async Task PersistImportedGatewaysAsync(
        IReadOnlyList<ServerProfileDto> imported,
        IReadOnlyList<SshGatewayDto> gateways)
    {
        HashSet<string> referencedIds = imported
            .Select(server => server.SshGatewayId)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<SshGatewayDto> referenced = gateways
            .Where(gateway => referencedIds.Contains(gateway.Id))
            .ToList();
        if (referenced.Count == 0)
        {
            return;
        }

        GatewayImportReconciliationResult? reconciliation = null;
        await _configManager.MergeSettingAsync(settings =>
        {
            reconciliation = GatewayImportReconciler.Reconcile(settings.SshGateways, referenced, imported);
            settings.SshGateways.AddRange(reconciliation.GatewaysToAdd);
        });

        if (reconciliation is null)
        {
            return;
        }

        foreach (ServerProfileDto server in imported)
        {
            if (server.SshGatewayId is not null
                && reconciliation.GatewayIdMap.TryGetValue(server.SshGatewayId, out string? keptId))
            {
                server.SshGatewayId = keptId;
            }
        }

        FileLogger.Info(
            $"MobaXterm import gateways: {reconciliation.CreatedCount} created, "
            + $"{reconciliation.MergedCount} reused, {reconciliation.OrphanReferences.Count} orphan reference(s).");
    }

    private async Task<(List<ServerProfileDto> Servers, List<string>? Warnings)> ImportRdcManAsync(
        string filePath, CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(filePath, cancellationToken);
        var rdcResult = RdcManImporter.Parse(content);
        return (rdcResult.Servers, FormatRdcManWarnings(rdcResult));
    }

    /// <summary>
    /// The parser's own warnings, with the raw parse-error entry replaced by its localized line,
    /// then one localized line per server it had to leave out for lack of a name, so an unnamed
    /// server is never dropped without a word.
    /// </summary>
    internal List<string> FormatRdcManWarnings(RdcManImporter.ImportResult result)
    {
        var warnings = new List<string>();
        string? rawParseErrorWarning = result.ParseError is not null
            ? RdcManImporter.ImportResult.FormatParseErrorWarning(result.ParseError)
            : null;
        bool skippedParseErrorWarning = false;
        foreach (string warning in result.Warnings)
        {
            if (!skippedParseErrorWarning
                && rawParseErrorWarning is not null
                && string.Equals(warning, rawParseErrorWarning, StringComparison.Ordinal))
            {
                skippedParseErrorWarning = true;
                continue;
            }

            warnings.Add(warning);
        }

        if (result.ParseError is not null)
        {
            warnings.Add(_localizer.Format("ImportRdcManWarningParseError", result.ParseError));
        }

        foreach (RdcManImporter.SkippedServer skipped in result.SkippedServers)
        {
            warnings.Add(skipped.GroupPath.Length == 0
                ? _localizer["ImportRdcManWarningUnnamedServerNoGroup"]
                : _localizer.Format("ImportRdcManWarningUnnamedServer", skipped.GroupPath));
        }

        return warnings;
    }

    private string FormatMRemoteNgWarning(MRemoteNgImporter.ImportWarning warning) =>
        warning.Kind switch
        {
            MRemoteNgImporter.ImportWarningKind.FullFileEncryption => _localizer["ImportMRemoteNgWarningFullFileEncryption"],
            MRemoteNgImporter.ImportWarningKind.ParseError => _localizer.Format("ImportMRemoteNgWarningParseError", warning.Detail),
            MRemoteNgImporter.ImportWarningKind.UnknownProtocol => _localizer.Format("ImportMRemoteNgWarningUnknownProtocol", warning.NodeName, warning.Detail),
            _ => _localizer.Format("ImportMRemoteNgWarningNodeError", warning.NodeName, warning.Detail),
        };

    private string FormatCitrixIssue(CitrixScanWarning issue) =>
        issue.Kind switch
        {
            CitrixScanWarningKind.DirectoryNotFound => _localizer["CitrixNoAppsFound"],
            CitrixScanWarningKind.NoCacheFiles => _localizer["CitrixNoAppsFound"],
            CitrixScanWarningKind.FileUnreadable => _localizer.Format("CitrixScanFileUnreadable", issue.FileName, issue.Detail),
            _ => _localizer["CitrixNoAppsFound"],
        };

    /// <summary>
    /// Persists what an mRemoteNG import does to the folders: the order that shows the file's
    /// folders in file order, and the empty folders the file holds. Both go in one settings write.
    /// </summary>
    /// <param name="groupsBefore">The groups of the sessions Heimdall held before the import.</param>
    /// <param name="addedGroups">The groups of the sessions the import added.</param>
    /// <param name="containers">Every container path of the file, parents first.</param>
    /// <param name="failureIsFatal">
    /// Whether a failure is raised. It is not when the sessions are already saved, so a failure only
    /// leaves the folders alphabetical and must not turn a successful import into an error.
    /// </param>
    /// <returns>
    /// The number of empty folders written, or <see langword="null"/> when a failure was swallowed.
    /// </returns>
    private async Task<int?> PersistImportedFoldersAsync(
        IReadOnlyList<string?> groupsBefore,
        IReadOnlyList<string?> addedGroups,
        IReadOnlyList<string> containers,
        bool failureIsFatal)
    {
        try
        {
            AppSettings current = await _configManager.LoadSettingsAsync();
            (List<string>? order, IReadOnlyList<string> toCreate) =
                PlanImportedFolders(current, groupsBefore, addedGroups, containers);
            if (order is null && toCreate.Count == 0)
            {
                return 0;
            }

            int created = 0;
            await _configManager.MergeSettingAsync(settings =>
            {
                // The order is worked out before the new folders are added: once they are in the
                // settings they count as existing and would get no rank.
                (List<string>? freshOrder, IReadOnlyList<string> freshFolders) =
                    PlanImportedFolders(settings, groupsBefore, addedGroups, containers);
                if (freshOrder is not null)
                {
                    settings.FolderOrder = freshOrder;
                }

                settings.EmptyGroups.AddRange(freshFolders);
                created = freshFolders.Count;
            });
            return created;
        }
        catch (Exception ex) when (!failureIsFatal)
        {
            FileLogger.Warn("[Import] Folder order and empty folders were not saved", ex);
            return null;
        }
    }

    private static (List<string>? Order, IReadOnlyList<string> ToCreate) PlanImportedFolders(
        AppSettings settings,
        IReadOnlyList<string?> groupsBefore,
        IReadOnlyList<string?> addedGroups,
        IReadOnlyList<string> containers)
    {
        List<string>? order = ImportSourceOrder.MergeFolderOrder(
            settings.FolderOrder,
            ImportSourceOrder.FolderPathsOf(groupsBefore.Concat(settings.EmptyGroups)),
            ImportSourceOrder.PathsInFileOrder(containers));
        IReadOnlyList<string> toCreate = ImportSourceOrder.EmptyFoldersToCreate(
            containers,
            ImportSourceOrder.FolderPathsOf(groupsBefore.Concat(addedGroups).Concat(settings.EmptyGroups)));
        return (order, toCreate);
    }

    private async Task<(List<ServerProfileDto> Servers, List<string>? Warnings)> ImportXmlAsync(
        string filePath, CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(filePath, cancellationToken);
        if (content.Contains("<Connections", StringComparison.OrdinalIgnoreCase)
            || content.Contains("Type=\"Connection\"", StringComparison.OrdinalIgnoreCase)
            || content.Contains("Type=\"Container\"", StringComparison.OrdinalIgnoreCase))
        {
            var mrnResult = MRemoteNgImporter.Parse(content);
            _importKeepsSourceOrder = true;
            _importContainers = mrnResult.Containers;
            return (mrnResult.Servers, mrnResult.Warnings.Select(FormatMRemoteNgWarning).ToList());
        }

        var rdcResult = RdcManImporter.Parse(content);
        return (rdcResult.Servers, FormatRdcManWarnings(rdcResult));
    }

    [RelayCommand]
    private async Task ImportCitrixAppsAsync(CancellationToken cancellationToken)
    {
        try
        {
            AppSettings? loadedSettings = _savedSettings is null
                ? await _configManager.LoadSettingsAsync()
                : null;
            string? cacheDirectory = !string.IsNullOrWhiteSpace(CitrixCacheDirectory)
                ? CitrixCacheDirectory
                : loadedSettings?.CitrixCacheDirectory;
            string? storePrefix = !string.IsNullOrWhiteSpace(CitrixCacheStorePrefix)
                ? CitrixCacheStorePrefix
                : loadedSettings?.CitrixCacheStorePrefix;
            Func<CitrixScanResult>? scanProvider = CitrixScanProvider;
            CitrixScanResult scanResult = await Task.Run(
                () => scanProvider is not null
                    ? scanProvider()
                    : CitrixCacheScanner.Scan(cacheDirectory, storePrefix),
                cancellationToken);

            foreach (string warning in scanResult.Warnings)
            {
                FileLogger.Warn($"Citrix cache scan warning: {warning}");
            }

            if (scanResult.Resources.Count == 0)
            {
                var warningMsg = scanResult.Issues.Count > 0
                    ? string.Join("\n", scanResult.Issues.Select(FormatCitrixIssue).Distinct(StringComparer.Ordinal))
                    : _localizer["CitrixNoAppsFound"];
                _dialogService.ShowInfo(_localizer["CitrixScanTitle"], warningMsg);
                return;
            }

            var confirmed = await _dialogService.ShowConfirmAsync(
                _localizer["CitrixScanTitle"],
                _localizer.FormatCount(
                    scanResult.Resources.Count,
                    "CitrixScanConfirmOne",
                    "CitrixScanConfirm",
                    scanResult.Resources.Count));

            if (!confirmed) return;

            List<ServerProfileDto> imported = CitrixCacheScanner.ToServerProfiles(scanResult.Resources);
            if (!TryProtectCitrixImportsForCurrentVaultState(imported))
            {
                return;
            }

            CitrixImportMergeResult mergeResult = await _configManager.MutateServersAsync(existing =>
            {
                return CitrixImportMerger.Merge(existing, imported);
            });

            var updatedText = _localizer.FormatCount(mergeResult.Updated, "CitrixScanUpdatedOne", "CitrixScanUpdated", mergeResult.Updated);
            var unchangedText = _localizer.FormatCount(mergeResult.Unchanged, "CitrixScanUnchangedOne", "CitrixScanUnchanged", mergeResult.Unchanged);
            var statusMsg = _localizer.FormatCount(mergeResult.Added, "CitrixScanSuccessOne", "CitrixScanSuccess", mergeResult.Added, updatedText, unchangedText);
            if (scanResult.Issues.Count > 0)
            {
                statusMsg += "\n\n" + string.Join(
                    "\n",
                    scanResult.Issues
                        .Select(FormatCitrixIssue)
                        .Distinct(StringComparer.Ordinal)
                        .Take(CitrixImportIssueLineLimit));
            }

            _dialogService.ShowInfo(_localizer["CitrixScanTitle"], statusMsg);
            FileLogger.Info($"Imported Citrix apps from local cache: {mergeResult.Added} added, {mergeResult.Updated} updated, {mergeResult.Unchanged} unchanged");
            ServerInventoryChanged?.Invoke();
        }
        catch (VaultLockedException)
        {
            FileLogger.Warn("Citrix cache import refused because the vault locked before persistence");
            ShowCitrixImportVaultLocked();
        }
        catch (Exception ex)
        {
            FileLogger.Error("Citrix scan failed", ex);
            _dialogService.ShowError(
                _localizer["CitrixScanTitle"],
                _localizer.Format("StatusImportFailed", ex.Message));
        }
    }

    private bool TryProtectCitrixImportsForCurrentVaultState(List<ServerProfileDto> imported)
    {
        bool vaultEnabled = CredentialProtector.IsVaultEnabled;
        if (!vaultEnabled)
        {
            return true;
        }

        bool vaultUnlocked = CredentialProtector.IsVaultUnlocked;
        if (!vaultUnlocked)
        {
            ShowCitrixImportVaultLocked();
            return false;
        }

        foreach (ServerProfileDto profile in imported)
        {
            string? launchToken = profile.CitrixLaunchCommandLine;
            if (!string.IsNullOrEmpty(launchToken))
            {
                profile.CitrixLaunchCommandLine = CredentialProtector.Protect(launchToken);
            }
        }

        return true;
    }

    private void ShowCitrixImportVaultLocked()
    {
        _dialogService.ShowInfo(
            _localizer["CitrixScanTitle"],
            _localizer["CitrixImportVaultLocked"]);
    }

    [RelayCommand]
    private async Task AddGatewayAsync(CancellationToken cancellationToken)
    {
        var vm = new GatewayDialogViewModel();
        vm.AvailableParents = GatewayParentEligibility.BuildOptions(_pendingGateways, gatewayId: null);

        var result = await _dialogService.ShowGatewayDialogAsync(vm);
        if (result?.Saved == true)
        {
            result.Gateway.Id = Guid.NewGuid().ToString();
            _pendingGateways.Add(result.Gateway);
            _editedGatewayIds.Add(result.Gateway.Id);
            Gateways.Add(CreateGatewayItem(result.Gateway));

            MarkEditTheComparisonCannotSee();
        }
    }

    /// <summary>
    /// Adds a gateway from outside the settings panel and persists it immediately.
    /// </summary>
    /// <remarks>
    /// The panel's own Add buffers into the pending list because the panel owns a Save
    /// button. The Add menu and the tree context menu own no such button: buffering there
    /// produced a gateway that no session could select and that the next configuration
    /// reload discarded without a word. This path writes through
    /// <see cref="IConfigManager.MergeSettingAsync"/> - reload from disk, mutate, atomic
    /// write - so the server dialog, which reads settings afresh every time it opens,
    /// offers the gateway at once.
    /// </remarks>
    [RelayCommand]
    private async Task AddGatewayOutsidePanelAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _gatewayCreation ??= new GatewayCreationService(_configManager, _dialogService);
        SshGatewayDto? created = await _gatewayCreation.CreateAsync();
        if (created is null)
        {
            return;
        }

        // The panel keeps its own buffer. Seeding it here keeps an open panel showing what
        // disk holds, and deliberately does NOT raise IsDirty: nothing is pending, the
        // write already happened.
        _pendingGateways.Add(CloneGateway(created));
        Gateways.Add(CreateGatewayItem(created));
    }

    /// <summary>
    /// Takes in gateways that appeared on disk while this panel was open, without disturbing
    /// anything the user has edited here but not yet saved.
    /// </summary>
    /// <remarks>
    /// The panel seeds its buffer once, at <c>LoadFromSettings</c>, which runs at startup, on a
    /// full configuration reload, on Discard and on Reset - and on none of those does simply
    /// walking to the Settings tab count. So a gateway created from a session dialog reached the
    /// disk and the session tree correctly and was still absent from this list, which read
    /// "no gateway configured" over a file that had one. Reported from a live session on
    /// 2026-08-25, right after the missing-badge defect it looks like but is not.
    ///
    /// Reseeding wholesale would be the obvious fix and it would be wrong: this panel buffers on
    /// purpose, because its Save button is the contract and Cancel must still discard. Throwing
    /// the buffer away on an unrelated external write would silently destroy edits in progress -
    /// a worse defect than the one being fixed. So this ADDS ids the buffer has never seen,
    /// never touches an entry added or edited here, and skips anything staged for deletion.
    ///
    /// An entry the panel holds but never edited is refreshed from disk: the server dialog edits
    /// gateways in place, and a buffer left on the old copy showed the old name and handed the
    /// old one to the next edit made here. Its row only changes when what it shows changed, so a
    /// write elsewhere does not disturb a row that reads the same.
    ///
    /// It deliberately leaves <see cref="IsDirty"/> alone: absorbing someone else's write is not
    /// a user edit, and arming Save here would invite the user to write the buffer back.
    /// </remarks>
    internal void AbsorbExternallyCreatedGateways(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        foreach (SshGatewayDto gateway in settings.SshGateways)
        {
            if (string.IsNullOrWhiteSpace(gateway.Id)
                || _deletedGatewayIds.Contains(gateway.Id)
                || _editedGatewayIds.Contains(gateway.Id))
            {
                continue;
            }

            // A parent staged for deletion is still on disk until Save, and so is the reference
            // to it; the buffer already dropped that reference and must not take it back.
            SshGatewayDto fromDisk = CloneGateway(gateway);
            if (fromDisk.ParentGatewayId is not null && _deletedGatewayIds.Contains(fromDisk.ParentGatewayId))
            {
                fromDisk.ParentGatewayId = null;
            }

            int index = _pendingGateways.FindIndex(pending => string.Equals(
                pending.Id, gateway.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                _pendingGateways.Add(fromDisk);
                Gateways.Add(CreateGatewayItem(fromDisk));
                continue;
            }

            GatewayItemViewModel shownBefore = CreateGatewayItem(_pendingGateways[index]);
            _pendingGateways[index] = fromDisk;
            GatewayItemViewModel shownNow = CreateGatewayItem(fromDisk);
            GatewayItemViewModel? row = Gateways.FirstOrDefault(item => string.Equals(
                item.Id, gateway.Id, StringComparison.OrdinalIgnoreCase));
            if (row is not null && !ShowsTheSame(shownBefore, shownNow))
            {
                CopyShownFields(shownNow, row);
            }
        }
    }

    private static bool ShowsTheSame(GatewayItemViewModel first, GatewayItemViewModel second) =>
        string.Equals(first.Name, second.Name, StringComparison.Ordinal)
        && string.Equals(first.Host, second.Host, StringComparison.Ordinal)
        && first.Port == second.Port
        && string.Equals(first.User, second.User, StringComparison.Ordinal)
        && first.HasKey == second.HasKey
        && first.HasPassword == second.HasPassword
        && string.Equals(first.ParentGatewayId, second.ParentGatewayId, StringComparison.OrdinalIgnoreCase);

    private static void CopyShownFields(GatewayItemViewModel source, GatewayItemViewModel target)
    {
        target.Name = source.Name;
        target.Host = source.Host;
        target.Port = source.Port;
        target.User = source.User;
        target.HasKey = source.HasKey;
        target.HasPassword = source.HasPassword;
        target.ParentGatewayId = source.ParentGatewayId;
    }

    private static GatewayItemViewModel CreateGatewayItem(SshGatewayDto gateway) =>
        new()
        {
            Id = gateway.Id,
            Name = gateway.Name,
            Host = gateway.Host,
            Port = gateway.Port,
            User = gateway.User,
            HasKey = !string.IsNullOrEmpty(gateway.KeyPath),
            HasPassword = !string.IsNullOrEmpty(gateway.SshPasswordEncrypted),
            ParentGatewayId = gateway.ParentGatewayId
        };

    private bool CanEditGateway() => SelectedGateway is not null;

    [RelayCommand(CanExecute = nameof(CanEditGateway))]
    private async Task EditGatewayAsync(CancellationToken cancellationToken)
    {
        var gateway = SelectedGateway!;
        var gwDto = _pendingGateways.FirstOrDefault(g => g.Id == gateway.Id);
        if (gwDto == null) return;

        var vm = GatewayDialogViewModel.FromDto(gwDto);
        vm.AvailableParents = GatewayParentEligibility.BuildOptions(_pendingGateways, gwDto.Id);

        var result = await _dialogService.ShowGatewayDialogAsync(vm);
        if (result?.Saved == true)
        {
            var idx = _pendingGateways.FindIndex(g => g.Id == gwDto.Id);
            if (idx >= 0)
            {
                result.Gateway.Id = gwDto.Id;
                _pendingGateways[idx] = result.Gateway;
                _editedGatewayIds.Add(gwDto.Id);

                gateway.Name = result.Gateway.Name;
                gateway.Host = result.Gateway.Host;
                gateway.Port = result.Gateway.Port;
                gateway.User = result.Gateway.User;
                gateway.HasKey = !string.IsNullOrEmpty(result.Gateway.KeyPath);
                gateway.HasPassword = !string.IsNullOrEmpty(result.Gateway.SshPasswordEncrypted);
                gateway.ParentGatewayId = result.Gateway.ParentGatewayId;
            }

            MarkEditTheComparisonCannotSee();
        }
    }

    private bool CanDeleteGateway() => SelectedGateway is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteGateway))]
    private async Task DeleteGatewayAsync(CancellationToken cancellationToken)
    {
        var gateway = SelectedGateway!;
        SshGatewayDto? gatewayDto = _pendingGateways.LastOrDefault(candidate =>
            string.Equals(candidate.Id, gateway.Id, StringComparison.OrdinalIgnoreCase));
        if (gatewayDto is null)
        {
            return;
        }

        AppSettings persistedSettings = await _configManager.LoadSettingsAsync();
        cancellationToken.ThrowIfCancellationRequested();
        List<ServerProfileDto> servers = await _configManager.LoadServersAsync();
        cancellationToken.ThrowIfCancellationRequested();
        GatewayReferenceImpact impact = GatewayReferenceAnalyzer.AnalyzeDeletion(
            gatewayDto.Id,
            _pendingGateways,
            servers,
            persistedSettings.GroupDefaults);
        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["ConfirmDeleteGatewayTitle"],
            _localizer.Format(
                "ConfirmDeleteGatewayImpactMessage",
                gateway.Name,
                impact.ServerCount,
                impact.GroupDefaultCount,
                impact.ChildGatewayCount),
            "danger");

        if (!confirmed) return;

        foreach (SshGatewayDto child in _pendingGateways.Where(candidate =>
            string.Equals(
                candidate.ParentGatewayId,
                impact.GatewayId,
                StringComparison.OrdinalIgnoreCase)))
        {
            child.ParentGatewayId = null;
        }

        foreach (GatewayItemViewModel child in Gateways.Where(candidate =>
            string.Equals(
                candidate.ParentGatewayId,
                impact.GatewayId,
                StringComparison.OrdinalIgnoreCase)))
        {
            child.ParentGatewayId = null;
        }

        _pendingGateways.RemoveAll(candidate => string.Equals(
            candidate.Id,
            impact.GatewayId,
            StringComparison.OrdinalIgnoreCase));
        _deletedGatewayIds.Add(impact.GatewayId);
        Gateways.Remove(gateway);
        SelectedGateway = null;
        MarkEditTheComparisonCannotSee();
    }

    [RelayCommand]
    private async Task ShowGatewayOverviewAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            AppSettings persistedSettings = await _configManager.LoadSettingsAsync();
            cancellationToken.ThrowIfCancellationRequested();
            List<ServerProfileDto> servers = await _configManager.LoadServersAsync();
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<SshGatewayDto> persistedGateways = persistedSettings.SshGateways;
            GatewayOverview overview = GatewayOverviewBuilder.Build(
                persistedGateways,
                servers,
                persistedSettings.GroupDefaults);
            string? warningMessage = HaveSameGatewayIds(persistedGateways, _pendingGateways)
                ? null
                : _localizer["GatewayOverviewUnsavedGatewayChangesWarning"];
            var viewModel = new GatewayOverviewDialogViewModel(
                overview,
                _localizer,
                BuildGatewayOverviewOptions(persistedGateways),
                GatewayReferenceMutationHandler,
                ReloadGatewayOverviewAsync,
                warningMessage);
            await _dialogService.ShowGatewayOverviewAsync(viewModel);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            FileLogger.Error("Gateway overview failed", ex);
            _dialogService.ShowError(
                _localizer["GatewayOverviewTitle"],
                _localizer.Format("GatewayOverviewLoadFailed", ex.Message));
        }

        async Task<GatewayOverview> ReloadGatewayOverviewAsync(CancellationToken reloadCancellationToken)
        {
            AppSettings refreshedSettings = await _configManager.LoadSettingsAsync();
            reloadCancellationToken.ThrowIfCancellationRequested();
            List<ServerProfileDto> refreshedServers = await _configManager.LoadServersAsync();
            reloadCancellationToken.ThrowIfCancellationRequested();
            return GatewayOverviewBuilder.Build(
                refreshedSettings.SshGateways,
                refreshedServers,
                refreshedSettings.GroupDefaults);
        }
    }

    /// <summary>
    /// Merges the panel's gateway buffer into the list just read from disk.
    /// </summary>
    /// <remarks>
    /// Entries the panel added or edited (<paramref name="editedGatewayIds"/>) are replaced by
    /// its own version: it carries the edit the user just typed. Every other entry keeps what
    /// disk holds, because the panel's copy of it is a snapshot from when the panel loaded and
    /// the server dialog may have edited that gateway since. Entries it never saw - persisted
    /// by the Add menu, the tree context menu, or a profile import while the panel was open -
    /// are preserved, and entries the panel deleted are dropped wherever they appear.
    /// Deleting a gateway also clears the parent reference of anything that pointed at it, on
    /// the reconciled list rather than on the buffer, so a gateway added elsewhere cannot keep
    /// a dangling parent.
    /// </remarks>
    internal static List<SshGatewayDto> ReconcileGateways(
        IEnumerable<SshGatewayDto> persisted,
        IEnumerable<SshGatewayDto> pending,
        IReadOnlySet<string> editedGatewayIds,
        IReadOnlySet<string> deletedGatewayIds)
    {
        ArgumentNullException.ThrowIfNull(persisted);
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(editedGatewayIds);
        ArgumentNullException.ThrowIfNull(deletedGatewayIds);

        List<SshGatewayDto> pendingList = pending.ToList();
        Dictionary<string, SshGatewayDto> pendingById = pendingList
            .Where(gateway => !string.IsNullOrWhiteSpace(gateway.Id))
            .GroupBy(gateway => gateway.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        List<SshGatewayDto> reconciled = [];
        HashSet<string> takenFromPending = new(StringComparer.OrdinalIgnoreCase);

        foreach (SshGatewayDto stored in persisted)
        {
            if (string.IsNullOrWhiteSpace(stored.Id))
            {
                reconciled.Add(stored);
                continue;
            }

            if (deletedGatewayIds.Contains(stored.Id))
            {
                continue;
            }

            if (pendingById.TryGetValue(stored.Id, out SshGatewayDto? edited))
            {
                if (editedGatewayIds.Contains(stored.Id))
                {
                    // Display-only field: the editor's snapshot may predate a removal of the
                    // trusted key (which clears it), so the persisted value is kept.
                    edited.HostKeyFingerprint = stored.HostKeyFingerprint;
                }

                reconciled.Add(editedGatewayIds.Contains(stored.Id) ? edited : stored);
                takenFromPending.Add(stored.Id);
                continue;
            }

            reconciled.Add(stored);
        }

        foreach (SshGatewayDto buffered in pendingList)
        {
            // A gateway without an id can only have come from disk, where the loop above already
            // kept it: the panel gives every gateway it adds an id. Appending its copy as well
            // wrote it twice on every save, and two blank ids made every chain lookup throw.
            if (string.IsNullOrWhiteSpace(buffered.Id)
                || takenFromPending.Contains(buffered.Id)
                || deletedGatewayIds.Contains(buffered.Id))
            {
                continue;
            }

            reconciled.Add(buffered);
        }

        foreach (SshGatewayDto gateway in reconciled)
        {
            if (gateway.ParentGatewayId is not null
                && deletedGatewayIds.Contains(gateway.ParentGatewayId))
            {
                gateway.ParentGatewayId = null;
            }
        }

        return reconciled;
    }

    internal static bool HaveSameGatewayIds(
        IEnumerable<SshGatewayDto> first,
        IEnumerable<SshGatewayDto> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        string[] firstIds = NormalizeGatewayIds(first);
        string[] secondIds = NormalizeGatewayIds(second);
        return firstIds.SequenceEqual(secondIds, StringComparer.OrdinalIgnoreCase);
    }

    private static string[] NormalizeGatewayIds(IEnumerable<SshGatewayDto> gateways)
    {
        return gateways
            .Select(gateway => gateway.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<GatewayOption> BuildGatewayOverviewOptions(IEnumerable<SshGatewayDto> gateways)
    {
        return gateways
            .Where(gateway => !string.IsNullOrWhiteSpace(gateway.Id))
            .Select(gateway => new GatewayOption(
                gateway.Id,
                FormatGatewayOverviewOption(gateway),
                gateway.Name,
                gateway.Host,
                gateway.Port))
            .ToList();
    }

    private static string FormatGatewayOverviewOption(SshGatewayDto gateway)
    {
        string name = string.IsNullOrWhiteSpace(gateway.Name) ? gateway.Id : gateway.Name;
        string endpoint = gateway.Port > 0 ? $"{gateway.Host}:{gateway.Port}" : gateway.Host;
        return string.IsNullOrWhiteSpace(endpoint) ? name : $"{name} ({endpoint})";
    }

    [RelayCommand]
    private Task AddExternalToolAsync(CancellationToken cancellationToken)
    {
        var newTool = new ExternalToolItemViewModel
        {
            Name = _localizer["ExternalToolDefaultName"],
            Arguments = NewExternalToolArguments
        };

        ExternalTools.Add(newTool);
        SelectedExternalTool = newTool;
        MarkEditTheComparisonCannotSee();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RemoveExternalToolAsync(CancellationToken cancellationToken)
    {
        ExternalToolItemViewModel? tool = SelectedExternalTool;
        if (tool is null) return;

        bool confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsExtToolRemoveConfirmTitle"],
            _localizer.Format("SettingsExtToolRemoveConfirmMessage", tool.Name),
            "warning");
        if (!confirmed) return;

        ExternalTools.Remove(tool);
        SelectedExternalTool = null;
        MarkEditTheComparisonCannotSee();
    }

    [ObservableProperty]
    private string? _credentialProviderTestResult;

    /// <summary>
    /// How the last test ended: true when a password was read, false when it failed, null while
    /// it runs or before one. A success and a failure looked the same, small grey italic text.
    /// </summary>
    [ObservableProperty]
    private bool? _credentialProviderTestSucceeded;

    /// <summary>
    /// The vault entry the Test button looks up. Not saved. The test used to look up an entry
    /// called "TestEntry", which no vault holds, so it reported a failure for every working setup
    /// and could not tell a wrong unlock secret from a wrong command.
    /// </summary>
    [ObservableProperty]
    private string _credentialProviderTestEntry = "";

    [RelayCommand]
    private async Task ConfigurePinAsync()
    {
        AppSettings current = await _configManager.LoadSettingsAsync();
        PinSetupDialogViewModel dialogViewModel =
            new PinSetupDialogViewModel(_pinManager, current.PinHash, current.PinSalt);
        PinSetupResult? result = await _dialogService.ShowPinSetupDialogAsync(dialogViewModel);
        if (result is null)
        {
            return;
        }

        if (result.Outcome == PinSetupOutcome.Set)
        {
            await _configManager.MergeSettingAsync((AppSettings settings) =>
            {
                settings.PinHash = result.Hash;
                settings.PinSalt = result.Salt;
                settings.PinFailureCount = 0;
                settings.PinLockoutUntilUtc = null;
            });

            IsPinConfigured = true;
            FileLogger.Info("PIN configured: set.");
            return;
        }

        await _configManager.MergeSettingAsync((AppSettings settings) =>
        {
            settings.PinHash = null;
            settings.PinSalt = null;
            settings.PinFailureCount = 0;
            settings.PinLockoutUntilUtc = null;
        });

        IsPinConfigured = false;
        FileLogger.Info("PIN configured: removed.");
    }

    [RelayCommand]
    private async Task EnableVaultAsync()
    {
        VaultEnableDialogViewModel dialogViewModel = new VaultEnableDialogViewModel(
            password => _vaultLifecycle.EnableAsync(password, Argon2idParameters.Recommended),
            _localizer);
        await _dialogService.ShowVaultEnableDialogAsync(dialogViewModel);
        if (dialogViewModel.CompletionNotice.Length > 0)
        {
            // The master password is on; some stores are sealed at the next unlock.
            _dialogService.ShowInfo(_localizer["VaultEnableTitle"], dialogViewModel.CompletionNotice);
        }

        await RefreshVaultStatusAsync();
    }

    [RelayCommand]
    private async Task ChangeMasterPasswordAsync()
    {
        VaultChangePasswordDialogViewModel dialogViewModel = new VaultChangePasswordDialogViewModel(
            (current, next) => _vaultLifecycle.ChangeMasterPasswordAsync(current, next, Argon2idParameters.Recommended),
            _localizer);
        await _dialogService.ShowVaultChangePasswordDialogAsync(dialogViewModel);
        await RefreshVaultStatusAsync();
    }

    /// <summary>
    /// Whether a disable was undone but could not write the key back to disk: the application must
    /// not be closed until the dialog's Retry has succeeded.
    /// </summary>
    public bool IsVaultDisableIncomplete => _vaultLifecycle.IsDisableIncomplete;

    /// <summary>
    /// Finishes a disable that was undone but could not write the key back to disk. Offered while
    /// <see cref="IsVaultDisableIncomplete"/> is set; if it cannot complete, the next start restores
    /// the vault from its journal.
    /// </summary>
    [RelayCommand]
    private async Task RetryVaultRestoreAsync()
    {
        try
        {
            await _vaultLifecycle.RetryRestoreAsync();
        }
        catch (VaultDisableIncompleteException)
        {
            _dialogService.ShowWarning(_localizer["VaultDisableTitle"], _localizer["VaultDisableIncompleteError"]);
        }
        catch (VaultResidueException ex)
        {
            _dialogService.ShowWarning(
                _localizer["VaultDisableTitle"],
                ex.ProtectionRestored ? _localizer["VaultDisableError"] : _localizer["VaultDisableRestoreIncomplete"]);
        }

        await RefreshVaultStatusAsync();
    }

    [RelayCommand]
    private async Task DisableVaultAsync()
    {
        // The panel keeps edited gateways in memory and writes them over what is on disk when it
        // saves. One edited before the disable and saved after it would write back the secret as
        // the vault sealed it, which nothing could open once the key is gone.
        if (_editedGatewayIds.Count > 0)
        {
            _dialogService.ShowWarning(
                _localizer["VaultDisableTitle"],
                _localizer["VaultDisableUnsavedGatewaysMessage"]);
            return;
        }

        VaultDisableDialogViewModel dialogViewModel = new VaultDisableDialogViewModel(
            (password, dropUnreadable) => _vaultLifecycle.DisableAsync(password, dropUnreadable),
            () => _vaultLifecycle.RetryRestoreAsync(),
            _localizer);
        await _dialogService.ShowVaultDisableDialogAsync(dialogViewModel);
        await RefreshVaultStatusAsync();
    }

    private bool CanRunEnableVaultHello() => CanEnableVaultHello;

    [RelayCommand(CanExecute = nameof(CanRunEnableVaultHello))]
    private async Task EnableVaultHelloAsync(CancellationToken cancellationToken)
    {
        IsVaultHelloBusy = true;
        VaultHelloStatusText = _localizer["SettingsVaultHelloStatusEnrolling"];
        string? failureKey = null;
        bool enrolled = false;
        try
        {
            await _vaultLifecycle.EnrollHelloAsync(cancellationToken);
            enrolled = true;
        }
        catch (VaultHelloException ex)
        {
            failureKey = ex.Reason switch
            {
                // The user chose not to: the card keeps saying that Hello is available.
                VaultHelloFailureReason.UserCanceled or VaultHelloFailureReason.UserPrefersPassword => null,
                VaultHelloFailureReason.Unavailable => "SettingsVaultHelloStatusUnavailable",
                _ => "SettingsVaultHelloStatusEnrollFailed"
            };
        }
        catch (InvalidOperationException)
        {
            failureKey = "SettingsVaultHelloStatusUnlockRequired";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Core.Logging.FileLogger.Warn(
                $"Windows Hello vault enrollment failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            failureKey = "SettingsVaultHelloStatusEnrollFailed";
        }
        finally
        {
            // Whatever was thrown: nothing else clears the flag, and the card is unusable while set.
            IsVaultHelloBusy = false;
        }

        if (enrolled)
        {
            await RefreshVaultStatusAsync();
            return;
        }

        ShowVaultHelloOutcome(failureKey);
    }

    private async Task RefreshAfterVaultHelloChangeAsync()
    {
        IsVaultHelloBusy = false;
        await RefreshVaultStatusAsync();
    }

    // Ending the busy state rewrites the status from the card's state, so a failure is said after it.
    private void ShowVaultHelloOutcome(string? failureKey)
    {
        IsVaultHelloBusy = false;
        if (failureKey is not null)
        {
            VaultHelloStatusText = _localizer[failureKey];
        }
    }

    private bool CanRunDisableVaultHello() => CanDisableVaultHello;

    [RelayCommand(CanExecute = nameof(CanRunDisableVaultHello))]
    private async Task DisableVaultHelloAsync(CancellationToken cancellationToken)
    {
        IsVaultHelloBusy = true;
        VaultHelloStatusText = _localizer["SettingsVaultHelloStatusRemoving"];
        try
        {
            await _vaultLifecycle.RemoveHelloAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            IsVaultHelloBusy = false;
            throw;
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn(
                $"Windows Hello vault removal failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            ShowVaultHelloOutcome("SettingsVaultHelloStatusRemoveFailed");
            return;
        }

        await RefreshAfterVaultHelloChangeAsync();
    }

    public async Task RefreshVaultStatusAsync()
    {
        OnPropertyChanged(nameof(IsVaultDisableIncomplete));
        OnPropertyChanged(nameof(VaultDisabledActionsVisible));
        OnPropertyChanged(nameof(VaultStatusText));
        AppSettings settings = await _configManager.LoadSettingsAsync();
        IsVaultEnabled = settings.VaultEnabled;
        IsVaultHelloEnrolled = settings.VaultHelloEnrolled;
        IsVaultHelloAvailable = IsVaultEnabled
            && await _vaultLifecycle.IsHelloEnrollmentAvailableAsync().ConfigureAwait(true);
        RefreshVaultHelloUiState();
    }

    private void RefreshVaultHelloUiState()
    {
        OnPropertyChanged(nameof(VaultHelloSectionVisible));
        OnPropertyChanged(nameof(VaultHelloEnrollVisible));
        OnPropertyChanged(nameof(VaultHelloDisableVisible));
        OnPropertyChanged(nameof(VaultHelloUnavailableVisible));
        OnPropertyChanged(nameof(CanEnableVaultHello));
        OnPropertyChanged(nameof(CanDisableVaultHello));
        EnableVaultHelloCommand.NotifyCanExecuteChanged();
        DisableVaultHelloCommand.NotifyCanExecuteChanged();

        if (IsVaultHelloBusy)
        {
            return;
        }

        if (!IsVaultEnabled)
        {
            VaultHelloStatusText = "";
            return;
        }

        if (IsVaultHelloEnrolled)
        {
            VaultHelloStatusText = _localizer["SettingsVaultHelloStatusEnabled"];
            return;
        }

        VaultHelloStatusText = IsVaultHelloAvailable
            ? _localizer["SettingsVaultHelloStatusAvailable"]
            : _localizer["SettingsVaultHelloStatusUnavailable"];
    }

    [RelayCommand]
    private async Task TestCredentialProviderAsync(CancellationToken cancellationToken)
    {
        // The Credential Manager has no command to check: only the entry name is needed. The
        // button used to sit with the command fields alone, so that provider could not be tested.
        bool commandProvider = !IsWindowsCredentialManagerProvider;
        CredentialProviderTestSucceeded = null;
        if (commandProvider && string.IsNullOrWhiteSpace(CredentialProviderCommand))
        {
            CredentialProviderTestResult = _localizer["CredProvTestNoCommand"];
            return;
        }

        // A {KeyFile} template (KeePassXC key-file presets) requires a key file path;
        // launching with an empty path would fail opaquely, so warn and stop here.
        if (commandProvider
            && CredentialProviderCommand.Contains("{KeyFile}", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(CredentialProviderKeyFile))
        {
            CredentialProviderTestResult = _localizer["CredProvTestNoKeyFile"];
            return;
        }

        string entry = CredentialProviderTestEntry.Trim();
        if (entry.Length == 0)
        {
            CredentialProviderTestResult = _localizer["CredProvTestNoEntry"];
            return;
        }

        CredentialProviderTestResult = _localizer["CredProvTestRunning"];

        try
        {
            Core.Security.ICredentialProvider provider = commandProvider
                ? new Core.Security.CommandCredentialProvider(
                    CredentialProviderCommand, CredentialProviderDatabase,
                    CredentialProviderTimeoutMs,
                    string.IsNullOrEmpty(CredentialProviderUnlockSecret)
                        ? null
                        : CredentialProviderUnlockSecret,
                    string.IsNullOrWhiteSpace(CredentialProviderUsernameCommand)
                        ? null
                        : CredentialProviderUsernameCommand,
                    CredentialProviderFirstLineOnly,
                    string.IsNullOrWhiteSpace(CredentialProviderKeyFile)
                        ? null
                        : CredentialProviderKeyFile.Trim())
                : new Core.Security.WindowsCredentialManagerProvider();

            // The entry stands in for the host too, so a template keyed on {Host} is tested with
            // the name typed. No username hint: the username command, when there is one, runs.
            var result = await provider.GetCredentialAsync(
                entry, Heimdall.Core.Models.DefaultPorts.Ssh, null, entry, cancellationToken);

            CredentialProviderTestSucceeded = result is not null;
            CredentialProviderTestResult = result switch
            {
                null => _localizer.Format("CredProvTestNoResult", entry),
                { Username.Length: > 0 } => _localizer.Format("CredProvTestSuccessWithUser", entry, result.Username)
                    + DescribeTestValueShape(result.Password),
                _ => _localizer.Format("CredProvTestSuccess", entry) + DescribeTestValueShape(result.Password),
            };
        }
        catch (Core.Security.CredentialProviderTimeoutException)
        {
            CredentialProviderTestSucceeded = false;
            CredentialProviderTestResult = _localizer.Format("CredProvTestTimeout", CredentialProviderTimeoutMs);
        }
        catch (Core.Security.CredentialProviderLaunchException ex)
        {
            CredentialProviderTestSucceeded = false;
            CredentialProviderTestResult = _localizer.Format("CredProvTestNotFound", ex.Executable);
        }
        catch (Core.Security.CredentialProviderArgumentException ex)
        {
            CredentialProviderTestSucceeded = false;
            CredentialProviderTestResult = ServerListViewModel.DescribeRefusedArgument(_localizer, ex);
        }
        catch (OperationCanceledException)
        {
            CredentialProviderTestResult = _localizer["CredProvTestCancelled"];
        }
        catch (Exception ex)
        {
            CredentialProviderTestSucceeded = false;
            CredentialProviderTestResult = _localizer.Format("CredProvTestError", ex.Message);
        }
    }

    /// <summary>
    /// What a test says about the shape of the value it read, never the value itself: a value
    /// over several lines (a tool printing more than the password) or with a space at an edge
    /// (sent as is) looked like a plain success, and failed only at the next login.
    /// </summary>
    private string DescribeTestValueShape(string password)
    {
        int lines = password.Split('\n').Length;
        if (lines > 1)
        {
            return " " + _localizer.Format("CredProvTestShapeMultiline", lines);
        }

        bool edgeSpace = password.Length > 0
            && (char.IsWhiteSpace(password[0]) || char.IsWhiteSpace(password[^1]));
        return edgeSpace ? " " + _localizer["CredProvTestShapeEdgeSpace"] : string.Empty;
    }

    partial void OnDefaultThemeChanged(string value)
    {
        ThemeChanged?.Invoke(value);
    }

    partial void OnAccentTintChanged(string value)
    {
        AccentTintChanged?.Invoke(value);
    }

    /// <summary>
    /// Applies the picked language at once, the way the theme box beside it applies a theme.
    /// </summary>
    /// <remarks>
    /// Applying only on Save made this the one control on the panel that answered a pick with
    /// nothing at all, which reads as a broken setting rather than as a deferred one.
    /// </remarks>
    partial void OnDefaultLocaleChanged(string value)
    {
        _ = QueueLocaleApplyAsync(value);
    }

    /// <summary>
    /// Applies <paramref name="locale"/> to the running interface behind every switch already
    /// queued, and returns the task that completes when the queue has drained.
    /// </summary>
    /// <param name="announceFailure">
    /// Whether a language that cannot be loaded is worth a dialog. True where the user has just
    /// picked one and is owed an answer; false where the switch is a confirmation of a language
    /// already on screen and the caller may be a close handler.
    /// </param>
    private Task QueueLocaleApplyAsync(string locale, bool announceFailure = true)
    {
        if (_suppressLocaleApply)
        {
            return Task.CompletedTask;
        }

        lock (_localeApplyGate)
        {
            _localeApplyChain = ApplyLocaleAfterAsync(_localeApplyChain, locale, announceFailure);
            return _localeApplyChain;
        }
    }

    /// <summary>
    /// Completes once every language switch this panel has asked for has been applied.
    /// </summary>
    internal Task WhenLocaleAppliedAsync()
    {
        lock (_localeApplyGate)
        {
            return _localeApplyChain;
        }
    }

    private async Task ApplyLocaleAfterAsync(Task pending, string locale, bool announceFailure)
    {
        try
        {
            await pending;
        }
        catch
        {
            // A switch that failed has already reported itself where it happened. It must not
            // take the switches queued behind it down as well, or one bad pick would leave the
            // language box inert for the rest of the session.
        }

        if (string.IsNullOrWhiteSpace(locale)
            || string.Equals(_localizer.CurrentLocale, locale, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await _localizer.SwitchLocaleAsync(locale);
        }
        catch (Exception ex)
        {
            // Only load or precondition failures reach this catch: the string table is swapped
            // only once the new file has parsed, so what is on screen is still coherent - it is
            // simply not what the box now says. A subscriber that fails is logged by the
            // localizer, not reported here. Leaving the pick standing would offer to persist a
            // locale that cannot be loaded, and the next launch reads that value before there
            // is any panel to correct it from.
            FileLogger.Error($"Applying locale '{locale}' failed.", ex);
            RestoreLanguageSelection();
            if (announceFailure)
            {
                _dialogService.ShowWarning(
                    _localizer["SettingsLanguageApplyFailedTitle"],
                    _localizer.Format("SettingsLanguageApplyFailedMessage", locale));
            }
        }
    }

    /// <summary>
    /// Puts the language box back to the language that is actually loaded.
    /// </summary>
    private void RestoreLanguageSelection()
    {
        _suppressLocaleApply = true;
        try
        {
            DefaultLocale = _localizer.CurrentLocale;
        }
        finally
        {
            _suppressLocaleApply = false;
        }
    }

    /// <summary>
    /// Abandons the pending edits and reloads the panel from the persisted settings.
    /// </summary>
    /// <remarks>
    /// The language is put back here rather than left to the reseed below. The reseed does ask
    /// for the same switch, but nothing waits for it - so this method would report the edit
    /// abandoned while the product was still speaking the previewed language - and it does not
    /// run at all if the reload throws, which is the one case where being left in a language
    /// nobody chose cannot be undone from inside the panel.
    /// </remarks>
    public async Task DiscardChangesAsync()
    {
        DefaultTheme = _originalTheme;
        AccentTint = _originalAccentTint;
        DefaultLocale = _originalLocale;
        await WhenLocaleAppliedAsync();

        var settings = await _configManager.LoadSettingsAsync();
        _hasEditsTheComparisonCannotSee = false;
        LoadFromSettings(settings);
        await WhenLocaleAppliedAsync();
    }

    /// <summary>
    /// Drops the in-memory credential provider unlock secret when the workspace locks and
    /// decrypts it back from the stored ciphertext when the workspace unlocks again.
    /// </summary>
    public void OnWorkspaceLockStateChanged(bool locked)
    {
        if (locked)
        {
            bool wasDirty = IsDirty;
            _loadingPanel = true;
            try
            {
                _unlockSecretWithheld = true;
                CredentialProviderUnlockSecret = "";
            }
            finally
            {
                _loadingPanel = false;
                IsDirty = wasDirty;
            }

            CredentialProviderUnlockSecretReset?.Invoke();
            return;
        }

        if (!_unlockSecretWithheld)
        {
            return;
        }

        bool dirtyBeforeUnlock = IsDirty;
        _loadingPanel = true;
        try
        {
            if (string.IsNullOrEmpty(_unlockSecretCiphertext))
            {
                CredentialProviderUnlockSecret = "";
                _unlockSecretWithheld = false;
            }
            else
            {
                try
                {
                    string? unlockSecret = CredentialProtector.Unprotect(_unlockSecretCiphertext);
                    CredentialProviderUnlockSecret = unlockSecret ?? "";
                    _unlockSecretWithheld = unlockSecret is null;
                }
                catch (VaultLockedException)
                {
                    CredentialProviderUnlockSecret = "";
                    _unlockSecretWithheld = true;
                }
                catch (System.Security.Cryptography.CryptographicException ex)
                {
                    // A tampered or foreign blob must not abort the unlock: keep it withheld, so
                    // a save leaves the stored value alone.
                    CredentialProviderUnlockSecret = "";
                    _unlockSecretWithheld = true;
                    FileLogger.Warn("[Settings] Stored unlock secret could not be decrypted; keeping it withheld", ex);
                }
            }
        }
        finally
        {
            _loadingPanel = false;
            IsDirty = dirtyBeforeUnlock;
        }

        CredentialProviderUnlockSecretReset?.Invoke();
    }

    private void SubscribeExternalToolTracking()
    {
        foreach (var tool in ExternalTools)
            tool.PropertyChanged += OnExternalToolItemPropertyChanged;
        ExternalTools.CollectionChanged += OnExternalToolsCollectionChanged;
    }

    private void UnsubscribeExternalToolTracking()
    {
        if (ExternalTools is null) return;
        foreach (var tool in ExternalTools)
            tool.PropertyChanged -= OnExternalToolItemPropertyChanged;
        ExternalTools.CollectionChanged -= OnExternalToolsCollectionChanged;
    }

    private void OnExternalToolItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        MarkEditTheComparisonCannotSee();
        ClearExternalToolsValidationError();
    }

    /// <summary>
    /// Withdraws the external-tool error once the tools change: it was only cleared by the next
    /// Save, so fixing or removing the tool, or undoing the edit, left the banner up.
    /// </summary>
    private void ClearExternalToolsValidationError()
    {
        if (_externalToolsValidationError is null)
        {
            return;
        }

        _externalToolsValidationError = null;
        RefreshValidationSummary();
    }

    private void OnExternalToolsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ClearExternalToolsValidationError();
        if (e.OldItems is not null)
            foreach (ExternalToolItemViewModel tool in e.OldItems)
                tool.PropertyChanged -= OnExternalToolItemPropertyChanged;
        if (e.NewItems is not null)
            foreach (ExternalToolItemViewModel tool in e.NewItems)
                tool.PropertyChanged += OnExternalToolItemPropertyChanged;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        UnsubscribeExternalToolTracking();
        UnsubscribeMobaXtermVariableTracking();
        UnsubscribeSharedSessionSourceTracking();
        UnsubscribeFromSharedSessionProvider();
        _localizer.LocaleChanged -= OnPanelLocaleChanged;
        _toolRegistry.RecipeToolsChanged -= OnRecipeToolsChanged;
        TrustedHostKeys.Dispose();
        TrustedRdpCertificates.Dispose();
        TrustedWebCertificates?.Dispose();
        TrustedFtpsCertificates?.Dispose();
        Recipes?.Dispose();
        GC.SuppressFinalize(this);
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // Only a property Save writes can make the panel dirty. This used to be the other way
        // round - every property, minus a list of exclusions - and every status line, visibility
        // flag or test result added without its exclusion line armed the unsaved-changes prompt:
        // enabling the vault, which writes to disk at once, then asked the user whether to save
        // or discard a change neither button could act on.
        if (e.PropertyName is not null && PersistedPropertyNames.Contains(e.PropertyName))
        {
            IsDirty = PendingDiffersFromSaved(e.PropertyName);
            RefreshDefaultMarker(e.PropertyName);
        }

        if (e.PropertyName is not null && SecurityPosturePropertyNames.Contains(e.PropertyName))
        {
            RefreshSecurityPosture();
        }
    }

    /// <summary>
    /// The panel properties whose name differs from the <see cref="AppSettings"/> property Save
    /// writes them to.
    /// </summary>
    private static readonly Dictionary<string, string> PersistedPropertyAliases = new(StringComparer.Ordinal)
    {
        [nameof(AntiIdleInterval)] = nameof(AppSettings.AntiIdleIntervalSeconds),
        [nameof(SshTmoutResetInterval)] = nameof(AppSettings.SshTmoutResetIntervalSeconds),
        [nameof(CredentialProviderUnlockSecret)] = nameof(AppSettings.CredentialProviderUnlockSecretEncrypted),
    };

    /// <summary>The <see cref="AppSettings"/> property a panel property is saved to.</summary>
    internal static string SettingNameOf(string panelPropertyName) =>
        PersistedPropertyAliases.TryGetValue(panelPropertyName, out string? alias) ? alias : panelPropertyName;

    /// <summary>
    /// Panel properties named like a setting that are nevertheless written the moment they
    /// change, outside the pending-edit buffer, so neither Save nor Discard can act on them.
    /// </summary>
    private static readonly HashSet<string> WrittenImmediatelyPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(UpdateSkippedVersion),

        // The sidebar writes its Servers/Tools choice itself, and the panel has no control for it.
        // Saving the copy the panel read at load put back whatever the sidebar showed then.
        nameof(ShowToolsPanel),
    };

    /// <summary>
    /// Every panel property whose change is a pending edit: the ones Save writes into
    /// <see cref="AppSettings"/>, and the text of every field that edits one of them.
    /// </summary>
    /// <remarks>
    /// Derived from the settings type rather than listed, so a new setting is tracked the day it
    /// is added to both, and a new status line is not tracked at all.
    /// </remarks>
    internal static readonly IReadOnlySet<string> PersistedPropertyNames = BuildPersistedPropertyNames();

    private static HashSet<string> BuildPersistedPropertyNames()
    {
        const System.Reflection.BindingFlags Public =
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
        const string textSuffix = "Text";

        HashSet<string> settingNames = typeof(AppSettings)
            .GetProperties(Public)
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> panelNames = typeof(SettingsViewModel)
            .GetProperties(Public)
            .Where(property => property.CanWrite)
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        HashSet<string> persisted = new(StringComparer.Ordinal);
        foreach (string name in panelNames)
        {
            string target = PersistedPropertyAliases.TryGetValue(name, out string? alias) ? alias : name;
            if (settingNames.Contains(target) && !WrittenImmediatelyPropertyNames.Contains(name))
            {
                persisted.Add(name);
            }
        }

        foreach (string name in persisted.ToList())
        {
            if (panelNames.Contains(name + textSuffix))
            {
                persisted.Add(name + textSuffix);
            }
        }

        return persisted;
    }

    [ObservableProperty]
    private bool _hasValidationErrors;

    [ObservableProperty]
    private string? _validationSummary;

    [ObservableProperty]
    private int _generalTabErrorCount;

    [ObservableProperty]
    private int _terminalTabErrorCount;

    [ObservableProperty]
    private int _sshTabErrorCount;

    [ObservableProperty]
    private int _advancedTabErrorCount;

    [ObservableProperty]
    private int _rdpTabErrorCount;

    [ObservableProperty]
    private int _securityTabErrorCount;

    public bool HasGeneralTabErrors => GeneralTabErrorCount > 0;

    public bool HasTerminalTabErrors => TerminalTabErrorCount > 0;

    public bool HasSshTabErrors => SshTabErrorCount > 0;

    public bool HasAdvancedTabErrors => AdvancedTabErrorCount > 0;

    public bool HasRdpTabErrors => RdpTabErrorCount > 0;

    public bool HasSecurityTabErrors => SecurityTabErrorCount > 0;

    partial void OnGeneralTabErrorCountChanged(int value) => OnPropertyChanged(nameof(HasGeneralTabErrors));

    partial void OnTerminalTabErrorCountChanged(int value) => OnPropertyChanged(nameof(HasTerminalTabErrors));

    partial void OnSshTabErrorCountChanged(int value) => OnPropertyChanged(nameof(HasSshTabErrors));

    partial void OnAdvancedTabErrorCountChanged(int value) => OnPropertyChanged(nameof(HasAdvancedTabErrors));

    // The badge shows on Has<Tab>TabErrors, which is computed and so says nothing unless the count
    // that feeds it announces the change. The RDP badge had the count and not this line, so it
    // stayed hidden no matter how many errors its tab held.
    partial void OnRdpTabErrorCountChanged(int value) => OnPropertyChanged(nameof(HasRdpTabErrors));

    partial void OnSecurityTabErrorCountChanged(int value) => OnPropertyChanged(nameof(HasSecurityTabErrors));

    /// <summary>
    /// Validates the text of a settings field that edits a whole number: it has to parse, and the
    /// number it parses to has to sit in the range the edited setting declares.
    /// </summary>
    /// <param name="value">The text currently in the field.</param>
    /// <param name="context">The validation context supplied by the data annotations pipeline.</param>
    /// <returns>A validation error when the text is not a whole number, or is out of range.</returns>
    /// <remarks>
    /// The box on screen is bound to the text, so only an error on the text reaches it. The range
    /// used to be checked on the number alone, and an out-of-range entry then left the box looking
    /// valid while the banner and the badge reported it. The range error raised here is the same
    /// token the number's own attribute raises, so it is localized by the same map and names the
    /// same bounds; <see cref="GetLocalizedFieldError"/> holds the number's copy back so the field
    /// still counts once.
    /// </remarks>
    public static System.ComponentModel.DataAnnotations.ValidationResult? ValidateWholeNumberText(
        string? value,
        ValidationContext context)
    {
        string? memberName = context?.MemberName;
        string[] members = memberName is null ? [] : [memberName];

        if (!TryParseWholeNumber(value, out int number))
        {
            return new System.ComponentModel.DataAnnotations.ValidationResult(
                "This setting must be a whole number.",
                members);
        }

        if (memberName is not null
            && RangeOfNumberEditedBy(memberName) is { } range
            && !range.Range.Accepts(number))
        {
            return new System.ComponentModel.DataAnnotations.ValidationResult(range.SettingsPropertyName, members);
        }

        return System.ComponentModel.DataAnnotations.ValidationResult.Success;
    }

    private const string NumberTextSuffix = "Text";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SettingRangeOfAttribute?> RangeByTextProperty = new(StringComparer.Ordinal);

    /// <summary>The range declared on the number a text property edits, or null when it declares none.</summary>
    private static SettingRangeOfAttribute? RangeOfNumberEditedBy(string textPropertyName)
        => RangeByTextProperty.GetOrAdd(textPropertyName, static name =>
        {
            if (!name.EndsWith(NumberTextSuffix, StringComparison.Ordinal))
            {
                return null;
            }

            string numberName = name[..^NumberTextSuffix.Length];

            // The attribute is written on the backing field the generator turns into the property.
            string fieldName = "_" + char.ToLowerInvariant(numberName[0]) + numberName[1..];
            System.Reflection.FieldInfo? field = typeof(SettingsViewModel).GetField(
                fieldName,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return field is null
                ? null
                : (SettingRangeOfAttribute?)Attribute.GetCustomAttribute(field, typeof(SettingRangeOfAttribute));
        });

    /// <summary>Parses the text of a settings field that edits a whole number.</summary>
    /// <remarks>
    /// <see cref="NumberStyles.Integer"/> against the invariant culture is what the binding's own
    /// Int32 converter accepted before the fields were bound to text: a sign and surrounding space,
    /// no group separators. Nothing the fields took then is refused now.
    /// </remarks>
    private static bool TryParseWholeNumber(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Assigns the number a field's text commits to, and leaves the number alone when the text is
    /// not one.
    /// </summary>
    /// <remarks>
    /// Holding the last good number is half of keeping the two error channels apart, and only half:
    /// the last good number can itself be out of range, because the box commits on every keystroke
    /// and "24h" reaches this method as "24" on the way in. What makes a field raise one error
    /// rather than two is <see cref="GetLocalizedFieldError"/>, which holds the number's error back
    /// while the text does not parse.
    /// </remarks>
    private static void CommitNumericText(string? text, Action<int> assign)
    {
        if (TryParseWholeNumber(text, out int value))
        {
            assign(value);
        }
    }

    private static readonly Dictionary<string, string> SettingsValidationKeyMap = new(StringComparer.Ordinal)
    {
        // Every number field raises this one when its text is not a number at all; the field's
        // label is formatted into it, see FieldLabelKeyByNumber.
        ["This setting must be a whole number."] = "ValidationSettingsWholeNumber",
    };

    /// <summary>
    /// The locale key of each ranged setting message, keyed by the settings property whose
    /// declared range the field validates against.
    /// </summary>
    /// <remarks>
    /// The message itself is a template: the declared minimum and maximum are formatted into it
    /// at display time, so neither this map nor the translations spell a bound. This map used to
    /// be keyed by the English sentence the range attribute produced, numbers included, which was
    /// the fourth place a bound had to be kept in step by hand.
    /// </remarks>
    private static readonly Dictionary<string, string> SettingsValidationKeyByProperty = new(StringComparer.Ordinal)
    {
        [nameof(AppSettings.MaxEmbeddedSessions)] = "ValidationSettingsMaxSessions",
        [nameof(AppSettings.UpdateCheckIntervalHours)] = "ValidationSettingsUpdateCheckInterval",
        [nameof(AppSettings.RdpKeepAliveIntervalMs)] = "ValidationSettingsRdpKeepAlive",
        [nameof(AppSettings.TerminalFontSize)] = "ValidationSettingsFontSize",
        [nameof(AppSettings.TerminalScrollbackLines)] = "ValidationSettingsScrollbackLines",
        [nameof(AppSettings.AntiIdleIntervalSeconds)] = "ValidationSettingsAntiIdle",
        [nameof(AppSettings.SshTmoutResetIntervalSeconds)] = "ValidationSettingsTmoutReset",
        [nameof(AppSettings.SshAutoReconnectAttempts)] = "ValidationSettingsSshAutoReconnectAttempts",
        [nameof(AppSettings.TunnelAutoReconnectMaxAttempts)] = "ValidationSettingsTunnelAutoReconnectMaxAttempts",
        [nameof(AppSettings.TunnelEstablishmentDelayMs)] = "ValidationSettingsTunnelDelay",
        [nameof(AppSettings.RdpConnectWatchdogTimeoutMs)] = "ValidationSettingsRdpTimeout",
        [nameof(AppSettings.RdpResizeEnableDelayMs)] = "ValidationSettingsRdpResizeDelay",
        [nameof(AppSettings.RdpArtifactCleanupDelayMs)] = "ValidationSettingsRdpArtifactCleanupDelay",
        [nameof(AppSettings.RdpCredentialAutofillTimeoutMs)] = "ValidationSettingsRdpCredentialAutofillTimeout",
        [nameof(AppSettings.RdpAutoReconnectMaxAttempts)] = "ValidationSettingsRdpAutoReconnectMaxAttempts",
        [nameof(AppSettings.RdpHostPoolCapacity)] = "ValidationSettingsRdpHostPoolCapacity",
        [nameof(AppSettings.RdpHostPoolIdleExpiryMinutes)] = "ValidationSettingsRdpHostPoolIdleExpiry",
        [nameof(AppSettings.DefaultResolutionWidth)] = "ValidationSettingsRdpWidth",
        [nameof(AppSettings.DefaultResolutionHeight)] = "ValidationSettingsRdpHeight",
        [nameof(AppSettings.WindowsHelloGraceMinutes)] = "ValidationSettingsWindowsHelloGrace",
        [nameof(AppSettings.AutoLockIdleMinutes)] = "ValidationSettingsAutoLockIdle",
        [nameof(AppSettings.ExternalToolTimeoutMs)] = "ValidationSettingsExtToolTimeout",
        [nameof(AppSettings.SessionHealthCheckIntervalSeconds)] = "ValidationSettingsHealthCheckInterval",
        [nameof(AppSettings.SessionLogRetentionDays)] = "ValidationSettingsSessionLogRetention",
        [nameof(AppSettings.SessionHealthProbeTimeoutMs)] = "ValidationSettingsHealthProbeTimeout",
        [nameof(AppSettings.SessionHealthMaxConcurrent)] = "ValidationSettingsHealthMaxConcurrent",
        [nameof(AppSettings.SshKeepAliveIntervalSeconds)] = "ValidationSettingsSshKeepAlive",
        [nameof(AppSettings.SshHealthMonitorIntervalSeconds)] = "ValidationSettingsSshHealthMonitorInterval",
        [nameof(AppSettings.SshAgentLookupTimeoutMs)] = "ValidationSettingsSshAgentLookupTimeout",
        [nameof(AppSettings.SftpCompanionWidthPercent)] = "ValidationSettingsSftpCompanionWidth",
        [nameof(AppSettings.CredentialProviderTimeoutMs)] = "ValidationSettingsCredProviderTimeout",
        [nameof(AppSettings.VaultHelloMaxDaysBeforeMasterPassword)] = "ValidationSettingsVaultHelloMaxDays",
    };

    /// <summary>
    /// The label key of every number field, so the "not a whole number" message says which field
    /// it is about. The range messages name their setting already.
    /// </summary>
    private static readonly Dictionary<string, string> FieldLabelKeyByNumber = new(StringComparer.Ordinal)
    {
        [nameof(MaxEmbeddedSessions)] = "SettingsLabelMaxEmbeddedSessions",
        [nameof(UpdateCheckIntervalHours)] = "SettingsLabelUpdateInterval",
        [nameof(TerminalFontSize)] = "SettingsLabelTerminalFontSize",
        [nameof(TerminalScrollbackLines)] = "SettingsLabelTerminalScrollback",
        [nameof(AntiIdleInterval)] = "SettingsLabelAntiIdleInterval",
        [nameof(SshTmoutResetInterval)] = "SettingsLabelSshTmoutReset",
        [nameof(SshAutoReconnectAttempts)] = "SettingsSshAutoReconnectMaxAttempts",
        [nameof(TunnelAutoReconnectMaxAttempts)] = "SettingsLabelTunnelAutoReconnectMaxAttempts",
        [nameof(TunnelEstablishmentDelayMs)] = "SettingsLabelTunnelDelay",
        [nameof(RdpConnectWatchdogTimeoutMs)] = "SettingsLabelRdpTimeout",
        [nameof(ExternalToolTimeoutMs)] = "SettingsLabelExtToolTimeout",
        [nameof(RdpResizeEnableDelayMs)] = "SettingsLabelRdpResizeEnableDelay",
        [nameof(RdpArtifactCleanupDelayMs)] = "SettingsLabelRdpArtifactCleanupDelay",
        [nameof(RdpCredentialAutofillTimeoutMs)] = "SettingsLabelRdpCredentialAutofillTimeout",
        [nameof(RdpAutoReconnectMaxAttempts)] = "SettingsLabelRdpAutoReconnectMaxAttempts",
        [nameof(RdpKeepAliveIntervalMs)] = "SettingsLabelRdpKeepAliveInterval",
        [nameof(RdpHostPoolCapacity)] = "SettingsLabelRdpHostPoolCapacity",
        [nameof(RdpHostPoolIdleExpiryMinutes)] = "SettingsLabelRdpHostPoolIdleExpiry",
        [nameof(SessionHealthCheckIntervalSeconds)] = "SettingsLabelSessionHealthCheckInterval",
        [nameof(SessionLogRetentionDays)] = "SettingsLabelSessionLogRetentionDays",
        [nameof(SessionHealthProbeTimeoutMs)] = "SettingsLabelSessionHealthProbeTimeout",
        [nameof(SessionHealthMaxConcurrent)] = "SettingsLabelSessionHealthMaxConcurrent",
        [nameof(DefaultResolutionWidth)] = "SettingsLabelRdpWidth",
        [nameof(DefaultResolutionHeight)] = "SettingsLabelRdpHeight",
        [nameof(WindowsHelloGraceMinutes)] = "SettingsLabelWindowsHelloGrace",
        [nameof(AutoLockIdleMinutes)] = "SettingsAutoLockLabel",
        [nameof(SshKeepAliveIntervalSeconds)] = "SettingsLabelSshKeepAliveInterval",
        [nameof(SshHealthMonitorIntervalSeconds)] = "SettingsLabelSshHealthMonitorInterval",
        [nameof(SshAgentLookupTimeoutMs)] = "SettingsLabelSshAgentLookupTimeout",
        [nameof(SftpCompanionWidthPercent)] = "SettingsLabelSftpCompanionWidth",
        [nameof(CredentialProviderTimeoutMs)] = "SettingsLabelCredProviderTimeout",
        [nameof(VaultHelloMaxDaysBeforeMasterPassword)] = "SettingsLabelVaultHelloMaxDays",
    };

    private static readonly string[] GeneralValidatedSettingPropertyNames =
    [
        nameof(MaxEmbeddedSessions),
        nameof(MaxEmbeddedSessionsText),
        nameof(UpdateCheckIntervalHours),
        nameof(UpdateCheckIntervalHoursText),
    ];

    private static readonly string[] TerminalValidatedSettingPropertyNames =
    [
        nameof(TerminalFontSize),
        nameof(TerminalFontSizeText),
        nameof(TerminalScrollbackLines),
        nameof(TerminalScrollbackLinesText),
    ];

    private static readonly string[] SshValidatedSettingPropertyNames =
    [
        nameof(AntiIdleInterval),
        nameof(AntiIdleIntervalText),
        nameof(SshTmoutResetInterval),
        nameof(SshTmoutResetIntervalText),
        nameof(SshAutoReconnectAttempts),
        nameof(SshAutoReconnectAttemptsText),
        nameof(TunnelAutoReconnectMaxAttempts),
        nameof(TunnelAutoReconnectMaxAttemptsText),
        nameof(SshKeepAliveIntervalSeconds),
        nameof(SshKeepAliveIntervalSecondsText),
        nameof(SshHealthMonitorIntervalSeconds),
        nameof(SshHealthMonitorIntervalSecondsText),
        nameof(SshAgentLookupTimeoutMs),
        nameof(SshAgentLookupTimeoutMsText),
        nameof(SftpCompanionWidthPercent),
        nameof(SftpCompanionWidthPercentText),
    ];

    private static readonly string[] AdvancedValidatedSettingPropertyNames =
    [
        nameof(TunnelEstablishmentDelayMs),
        nameof(TunnelEstablishmentDelayMsText),
        nameof(RdpConnectWatchdogTimeoutMs),
        nameof(RdpConnectWatchdogTimeoutMsText),
        nameof(ExternalToolTimeoutMs),
        nameof(ExternalToolTimeoutMsText),
        nameof(SessionHealthCheckIntervalSeconds),
        nameof(SessionHealthCheckIntervalSecondsText),
        nameof(SessionHealthProbeTimeoutMs),
        nameof(SessionHealthProbeTimeoutMsText),
        nameof(SessionHealthMaxConcurrent),
        nameof(SessionHealthMaxConcurrentText),
        nameof(SessionLogRetentionDays),
        nameof(SessionLogRetentionDaysText),
    ];

    /// <summary>
    /// The validated settings whose fields live on the RDP tab.
    /// </summary>
    /// <remarks>
    /// Four of these were counted on the Advanced badge while their fields are on this tab, so the
    /// badge sent the user to look somewhere the field is not. Two further settings were in no list
    /// at all, which is worse: the save was refused with no banner, no badge and no field error, so
    /// pressing Save simply did nothing.
    /// </remarks>
    private static readonly string[] RdpValidatedSettingPropertyNames =
    [
        nameof(RdpResizeEnableDelayMs),
        nameof(RdpResizeEnableDelayMsText),
        nameof(RdpArtifactCleanupDelayMs),
        nameof(RdpArtifactCleanupDelayMsText),
        nameof(RdpCredentialAutofillTimeoutMs),
        nameof(RdpCredentialAutofillTimeoutMsText),
        nameof(RdpAutoReconnectMaxAttempts),
        nameof(RdpAutoReconnectMaxAttemptsText),
        nameof(RdpKeepAliveIntervalMs),
        nameof(RdpKeepAliveIntervalMsText),
        nameof(RdpHostPoolCapacity),
        nameof(RdpHostPoolCapacityText),
        nameof(RdpHostPoolIdleExpiryMinutes),
        nameof(RdpHostPoolIdleExpiryMinutesText),
        nameof(DefaultResolutionWidth),
        nameof(DefaultResolutionWidthText),
        nameof(DefaultResolutionHeight),
        nameof(DefaultResolutionHeightText),
        nameof(RdpResolutionPresetsText),
    ];

    /// <summary>
    /// The validated settings whose fields live on the Security tab.
    /// </summary>
    /// <remarks>
    /// This tab had no badge because nothing on it validated. Both of its number fields were bound
    /// straight to their int, so a text that did not convert was dropped before any setter ran and
    /// nothing anywhere recorded it. On an idle auto-lock threshold that is a security timeout the
    /// user believes is set and is not.
    /// </remarks>
    private static readonly string[] SecurityValidatedSettingPropertyNames =
    [
        nameof(WindowsHelloGraceMinutes),
        nameof(WindowsHelloGraceMinutesText),
        nameof(AutoLockIdleMinutes),
        nameof(AutoLockIdleMinutesText),
        nameof(CredentialProviderTimeoutMs),
        nameof(CredentialProviderTimeoutMsText),
        nameof(VaultHelloMaxDaysBeforeMasterPassword),
        nameof(VaultHelloMaxDaysBeforeMasterPasswordText),
    ];

    private static readonly string[][] AllValidatedSettingPropertyNames =
    [
        GeneralValidatedSettingPropertyNames,
        TerminalValidatedSettingPropertyNames,
        SshValidatedSettingPropertyNames,
        RdpValidatedSettingPropertyNames,
        SecurityValidatedSettingPropertyNames,
        AdvancedValidatedSettingPropertyNames,
    ];

    /// <summary>The numbers a field edits through its text, read off the badge arrays above.</summary>
    /// <remarks>
    /// Derived rather than written out again: a third list of the same fields is a third place to
    /// forget one, and a field forgotten in a list of exactly these fields is what the badge defect
    /// was.
    /// </remarks>
    private static readonly HashSet<string> NumbersEditedThroughText = BuildNumbersEditedThroughText();

    private static HashSet<string> BuildNumbersEditedThroughText()
    {
        const string suffix = "Text";
        HashSet<string> numbers = new(StringComparer.Ordinal);

        foreach (string[] tab in AllValidatedSettingPropertyNames)
        {
            foreach (string name in tab)
            {
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    numbers.Add(name[..^suffix.Length]);
                }
            }
        }

        return numbers;
    }

    /// <summary>The localized error to report for one property, or null when it has none to report.</summary>
    /// <remarks>
    /// A field is a number plus the text that edits it, and the text is what the user is looking at.
    /// Committing on every keystroke, "24h" typed into a field bounded at 20 passes through "24":
    /// the number takes it and latches its range error, then the text stops parsing while that error
    /// stays behind. Reported as well, one field counts as two errors and the banner names a bound
    /// the box does not show. So while the text does not parse, the number's error waits for it. The
    /// save is refused either way - that guard reads HasErrors, which still sees both.
    /// </remarks>
    private string? GetLocalizedFieldError(string propertyName)
    {
        if (NumbersEditedThroughText.Contains(propertyName)
            && GetErrors(propertyName + "Text").Any())
        {
            return null;
        }

        var error = GetErrors(propertyName)
            .OfType<System.ComponentModel.DataAnnotations.ValidationResult>()
            .FirstOrDefault();

        var message = error?.ErrorMessage;
        if (message is null)
        {
            return null;
        }

        if (SettingsValidationKeyMap.TryGetValue(message, out var key))
        {
            string number = propertyName.EndsWith(NumberTextSuffix, StringComparison.Ordinal)
                ? propertyName[..^NumberTextSuffix.Length]
                : propertyName;
            string label = FieldLabelKeyByNumber.TryGetValue(number, out string? labelKey)
                ? _localizer[labelKey]
                : _localizer["SettingsValidationUnnamedField"];
            return _localizer.Format(key, label);
        }

        if (message.StartsWith(ResolutionPresetsErrorPrefix, StringComparison.Ordinal))
        {
            return _localizer.Format(
                "ValidationSettingsRdpResolutionPresets",
                message[ResolutionPresetsErrorPrefix.Length..],
                RdpDisplayLimits.MinimumFixedDimension,
                RdpDisplayLimits.MaximumFixedWidth,
                RdpDisplayLimits.MaximumFixedHeight);
        }

        // A ranged field reports the settings property it is bound by; the numbers come from
        // that property declaration, never from the message or the translation.
        if (SettingsValidationKeyByProperty.TryGetValue(message, out var rangedKey))
        {
            SettingRange range = SettingRanges.Of(message);
            return _localizer.Format(rangedKey, range.Min, range.Max);
        }

        return message;
    }

    private void RefreshValidationSummary()
    {
        GeneralTabErrorCount = CountValidationErrors(GeneralValidatedSettingPropertyNames);
        TerminalTabErrorCount = CountValidationErrors(TerminalValidatedSettingPropertyNames);
        SshTabErrorCount = CountValidationErrors(SshValidatedSettingPropertyNames);
        AdvancedTabErrorCount = CountValidationErrors(AdvancedValidatedSettingPropertyNames);
        RdpTabErrorCount = CountValidationErrors(RdpValidatedSettingPropertyNames);
        SecurityTabErrorCount = CountValidationErrors(SecurityValidatedSettingPropertyNames);

        string? firstInvalid = FirstInvalidProperty();
        string? firstError = firstInvalid is null ? null : GetLocalizedFieldError(firstInvalid);
        int errorCount = GeneralTabErrorCount + TerminalTabErrorCount + SshTabErrorCount
            + AdvancedTabErrorCount + RdpTabErrorCount + SecurityTabErrorCount;

        // Field errors keep precedence: a save never reaches the external tools while one stands.
        // With several, the banner says how many: showing only the first read as "fix this one
        // and you are done", and the next Save then refused again over a field nobody had named.
        ValidationSummary = firstError is null
            ? _externalToolsValidationError ?? _mobaXtermVariablesValidationError ?? _sharedSessionSourcesValidationError
            : errorCount > 1
                ? _localizer.Format("SettingsValidationSummaryCount", errorCount, firstError)
                : firstError;
        HasValidationErrors = ValidationSummary is not null;
    }

    /// <summary>The first property in error, in tab order, or null when there is none.</summary>
    private string? FirstInvalidProperty()
    {
        foreach (string[] tab in AllValidatedSettingPropertyNames)
        {
            foreach (string propertyName in tab)
            {
                if (GetLocalizedFieldError(propertyName) is not null)
                {
                    return propertyName;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The property of the first field in error, in tab order, named as the box on screen binds it:
    /// the text of a number field rather than the number.
    /// </summary>
    internal string? FirstInvalidFieldProperty()
    {
        string? propertyName = FirstInvalidProperty();
        return propertyName is not null && NumbersEditedThroughText.Contains(propertyName)
            ? propertyName + NumberTextSuffix
            : propertyName;
    }

    /// <summary>
    /// The localized message for the error a settings box shows, for its tooltip and its
    /// accessible help text. Null when the property holds no error.
    /// </summary>
    public string? DescribeFieldError(string propertyName) => GetLocalizedFieldError(propertyName);

    /// <summary>
    /// Whether the box bound to <paramref name="boxProperty"/> counts as a field in error, the way
    /// the tab badges count it: its text does not parse, or its number is out of range.
    /// </summary>
    /// <remarks>
    /// A box binds the text of its number, and a range error sits on the number, so asking about
    /// the text alone missed every out-of-range value. The two never report together (the number
    /// waits while the text does not parse), so a field counts once.
    /// </remarks>
    public bool FieldHasError(string boxProperty) =>
        GetLocalizedFieldError(boxProperty) is not null
        || (boxProperty.EndsWith(NumberTextSuffix, StringComparison.Ordinal)
            && GetLocalizedFieldError(boxProperty[..^NumberTextSuffix.Length]) is not null);

    /// <summary>
    /// Raised when a save is refused over a field error, with the property the first field in
    /// error is bound to, so the view can take the user there.
    /// </summary>
    public event Action<string>? InvalidFieldFocusRequested;

    private int CountValidationErrors(string[] propertyNames)
    {
        int count = 0;
        foreach (string propertyName in propertyNames)
        {
            if (GetLocalizedFieldError(propertyName) is not null)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Returns a localized error message if any external tool has an empty name,
    /// empty executable path, duplicate name, or references a non-existent binary.
    /// Returns null when valid.
    /// </summary>
    private string? ValidateExternalTools()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in ExternalTools)
        {
            if (string.IsNullOrWhiteSpace(tool.Name) || string.IsNullOrWhiteSpace(tool.ExecutablePath))
            {
                return _localizer["ValidationExtToolIncomplete"];
            }

            if (!seen.Add(tool.Name.Trim()))
            {
                return _localizer.Format("ValidationExtToolDuplicate", tool.Name.Trim());
            }

            var exePath = tool.ExecutablePath.Trim();
            if (!ExeExistsOnDiskOrPath(exePath))
            {
                return _localizer.Format("ValidationExtToolNotFound", tool.Name.Trim(), exePath);
            }
        }

        return null;
    }

    /// <summary>
    /// Returns true if the executable exists at the given absolute path
    /// or can be found on the system PATH.
    /// </summary>
    private static bool ExeExistsOnDiskOrPath(string exePath)
    {
        if (System.IO.File.Exists(exePath)) return true;

        // Bare filename like "ping.exe" - search PATH
        if (!System.IO.Path.IsPathRooted(exePath))
        {
            var pathDirs = Environment.GetEnvironmentVariable("PATH")?.Split(';') ?? [];
            foreach (var dir in pathDirs)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var fullPath = System.IO.Path.Combine(dir.Trim(), exePath);
                if (System.IO.File.Exists(fullPath)) return true;
            }
        }

        return false;
    }

    // Field-by-field this raised the passphrase presence flag on every copy, which flips
    // UsesLegacySshCredentialMapping and changes how the gateway authenticates.
    private static SshGatewayDto CloneGateway(SshGatewayDto g) => g.CloneFaithfully();
}
