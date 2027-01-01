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
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Ssh.Agents;

namespace Heimdall.App.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the SSH gateway add/edit dialog.
/// Supports chained gateways via parent gateway selection.
/// </summary>
public partial class GatewayDialogViewModel : ObservableValidator
{
    // Shared by the [Range] attribute and the unreadable-port path, so the two cannot name
    // different messages for the same refusal.
    private const string PortRangeKey = "ValidationGatewayPortRange";

    /// <summary>
    /// Localizer for translating validation error messages. Set by the dialog service.
    /// </summary>
    public LocalizationManager? Localizer { get; set; }

    // --- Dialog state ---

    [ObservableProperty]
    private string _dialogTitle = "";

    [ObservableProperty]
    private bool _isEditMode;

    // --- Gateway fields ---

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "ValidationGatewayNameRequired")]
    [MinLength(1, ErrorMessage = "ValidationGatewayNameEmpty")]
    private string _name = "";

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "ValidationGatewayHostRequired")]
    [MinLength(1, ErrorMessage = "ValidationGatewayHostEmpty")]
    private string _host = "";

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Range(1, 65535, ErrorMessage = PortRangeKey)]
    private int _port = 22;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "ValidationUsernameRequired")]
    [MinLength(1, ErrorMessage = "ValidationUsernameEmpty")]
    private string _user = "";

    [ObservableProperty]
    private string _keyPath = "";

    [ObservableProperty]
    private string _sshCertificatePath = "";

    /// <summary>
    /// Selected crypto policy tag: empty for global default, or <c>Standard</c> / <c>StrictModern</c> / <c>LegacyCompatible</c>.
    /// </summary>
    [ObservableProperty]
    private string _sshCryptoPolicySelection = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSshProxy))]
    private string _sshProxyTypeSelection = "";

    [ObservableProperty]
    private string _sshProxyHost = "";

    [ObservableProperty]
    private string _sshProxyPortText = "";

    [ObservableProperty]
    private string _sshProxyUsername = "";

    [ObservableProperty]
    private string _sshProxyPassword = "";

    public string? ExistingSshProxyPasswordEncrypted { get; set; }

    public bool HasSshProxy => !string.IsNullOrEmpty(SshProxyTypeSelection);

    public bool HasStoredSshProxyPassword => !string.IsNullOrEmpty(ExistingSshProxyPasswordEncrypted);

    [RelayCommand]
    private void ClearStoredSshProxyPassword()
    {
        ExistingSshProxyPasswordEncrypted = null;
        SshProxyPassword = "";
        OnPropertyChanged(nameof(HasStoredSshProxyPassword));
        IsDirty = true;
        InvalidateDiagnosticResult();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChosenSshAgentKey))]
    private string? _sshAgentKeyFingerprint;

    private IReadOnlyList<SshAgentKeyInfo> _loadedAgentKeys = [];
    private IReadOnlyList<SshAgentKeyChoice> _sshAgentKeyChoices = [];
    private SshAgentKeyChoice? _selectedSshAgentKeyChoice;
    private bool _isRebuildingSshAgentKeyChoices;

    /// <summary>Whether a specific SSH agent key fingerprint is pinned for this gateway.</summary>
    public bool HasChosenSshAgentKey => !string.IsNullOrWhiteSpace(SshAgentKeyFingerprint);

    /// <summary>Choices displayed in the gateway SSH agent key picker.</summary>
    public IReadOnlyList<SshAgentKeyChoice> SshAgentKeyChoices => _sshAgentKeyChoices;

    /// <summary>Currently selected SSH agent key choice.</summary>
    public SshAgentKeyChoice? SelectedSshAgentKeyChoice
    {
        get => _selectedSshAgentKeyChoice;
        set
        {
            if (_isRebuildingSshAgentKeyChoices || ReferenceEquals(value, _selectedSshAgentKeyChoice))
            {
                return;
            }

            if (value is null)
            {
                OnPropertyChanged(nameof(SelectedSshAgentKeyChoice));
                return;
            }

            _selectedSshAgentKeyChoice = value;
            OnPropertyChanged();
            SshAgentKeyFingerprint = value.Fingerprint;
            if (!_isInitializing)
            {
                IsDirty = true;
                InvalidateDiagnosticResult();
            }
        }
    }

    partial void OnSshAgentKeyFingerprintChanged(string? value)
    {
        if (_selectedSshAgentKeyChoice is not null && _selectedSshAgentKeyChoice.Fingerprint == value)
        {
            return;
        }

        RebuildSshAgentKeyChoices();
    }

    /// <summary>Updates the available agent keys shown in the picker without discarding a saved fingerprint.</summary>
    public void SetLoadedAgentKeys(IReadOnlyList<SshAgentKeyInfo> loadedKeys)
    {
        _loadedAgentKeys = loadedKeys ?? [];
        RebuildSshAgentKeyChoices();
    }

    /// <summary>Rebuilds the agent key choices from the loaded keys and the saved fingerprint.</summary>
    public void RebuildSshAgentKeyChoices()
    {
        _isRebuildingSshAgentKeyChoices = true;
        try
        {
            string L(string key) => Localizer?[key] ?? key;

            List<SshAgentKeyChoice> choices = [new(null, L("ServerDialogSshAgentKeyAny"))];
            foreach (var key in _loadedAgentKeys)
            {
                choices.Add(new SshAgentKeyChoice(
                    key.Fingerprint,
                    string.Format(
                        CultureInfo.CurrentCulture,
                        L("ServerDialogSshAgentKeyItem"),
                        string.IsNullOrWhiteSpace(key.Comment) ? L("ServerDialogSshAgentKeyNoComment") : key.Comment,
                        key.KeyType,
                        key.Fingerprint)));
            }

            string? saved = HasChosenSshAgentKey ? SshAgentKeyFingerprint : null;
            SshAgentKeyChoice? selected = choices.FirstOrDefault(
                c => string.Equals(c.Fingerprint, saved, StringComparison.Ordinal));
            if (selected is null && saved is not null)
            {
                selected = new SshAgentKeyChoice(
                    saved,
                    string.Format(CultureInfo.CurrentCulture, L("ServerDialogSshAgentKeyNotLoaded"), saved));
                choices.Add(selected);
            }

            _sshAgentKeyChoices = choices;
            OnPropertyChanged(nameof(SshAgentKeyChoices));
            // The selection comes last: a control that reads it while replacing its items keeps
            // the entry but draws an empty box when the entry's text has changed.
            _selectedSshAgentKeyChoice = selected ?? choices[0];
            OnPropertyChanged(nameof(SelectedSshAgentKeyChoice));
        }
        finally
        {
            _isRebuildingSshAgentKeyChoices = false;
        }
    }

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _keyPassphrase = "";

    // Existing encrypted SSH secrets (preserved on edit if user doesn't change them)
    public string? ExistingSshPasswordEncrypted { get; set; }
    public string? ExistingSshKeyPassphraseEncrypted { get; set; }

    /// <summary>Whether a password is stored for this gateway.</summary>
    public bool HasStoredPassword => !string.IsNullOrEmpty(ExistingSshPasswordEncrypted);

    /// <summary>Whether a key passphrase is stored for this gateway.</summary>
    public bool HasStoredKeyPassphrase => !string.IsNullOrEmpty(ExistingSshKeyPassphraseEncrypted);

    /// <summary>Forgets the stored password.</summary>
    /// <remarks>
    /// An empty box means "keep what is stored", while the hint invites the user to leave it
    /// blank for key-only sign-in: the one gesture that looks like a removal kept the secret, and
    /// a gateway moved to a key or an agent went on sending its old password. The server dialog
    /// has carried these two commands for the same reason.
    /// </remarks>
    [RelayCommand]
    private void ClearStoredPassword()
    {
        ExistingSshPasswordEncrypted = null;
        Password = "";
        OnPropertyChanged(nameof(HasStoredPassword));
        IsDirty = true;
    }

    /// <summary>Forgets the stored key passphrase.</summary>
    [RelayCommand]
    private void ClearStoredKeyPassphrase()
    {
        ExistingSshKeyPassphraseEncrypted = null;
        KeyPassphrase = "";
        OnPropertyChanged(nameof(HasStoredKeyPassphrase));
        IsDirty = true;
    }

    /// <summary>
    /// Gives the window its title when the caller did not, from whether a gateway is being edited.
    /// </summary>
    /// <remarks>
    /// The title is bound to <see cref="DialogTitle"/>, which no caller ever assigned, so the
    /// window, its taskbar entry and screen readers had no name for it.
    /// </remarks>
    public void EnsureDialogTitle()
    {
        if (string.IsNullOrEmpty(DialogTitle) && Localizer is not null)
        {
            DialogTitle = Localizer[IsEditMode ? "GatewayDialogTitleEdit" : "GatewayDialogTitleAdd"];
        }
    }

    /// <summary>
    /// Reports a port the box could not turn into a number.
    /// </summary>
    /// <remarks>
    /// The box converts its text to a number on the way to <see cref="Port"/>; text that does not
    /// convert never arrives, so validation saw the previous port and Save stored it.
    /// </remarks>
    public void ReportUnreadablePort()
    {
        PortError = Localizer?[PortRangeKey] ?? PortRangeKey;
        RefreshValidationSummary();
    }

    // Whether the gateway loaded for edit relied on the legacy mapping, where the stored password
    // doubles as the key passphrase. The mapping is derived from the passphrase field being absent,
    // so writing an empty one on save switched it off and broke an encrypted key on a mere rename.
    private bool _sourceUsesLegacySshCredentialMapping;

    // Fields of the gateway this dialog does not show, carried through the edit: the caller
    // replaces the stored gateway with what ToDto returns, so anything left out is deleted.
    private Dictionary<string, System.Text.Json.JsonElement>? _sourceExtensionData;

    /// <summary>
    /// Returns the label for the SSH password field.
    /// </summary>
    public string GatewayPasswordLabel => Localizer?["GatewayDialogLabelPassword"] ?? "Password";

    /// <summary>Whether the key passphrase field should be shown.</summary>
    public bool HasKeyPath => !string.IsNullOrWhiteSpace(KeyPath);

    /// <summary>
    /// Returns the gateway password field hint.
    /// </summary>
    public string GatewayAuthHint => Localizer?["GatewayAuthHintPassword"] ?? "";

    /// <summary>Returns the gateway key passphrase field hint.</summary>
    public string GatewayKeyPassphraseHint => Localizer?["GatewayAuthHintKey"] ?? "";

    /// <summary>
    /// Shows the resulting chain topology when a parent gateway is selected.
    /// </summary>
    public string GatewayChainSummary => string.IsNullOrWhiteSpace(SelectedParentGatewayId)
        ? ""
        : Localizer?["GatewayChainLabel"] is string label
            ? $"{label}: {AvailableParents.FirstOrDefault(p => string.Equals(p.Id, SelectedParentGatewayId, StringComparison.OrdinalIgnoreCase))?.DisplayText ?? SelectedParentGatewayId} \u2192 {Name}"
            : "";

    /// <summary>
    /// Optional parent gateway for chained SSH tunnels.
    /// Empty string means no parent (direct connection).
    /// </summary>
    [ObservableProperty]
    private string _selectedParentGatewayId = "";

    /// <summary>
    /// Read-only display of the SSH host key fingerprint (populated after first connection).
    /// </summary>
    [ObservableProperty]
    private string _hostKeyFingerprint = "";

    /// <summary>
    /// Available parent gateways for chaining. The caller builds it with
    /// <see cref="Services.GatewayParentEligibility"/>, which leaves out every parent that
    /// would close a loop or make a chain longer than a connection follows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParentChoices))]
    private ObservableCollection<GatewayOption> _availableParents = [];

    /// <summary>
    /// What the parent picker lists: no parent first, then <see cref="AvailableParents"/>.
    /// </summary>
    /// <remarks>
    /// The picker had no way back to a direct connection, so a parent once chosen could only
    /// be swapped for another. A loop already on disk could not be broken at all when every
    /// other gateway sat inside it.
    /// </remarks>
    public IReadOnlyList<GatewayOption> ParentChoices =>
        [new GatewayOption(string.Empty, Localizer?["GatewayDialogNoParent"] ?? "None"), .. AvailableParents];

    // --- Dirty state tracking ---

    [ObservableProperty]
    private bool _isDirty;

    /// <summary>
    /// Suppresses dirty tracking during initialization (e.g., FromDto).
    /// </summary>
    private bool _isInitializing;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (_isInitializing) return;

        // Mark dirty when any user-editable property changes
        if (e.PropertyName is nameof(Name) or nameof(Host) or nameof(Port)
            or nameof(User) or nameof(KeyPath) or nameof(SshCertificatePath) or nameof(SshCryptoPolicySelection)
            or nameof(SshProxyTypeSelection) or nameof(SshProxyHost) or nameof(SshProxyPortText)
            or nameof(SshProxyUsername) or nameof(SshProxyPassword)
            or nameof(Password) or nameof(KeyPassphrase)
            or nameof(SelectedParentGatewayId))
        {
            IsDirty = true;
            InvalidateDiagnosticResult();
        }
    }

    // --- Validation ---

    [ObservableProperty]
    private string? _validationError;

    [ObservableProperty]
    private string? _nameError;

    [ObservableProperty]
    private string? _hostError;

    [ObservableProperty]
    private string? _portError;

    [ObservableProperty]
    private string? _userError;

    [ObservableProperty]
    private string? _sshProxyError;

    /// <summary>
    /// Triggers full validation of all annotated properties.
    /// Populates per-field inline errors and an aggregate summary.
    /// </summary>
    [RelayCommand]
    private void Validate()
    {
        ValidateAllProperties();

        NameError = GetLocalizedFieldError(nameof(Name));
        HostError = GetLocalizedFieldError(nameof(Host));
        PortError = GetLocalizedFieldError(nameof(Port));
        UserError = GetLocalizedFieldError(nameof(User));
        ValidateSshProxy();

        RefreshValidationSummary();
    }

    private void ValidateSshProxy()
    {
        SshProxyError = null;
        if (!HasSshProxy)
        {
            return;
        }

        string host = SshProxyHost?.Trim() ?? string.Empty;
        bool validHost = !string.IsNullOrEmpty(host)
            && (System.Net.IPAddress.TryParse(host, out _)
                || Heimdall.Core.Security.InputValidator.Validate(host, "SshGateway"));
        bool validPort = int.TryParse(SshProxyPortText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            && port is >= 1 and <= 65535;

        if (!validHost || !validPort)
        {
            SshProxyError = Localizer?["ValidationSshProxyInvalid"] ?? "Enter a valid proxy host and port (1-65535).";
        }
    }

    partial void OnSshProxyTypeSelectionChanged(string value)
    {
        if (!_isInitializing
            && Enum.TryParse<Heimdall.Core.Ssh.SshProxyType>(value, out var proxyType)
            && proxyType != Heimdall.Core.Ssh.SshProxyType.None
            && string.IsNullOrWhiteSpace(SshProxyPortText))
        {
            SshProxyPortText = proxyType == Heimdall.Core.Ssh.SshProxyType.Http ? "8080" : "1080";
        }

        if (SshProxyError is not null)
        {
            ValidateSshProxy();
            RefreshValidationSummary();
        }
    }

    partial void OnSshProxyHostChanged(string value)
    {
        if (SshProxyError is not null)
        {
            ValidateSshProxy();
            RefreshValidationSummary();
        }
    }

    partial void OnSshProxyPortTextChanged(string value)
    {
        if (SshProxyError is not null)
        {
            ValidateSshProxy();
            RefreshValidationSummary();
        }
    }

    private void RefreshValidationSummary()
    {
        ValidationError = NameError ?? HostError ?? PortError ?? UserError ?? SshProxyError;
    }

    // --- Live re-validation (only when errors are already showing) ---

    partial void OnKeyPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasKeyPath));
        if (string.IsNullOrWhiteSpace(value))
        {
            KeyPassphrase = "";
            ExistingSshKeyPassphraseEncrypted = null;
            OnPropertyChanged(nameof(HasStoredKeyPassphrase));
        }
    }

    partial void OnSelectedParentGatewayIdChanged(string value)
    {
        OnPropertyChanged(nameof(GatewayChainSummary));
    }

    partial void OnAvailableParentsChanged(ObservableCollection<GatewayOption> value)
    {
        // Ids match without regard to case everywhere but in the picker, which compares them
        // exactly: a parent stored as "A" for the option "a" read as no selection, and the
        // picker cleared it. Adopting the option's spelling is not an edit.
        GatewayOption? match = value.FirstOrDefault(option => string.Equals(
            option.Id, SelectedParentGatewayId, StringComparison.OrdinalIgnoreCase));
        if (match is not null && !string.Equals(match.Id, SelectedParentGatewayId, StringComparison.Ordinal))
        {
            bool wasInitializing = _isInitializing;
            _isInitializing = true;
            SelectedParentGatewayId = match.Id;
            _isInitializing = wasInitializing;
        }

        OnPropertyChanged(nameof(GatewayChainSummary));
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(GatewayChainSummary));

        if (NameError is not null)
        {
            ValidateProperty(value, nameof(Name));
            NameError = GetLocalizedFieldError(nameof(Name));
            RefreshValidationSummary();
        }
    }

    partial void OnHostChanged(string value)
    {
        if (HostError is not null)
        {
            ValidateProperty(value, nameof(Host));
            HostError = GetLocalizedFieldError(nameof(Host));
            RefreshValidationSummary();
        }
    }

    partial void OnPortChanged(int value)
    {
        if (PortError is not null)
        {
            ValidateProperty(value, nameof(Port));
            PortError = GetLocalizedFieldError(nameof(Port));
            RefreshValidationSummary();
        }
    }

    partial void OnUserChanged(string value)
    {
        if (UserError is not null)
        {
            ValidateProperty(value, nameof(User));
            UserError = GetLocalizedFieldError(nameof(User));
            RefreshValidationSummary();
        }
    }

    /// <summary>
    /// Opens a file picker for SSH key selection.
    /// The View layer handles the actual file dialog; this command signals intent.
    /// </summary>
    [RelayCommand]
    private void BrowseKey()
    {
        // Intentionally empty: View binds via interaction trigger to open file dialog.
    }

    /// <summary>
    /// Maps the current ViewModel state to a flat DTO for persistence.
    /// </summary>
    /// <summary>
    /// Builds what Save stores. Returns null, with the reason in <c>ValidationError</c>, when the
    /// workspace locked and a typed password cannot be sealed.
    /// </summary>
    internal SshGatewayDto? TryBuildForSave()
    {
        try
        {
            return ToDto();
        }
        catch (Heimdall.Core.Security.Vault.VaultLockedException)
        {
            ValidationError = Localizer?["DialogSaveWorkspaceLocked"] ?? "DialogSaveWorkspaceLocked";
            return null;
        }
    }

    public SshGatewayDto ToDto()
    {
        var keyPath = string.IsNullOrWhiteSpace(KeyPath) ? null : KeyPath;

        var dto = new SshGatewayDto
        {
            Name = Name,
            Host = Host,
            Port = Port,
            User = User,
            KeyPath = keyPath,
            SshCertificatePath = string.IsNullOrWhiteSpace(SshCertificatePath) ? null : SshCertificatePath.Trim(),
            SshCryptoPolicy = Enum.TryParse<Heimdall.Core.Ssh.SshCryptoPolicy>(SshCryptoPolicySelection, out var parsedCryptoPolicy)
                ? parsedCryptoPolicy
                : null,
            SshProxyType = Enum.TryParse<Heimdall.Core.Ssh.SshProxyType>(SshProxyTypeSelection, out var parsedProxyType)
                ? parsedProxyType
                : Heimdall.Core.Ssh.SshProxyType.None,
            SshProxyHost = string.IsNullOrWhiteSpace(SshProxyHost) ? null : SshProxyHost.Trim(),
            SshProxyPort = int.TryParse(SshProxyPortText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedProxyPort)
                && parsedProxyPort is > 0 and <= 65535
                ? parsedProxyPort
                : 0,
            SshProxyUsername = string.IsNullOrWhiteSpace(SshProxyUsername) ? null : SshProxyUsername.Trim(),
            SshProxyPasswordEncrypted = !HasSshProxy
                ? null
                : string.IsNullOrEmpty(SshProxyPassword)
                    ? ExistingSshProxyPasswordEncrypted
                    : Heimdall.Core.Security.CredentialProtector.Protect(SshProxyPassword),
            SshAgentKeyFingerprint = string.IsNullOrWhiteSpace(SshAgentKeyFingerprint)
                ? null
                : SshAgentKeyFingerprint,
            SshPasswordEncrypted = string.IsNullOrEmpty(Password)
                ? ExistingSshPasswordEncrypted
                : Heimdall.Core.Security.CredentialProtector.Protect(Password),
            ParentGatewayId = string.IsNullOrWhiteSpace(SelectedParentGatewayId)
                ? null
                : SelectedParentGatewayId,
            HostKeyFingerprint = string.IsNullOrWhiteSpace(HostKeyFingerprint)
                ? null
                : HostKeyFingerprint
        };

        // The passphrase setter declares the field even when it assigns null, so it is only
        // called when the field has to be declared.
        if (!KeepsLegacySshCredentialMapping(keyPath))
        {
            dto.SshKeyPassphraseEncrypted = keyPath is null
                ? null
                : string.IsNullOrEmpty(KeyPassphrase)
                    ? ExistingSshKeyPassphraseEncrypted ?? string.Empty
                    : Heimdall.Core.Security.CredentialProtector.Protect(KeyPassphrase);
        }

        if (_sourceExtensionData is not null)
        {
            dto.ExtensionData = new Dictionary<string, System.Text.Json.JsonElement>(
                _sourceExtensionData,
                _sourceExtensionData.Comparer);
        }

        return dto;
    }

    private bool KeepsLegacySshCredentialMapping(string? keyPath) =>
        _sourceUsesLegacySshCredentialMapping
        && keyPath is not null
        && string.IsNullOrEmpty(KeyPassphrase)
        && ExistingSshKeyPassphraseEncrypted is null;

    /// <summary>
    /// Creates a ViewModel pre-populated from an existing DTO (for edit mode).
    /// </summary>
    /// <param name="dto">The gateway DTO to load values from.</param>
    /// <returns>A populated GatewayDialogViewModel in edit mode.</returns>
    public static GatewayDialogViewModel FromDto(SshGatewayDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var vm = new GatewayDialogViewModel { _isInitializing = true };
        vm.IsEditMode = true;
        vm._diagnosticGatewayId = dto.Id;
        vm.Name = dto.Name;
        vm.Host = dto.Host;
        vm.Port = dto.Port;
        vm.User = dto.User;
        vm.KeyPath = dto.KeyPath ?? "";
        vm.SshCertificatePath = dto.SshCertificatePath ?? "";
        vm.SshCryptoPolicySelection = dto.SshCryptoPolicy?.ToString() ?? "";
        vm.SshProxyTypeSelection = dto.SshProxyType == Heimdall.Core.Ssh.SshProxyType.None ? "" : dto.SshProxyType.ToString();
        vm.SshProxyHost = dto.SshProxyHost ?? "";
        vm.SshProxyPortText = dto.SshProxyPort > 0 ? dto.SshProxyPort.ToString(CultureInfo.InvariantCulture) : "";
        vm.SshProxyUsername = dto.SshProxyUsername ?? "";
        vm.ExistingSshProxyPasswordEncrypted = dto.SshProxyPasswordEncrypted;
        vm.SshAgentKeyFingerprint = dto.SshAgentKeyFingerprint;
        vm.SelectedParentGatewayId = dto.ParentGatewayId ?? "";
        vm.HostKeyFingerprint = dto.HostKeyFingerprint ?? "";
        vm.ExistingSshPasswordEncrypted = dto.SshPasswordEncrypted;
        vm.ExistingSshKeyPassphraseEncrypted = dto.SshKeyPassphraseEncrypted;
        vm._sourceUsesLegacySshCredentialMapping = dto.UsesLegacySshCredentialMapping;
        vm._sourceExtensionData = dto.CloneFaithfully().ExtensionData;
        vm._isInitializing = false;
        return vm;
    }

    private string? GetLocalizedFieldError(string propertyName)
    {
        var error = GetErrors(propertyName)
            .OfType<System.ComponentModel.DataAnnotations.ValidationResult>()
            .FirstOrDefault();

        // The attribute carries a locale key, not a sentence.
        var message = error?.ErrorMessage;
        return message is not null && Localizer is not null ? Localizer[message] : message;
    }
}

/// <summary>
/// Immutable result returned by the gateway dialog on close.
/// </summary>
/// <param name="Gateway">The gateway DTO with user-entered values.</param>
/// <param name="Saved">True if the user clicked Save, false if cancelled.</param>
public sealed record GatewayDialogResult(SshGatewayDto Gateway, bool Saved);
