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
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.Tests;

public sealed partial class SettingsViewModelTests
{
    private const string HelloMasterPassword = "MasterPass1!";

    // The card rewrites its status as soon as the busy flag drops, which used to erase the reason
    // of a failed enrolment in the same turn. An empty localizer returns the key.
    [Theory]
    [InlineData(VaultHelloFailureReason.CryptoFailure, "SettingsVaultHelloStatusEnrollFailed")]
    [InlineData(VaultHelloFailureReason.SecurityDeviceLocked, "SettingsVaultHelloStatusEnrollFailed")]
    [InlineData(VaultHelloFailureReason.Unavailable, "SettingsVaultHelloStatusUnavailable")]
    [InlineData(VaultHelloFailureReason.UserCanceled, "SettingsVaultHelloStatusAvailable")]
    [InlineData(VaultHelloFailureReason.UserPrefersPassword, "SettingsVaultHelloStatusAvailable")]
    public async Task EnableVaultHello_Failure_LeavesTheStatusThatSaysWhy(
        VaultHelloFailureReason reason, string expectedKey)
    {
        await WithUnlockedVaultAsync(new FailingHelloService(enrollFailure: reason), async viewModel =>
        {
            await viewModel.EnableVaultHelloCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsVaultHelloBusy);
            Assert.Equal(expectedKey, viewModel.VaultHelloStatusText);
        });
    }

    // Enrolment also reads and writes the settings file and calls WinRT, so it can fail with more
    // than a Hello error. The busy state has to end then too, or the card stays unusable.
    [Fact]
    public async Task EnableVaultHello_UnexpectedFailure_EndsTheBusyStateAndSaysItFailed()
    {
        await WithUnlockedVaultAsync(new FailingHelloService(enrollError: new IOException()), async viewModel =>
        {
            await viewModel.EnableVaultHelloCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsVaultHelloBusy);
            Assert.Equal("SettingsVaultHelloStatusEnrollFailed", viewModel.VaultHelloStatusText);
        });
    }

    [Fact]
    public async Task EnableVaultHello_Canceled_EndsTheBusyState()
    {
        await WithUnlockedVaultAsync(
            new FailingHelloService(enrollError: new OperationCanceledException()),
            async viewModel =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => viewModel.EnableVaultHelloCommand.ExecuteAsync(null));

                Assert.False(viewModel.IsVaultHelloBusy);
            });
    }

    [Fact]
    public async Task DisableVaultHello_RemovalFails_SaysSoInsteadOfThrowing()
    {
        await WithUnlockedVaultAsync(new FailingHelloService(), async viewModel =>
        {
            await viewModel.EnableVaultHelloCommand.ExecuteAsync(null);

            await viewModel.DisableVaultHelloCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsVaultHelloBusy);
            Assert.Equal("SettingsVaultHelloStatusRemoveFailed", viewModel.VaultHelloStatusText);
        });
    }

    private static async Task WithUnlockedVaultAsync(
        IVaultHelloService hello, Func<SettingsViewModel, Task> act)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Heimdall.Hello." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ConfigManager vaultConfig = new(directory);
            await vaultConfig.InitializeAsync();
            using VaultLifecycleService lifecycle = new(vaultConfig, hello);
            await lifecycle.EnableAsync(
                HelloMasterPassword.ToCharArray(), new Argon2idParameters(MemoryKib: 256, Iterations: 1, Parallelism: 1));

            SettingsViewModel viewModel = CreateViewModel(new FakeConfigManager(), vaultLifecycle: lifecycle);
            viewModel.IsVaultEnabled = true;
            viewModel.IsVaultHelloAvailable = true;

            await act(viewModel);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Enrols or refuses on demand, and always fails to remove.</summary>
    private sealed class FailingHelloService(
        VaultHelloFailureReason? enrollFailure = null, Exception? enrollError = null) : IVaultHelloService
    {
        public Task<bool> IsEnrollmentAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<VaultHelloEnrollment> EnrollAsync(
            ReadOnlyMemory<byte> dek, string vaultId, CancellationToken ct)
        {
            if (enrollError is not null)
            {
                throw enrollError;
            }

            return enrollFailure is { } reason
                ? throw new VaultHelloException(reason)
                : Task.FromResult(new VaultHelloEnrollment(vaultId, "wrapped", "challenge", "salt", "name", "hash"));
        }

        public Task<VaultDekHolder> UnlockAsync(VaultHelloEnrollment stored, CancellationToken ct)
            => throw new NotSupportedException();

        public Task RemoveAsync(string credentialName, CancellationToken ct = default)
            => throw new VaultHelloException(VaultHelloFailureReason.SecurityDeviceLocked);
    }
}
