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
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the dedicated known_hosts import preview dialog.
/// </summary>
public partial class ImportKnownHostsDialogViewModel(
    KnownHostsImporter importer,
    LocalizationManager localizer,
    IClipboardService? clipboard = null) : ObservableObject
{
    private readonly KnownHostsImporter _importer = importer;
    private readonly LocalizationManager _localizer = localizer;
    private readonly IClipboardService _clipboard = clipboard ?? new WpfClipboardService();
    private bool _syncingSelection;
    private bool _allSelected;

    public ObservableCollection<KnownHostItemViewModel> Items { get; } = [];

    /// <summary>The <c>@cert-authority</c> and <c>@revoked</c> lines of the file, one decision each.</summary>
    public ObservableCollection<KnownHostRuleItemViewModel> Rules { get; } = [];

    public bool HasRules => Rules.Count > 0;

    public string RulesTitle => _localizer["LabelImportKnownHostsRulesTitle"];

    public string RulesIntro => _localizer["LabelImportKnownHostsRulesIntro"];

    public string RuleKindColumnHeader => _localizer["HeaderRuleKind"];

    public string RulePatternsColumnHeader => _localizer["HeaderRulePatterns"];

    public string RuleKeyTypeColumnHeader => _localizer["HeaderRuleKeyType"];

    public string CopyFingerprintLabel => _localizer["BtnTrustedHostKeyCopyFingerprint"];

    public ObservableCollection<KnownHostDiagnosticViewModel> Diagnostics { get; } = [];

    public string DialogTitle => _localizer["DialogTitleImportKnownHosts"];

    public string DialogConfirmLabel => _localizer["BtnConfirmImport"];

    public string DialogCancelLabel => _localizer["BtnCancel"];

    public string ImportColumnHeader => _localizer["HeaderImport"];

    public string HostColumnHeader => _localizer["HeaderHost"];

    public string PortColumnHeader => _localizer["HeaderPort"];

    public string FingerprintColumnHeader => _localizer["HeaderFingerprint"];

    public string StatusColumnHeader => _localizer["HeaderStatus"];

    public string NotesColumnHeader => _localizer["HeaderNotes"];

    public bool HasDiagnostics => Diagnostics.Count > 0;

    public KnownHostsImportOutcome? Result { get; private set; }

    public event Action<bool>? CloseRequested;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string _rulesSummaryText = string.Empty;

    [ObservableProperty]
    private string _diagnosticsHeader = string.Empty;

    [ObservableProperty]
    private bool _isDiagnosticsExpanded;

    public bool AllSelected
    {
        get => _allSelected;
        set
        {
            if (SetProperty(ref _allSelected, value) && !_syncingSelection)
            {
                _syncingSelection = true;
                try
                {
                    foreach (var item in Items.Where(item => item.IsSelectable))
                    {
                        item.IsSelected = value;
                    }
                }
                finally
                {
                    _syncingSelection = false;
                }

                RefreshState();
            }
        }
    }

    /// <summary>
    /// True when at least one row can be ticked. The select-all box is disabled otherwise, and an
    /// empty selectable set never reads as "all selected".
    /// </summary>
    public bool HasSelectableItems => Items.Any(item => item.IsSelectable);

    /// <summary>
    /// Confirm needs at least one ticked row, key or rule: a file that only holds an unticked CA
    /// imports nothing, and the dialog says so by keeping the button off.
    /// </summary>
    public bool CanConfirm =>
        Items.Any(item => item.IsSelectable && item.IsSelected)
        || Rules.Any(rule => rule.IsSelectable && rule.IsSelected);

    public async Task InitializeAsync(KnownHostsImportPreview preview, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);

        ct.ThrowIfCancellationRequested();
        foreach (var item in Items)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }

        foreach (var rule in Rules)
        {
            rule.PropertyChanged -= OnItemPropertyChanged;
        }

        Items.Clear();
        Rules.Clear();
        Diagnostics.Clear();

        foreach (var row in preview.Rows)
        {
            var notes = row.Status switch
            {
                KnownHostsCandidateStatus.Existing => _localizer["NotesExistingSameFingerprint"],
                KnownHostsCandidateStatus.Revoked => _localizer["NotesKnownHostRevoked"],
                KnownHostsCandidateStatus.Conflict when row.HeldOnlyByUnattachedHashedPin =>
                    _localizer["NotesConflictUnattachedHashedPin"],
                KnownHostsCandidateStatus.Conflict when !string.IsNullOrWhiteSpace(row.ExistingFingerprint)
                    && !string.IsNullOrWhiteSpace(row.ExistingHostPort) =>
                    _localizer.Format(
                        "NotesConflictVsStoredSpelling",
                        KnownHostItemViewModel.GetFingerprintDisplay(row.ExistingFingerprint),
                        row.ExistingHostPort),
                KnownHostsCandidateStatus.Conflict when !string.IsNullOrWhiteSpace(row.ExistingFingerprint) =>
                    _localizer.Format("NotesConflictVsStore", KnownHostItemViewModel.GetFingerprintDisplay(row.ExistingFingerprint)),
                KnownHostsCandidateStatus.Conflict when row.HashedCrossCheckSkipped => _localizer["NotesConflictHashedCrossCheckSkipped"],
                KnownHostsCandidateStatus.Conflict => _localizer["NotesConflictIntraFile"],
                _ => string.Empty
            };

            // A hashed entry has no port of its own to show: the parser's placeholder is not the port.
            var portDisplay = KnownHostsHash.IsHashedToken(row.Candidate.Host)
                ? _localizer["LabelKnownHostPortHashed"]
                : row.Candidate.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var item = new KnownHostItemViewModel(
                row.Candidate,
                row.Candidate.Host,
                row.Candidate.Port,
                row.Candidate.Fingerprint,
                row.Status,
                GetStatusDisplay(row.Status),
                notes,
                _localizer.Format(
                    "A11yImportKnownHostRow",
                    row.Candidate.Host,
                    portDisplay,
                    GetStatusDisplay(row.Status)),
                portDisplay);
            item.PropertyChanged += OnItemPropertyChanged;
            Items.Add(item);
        }

        foreach (var rule in preview.Rules ?? [])
        {
            var item = BuildRuleItem(rule);
            item.PropertyChanged += OnItemPropertyChanged;
            Rules.Add(item);
        }

        foreach (var diagnostic in preview.Diagnostics)
        {
            Diagnostics.Add(BuildDiagnostic(diagnostic));
        }

        OnPropertyChanged(nameof(HasRules));
        RefreshState();
    }

    private KnownHostRuleItemViewModel BuildRuleItem(KnownHostsPreviewRule rule)
    {
        var isCertAuthority = rule.Kind == KnownHostsRuleKind.CertAuthority;
        var kindDisplay = _localizer[isCertAuthority ? "TrustedHostKeysPolicyKindCa" : "TrustedHostKeysPolicyKindRevoked"];
        var statusDisplay = rule.Status switch
        {
            KnownHostsRuleStatus.New => _localizer["StatusKnownHostNew"],
            KnownHostsRuleStatus.Existing => _localizer["StatusKnownHostRuleExisting"],
            KnownHostsRuleStatus.AlsoRevoked => _localizer["StatusKnownHostRuleAlsoRevoked"],
            _ => rule.Status.ToString()
        };

        var isBroad = isCertAuthority && KnownHostsPolicyPatterns.IsBroad(rule.HostPatterns);
        string? warning = null;
        string notes;
        if (rule.Status == KnownHostsRuleStatus.Existing)
        {
            notes = _localizer["NotesKnownHostsRuleExisting"];
        }
        else if (rule.Status == KnownHostsRuleStatus.AlsoRevoked)
        {
            notes = _localizer["NotesKnownHostsRuleAlsoRevoked"];
        }
        else if (isCertAuthority)
        {
            warning = isBroad
                ? _localizer.Format("WarnKnownHostsRuleCaBroadCombined", _localizer["WarnKnownHostsRuleCaBroad"], _localizer["WarnKnownHostsRuleCa"])
                : _localizer["WarnKnownHostsRuleCa"];
            notes = warning;
        }
        else
        {
            notes = _localizer["NotesKnownHostsRuleRevoked"];
        }

        return new KnownHostRuleItemViewModel(
            rule,
            kindDisplay,
            statusDisplay,
            notes,
            warning,
            _localizer.Format("A11yImportKnownHostRule", kindDisplay, rule.HostPatterns, statusDisplay),
            fingerprint => _clipboard.SetText(fingerprint));
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        var selected = Items
            .Where(item => item.IsSelectable && item.IsSelected)
            .Select(item => item.Candidate)
            .ToList();
        var ticked = Rules
            .Where(rule => rule.IsSelectable && rule.IsSelected)
            .Select(rule => rule.Rule)
            .ToList();
        if (selected.Count == 0 && ticked.Count == 0)
        {
            return;
        }

        // Only the ticked rules travel to the importer: an unticked CA is never trusted.
        var policyEntries = new KnownHostsPolicyEntries(
            ticked.Where(rule => rule.CertAuthority is not null).Select(rule => rule.CertAuthority!).ToList(),
            ticked.Where(rule => rule.Revoked is not null).Select(rule => rule.Revoked!).ToList());
        Result = await _importer.ImportSelectedAsync(selected, policyEntries).ConfigureAwait(true);
        CloseRequested?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(false);
    }

    private string GetStatusDisplay(KnownHostsCandidateStatus status)
    {
        return status switch
        {
            KnownHostsCandidateStatus.New => _localizer["StatusKnownHostNew"],
            KnownHostsCandidateStatus.Existing => _localizer["StatusKnownHostExisting"],
            KnownHostsCandidateStatus.Conflict => _localizer["StatusKnownHostConflict"],
            KnownHostsCandidateStatus.Revoked => _localizer["StatusKnownHostRevoked"],
            _ => status.ToString()
        };
    }

    private KnownHostDiagnosticViewModel BuildDiagnostic(KnownHostsImportDiagnostic diagnostic)
    {
        var key = diagnostic.Code switch
        {
            KnownHostsDiagnosticCode.HashedEntryNotSupported => "DiagKnownHostsHashedEntryNotSupported",
            KnownHostsDiagnosticCode.PolicyLineInvalid => "DiagKnownHostsPolicyLineInvalid",
            KnownHostsDiagnosticCode.UnsupportedHostPattern => "DiagKnownHostsUnsupportedHostPattern",
            KnownHostsDiagnosticCode.UnsupportedKeyType => "DiagKnownHostsUnsupportedKeyType",
            KnownHostsDiagnosticCode.MalformedLine => "DiagKnownHostsMalformedLine",
            KnownHostsDiagnosticCode.DuplicateFingerprintInSourceMerged => "DiagKnownHostsDuplicateFingerprintInSourceMerged",
            KnownHostsDiagnosticCode.IntraFileFingerprintConflict => "DiagKnownHostsIntraFileFingerprintConflict",
            KnownHostsDiagnosticCode.LegacyKeyType => "DiagKnownHostsLegacyKeyType",
            KnownHostsDiagnosticCode.FileTooLarge => "DiagKnownHostsFileTooLarge",
            KnownHostsDiagnosticCode.FileReadError => "DiagKnownHostsFileReadError",
            KnownHostsDiagnosticCode.HashedCrossCheckSkipped => "DiagKnownHostsHashedCrossCheckSkipped",
            KnownHostsDiagnosticCode.KeyTypeLabelMismatch => "DiagKnownHostsKeyTypeLabelMismatch",
            _ => null
        };

        // File-level diagnostics describe the whole file and carry no source line;
        // their templates take the context only, so "line 0" is never rendered.
        var message = key switch
        {
            "DiagKnownHostsFileTooLarge" or
            "DiagKnownHostsFileReadError" or
            "DiagKnownHostsHashedCrossCheckSkipped" =>
                _localizer.Format(key, diagnostic.Context ?? string.Empty),
            "DiagKnownHostsUnsupportedHostPattern" or
            "DiagKnownHostsUnsupportedKeyType" or
            "DiagKnownHostsMalformedLine" or
            "DiagKnownHostsIntraFileFingerprintConflict" or
            "DiagKnownHostsLegacyKeyType" or
            "DiagKnownHostsKeyTypeLabelMismatch" or
            "DiagKnownHostsPolicyLineInvalid" =>
                _localizer.Format(key, diagnostic.SourceLineNumber, diagnostic.Context ?? string.Empty),
            not null => _localizer.Format(key, diagnostic.SourceLineNumber),
            _ => diagnostic.Code.ToString()
        };

        return new KnownHostDiagnosticViewModel(
            diagnostic.Level == KnownHostsDiagnosticLevel.Warning
                ? _localizer["LevelDiagnosticWarning"]
                : _localizer["LevelDiagnosticInfo"],
            diagnostic.SourceLineNumber,
            message);
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(KnownHostItemViewModel.IsSelected)
            or nameof(KnownHostRuleItemViewModel.IsSelected))
        {
            RefreshState();
        }
    }

    private void RefreshState()
    {
        _syncingSelection = true;
        try
        {
            AllSelected = HasSelectableItems && Items.Where(item => item.IsSelectable).All(item => item.IsSelected);
        }
        finally
        {
            _syncingSelection = false;
        }

        SummaryText = ImportSummaryText.KnownHostsPreview(
            _localizer,
            Items.Count,
            Items.Count(item => item.Status == KnownHostsCandidateStatus.New),
            Items.Count(item => item.Status == KnownHostsCandidateStatus.Existing),
            Items.Count(item => item.Status == KnownHostsCandidateStatus.Conflict),
            Items.Count(item => item.Status == KnownHostsCandidateStatus.Revoked));
        RulesSummaryText = ImportSummaryText.KnownHostsRulesPreview(
            _localizer,
            Rules.Count,
            Rules.Count(rule => rule.IsSelectable && rule.IsSelected));
        DiagnosticsHeader = _localizer.Format("LabelDiagnosticsExpander", Diagnostics.Count);
        OnPropertyChanged(nameof(HasDiagnostics));
        OnPropertyChanged(nameof(CanConfirm));
        OnPropertyChanged(nameof(HasSelectableItems));
        ConfirmCommand.NotifyCanExecuteChanged();
    }
}

public sealed partial class KnownHostItemViewModel : ObservableObject, IAccessibleItemViewModel
{
    public KnownHostItemViewModel(
        KnownHostsImportCandidate candidate,
        string host,
        int port,
        string fingerprint,
        KnownHostsCandidateStatus status,
        string statusDisplay,
        string notes,
        string accessibleName,
        string? portDisplay = null)
    {
        Candidate = candidate;
        Host = host;
        Port = port;
        PortDisplay = portDisplay ?? port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Fingerprint = fingerprint;
        FingerprintDisplay = GetFingerprintDisplay(fingerprint);
        Status = status;
        StatusDisplay = statusDisplay;
        Notes = notes;
        AccessibleName = accessibleName;
        _isSelected = status == KnownHostsCandidateStatus.New;
    }

    [ObservableProperty]
    private bool _isSelected;

    public KnownHostsImportCandidate Candidate { get; }

    public string Host { get; }

    public int Port { get; }

    /// <summary>The port as shown: the number, or a localized text for a hashed entry, whose port is inside the hash.</summary>
    public string PortDisplay { get; }

    public string Fingerprint { get; }

    public string FingerprintDisplay { get; }

    public KnownHostsCandidateStatus Status { get; }

    public string StatusDisplay { get; }

    public string Notes { get; }

    /// <inheritdoc />
    /// <remarks>
    /// Composed by the parent, which owns the localizer, exactly as
    /// <see cref="StatusDisplay" /> and <see cref="Notes" /> already are.
    /// </remarks>
    public string AccessibleName { get; }

    /// <inheritdoc />
    public string? AccessibleHelpText => null;


    public bool IsSelectable => Status == KnownHostsCandidateStatus.New;

    public static string GetFingerprintDisplay(string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        return fingerprint.Length > 25
            ? $"{fingerprint[..17]}...{fingerprint[^10..]}"
            : fingerprint;
    }

    partial void OnIsSelectedChanged(bool value)
    {
        if (!IsSelectable && value)
        {
            IsSelected = false;
        }
    }
}

/// <summary>
/// One <c>@cert-authority</c> or <c>@revoked</c> line of the file. Revocations are ticked by default
/// because they can only narrow trust; a CA never is, because it widens it.
/// </summary>
public sealed partial class KnownHostRuleItemViewModel : ObservableObject, IAccessibleItemViewModel
{
    public KnownHostRuleItemViewModel(
        KnownHostsPreviewRule rule,
        string kindDisplay,
        string statusDisplay,
        string notes,
        string? warning,
        string accessibleName,
        Action<string> copyFingerprint)
    {
        Rule = rule;
        KindDisplay = kindDisplay;
        StatusDisplay = statusDisplay;
        Notes = notes;
        AccessibleName = accessibleName;
        AccessibleHelpText = warning;
        IsCertAuthority = rule.Kind == KnownHostsRuleKind.CertAuthority;
        IsBroad = IsCertAuthority && KnownHostsPolicyPatterns.IsBroad(rule.HostPatterns);
        _copyFingerprint = copyFingerprint;
        _isSelected = IsSelectable && !IsCertAuthority;
    }

    private readonly Action<string> _copyFingerprint;

    [ObservableProperty]
    private bool _isSelected;

    public KnownHostsPreviewRule Rule { get; }

    public bool IsCertAuthority { get; }

    /// <summary>True when the patterns match every host (a CA with them vouches for the whole fleet).</summary>
    public bool IsBroad { get; }

    public string KindDisplay { get; }

    public string HostPatterns => Rule.HostPatterns;

    public string KeyType => Rule.KeyType;

    /// <summary>The full SHA256 fingerprint: the user decides on it, so it is never shortened.</summary>
    public string Fingerprint => Rule.Fingerprint;

    public KnownHostsRuleStatus Status => Rule.Status;

    public string StatusDisplay { get; }

    public string Notes { get; }

    /// <inheritdoc />
    public string AccessibleName { get; }

    /// <inheritdoc />
    public string? AccessibleHelpText { get; }

    /// <summary>Only a rule that is new can be chosen: an existing or self-revoked one has nothing to import.</summary>
    public bool IsSelectable => Rule.Status == KnownHostsRuleStatus.New;

    [RelayCommand]
    private void CopyFingerprint() => _copyFingerprint(Fingerprint);

    partial void OnIsSelectedChanged(bool value)
    {
        if (!IsSelectable && value)
        {
            IsSelected = false;
        }
    }
}

public sealed class KnownHostDiagnosticViewModel
{
    public KnownHostDiagnosticViewModel(string levelDisplay, int lineNumber, string message)
    {
        LevelDisplay = levelDisplay;
        LineNumber = lineNumber;
        Message = message;
    }

    public string LevelDisplay { get; }

    public int LineNumber { get; }

    public bool HasLineNumber => LineNumber >= 0;

    public string Message { get; }
}
