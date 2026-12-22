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

using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>What the rotation dialog says about the restrictions of the old key.</summary>
public sealed class SshKeyRotationRestrictionTextTests
{
    private static readonly SshPublicKeyDeployResult Deployed = new(true, false);

    [Fact]
    public void EveryRefusalHasItsOwnSentence()
    {
        string[] keys = Enum.GetValues<SshKeyRestrictionRefusal>()
            .Where(static refusal => refusal != SshKeyRestrictionRefusal.None)
            .Select(SshKeyRotationDialogViewModel.RestrictionRefusalKey)
            .ToArray();

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TheStepsNameWhatWasCopiedOrSayThatNothingWas()
    {
        Assert.Equal(
            ["SshKeyRotateStepRestrictionsNotChecked"],
            Keys(new SshKeyRotationDeployResult(Deployed)));
        Assert.Equal(
            ["SshKeyRotateStepNoRestriction"],
            Keys(new SshKeyRotationDeployResult(Deployed) { OldKeyChecked = true }));
        Assert.Equal(
            ["SshKeyRotateStepRestrictionsCopied", "SshKeyRotateStepExpiry", "SshKeyRotateStepHardwareLost"],
            Keys(new SshKeyRotationDeployResult(Deployed)
            {
                OldKeyChecked = true,
                CopiedOptions = "restrict",
                ExpiresOn = new DateTime(2099, 12, 31),
                HardwareProtectionLost = true
            }));
    }

    [Fact]
    public void AKeyThatWasAlreadyThere_GetsNoLineAboutRestrictions()
    {
        Assert.Empty(Keys(new SshKeyRotationDeployResult(new SshPublicKeyDeployResult(true, true))
        {
            OldKeyChecked = true
        }));
    }

    private static string[] Keys(SshKeyRotationDeployResult result) =>
        SshKeyRotationDialogViewModel.RestrictionSteps(result).Select(static step => step.Key).ToArray();
}
