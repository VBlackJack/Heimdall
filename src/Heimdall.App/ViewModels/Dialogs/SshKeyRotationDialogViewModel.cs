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
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.ViewModels.Dialogs;

/// <summary>
/// View-model driving the 5-step guided SSH key rotation wizard with isolated new-key verification,
/// profile persistence BEFORE old-key removal (eliminating lockout windows), and atomic old-key cleanup.
/// </summary>
public sealed partial class SshKeyRotationDialogViewModel : ObservableObject
{
    public sealed record AlgorithmOption(SshKeyAlgorithm Algorithm, string DisplayName);

    private readonly IServiceProvider _services;
    private readonly ServerProfileDto _target;
    private readonly string? _ownKeyPath;
    private readonly AppSettings _settings;
    private readonly LocalizationManager _localizer;
    private readonly string? _oldPublicKeyLine;
    private CancellationTokenSource? _cts;

    public SshKeyRotationDialogViewModel(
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

        Algorithms =
        [
            new AlgorithmOption(SshKeyAlgorithm.Ed25519, _localizer["SshKeyRotateAlgoEd25519Recommended"]),
            new AlgorithmOption(SshKeyAlgorithm.EcdsaP256, "ECDSA P-256"),
            new AlgorithmOption(SshKeyAlgorithm.EcdsaP384, "ECDSA P-384"),
            new AlgorithmOption(SshKeyAlgorithm.Rsa4096, "RSA 4096")
        ];
        _selectedAlgorithm = Algorithms[0];

        int port = _target.SshPort > 0 ? _target.SshPort : DefaultPorts.Ssh;
        TargetSummary = $"{_target.DisplayName} ({_target.RemoteServer}:{port})";
        CurrentKeyDisplay = string.IsNullOrWhiteSpace(_target.SshKeyPath)
            ? _localizer["SshKeyRotateNoCurrentKey"]
            : _target.SshKeyPath;

        _oldPublicKeyLine = SshKeyRotationOtherUsersMatcher.TryReadPublicKeyLine(_target.SshKeyPath);
        CanRemoveOldKey = _oldPublicKeyLine is not null;
        // Other sessions of the folder log in with this key: removing it must be a deliberate choice.
        HasFolderKeyNotice = CanRemoveOldKey && FolderUsesKey(_target, _settings.GroupDefaults);
        _removeOldKeyFromServer = CanRemoveOldKey && !HasFolderKeyNotice;
        _newPrivateKeyPath = SuggestNewKeyPath(_target);
    }

    public IReadOnlyList<AlgorithmOption> Algorithms { get; }

    public string TargetSummary { get; }

    public string CurrentKeyDisplay { get; }

    public bool CanRemoveOldKey { get; }

    /// <summary>The old key is the one the profile's folder hands out, so the box starts unticked and says why.</summary>
    public bool HasFolderKeyNotice { get; }

    [ObservableProperty]
    private AlgorithmOption _selectedAlgorithm;

    [ObservableProperty]
    private string _newPrivateKeyPath;

    public string NewKeyPassphrase { get; set; } = string.Empty;

    [ObservableProperty]
    private bool _removeOldKeyFromServer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditOptions))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private bool _completed;

    [ObservableProperty]
    private bool _hasStarted;

    [ObservableProperty]
    private string _progressLog = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    public bool CanEditOptions => !IsRunning && !Completed;

    public bool CanStart => !IsRunning && !Completed;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool Succeeded { get; private set; }

    /// <summary>The other profiles the rotation moved to the new key; their rows need a refresh.</summary>
    internal IReadOnlyList<string> MovedProfileIds { get; private set; } = [];

    public event Action<bool>? CloseRequested;

    public void CancelActiveRotation()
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
    private void CancelOrClose()
    {
        if (IsRunning)
        {
            _cts?.Cancel();
            return;
        }

        CloseRequested?.Invoke(Succeeded);
    }

    [RelayCommand]
    private async Task StartRotationAsync()
    {
        if (IsRunning || Completed)
        {
            return;
        }

        var configManager = _services.GetService<IConfigManager>();
        var dialogService = _services.GetService<IDialogService>();
        var hostKeyStore = _services.GetService<HostKeyStore>();
        var hostKeyVerifier = _services.GetService<IHostKeyVerifier>();
        var tunnelService = _services.GetService<ITunnelService>();

        if (configManager is null || dialogService is null || hostKeyStore is null || hostKeyVerifier is null)
        {
            ReportError(_localizer["ToolSshKeyGenDeployNoServers"]);
            return;
        }

        string privateKeyPath = NewPrivateKeyPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(privateKeyPath))
        {
            ReportError(_localizer["SshKeyRotateOutputPathLabel"]);
            return;
        }

        if (ImportedPathPolicy.IsNetworkOrDevicePath(privateKeyPath))
        {
            ReportError(_localizer["SshKeyRotateErrNetworkPath"]);
            return;
        }

        string fullNewPrivatePath;
        string? fullCurrentKeyPath;
        try
        {
            fullNewPrivatePath = Path.GetFullPath(privateKeyPath);
            fullCurrentKeyPath = string.IsNullOrWhiteSpace(_target.SshKeyPath)
                ? null
                : Path.GetFullPath(_target.SshKeyPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ReportError(_localizer["SshKeyRotateErrInvalidPath"]);
            return;
        }

        string publicKeyPath = fullNewPrivatePath + ".pub";
        if (File.Exists(fullNewPrivatePath)
            || File.Exists(publicKeyPath)
            || (fullCurrentKeyPath is not null
                && string.Equals(fullNewPrivatePath, fullCurrentKeyPath, StringComparison.OrdinalIgnoreCase)))
        {
            ReportError(_localizer["SshKeyRotateErrOutputExists"]);
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        IsRunning = true;
        HasStarted = true;
        StatusMessage = string.Empty;
        IsStatusError = false;
        ProgressLog = string.Empty;

        TunnelLease? tunnelLease = null;
        bool wroteNewKeyFiles = false;
        bool newKeyReferenced = false;
        try
        {
            // Step 1: Generate new key pair & write to new files (never overwrite old key in place).
            AppendStep(_localizer["SshKeyRotateStepGenerate"]);
            string comment = $"{_target.SshUsername}@{_target.RemoteServer}-rotated-{DateTime.UtcNow:yyyyMMdd}";
            string newKeyPassphrase = NewKeyPassphrase;

            // Sealed before anything is written or deployed: an idle lock during the run drops the
            // vault key, and sealing at save time would then fail with the new key on the server.
            string? sealedNewKeyPassphrase = string.IsNullOrEmpty(newKeyPassphrase)
                ? null
                : CredentialProtector.Protect(newKeyPassphrase);
            GeneratedSshKeyPair pair = await Task.Run(
                () => SshKeyPairGenerator.Generate(
                    SelectedAlgorithm.Algorithm,
                    comment,
                    newKeyPassphrase,
                    SshPrivateKeyFormat.OpenSsh),
                ct).ConfigureAwait(true);

            string? dir = Path.GetDirectoryName(fullNewPrivatePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            SshKeyFileWriter.WritePrivateKey(fullNewPrivatePath, pair.PrivateKey);
            SshKeyFileWriter.WritePublicKey(publicKeyPath, pair.PublicKeyOpenSsh);
            wroteNewKeyFiles = true;

            // Prepare optional gateway tunnel lease once for deploy + verify + cleanup.
            int targetPort = _target.SshPort > 0 ? _target.SshPort : DefaultPorts.Ssh;
            string connectHost = _target.RemoteServer;
            int connectPort = targetPort;
            string? logicalHost = null;
            int? logicalPort = null;

            if (SshGatewayRoute.GatewayIdFor(_target, _settings.GroupDefaults) is not null)
            {
                if (tunnelService is null)
                {
                    ReportError(_localizer[SshLocalizationKeys.ErrorTunnelFailed]);
                    return;
                }

                var tunnelOutcome = await tunnelService.SetupTunnelIfNeededAsync(
                    ProfileExecutionTrust.WithoutUnconfirmedRemoteForward(_target),
                    targetPort,
                    _settings,
                    ct).ConfigureAwait(true);
                if (!tunnelOutcome.Success)
                {
                    ReportError(tunnelOutcome.ErrorMessage ?? _localizer[SshLocalizationKeys.ErrorTunnelFailed]);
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

            // Steps 2-5 run in the workflow, which orders them: the old key leaves the server only
            // after the new key is verified and every entry the user chose to move is saved.
            var steps = new RotationSteps(
                this,
                new RotationContext(
                    configManager,
                    dialogService,
                    hostKeyStore,
                    hostKeyVerifier,
                    fullNewPrivatePath,
                    pair,
                    newKeyPassphrase,
                    sealedNewKeyPassphrase,
                    targetPort,
                    connectHost,
                    connectPort,
                    logicalHost,
                    logicalPort));
            var workflow = new SshKeyRotationWorkflow(steps);
            SshKeyRotationOutcome outcome = await workflow.RunAsync(
                    RemoveOldKeyFromServer && _oldPublicKeyLine is not null,
                    ct)
                .ConfigureAwait(true);

            newKeyReferenced = outcome.NewKeyReferenced;
            Succeeded = outcome.NewKeyReferenced;
            MovedProfileIds = outcome.MovedProfileIds ?? [];
            ApplyOutcome(outcome, pair.Fingerprint);
        }
        catch (OperationCanceledException)
        {
            ReportError(_localizer["SshKeyRotateCancelled"]);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[SshKeyRotation] rotation failed: {SshDialogFailureText.LogDetail(ex)}");
            ReportError(SshDialogFailureText.Describe(ex, _localizer, _target.RemoteServer));
        }
        finally
        {
            if (wroteNewKeyFiles && !newKeyReferenced)
            {
                TryDeleteOrphanedKeyFile(fullNewPrivatePath);
                TryDeleteOrphanedKeyFile(publicKeyPath);
            }

            tunnelLease?.Dispose();
            _cts?.Dispose();
            _cts = null;
            IsRunning = false;
        }
    }

    private void ApplyOutcome(SshKeyRotationOutcome outcome, string fingerprint)
    {
        switch (outcome.Kind)
        {
            case SshKeyRotationOutcomeKind.Failed:
                switch (outcome.FailedStep)
                {
                    case SshKeyRotationFailedStep.Verify when outcome.StepResult is not null:
                        ReportError(FormatRotationStepError(outcome.StepResult, verifyStep: true));
                        break;
                    case SshKeyRotationFailedStep.Save:
                        ReportError(_localizer["SshKeyRotateErrProfileSaveFailed"]);
                        break;
                }

                // A failed deploy was reported by the step that ran it.
                return;

            case SshKeyRotationOutcomeKind.Rotated:
                CompleteWith(isError: false, _localizer["SshKeyRotateSuccess"], fingerprint);
                return;

            case SshKeyRotationOutcomeKind.RotatedOldKeyKeptByChoice:
                CompleteWith(isError: false, _localizer["SshKeyRotateSuccessOldKeptByChoice"], fingerprint);
                return;

            case SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete:
                CompleteWith(isError: true, _localizer["SshKeyRotateSuccessOldKeptSaveIncomplete"], fingerprint);
                return;

            case SshKeyRotationOutcomeKind.RotatedRemovalInterrupted:
                CompleteWith(isError: true, _localizer["SshKeyRotateRemovalInterrupted"], fingerprint);
                return;

            case SshKeyRotationOutcomeKind.RotatedRemovalFailed:
                CompleteWith(
                    isError: true,
                    _localizer["SshKeyRotatePartialSuccess"],
                    outcome.StepResult is null
                        ? _localizer["SshKeyRotateErrVerifyFailed"]
                        : FormatRotationStepError(outcome.StepResult, verifyStep: false));
                return;
        }
    }

    private void CompleteWith(bool isError, string format, string argument)
    {
        Completed = true;
        IsStatusError = isError;
        StatusMessage = string.Format(CultureInfo.CurrentCulture, format, argument);
    }

    private static void TryDeleteOrphanedKeyFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            FileLogger.Debug($"[SshKeyRotation] failed to delete an orphaned key file: {ex.GetType().Name}");
        }
    }

    private void AppendStep(string line)
    {
        ProgressLog = string.IsNullOrEmpty(ProgressLog)
            ? line
            : ProgressLog + Environment.NewLine + line;
    }

    private void ReportError(string error)
    {
        IsStatusError = true;
        StatusMessage = string.Format(
            CultureInfo.CurrentCulture,
            _localizer["SshKeyRotateFailed"],
            error);
    }

    private string FormatRotationStepError(SshKeyRotationStepResult result, bool verifyStep)
    {
        string message = FormatRotationStepFailure(result, verifyStep);

        // Only the verification runs before the old key is touched, so only there is it true that
        // the old key is still exactly as it was.
        return verifyStep
            ? message + " " + _localizer["SshKeyRotateOldKeyUnchanged"]
            : message;
    }

    private string FormatRotationStepFailure(SshKeyRotationStepResult result, bool verifyStep) => result.ErrorCode switch
    {
        SshKeyRotationErrorCode.SymlinkRefused => _localizer["SshKeyRotateErrSymlinkRefused"],
        SshKeyRotationErrorCode.InvariantFailed => _localizer["SshKeyRotateErrInvariantFailed"],
        SshKeyRotationErrorCode.KeyNotFound => _localizer["SshKeyRotateErrKeyNotFound"],
        SshKeyRotationErrorCode.OldKeyStillInSecondFile => _localizer["SshKeyRotateErrStillInSecondFile"],
        SshKeyRotationErrorCode.NoAwk => _localizer["SshKeyRotateErrNoAwk"],
        SshKeyRotationErrorCode.NoRemoteResult => _localizer["SshKeyRotateErrNoRemoteResult"],
        SshKeyRotationErrorCode.VerificationFailed => _localizer["SshKeyRotateErrVerifyFailed"],
        SshKeyRotationErrorCode.RemoteCommandFailed when result.ExitStatus is { } exitCode =>
            string.Format(CultureInfo.CurrentCulture, _localizer["SshKeyRotateErrRemoteExit"], exitCode),
        SshKeyRotationErrorCode.RemoteCommandFailed => _localizer["SshAuthKeysErrRemoteRefused"],
        SshKeyRotationErrorCode.ConnectionFailed when verifyStep && IsAuthenticationRefusal(result.Failure) =>
            _localizer["SshKeyRotateErrVerifyFailed"],
        SshKeyRotationErrorCode.ConnectionFailed => SshDialogFailureText.ForConnectionFailure(result.Failure, _localizer, _target.RemoteServer),
        _ => SshDialogFailureText.Fixed(_localizer, connectionFailed: false)
    };

    private static bool IsAuthenticationRefusal(SshFailureInfo? failure) => failure?.Code is
        SshFailureCode.AuthRejected
        or SshFailureCode.KeyRejected
        or SshFailureCode.PasswordRejected
        or SshFailureCode.NoSupportedAuth
        or SshFailureCode.TooManyAuthFailures
        or SshFailureCode.PassphraseRejected
        or SshFailureCode.KeyboardInteractiveNoPassword
        or SshFailureCode.KeyboardInteractiveUnsupportedPrompt;

    private static bool FolderUsesKey(ServerProfileDto target, IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults)
    {
        if (string.IsNullOrWhiteSpace(target.Group)
            || string.IsNullOrWhiteSpace(target.SshKeyPath)
            || SharedSessionIds.IsSharedProfile(target))
        {
            return false;
        }

        string? folderKey = GroupDefaultsDto.Resolve(target.Group, groupDefaults).SshKeyPath;
        if (string.IsNullOrWhiteSpace(folderKey))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(folderKey.Trim()),
                Path.GetFullPath(target.SshKeyPath.Trim()),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Two paths that cannot be resolved are compared as written.
            return string.Equals(folderKey.Trim(), target.SshKeyPath.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string SuggestNewKeyPath(ServerProfileDto target)
    {
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(target.SshKeyPath))
        {
            string? dir = Path.GetDirectoryName(target.SshKeyPath);
            string baseName = Path.GetFileNameWithoutExtension(target.SshKeyPath);
            if (!string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(baseName))
            {
                return Path.Combine(dir, $"{baseName}_rotated_{stamp}");
            }
        }

        string sshDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".ssh");
        string safeHost = new string((target.RemoteServer ?? "host")
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_')
            .ToArray());
        return Path.Combine(sshDir, $"id_ed25519_{safeHost}_{stamp}");
    }
}
