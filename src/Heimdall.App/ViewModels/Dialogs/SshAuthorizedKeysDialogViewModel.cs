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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.ViewModels.Dialogs;

/// <summary>
/// View-model driving the remote <c>~/.ssh/authorized_keys</c> manager modal dialog.
/// Lists, adds (with optional OpenSSH restrictions), and safely removes authorized keys over
/// direct or gateway-routed SSH connections.
/// </summary>
public sealed partial class SshAuthorizedKeysDialogViewModel : ObservableObject
{
    private readonly IServiceProvider _services;
    private readonly ServerProfileDto _target;
    private readonly string? _ownKeyPath;
    private readonly AppSettings _settings;
    private readonly LocalizationManager _localizer;
    private CancellationTokenSource? _cts;
    private string? _cachedPromptedPassword;
    private AuthorizedKeysFileSource _filesSource = AuthorizedKeysFileSource.Default;

    public SshAuthorizedKeysDialogViewModel(
        IServiceProvider services,
        ServerProfileDto target,
        AppSettings settings,
        LocalizationManager localizer)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ArgumentNullException.ThrowIfNull(target);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        // Read before the folder's values are applied: an inherited key may not be on this server yet.
        _ownKeyPath = target.SshKeyPath;
        _target = SshKeyRotationOtherUsersMatcher.Effective(target, settings.GroupDefaults);
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));

        int port = _target.SshPort > 0 ? _target.SshPort : DefaultPorts.Ssh;
        TargetSummary = $"{_target.DisplayName} ({_target.RemoteServer}:{port})";
    }

    public string TargetSummary { get; }

    public string PublicKeyFileFilter => _localizer["TreeCtxDeploySshKeyPubFilter"];

    public ObservableCollection<AuthorizedKeyEntry> Entries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    private AuthorizedKeyEntry? _selectedEntry;

    [ObservableProperty]
    private string _newPublicKeyLine = string.Empty;

    [ObservableProperty]
    private string _newKeyOptions = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    public bool CanInteract => !IsBusy;

    public bool CanRemoveSelected => !IsBusy && SelectedEntry is not null;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    /// <summary>Which files were inspected and where that list came from; empty until a list was read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspectedFilesText))]
    private string _inspectedFilesText = string.Empty;

    public bool HasInspectedFilesText => !string.IsNullOrWhiteSpace(InspectedFilesText);

    public void CancelActiveOperation()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunWithConnectionAsync(async (connParams, hostKeyStore, hostKeyVerifier, ct) =>
        {
            var result = await SshAuthorizedKeysService.ListAsync(connParams, hostKeyStore, hostKeyVerifier, ct)
                .ConfigureAwait(true);

            if (!result.Success)
            {
                if (result.ErrorCode == SshAuthorizedKeysErrorCode.ConnectionFailed)
                {
                    _cachedPromptedPassword = null;
                }

                ReportStatus(FormatError(result.ErrorCode, null, result.Failure), isError: true);
                return;
            }

            ApplyList(result);

            ReportStatus(
                _localizer.FormatCount(
                    Entries.Count,
                    "SshAuthKeysStatusLoadedOne",
                    "SshAuthKeysStatusLoaded",
                    Entries.Count),
                isError: false);
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task AddKeyAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!SshPublicKeyDeployer.TryValidatePublicKeyLine(NewPublicKeyLine, out string normalizedKey))
        {
            ReportStatus(_localizer["ToolSshKeyDeployErrInvalidKey"], isError: true);
            return;
        }

        if (!SshAuthorizedKeysService.TryValidateOptions(NewKeyOptions, out string normalizedOptions))
        {
            ReportStatus(_localizer["SshAuthKeysErrInvalidOptions"], isError: true);
            return;
        }

        await RunWithConnectionAsync(async (connParams, hostKeyStore, hostKeyVerifier, ct) =>
        {
            var (addResult, listResult) = await SshAuthorizedKeysService.AddKeyAndListAsync(
                    connParams,
                    NewPublicKeyLine,
                    NewKeyOptions,
                    hostKeyStore,
                    hostKeyVerifier,
                    ct)
                .ConfigureAwait(true);

            if (!addResult.Success)
            {
                if (addResult.ErrorCode == SshAuthorizedKeysErrorCode.ConnectionFailed)
                {
                    _cachedPromptedPassword = null;
                }

                ReportStatus(FormatError(addResult.ErrorCode, addResult.ExitStatus, addResult.Failure, addResult.PrimaryFileNotInspected), isError: true);
                return;
            }

            if (listResult is { Success: true })
            {
                ApplyList(listResult);
            }

            if (addResult.PresentWithOtherOptions)
            {
                // Nothing was written: the key is there with other options. Offer the restricted replacement.
                await OfferReplaceAsync(
                        connParams,
                        hostKeyStore,
                        hostKeyVerifier,
                        normalizedKey,
                        normalizedOptions,
                        listResult,
                        ct)
                    .ConfigureAwait(true);
                return;
            }

            NewPublicKeyLine = string.Empty;
            NewKeyOptions = string.Empty;

            ReportStatus(
                _localizer[addResult.AlreadyPresent ? "SshAuthKeysStatusAlreadyExists" : "SshAuthKeysStatusAdded"],
                isError: false);
        }).ConfigureAwait(true);
    }

    private async Task OfferReplaceAsync(
        SshConnectionParams connParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        string normalizedKey,
        string normalizedOptions,
        SshAuthorizedKeysListResult? currentList,
        CancellationToken ct)
    {
        var dialogService = _services.GetService<IDialogService>();
        if (dialogService is null)
        {
            return;
        }

        string[] keyParts = normalizedKey.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string fingerprint = currentList?.Entries
            .FirstOrDefault(e => string.Equals(e.KeyType, keyParts[0], StringComparison.Ordinal)
                && string.Equals(e.KeyBase64, keyParts[1], StringComparison.Ordinal))
            ?.Fingerprint ?? keyParts[1];

        bool replace = await dialogService.ShowConfirmAsync(
                _localizer["SshAuthKeysDialogTitle"],
                _localizer.Format("SshAuthKeysConfirmReplace", fingerprint, normalizedOptions),
                "warning",
                _localizer["SshAuthKeysBtnReplace"],
                _localizer["BtnCancel"])
            .ConfigureAwait(true);
        if (!replace)
        {
            ReportStatus(_localizer["SshAuthKeysStatusAlreadyExists"], isError: false);
            return;
        }

        var (replaceResult, replaceList) = await SshAuthorizedKeysService.ReplaceKeyAndListAsync(
                connParams,
                NewPublicKeyLine,
                normalizedOptions,
                hostKeyStore,
                hostKeyVerifier,
                ct)
            .ConfigureAwait(true);

        if (replaceList is { Success: true })
        {
            ApplyList(replaceList);
        }

        AuthorizedKeysReplaceOutcomeKind outcome = AuthorizedKeysReplaceOutcome.Classify(replaceResult);
        if (outcome == AuthorizedKeysReplaceOutcomeKind.OldLineKept)
        {
            // The restricted line is written: the form is done, but the old line is still in another file.
            NewPublicKeyLine = string.Empty;
            NewKeyOptions = string.Empty;
            ReportStatus(
                _localizer.Format("SshAuthKeysStatusReplacedKeptOld", AuthorizedKeysFileResolver.FormatDisplayPath(replaceResult.WrittenToDisplay ?? string.Empty), AuthorizedKeysFileResolver.FormatDisplayPath(replaceResult.KeptInDisplay ?? string.Empty)),
                isError: true);
            return;
        }

        if (outcome == AuthorizedKeysReplaceOutcomeKind.Failed && replaceResult.NotInspected.Count > 0)
        {
            string unread = string.Join(", ", replaceResult.NotInspected.Select(AuthorizedKeysFileResolver.FormatDisplayPath));
            ReportStatus(_localizer.Format("SshAuthKeysFilesNotInspected", unread), isError: true);
            return;
        }

        if (outcome == AuthorizedKeysReplaceOutcomeKind.Failed)
        {
            if (replaceResult.ErrorCode == SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                _cachedPromptedPassword = null;
            }

            ReportStatus(FormatError(replaceResult.ErrorCode, replaceResult.ExitStatus, replaceResult.Failure, replaceResult.PrimaryFileNotInspected), isError: true);
            return;
        }

        NewPublicKeyLine = string.Empty;
        NewKeyOptions = string.Empty;
        if (outcome == AuthorizedKeysReplaceOutcomeKind.ReplacedWithUninspectedFiles)
        {
            string skipped = string.Join(", ", replaceResult.NotInspected.Select(AuthorizedKeysFileResolver.FormatDisplayPath));
            ReportStatus(_localizer.Format("SshAuthKeysStatusReplacedNotInspected", skipped), isError: true);
            return;
        }

        ReportStatus(_localizer["SshAuthKeysStatusReplaced"], isError: false);
    }

    private void ApplyList(SshAuthorizedKeysListResult result)
    {
        _filesSource = result.FilesSource;
        string? ignoredNote = result.FilesSource == AuthorizedKeysFileSource.Effective
            ? null
            : _localizer["SshAuthKeysFileNoteMayBeIgnored"];

        Entries.Clear();
        foreach (var entry in result.Entries)
        {
            Entries.Add(
                ignoredNote is not null
                && string.Equals(entry.SourceFile, AuthorizedKeysFileResolver.DefaultSecondaryPath, StringComparison.Ordinal)
                    ? entry with { FileNote = ignoredNote }
                    : entry);
        }

        InspectedFilesText = BuildInspectedFilesText(result);
    }

    private string BuildInspectedFilesText(SshAuthorizedKeysListResult result)
    {
        string files = string.Join(", ", result.InspectedFiles.Select(AuthorizedKeysFileResolver.FormatDisplayPath));
        string text = result.FilesSource switch
        {
            AuthorizedKeysFileSource.Disabled => _localizer["SshAuthKeysFilesDisabled"],
            AuthorizedKeysFileSource.Effective => _localizer.Format("SshAuthKeysFilesInspected", files),
            AuthorizedKeysFileSource.EffectiveUnsupported => _localizer.Format("SshAuthKeysFilesInspectedUnsupported", files),
            _ => _localizer.Format("SshAuthKeysFilesInspectedDefault", files)
        };

        if (result.NotInspected.Count > 0)
        {
            string skipped = string.Join(", ", result.NotInspected.Select(AuthorizedKeysFileResolver.FormatDisplayPath));
            text += Environment.NewLine + _localizer.Format("SshAuthKeysFilesNotInspected", skipped);
        }

        return text;
    }

    [RelayCommand]
    private async Task RemoveSelectedAsync()
    {
        if (IsBusy || SelectedEntry is not { } targetEntry)
        {
            return;
        }

        var dialogService = _services.GetService<IDialogService>();
        if (dialogService is null)
        {
            return;
        }

        // Other files count when the server really reads them all, and the primary file counts for the secondary one by default (AuthorizedKeysScopeRules.CountsForLastKey).
        bool isLastKey = AuthorizedKeysScopeRules.IsLastKey(Entries, targetEntry, _filesSource);
        // The per-file guard names the file the key lives in (its display path, never the expanded
        // remote path, which can carry the remote user name); across every file there is no single file to name.
        string confirmMessage = isLastKey
            ? (_filesSource == AuthorizedKeysFileSource.Effective
                ? _localizer.Format("SshAuthKeysConfirmRemoveLast", targetEntry.Fingerprint)
                : _localizer.Format("SshAuthKeysConfirmRemoveLastInFile", targetEntry.Fingerprint, targetEntry.DisplayFilePath))
            : _localizer.Format("SshAuthKeysConfirmRemove", targetEntry.Fingerprint);

        bool confirmed = await dialogService.ShowConfirmAsync(
                _localizer["SshAuthKeysDialogTitle"],
                confirmMessage,
                "warning",
                _localizer["SshAuthKeysBtnRemove"],
                _localizer["BtnCancel"])
            .ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        await RunWithConnectionAsync(async (connParams, hostKeyStore, hostKeyVerifier, ct) =>
        {
            var (removeResult, listResult) = await SshAuthorizedKeysService.RemoveKeyAndListAsync(
                    connParams,
                    targetEntry.KeyType,
                    targetEntry.KeyBase64,
                    allowRemoveLastKey: isLastKey,
                    hostKeyStore,
                    hostKeyVerifier,
                    ct,
                    exactRawLine: targetEntry.RawLine,
                    authorizedKeysFile: targetEntry.SourceFile)
                .ConfigureAwait(true);

            if (!removeResult.Success)
            {
                if (removeResult.ErrorCode == SshAuthorizedKeysErrorCode.ConnectionFailed)
                {
                    _cachedPromptedPassword = null;
                }

                // A key that was not there still comes with a fresh list: the view of the file was stale.
                if (listResult is { Success: true })
                {
                    ApplyList(listResult);
                }

                int identityLines = AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(
                    removeResult,
                    targetEntry,
                    listResult is { Success: true } ? listResult.Entries : null);
                if (identityLines > 0 && listResult is { Success: true })
                {
                    // The exact attempt ran and failed because the line holds a byte that is not valid UTF-8.
                    await OfferRemoveEveryLineAsync(
                            connParams,
                            hostKeyStore,
                            hostKeyVerifier,
                            targetEntry,
                            listResult,
                            identityLines,
                            dialogService,
                            ct)
                        .ConfigureAwait(true);
                    return;
                }

                ReportStatus(FormatError(removeResult.ErrorCode, removeResult.ExitStatus, removeResult.Failure, removeResult.PrimaryFileNotInspected), isError: true);
                return;
            }

            if (listResult is { Success: true })
            {
                ApplyList(listResult);
            }

            ReportStatus(_localizer.Format("SshAuthKeysStatusRemovedFrom", targetEntry.DisplayFile), isError: false);
        }).ConfigureAwait(true);
    }

    // Explicit, confirmed fallback for a line that cannot be matched byte for byte: removes every line that
    // carries the same key in that file. Never run without the user's answer.
    private async Task OfferRemoveEveryLineAsync(
        SshConnectionParams connParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier hostKeyVerifier,
        AuthorizedKeyEntry targetEntry,
        SshAuthorizedKeysListResult freshList,
        int lineCount,
        IDialogService dialogService,
        CancellationToken ct)
    {
        int inScope = AuthorizedKeysScopeRules.KeysInScope(freshList.Entries, targetEntry.SourceFile, freshList.FilesSource);
        bool leavesNoKey = inScope - lineCount <= 0;
        string message = _localizer.Format(
            leavesNoKey ? "SshAuthKeysConfirmRemoveEveryLast" : "SshAuthKeysConfirmRemoveEvery",
            targetEntry.Fingerprint,
            targetEntry.DisplayFile,
            lineCount);

        bool confirmed = await dialogService.ShowConfirmAsync(
                _localizer["SshAuthKeysDialogTitle"],
                message,
                "warning",
                _localizer["SshAuthKeysBtnRemoveEvery"],
                _localizer["BtnCancel"])
            .ConfigureAwait(true);
        if (!confirmed)
        {
            ReportStatus(FormatError(SshAuthorizedKeysErrorCode.KeyNotFound, null, null), isError: true);
            return;
        }

        var (identityResult, identityList) = await SshAuthorizedKeysService.RemoveKeyAndListAsync(
                connParams,
                targetEntry.KeyType,
                targetEntry.KeyBase64,
                allowRemoveLastKey: leavesNoKey,
                hostKeyStore,
                hostKeyVerifier,
                ct,
                exactRawLine: null,
                authorizedKeysFile: targetEntry.SourceFile)
            .ConfigureAwait(true);

        if (identityList is { Success: true })
        {
            ApplyList(identityList);
        }

        if (!identityResult.Success)
        {
            if (identityResult.ErrorCode == SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                _cachedPromptedPassword = null;
            }

            ReportStatus(FormatError(identityResult.ErrorCode, identityResult.ExitStatus, identityResult.Failure, identityResult.PrimaryFileNotInspected), isError: true);
            return;
        }

        ReportStatus(_localizer.Format("SshAuthKeysStatusRemovedFrom", targetEntry.DisplayFile), isError: false);
    }

    private async Task RunWithConnectionAsync(
        Func<SshConnectionParams, HostKeyStore, IHostKeyVerifier, CancellationToken, Task> action)
    {
        var dialogService = _services.GetService<IDialogService>();
        var hostKeyStore = _services.GetService<HostKeyStore>();
        var hostKeyVerifier = _services.GetService<IHostKeyVerifier>();
        var tunnelService = _services.GetService<ITunnelService>();

        if (dialogService is null || hostKeyStore is null || hostKeyVerifier is null)
        {
            ReportStatus(_localizer["ToolSshKeyGenDeployNoServers"], isError: true);
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        IsBusy = true;
        TunnelLease? tunnelLease = null;
        try
        {
            int targetPort = _target.SshPort > 0 ? _target.SshPort : DefaultPorts.Ssh;
            string? password = _cachedPromptedPassword ?? ConnectionHelpers.DecryptPassword(_target.SshPasswordEncrypted);
            string? passphrase = ConnectionHelpers.DecryptPassword(_target.SshKeyPassphraseEncrypted);

            if (string.IsNullOrEmpty(password))
            {
                password = await SshPublicKeyDeployUiHelper.TryResolveExternalSshPasswordAsync(
                    _services,
                    _target,
                    _settings,
                    targetPort,
                    ct).ConfigureAwait(true);
            }

            if (string.IsNullOrEmpty(password)
                && string.IsNullOrWhiteSpace(_ownKeyPath)
                && string.IsNullOrWhiteSpace(_target.SshAgentKeyFingerprint))
            {
                bool hasAgentKeys = false;
                try
                {
                    hasAgentKeys = SshAgentRegistry.CreateDefault(_settings.SshAgentPreference)
                        .Observe().OfferableIdentityCount > 0;
                }
                catch (Exception)
                {
                    hasAgentKeys = false;
                }

                if (!hasAgentKeys)
                {
                    var endpoint = string.IsNullOrWhiteSpace(_target.SshUsername)
                        ? _target.RemoteServer
                        : $"{_target.SshUsername}@{_target.RemoteServer}";
                    password = await dialogService.ShowPasswordInputAsync(
                        _localizer["DialogSshPasswordPromptTitle"],
                        _localizer.Format("DialogSshPasswordPromptMessage", endpoint),
                        ct).ConfigureAwait(true);
                    if (password is null)
                    {
                        return;
                    }

                    _cachedPromptedPassword = password;
                }
            }

            string connectHost = _target.RemoteServer;
            int connectPort = targetPort;
            string? logicalHost = null;
            int? logicalPort = null;

            if (SshGatewayRoute.GatewayIdFor(_target, _settings.GroupDefaults) is not null)
            {
                if (tunnelService is null)
                {
                    ReportStatus(_localizer[SshLocalizationKeys.ErrorTunnelFailed], isError: true);
                    return;
                }

                var tunnelOutcome = await tunnelService.SetupTunnelIfNeededAsync(
                    ProfileExecutionTrust.WithoutUnconfirmedRemoteForward(_target),
                    targetPort,
                    _settings,
                    ct).ConfigureAwait(true);
                if (!tunnelOutcome.Success)
                {
                    ReportStatus(tunnelOutcome.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed], isError: true);
                    return;
                }

                if (tunnelOutcome.UsesTunnel && tunnelOutcome.Port > 0)
                {
                    tunnelLease = new TunnelLease(
                        tunnelService,
                        usesTunnel: true,
                        localPort: tunnelOutcome.Port,
                        leaseId: tunnelOutcome.TunnelLeaseId);
                    connectHost = tunnelOutcome.Host;
                    connectPort = tunnelOutcome.Port;
                    logicalHost = _target.RemoteServer;
                    logicalPort = targetPort;
                }
            }

            var connParams = new SshConnectionParams
            {
                Host = connectHost,
                Port = connectPort,
                LogicalHost = logicalHost,
                LogicalPort = logicalPort,
                Username = _target.SshUsername ?? string.Empty,
                KeyPath = string.IsNullOrWhiteSpace(_target.SshKeyPath) ? null : _target.SshKeyPath,
                KeyIsInherited = SshKeyRotationOtherUsersMatcher.IsKeyInherited(_ownKeyPath, _target),
                CertificatePath = string.IsNullOrWhiteSpace(_target.SshCertificatePath) ? null : _target.SshCertificatePath,
                Password = password,
                KeyPassphrase = passphrase,
                SshAgentPreference = _settings.SshAgentPreference,
                AgentKeyFingerprint = _target.SshAgentKeyFingerprint,
                UseLegacyPasswordAsKeyPassphrase = _target.UsesLegacySshCredentialMapping,
                LegacyCredentialName = _target.DisplayName,
                ProfileId = _target.InventoryProfileId,
                CryptoPolicy = SshCryptoPolicyResolver.Resolve(_target.SshCryptoPolicy, _settings.SshCryptoPolicy),
                ProxyType = logicalHost is not null ? SshProxyType.None : _target.SshProxyType,
                ProxyHost = logicalHost is not null || string.IsNullOrWhiteSpace(_target.SshProxyHost) ? null : _target.SshProxyHost.Trim(),
                ProxyPort = logicalHost is not null ? 0 : _target.SshProxyPort,
                ProxyUsername = logicalHost is not null || string.IsNullOrWhiteSpace(_target.SshProxyUsername) ? null : _target.SshProxyUsername.Trim(),
                ProxyPassword = logicalHost is not null ? null : ConnectionHelpers.DecryptPassword(_target.SshProxyPasswordEncrypted),
                OnBeforeAgentSign = SshAgentSignConfirmHelper.BuildBeforeSignNotification(_localizer, reportStatus: null),
                ConfirmAgentSign = SshAgentSignConfirmHelper.BuildConfirmCallback(
                    _settings,
                    _target.RemoteServer,
                    targetPort,
                    _localizer,
                    ct),
                AuthenticationTimeout = TimeSpan.FromMinutes(2),
                KeyboardInteractiveResponder = request => dialogService.ShowPasswordInputAsync(
                    _localizer[SshLocalizationKeys.InteractivePromptTitle],
                    string.Format(
                        CultureInfo.CurrentCulture,
                        _localizer[SshLocalizationKeys.InteractivePromptMessage],
                        _target.RemoteServer,
                        _target.SshUsername ?? string.Empty,
                        ServerPromptText.Sanitize(request)),
                    ct).GetAwaiter().GetResult()
            };

            await action(connParams, hostKeyStore, hostKeyVerifier, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            ReportStatus(_localizer[SshLocalizationKeys.ErrorSshCancelled], isError: true);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[SshAuthorizedKeys] operation failed: {SshDialogFailureText.LogDetail(ex)}");
            ReportStatus(SshDialogFailureText.Describe(ex, _localizer, _target.RemoteServer), isError: true);
        }
        finally
        {
            tunnelLease?.Dispose();
            IsBusy = false;
        }
    }

    private string FormatError(
        SshAuthorizedKeysErrorCode code,
        int? exitStatus,
        SshFailureInfo? failure,
        bool primaryFileNotInspected = false) => code switch
        {
            SshAuthorizedKeysErrorCode.InvalidPublicKey => _localizer["ToolSshKeyDeployErrInvalidKey"],
            SshAuthorizedKeysErrorCode.InvalidOptions => _localizer["SshAuthKeysErrInvalidOptions"],
            SshAuthorizedKeysErrorCode.SymlinkRefused => _localizer["SshKeyRotateErrSymlinkRefused"],
            SshAuthorizedKeysErrorCode.LastKeyProtected => _localizer["SshAuthKeysErrLastKeyProtected"],
            SshAuthorizedKeysErrorCode.KeyNotFound => _localizer["SshAuthKeysErrKeyNotFound"],
            SshAuthorizedKeysErrorCode.NoAwk => _localizer["SshAuthKeysErrNoAwk"],
            SshAuthorizedKeysErrorCode.NoRemoteResult => _localizer["SshAuthKeysErrNoRemoteResult"],
            SshAuthorizedKeysErrorCode.InvalidTarget => _localizer["SshAuthKeysErrInvalidTarget"],
            SshAuthorizedKeysErrorCode.InvalidTargetControlCharacter => _localizer["SshAuthKeysErrLineHasControlChar"],
            SshAuthorizedKeysErrorCode.FilesDisabled => _localizer["SshAuthKeysErrFilesDisabled"],
            SshAuthorizedKeysErrorCode.RemoteCommandFailed when exitStatus is { } exitCode =>
                string.Format(CultureInfo.CurrentCulture, _localizer["ToolSshKeyDeployErrRemoteExit"], exitCode),
            SshAuthorizedKeysErrorCode.RemoteCommandFailed when primaryFileNotInspected => _localizer["SshAuthKeysErrPrimaryNotInspected"],
            SshAuthorizedKeysErrorCode.RemoteCommandFailed => _localizer["SshAuthKeysErrRemoteRefused"],
            SshAuthorizedKeysErrorCode.ConnectionFailed => SshDialogFailureText.ForConnectionFailure(failure, _localizer, _target.RemoteServer),
            _ => SshDialogFailureText.Fixed(_localizer, connectionFailed: false)
        };

    private void ReportStatus(string message, bool isError)
    {
        IsStatusError = isError;
        StatusMessage = message;
    }
}
