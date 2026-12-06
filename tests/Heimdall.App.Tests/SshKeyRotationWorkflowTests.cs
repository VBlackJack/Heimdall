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

using Heimdall.App.Services;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The order of a key rotation: the old key leaves the server only after the new key is verified
/// and every entry the user chose to move is saved, and the outcome says what was really done.
/// </summary>
public sealed class SshKeyRotationWorkflowTests
{
    private static readonly SshKeyOtherUser OtherProfile = new(
        SshKeyOtherUserKind.Profile, "p2", "Other", "root@host:22", IsShared: false);

    private static readonly SshKeyOtherUser OtherGateway = new(
        SshKeyOtherUserKind.Gateway, "g1", "Jump", "root@host:22", IsShared: false);

    private static readonly SshKeyOtherUser SharedProfile = new(
        SshKeyOtherUserKind.Profile, "shared:x", "Shared", "root@host:22", IsShared: true);

    [Fact]
    public async Task AVerificationFailureSavesNothingAndRemovesNothing()
    {
        var steps = new RecordingSteps { Verify = new SshKeyRotationStepResult(false, "no") };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(SshKeyRotationFailedStep.Verify, outcome.FailedStep);
        Assert.False(outcome.NewKeyReferenced);
        Assert.Equal(["deploy", "verify"], steps.Calls);
    }

    [Fact]
    public async Task ADeployFailureStopsBeforeVerification()
    {
        var steps = new RecordingSteps { DeployOk = false };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationFailedStep.Deploy, outcome.FailedStep);
        Assert.Equal(["deploy"], steps.Calls);
    }

    [Fact]
    public async Task AProfileSaveFailureSavesNoGatewayAndRemovesNothing()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([OtherProfile, OtherGateway]),
            UpdateOthers = true,
            ProfileSave = new ProfileSaveResult(false, 0, false)
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(SshKeyRotationFailedStep.Save, outcome.FailedStep);
        Assert.False(outcome.NewKeyReferenced);
        Assert.DoesNotContain("saveGateways", steps.Calls);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task AThrowingProfileSaveIsAFailureThatLeavesTheNewKeyUnreferenced()
    {
        var steps = new RecordingSteps { ThrowOnProfileSave = true };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.Failed, outcome.Kind);
        Assert.False(outcome.NewKeyReferenced);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task AGatewaySaveFailureKeepsTheOldKeyAndTheProfilesStayReferenced()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([OtherProfile, OtherGateway]),
            UpdateOthers = true,
            ProfileSave = new ProfileSaveResult(true, 1, false),
            GatewaySave = new GatewaySaveResult(false, 0, false)
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
        Assert.Equal(1, outcome.ProfilesMoved);
        Assert.False(outcome.OldKeyRemoved);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task AThrowingGatewaySaveIsTreatedAsAnIncompleteSave()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([OtherGateway]),
            UpdateOthers = true,
            ThrowOnGatewaySave = true
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task AFailedRemovalIsReportedAfterTheNewKeyWasSaved()
    {
        var steps = new RecordingSteps { Remove = new SshKeyRotationStepResult(false, "boom") };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedRemovalFailed, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
        Assert.False(outcome.OldKeyRemoved);
        Assert.Same(steps.Remove, outcome.StepResult);
    }

    [Fact]
    public async Task AThrowingRemovalIsReportedAsFailedRemovalNotAsAFailedRotation()
    {
        var steps = new RecordingSteps { ThrowOnRemove = true };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedRemovalFailed, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
    }

    [Fact]
    public async Task UpdatingTheOtherUsersSavesThemBeforeTheOldKeyIsRemoved()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([OtherProfile, OtherGateway]),
            UpdateOthers = true,
            ProfileSave = new ProfileSaveResult(true, 1, false),
            GatewaySave = new GatewaySaveResult(true, 1, false)
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(
            ["deploy", "verify", "find", "ask", "saveProfiles", "saveGateways", "remove"],
            steps.Calls);
        Assert.Equal(["p2"], steps.SavedProfileIds);
        Assert.Equal(["g1"], steps.SavedGatewayIds);
        Assert.Equal(SshKeyRotationOutcomeKind.Rotated, outcome.Kind);
        Assert.True(outcome.OldKeyRemoved);
        Assert.Equal(1, outcome.ProfilesMoved);
        Assert.Equal(1, outcome.GatewaysMoved);
    }

    [Fact]
    public async Task KeepingTheOldKeySkipsTheRemovalAndSavesOnlyTheTarget()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([OtherProfile]),
            UpdateOthers = false
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedOldKeyKeptByChoice, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
        Assert.False(outcome.OldKeyRemoved);
        Assert.Empty(steps.SavedProfileIds);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task OnlySharedUsersMeanTheOldKeyIsKeptEvenIfTheAnswerSaysUpdate()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([SharedProfile]),
            UpdateOthers = true
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedOldKeyKeptByChoice, outcome.Kind);
        Assert.DoesNotContain("remove", steps.Calls);
        Assert.Empty(steps.SavedProfileIds);
    }

    [Fact]
    public async Task NoOtherUsersMeansNoPromptAndTheOldKeyIsRemoved()
    {
        var steps = new RecordingSteps();

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.DoesNotContain("ask", steps.Calls);
        Assert.Equal(["deploy", "verify", "find", "saveProfiles", "remove"], steps.Calls);
        Assert.Equal(SshKeyRotationOutcomeKind.Rotated, outcome.Kind);
        Assert.True(outcome.OldKeyRemoved);
    }

    [Fact]
    public async Task NotRemovingTheOldKeyScansNothingAndAsksNothing()
    {
        var steps = new RecordingSteps { Users = new SshKeyOtherUsers([OtherProfile]) };

        SshKeyRotationOutcome outcome = await new SshKeyRotationWorkflow(steps)
            .RunAsync(removeOldKey: false, CancellationToken.None);

        Assert.Equal(["deploy", "verify", "saveProfiles"], steps.Calls);
        Assert.Equal(SshKeyRotationOutcomeKind.Rotated, outcome.Kind);
        Assert.False(outcome.OldKeyRemoved);
    }

    [Fact]
    public async Task AnUnconfirmedNewUserFoundDuringTheSaveKeepsTheOldKey()
    {
        var steps = new RecordingSteps { ProfileSave = new ProfileSaveResult(true, 0, true) };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete, outcome.Kind);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task ACancelAfterTheSaveIsNeverReportedAsNothingHappened()
    {
        using var cts = new CancellationTokenSource();
        var steps = new RecordingSteps { OnProfileSave = cts.Cancel };

        SshKeyRotationOutcome outcome = await new SshKeyRotationWorkflow(steps)
            .RunAsync(removeOldKey: true, cts.Token);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedRemovalInterrupted, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task ACancelDuringTheRemovalIsAnInterruptedRotationNotACancelledOne()
    {
        var steps = new RecordingSteps { CancelOnRemove = true };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedRemovalInterrupted, outcome.Kind);
        Assert.True(outcome.NewKeyReferenced);
        Assert.False(outcome.OldKeyRemoved);
    }

    [Fact]
    public async Task ACancelBeforeTheSaveEscapesToTheCaller()
    {
        var steps = new RecordingSteps { CancelOnVerify = true };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(steps));
        Assert.DoesNotContain("saveProfiles", steps.Calls);
    }

    [Fact]
    public async Task ATargetThatCannotBeIdentifiedKeepsTheOldKey()
    {
        var steps = new RecordingSteps { Users = SshKeyOtherUsers.Unidentified };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(SshKeyRotationOutcomeKind.RotatedOldKeyKeptSaveIncomplete, outcome.Kind);
        Assert.False(outcome.OldKeyRemoved);
        Assert.DoesNotContain("remove", steps.Calls);
    }

    [Fact]
    public async Task TheMovedProfilesAreReportedToTheCaller()
    {
        var steps = new RecordingSteps
        {
            Users = new SshKeyOtherUsers([OtherProfile]),
            UpdateOthers = true,
            ProfileSave = new ProfileSaveResult(true, 1, false, ["p2"])
        };

        SshKeyRotationOutcome outcome = await Run(steps);

        Assert.Equal(["p2"], outcome.MovedProfileIds);
    }

    private static Task<SshKeyRotationOutcome> Run(RecordingSteps steps) =>
        new SshKeyRotationWorkflow(steps).RunAsync(removeOldKey: true, CancellationToken.None);

    private sealed class RecordingSteps : ISshKeyRotationSteps
    {
        public List<string> Calls { get; } = [];

        public List<string> SavedProfileIds { get; } = [];

        public List<string> SavedGatewayIds { get; } = [];

        public bool DeployOk { get; init; } = true;

        public SshKeyRotationStepResult Verify { get; init; } = new(true);

        public SshKeyOtherUsers Users { get; init; } = SshKeyOtherUsers.None;

        public bool UpdateOthers { get; init; }

        public ProfileSaveResult ProfileSave { get; init; } = new(true, 0, false);

        public GatewaySaveResult GatewaySave { get; init; } = new(true, 0, false);

        public SshKeyRotationStepResult Remove { get; init; } = new(true);

        public bool ThrowOnProfileSave { get; init; }

        public bool ThrowOnGatewaySave { get; init; }

        public bool ThrowOnRemove { get; init; }

        public bool CancelOnRemove { get; init; }

        public bool CancelOnVerify { get; init; }

        public Action? OnProfileSave { get; init; }

        public Task<bool> DeployAsync(CancellationToken cancellationToken)
        {
            Calls.Add("deploy");
            return Task.FromResult(DeployOk);
        }

        public Task<SshKeyRotationStepResult> VerifyAsync(CancellationToken cancellationToken)
        {
            Calls.Add("verify");
            if (CancelOnVerify)
            {
                throw new OperationCanceledException();
            }

            return Task.FromResult(Verify);
        }

        public Task<SshKeyOtherUsers> FindOtherUsersAsync(CancellationToken cancellationToken)
        {
            Calls.Add("find");
            return Task.FromResult(Users);
        }

        public Task<bool> AskUpdateOtherUsersAsync(SshKeyOtherUsers users)
        {
            Calls.Add("ask");
            return Task.FromResult(UpdateOthers);
        }

        public Task<ProfileSaveResult> SaveProfilesAsync(IReadOnlyList<string> otherProfileIds)
        {
            Calls.Add("saveProfiles");
            SavedProfileIds.AddRange(otherProfileIds);
            if (ThrowOnProfileSave)
            {
                throw new InvalidOperationException("disk");
            }

            OnProfileSave?.Invoke();
            return Task.FromResult(ProfileSave);
        }

        public Task<GatewaySaveResult> SaveGatewaysAsync(IReadOnlyList<string> gatewayIds)
        {
            Calls.Add("saveGateways");
            SavedGatewayIds.AddRange(gatewayIds);
            if (ThrowOnGatewaySave)
            {
                throw new InvalidOperationException("disk");
            }

            return Task.FromResult(GatewaySave);
        }

        public Task<SshKeyRotationStepResult> RemoveOldKeyAsync(CancellationToken cancellationToken)
        {
            Calls.Add("remove");
            if (CancelOnRemove)
            {
                throw new OperationCanceledException();
            }

            if (ThrowOnRemove)
            {
                throw new InvalidOperationException("remote");
            }

            return Task.FromResult(Remove);
        }
    }
}
