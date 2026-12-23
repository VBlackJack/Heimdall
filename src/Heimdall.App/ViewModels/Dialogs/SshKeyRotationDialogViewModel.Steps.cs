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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.SharedSessions;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.ViewModels.Dialogs;

public sealed partial class SshKeyRotationDialogViewModel
{
    /// <summary>What the steps need from the run that created them.</summary>
    private sealed record RotationContext(
        IConfigManager ConfigManager,
        IDialogService DialogService,
        HostKeyStore HostKeyStore,
        IHostKeyVerifier HostKeyVerifier,
        string FullNewPrivatePath,
        GeneratedSshKeyPair Pair,
        string NewKeyPassphrase,
        int TargetPort,
        string ConnectHost,
        int ConnectPort,
        string? LogicalHost,
        int? LogicalPort);

    /// <summary>The sentence of a rotation refused because of the old key's restrictions.</summary>
    internal static string RestrictionRefusalKey(SshKeyRestrictionRefusal refusal) => refusal switch
    {
        SshKeyRestrictionRefusal.FileNotRead => "SshKeyRotateErrFilesNotRead",
        SshKeyRestrictionRefusal.UnreadableKeyLine => "SshKeyRotateErrKeyLineUnreadable",
        SshKeyRestrictionRefusal.ConflictingOptions => "SshKeyRotateErrConflictingRestrictions",
        SshKeyRestrictionRefusal.ForcedCommandOrCertificate => "SshKeyRotateErrForcedCommand",
        SshKeyRestrictionRefusal.UnusableOptions => "SshKeyRotateErrUnusableRestrictions",
        SshKeyRestrictionRefusal.Expired => "SshKeyRotateErrOldKeyExpired",
        _ => "SshKeyRotateErrListingNotAnswered"
    };

    /// <summary>The progress lines that say what became of the old key's restrictions, with their argument.</summary>
    internal static IReadOnlyList<(string Key, object? Argument)> RestrictionSteps(SshKeyRotationDeployResult result)
    {
        var steps = new List<(string, object?)>();
        if (result.Deployment.AlreadyInstalled)
        {
            // The line that was there keeps whatever it had: nothing to claim.
        }
        else if (!result.OldKeyChecked)
        {
            steps.Add(("SshKeyRotateStepRestrictionsNotChecked", null));
        }
        else if (result.CopiedOptions.Length == 0)
        {
            steps.Add(("SshKeyRotateStepNoRestriction", null));
        }
        else
        {
            steps.Add(("SshKeyRotateStepRestrictionsCopied", result.CopiedOptions));
        }

        if (result.ExpiresOn is { } expiresOn)
        {
            steps.Add(("SshKeyRotateStepExpiry", expiresOn.ToString("d", CultureInfo.CurrentCulture)));
        }

        if (result.HardwareProtectionLost)
        {
            steps.Add(("SshKeyRotateStepHardwareLost", null));
        }

        return steps;
    }

    /// <summary>The side effects of one rotation run, in the order the workflow asks for them.</summary>
    private sealed class RotationSteps(SshKeyRotationDialogViewModel owner, RotationContext context)
        : ISshKeyRotationSteps
    {
        private const int KeepChoiceIndex = 0;
        private const int UpdateChoiceIndex = 1;

        private SshConnectionParams? _deployParams;
        private SshConnectionParams? _isolatedVerifyParams;
        private IReadOnlyDictionary<string, GroupDefaultsDto> _groupDefaults =
            new Dictionary<string, GroupDefaultsDto>();

        private ServerProfileDto Target => owner._target;

        private LocalizationManager Localizer => owner._localizer;

        public async Task<bool> DeployAsync(CancellationToken cancellationToken)
        {
            AppSettings settings = owner._settings;
            owner.AppendStep(Localizer["SshKeyRotateStepDeploy"]);
            var currentPassword = ConnectionHelpers.DecryptPassword(Target.SshPasswordEncrypted);
            var currentPassphrase = ConnectionHelpers.DecryptPassword(Target.SshKeyPassphraseEncrypted);
            if (string.IsNullOrEmpty(currentPassword))
            {
                currentPassword = await SshPublicKeyDeployUiHelper.TryResolveExternalSshPasswordAsync(
                    owner._services,
                    Target,
                    settings,
                    context.TargetPort,
                    cancellationToken).ConfigureAwait(true);
            }

            if (string.IsNullOrEmpty(currentPassword)
                && string.IsNullOrWhiteSpace(owner._ownKeyPath)
                && string.IsNullOrWhiteSpace(Target.SshAgentKeyFingerprint))
            {
                bool hasAgentKeys = false;
                try
                {
                    hasAgentKeys = SshAgentRegistry.CreateDefault(settings.SshAgentPreference)
                        .Observe().OfferableIdentityCount > 0;
                }
                catch (Exception)
                {
                    hasAgentKeys = false;
                }

                if (!hasAgentKeys)
                {
                    var endpoint = string.IsNullOrWhiteSpace(Target.SshUsername)
                        ? Target.RemoteServer
                        : $"{Target.SshUsername}@{Target.RemoteServer}";
                    currentPassword = await context.DialogService.ShowPasswordInputAsync(
                        Localizer["DialogSshPasswordPromptTitle"],
                        Localizer.Format("DialogSshPasswordPromptMessage", endpoint),
                        cancellationToken).ConfigureAwait(true);
                    if (currentPassword is null)
                    {
                        owner.ReportError(Localizer["SshKeyRotateCancelled"]);
                        return false;
                    }
                }
            }

            string? logicalHost = context.LogicalHost;
            _deployParams = new SshConnectionParams
            {
                Host = context.ConnectHost,
                Port = context.ConnectPort,
                LogicalHost = logicalHost,
                LogicalPort = context.LogicalPort,
                Username = Target.SshUsername ?? string.Empty,
                KeyPath = string.IsNullOrWhiteSpace(Target.SshKeyPath) ? null : Target.SshKeyPath,
                KeyIsInherited = SshKeyRotationOtherUsersMatcher.IsKeyInherited(owner._ownKeyPath, Target),
                CertificatePath = string.IsNullOrWhiteSpace(Target.SshCertificatePath) ? null : Target.SshCertificatePath,
                Password = currentPassword,
                KeyPassphrase = currentPassphrase,
                SshAgentPreference = settings.SshAgentPreference,
                AgentKeyFingerprint = Target.SshAgentKeyFingerprint,
                UseLegacyPasswordAsKeyPassphrase = Target.UsesLegacySshCredentialMapping,
                LegacyCredentialName = Target.DisplayName,
                ProfileId = Target.InventoryProfileId,
                CryptoPolicy = SshCryptoPolicyResolver.Resolve(Target.SshCryptoPolicy, settings.SshCryptoPolicy),
                ProxyType = logicalHost is not null ? SshProxyType.None : Target.SshProxyType,
                ProxyHost = logicalHost is not null || string.IsNullOrWhiteSpace(Target.SshProxyHost) ? null : Target.SshProxyHost.Trim(),
                ProxyPort = logicalHost is not null ? 0 : Target.SshProxyPort,
                ProxyUsername = logicalHost is not null || string.IsNullOrWhiteSpace(Target.SshProxyUsername) ? null : Target.SshProxyUsername.Trim(),
                ProxyPassword = logicalHost is not null ? null : ConnectionHelpers.DecryptPassword(Target.SshProxyPasswordEncrypted),
                OnBeforeAgentSign = SshAgentSignConfirmHelper.BuildBeforeSignNotification(Localizer, reportStatus: null),
                ConfirmAgentSign = SshAgentSignConfirmHelper.BuildConfirmCallback(
                    settings,
                    Target.RemoteServer,
                    context.TargetPort,
                    Localizer,
                    cancellationToken),
                AuthenticationTimeout = TimeSpan.FromMinutes(2),
                KeyboardInteractiveResponder = request => context.DialogService.ShowPasswordInputAsync(
                    Localizer[SshLocalizationKeys.InteractivePromptTitle],
                    string.Format(
                        CultureInfo.CurrentCulture,
                        Localizer[SshLocalizationKeys.InteractivePromptMessage],
                        Target.RemoteServer,
                        Target.SshUsername ?? string.Empty,
                        ServerPromptText.Sanitize(request)),
                    cancellationToken).GetAwaiter().GetResult()
            };

            var rotationDeploy = await SshKeyRotator.DeployNewKeyAsync(
                    _deployParams,
                    owner._oldPublicKeyLine,
                    context.Pair.PublicKeyOpenSsh,
                    context.HostKeyStore,
                    context.HostKeyVerifier,
                    cancellationToken)
                .ConfigureAwait(true);

            if (rotationDeploy.Refusal != SshKeyRestrictionRefusal.None)
            {
                owner.ReportError(Localizer[RestrictionRefusalKey(rotationDeploy.Refusal)]);
                return false;
            }

            if (!rotationDeploy.Deployment.Success)
            {
                owner.ReportError(SshPublicKeyDeployUiHelper.FormatDeployError(rotationDeploy.Deployment, Localizer, Target.RemoteServer));
                return false;
            }

            // Shown in the dialog only: the options can name hosts, ports and variables, so they are never logged.
            foreach ((string key, object? argument) in RestrictionSteps(rotationDeploy))
            {
                owner.AppendStep(argument is null ? Localizer[key] : Localizer.Format(key, argument));
            }

            return true;
        }

        public async Task<SshKeyRotationStepResult> VerifyAsync(CancellationToken cancellationToken)
        {
            // Isolated connection with ONLY the new key (agent + password + cert disabled).
            owner.AppendStep(Localizer["SshKeyRotateStepVerify"]);
            _isolatedVerifyParams = SshKeyRotator.BuildIsolatedVerificationParams(
                _deployParams ?? throw new InvalidOperationException("Verification ran before deployment."),
                context.FullNewPrivatePath,
                context.NewKeyPassphrase);

            return await SshKeyRotator.VerifyNewKeyAsync(
                    _isolatedVerifyParams,
                    context.HostKeyStore,
                    context.HostKeyVerifier,
                    cancellationToken)
                .ConfigureAwait(true);
        }

        public async Task<SshKeyOtherUsers> FindOtherUsersAsync(CancellationToken cancellationToken)
        {
            List<ServerProfileDto> servers = await context.ConfigManager.LoadServersAsync().ConfigureAwait(true);
            AppSettings settings = await context.ConfigManager.LoadSettingsAsync().ConfigureAwait(true);
            ISharedSessionProvider? shared = owner._services.GetService<IProfileLookup>()?.SharedSessions;
            IReadOnlyList<ServerProfileDto> sharedProfiles = shared?.Profiles ?? [];
            IReadOnlyList<SshGatewayDto> sharedGateways = shared?.Gateways ?? [];
            _groupDefaults = settings.GroupDefaults;

            return await Task.Run(
                () => SshKeyRotationOtherUsersMatcher.Find(
                    Target,
                    Target.SshKeyPath,
                    owner._oldPublicKeyLine,
                    servers,
                    sharedProfiles,
                    settings.SshGateways,
                    sharedGateways,
                    settings.GroupDefaults),
                cancellationToken).ConfigureAwait(true);
        }

        public async Task<bool> AskUpdateOtherUsersAsync(SshKeyOtherUsers users)
        {
            string list = string.Join(
                Environment.NewLine,
                users.Items.Select(item => $"- {item.DisplayName} ({item.Endpoint})"));
            string message = Localizer.Format("SshKeyRotateOtherUsersMessage", list);
            IReadOnlyList<string> choices = [Localizer["SshKeyRotateOtherUsersKeep"]];
            if (users.CanUpdate)
            {
                choices = [.. choices, Localizer["SshKeyRotateOtherUsersUpdate"]];
            }
            else
            {
                message += Environment.NewLine + Environment.NewLine + Localizer["SshKeyRotateOtherUsersSharedOnly"];
            }

            int? picked = await context.DialogService.ShowChoiceAsync(
                Localizer["SshKeyRotateOtherUsersTitle"],
                message,
                choices,
                KeepChoiceIndex,
                Localizer["BtnCancel"]).ConfigureAwait(true);

            return users.CanUpdate && picked == UpdateChoiceIndex;
        }

        public async Task<ProfileSaveResult> SaveProfilesAsync(IReadOnlyList<string> otherProfileIds)
        {
            owner.AppendStep(Localizer["SshKeyRotateStepSave"]);
            string? encryptedPassphrase = ProtectedPassphrase();
            HashSet<string> confirmed = new(otherProfileIds, StringComparer.Ordinal);
            bool removalPlanned = owner.RemoveOldKeyFromServer && owner._oldPublicKeyLine is not null;

            return await context.ConfigManager.MutateServersAsync(inventory =>
                SshKeyRotationSaves.MoveConfirmedProfiles(
                    inventory,
                    Target.Id,
                    Target.SshKeyPath,
                    owner._oldPublicKeyLine,
                    confirmed,
                    removalPlanned,
                    _groupDefaults,
                    context.FullNewPrivatePath,
                    encryptedPassphrase)).ConfigureAwait(true);
        }

        public async Task<GatewaySaveResult> SaveGatewaysAsync(IReadOnlyList<string> gatewayIds)
        {
            string? encryptedPassphrase = ProtectedPassphrase();
            HashSet<string> confirmed = new(gatewayIds, StringComparer.Ordinal);
            GatewaySaveResult result = new(true, 0, false);

            await context.ConfigManager.MergeSettingAsync(settings =>
                result = SshKeyRotationSaves.MoveConfirmedGateways(
                    settings,
                    Target,
                    Target.SshKeyPath,
                    owner._oldPublicKeyLine,
                    confirmed,
                    context.FullNewPrivatePath,
                    encryptedPassphrase)).ConfigureAwait(true);

            return result;
        }

        public async Task<SshKeyRotationStepResult> RemoveOldKeyAsync(CancellationToken cancellationToken)
        {
            owner.AppendStep(Localizer["SshKeyRotateStepRemoveOld"]);
            return await SshKeyRotator.RemoveOldKeyAsync(
                    _isolatedVerifyParams ?? throw new InvalidOperationException("Removal ran before verification."),
                    owner._oldPublicKeyLine ?? throw new InvalidOperationException("No old public key to remove."),
                    context.Pair.PublicKeyOpenSsh,
                    context.HostKeyStore,
                    context.HostKeyVerifier,
                    cancellationToken)
                .ConfigureAwait(true);
        }

        private string? ProtectedPassphrase() => string.IsNullOrEmpty(context.NewKeyPassphrase)
            ? null
            : CredentialProtector.Protect(context.NewKeyPassphrase);
    }
}
