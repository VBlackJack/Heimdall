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

using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>The step of a rotation that failed before the new key was referenced anywhere.</summary>
internal enum SshKeyRotationFailedStep
{
    None,
    Deploy,
    Verify,
    Save
}

/// <summary>How a rotation ended, from what was really done rather than from where it stopped.</summary>
internal enum SshKeyRotationOutcomeKind
{
    /// <summary>Nothing references the new key: the caller may delete its files.</summary>
    Failed,

    /// <summary>New key saved; old key removed, or removal was not requested.</summary>
    Rotated,

    /// <summary>New key saved; the user chose to keep the old key because others still use it.</summary>
    RotatedOldKeyKeptByChoice,

    /// <summary>New key saved; the old key was kept because not every user could be moved.</summary>
    RotatedOldKeyKeptSaveIncomplete,

    /// <summary>New key saved; removing the old key failed.</summary>
    RotatedRemovalFailed,

    /// <summary>New key saved; the user cancelled before or during the removal of the old key.</summary>
    RotatedRemovalInterrupted
}

/// <summary>What the profile write did.</summary>
/// <param name="Saved">The target profile now points to the new key.</param>
/// <param name="OthersMoved">How many confirmed other profiles were moved to the new key.</param>
/// <param name="UnconfirmedUsers">A profile that uses the old key appeared that the user did not confirm.</param>
/// <param name="MovedProfileIds">The identifiers of the other profiles that were moved; null when none.</param>
internal readonly record struct ProfileSaveResult(
    bool Saved,
    int OthersMoved,
    bool UnconfirmedUsers,
    IReadOnlyList<string>? MovedProfileIds = null);

/// <summary>What the gateway write did.</summary>
/// <param name="Saved">The write completed.</param>
/// <param name="Moved">How many confirmed gateways were moved to the new key.</param>
/// <param name="UnconfirmedUsers">A gateway that uses the old key appeared that the user did not confirm.</param>
internal readonly record struct GatewaySaveResult(bool Saved, int Moved, bool UnconfirmedUsers);

/// <summary>The result of a whole rotation.</summary>
/// <param name="Kind">How it ended.</param>
/// <param name="FailedStep">The step that failed, for <see cref="SshKeyRotationOutcomeKind.Failed"/>.</param>
/// <param name="StepResult">The failing verification or removal result, when there is one.</param>
/// <param name="NewKeyReferenced">The new key is saved in at least one profile: its files must be kept.</param>
/// <param name="ProfilesMoved">Other profiles moved to the new key.</param>
/// <param name="GatewaysMoved">Gateways moved to the new key.</param>
/// <param name="OldKeyRemoved">The old key was removed from the server.</param>
/// <param name="MovedProfileIds">The identifiers of the other profiles moved to the new key; null when none.</param>
internal sealed record SshKeyRotationOutcome(
    SshKeyRotationOutcomeKind Kind,
    SshKeyRotationFailedStep FailedStep,
    SshKeyRotationStepResult? StepResult,
    bool NewKeyReferenced,
    int ProfilesMoved,
    int GatewaysMoved,
    bool OldKeyRemoved,
    IReadOnlyList<string>? MovedProfileIds = null);

/// <summary>The side effects of a rotation, each one a step the workflow orders.</summary>
internal interface ISshKeyRotationSteps
{
    /// <summary>Installs the new public key on the server. False when it could not be (already reported).</summary>
    Task<bool> DeployAsync(CancellationToken cancellationToken);

    /// <summary>Connects with the new key alone.</summary>
    Task<SshKeyRotationStepResult> VerifyAsync(CancellationToken cancellationToken);

    /// <summary>The saved profiles and gateways that authenticate to this server with the old key.</summary>
    Task<SshKeyOtherUsers> FindOtherUsersAsync(CancellationToken cancellationToken);

    /// <summary>Asks whether to move <paramref name="users"/> to the new key. False means keep the old key.</summary>
    Task<bool> AskUpdateOtherUsersAsync(SshKeyOtherUsers users);

    /// <summary>Saves the target profile and the confirmed other profiles in one write.</summary>
    Task<ProfileSaveResult> SaveProfilesAsync(IReadOnlyList<string> otherProfileIds);

    /// <summary>Saves the confirmed gateways in one write.</summary>
    Task<GatewaySaveResult> SaveGatewaysAsync(IReadOnlyList<string> gatewayIds);

    /// <summary>Removes the old public key from the server's authorized_keys.</summary>
    Task<SshKeyRotationStepResult> RemoveOldKeyAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The order of an SSH key rotation: deploy, verify, ask about the other users of the old key,
/// save, and only then remove the old key.
/// </summary>
/// <remarks>
/// The old key leaves the server only after the new key is verified and every entry the user chose
/// to move has been saved; the outcome says what was really done, so a cancel or a failure after
/// the save is never reported as if nothing had happened.
/// </remarks>
internal sealed class SshKeyRotationWorkflow(ISshKeyRotationSteps steps)
{
    private readonly ISshKeyRotationSteps _steps = steps ?? throw new ArgumentNullException(nameof(steps));

    public async Task<SshKeyRotationOutcome> RunAsync(bool removeOldKey, CancellationToken cancellationToken)
    {
        if (!await _steps.DeployAsync(cancellationToken).ConfigureAwait(true))
        {
            return Failed(SshKeyRotationFailedStep.Deploy, null);
        }

        SshKeyRotationStepResult verify = await _steps.VerifyAsync(cancellationToken).ConfigureAwait(true);
        if (!verify.Success)
        {
            return Failed(SshKeyRotationFailedStep.Verify, verify);
        }

        SshKeyOtherUsers users = SshKeyOtherUsers.None;
        bool updateOthers = false;
        if (removeOldKey)
        {
            users = await _steps.FindOtherUsersAsync(cancellationToken).ConfigureAwait(true);
            if (users.Any)
            {
                updateOthers = await _steps.AskUpdateOtherUsersAsync(users).ConfigureAwait(true) && users.CanUpdate;
            }
        }

        ProfileSaveResult profiles;
        try
        {
            profiles = await _steps.SaveProfilesAsync(updateOthers ? users.ProfileIds : [])
                .ConfigureAwait(true);
        }
        catch (Exception)
        {
            return Failed(SshKeyRotationFailedStep.Save, null);
        }

        if (!profiles.Saved)
        {
            return Failed(SshKeyRotationFailedStep.Save, null);
        }

        // From here the new key is referenced: nothing below may throw or report a failure.
        int gatewaysMoved = 0;
        // A target without a host or account cannot be checked: the old key stays, like an unconfirmed user.
        bool anyUnconfirmed = profiles.UnconfirmedUsers || users.TargetUnidentified;
        if (updateOthers && users.GatewayIds.Count > 0)
        {
            GatewaySaveResult gateways;
            try
            {
                gateways = await _steps.SaveGatewaysAsync(users.GatewayIds).ConfigureAwait(true);
            }
            catch (Exception)
            {
                gateways = new GatewaySaveResult(false, 0, false);
            }

            if (!gateways.Saved)
            {
                return Rotated(
                    SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete,
                    null,
                    profiles.OthersMoved,
                    0,
                    oldKeyRemoved: false,
                    profiles.MovedProfileIds);
            }

            gatewaysMoved = gateways.Moved;
            anyUnconfirmed |= gateways.UnconfirmedUsers;
        }

        if (!removeOldKey)
        {
            return Rotated(
                SshKeyRotationOutcomeKind.Rotated,
                null,
                profiles.OthersMoved,
                gatewaysMoved,
                false,
                profiles.MovedProfileIds);
        }

        if (users.Any && !updateOthers)
        {
            return Rotated(
                SshKeyRotationOutcomeKind.RotatedOldKeyKeptByChoice,
                null,
                profiles.OthersMoved,
                gatewaysMoved,
                false,
                profiles.MovedProfileIds);
        }

        if (anyUnconfirmed)
        {
            return Rotated(
                SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete,
                null,
                profiles.OthersMoved,
                gatewaysMoved,
                false,
                profiles.MovedProfileIds);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Rotated(
                SshKeyRotationOutcomeKind.RotatedRemovalInterrupted,
                null,
                profiles.OthersMoved,
                gatewaysMoved,
                false,
                profiles.MovedProfileIds);
        }

        SshKeyRotationStepResult removal;
        try
        {
            removal = await _steps.RemoveOldKeyAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return Rotated(
                SshKeyRotationOutcomeKind.RotatedRemovalInterrupted,
                null,
                profiles.OthersMoved,
                gatewaysMoved,
                false,
                profiles.MovedProfileIds);
        }
        catch (Exception ex)
        {
            removal = new SshKeyRotationStepResult(
                false,
                ex.Message,
                SshKeyRotationErrorCode.ConnectionFailed);
        }

        return removal.Success
            ? Rotated(
                SshKeyRotationOutcomeKind.Rotated,
                null,
                profiles.OthersMoved,
                gatewaysMoved,
                true,
                profiles.MovedProfileIds)
            : Rotated(
                SshKeyRotationOutcomeKind.RotatedRemovalFailed,
                removal,
                profiles.OthersMoved,
                gatewaysMoved,
                false,
                profiles.MovedProfileIds);
    }

    private static SshKeyRotationOutcome Failed(SshKeyRotationFailedStep step, SshKeyRotationStepResult? result) =>
        new(SshKeyRotationOutcomeKind.Failed, step, result, false, 0, 0, false);

    private static SshKeyRotationOutcome Rotated(
        SshKeyRotationOutcomeKind kind,
        SshKeyRotationStepResult? result,
        int profilesMoved,
        int gatewaysMoved,
        bool oldKeyRemoved,
        IReadOnlyList<string>? movedProfileIds = null) =>
        new(
            kind,
            SshKeyRotationFailedStep.None,
            result,
            true,
            profilesMoved,
            gatewaysMoved,
            oldKeyRemoved,
            movedProfileIds);
}
