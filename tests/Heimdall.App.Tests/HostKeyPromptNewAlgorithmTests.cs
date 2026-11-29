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

using System.IO;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the prompt of a known host presenting a key of a new type: it reads like a first use
/// (no changed-key styling), names the known types, but never answers Enter with Accept.
/// </summary>
public sealed class HostKeyPromptNewAlgorithmTests
{
    private static async Task<HostKeyPromptDialogViewModel> CreateViewModelAsync(IReadOnlyList<string>? known)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return new(
            localizer,
            "host.example.com",
            22,
            "rsa-sha2-512",
            "SHA256:presented",
            "SHA256:stored",
            ReadOnlyMemory<byte>.Empty,
            false,
            null,
            known);
    }

    [Fact]
    public async Task NewKeyType_RejectIsTheOnlyDefault_AndItIsNotAMismatch()
    {
        HostKeyPromptDialogViewModel vm = await CreateViewModelAsync(["ssh-ed25519"]);

        Assert.True(vm.IsNewAlgorithm);
        Assert.False(vm.IsMismatch);
        Assert.True(vm.RejectIsDefault);
        Assert.False(vm.AcceptIsDefault);
        Assert.False(vm.TrustOnceIsDefault);
    }

    [Fact]
    public async Task NewKeyType_UsesTheDedicatedTextAndAddButton()
    {
        HostKeyPromptDialogViewModel vm = await CreateViewModelAsync(["ecdsa-sha2-nistp256", "ssh-ed25519"]);

        Assert.Equal("HostKeyNewAlgorithmTitle", vm.HeaderTextKey);
        Assert.Equal("HostKeyNewAlgorithmWarning", vm.WarningTextKey);
        Assert.Contains("ecdsa-sha2-nistp256, ssh-ed25519", vm.WarningText, StringComparison.Ordinal);
        Assert.Contains("rsa-sha2-512", vm.WarningText, StringComparison.Ordinal);
        Assert.Contains("host.example.com:22", vm.WarningText, StringComparison.Ordinal);
        Assert.Equal("Add this key", vm.AcceptButtonText);
    }

    [Fact]
    public async Task StoredFingerprintWithoutKnownTypes_IsStillAMismatch()
    {
        HostKeyPromptDialogViewModel vm = await CreateViewModelAsync(null);

        Assert.False(vm.IsNewAlgorithm);
        Assert.True(vm.IsMismatch);
        Assert.True(vm.RejectIsDefault);
        Assert.False(vm.AcceptIsDefault);
    }
}
