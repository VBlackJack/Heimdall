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
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.Tests;

/// <summary>
/// The Lock workspace command follows the master password: it becomes available as soon as the vault
/// is enabled and goes away again when it is disabled, without a restart.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class WorkspaceLockAvailabilityTests
{
    private const string Password = "LockTest2026!Pass";

    private static readonly Argon2idParameters FastParameters = new(MemoryKib: 256, Iterations: 1, Parallelism: 1);

    [Fact]
    public void EnablingTheVault_MakesTheLockCommandExecutable_AndRaisesCanExecuteChanged()
    {
        string root = NewRoot();
        try
        {
            CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
            using var lifecycle = new VaultLifecycleService(new ConfigManager(root));
            using var service = new WorkspaceLockService(lifecycle);
            service.Configure(vaultEnabled: false, autoLockIdleMinutes: 0, disconnectOnLock: false);
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: service);
            var raised = 0;
            harness.Main.LockWorkspaceCommand.CanExecuteChanged += (_, _) => raised++;
            Assert.False(harness.Main.LockWorkspaceCommand.CanExecute(null));

            service.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: false);

            Assert.True(harness.Main.LockWorkspaceCommand.CanExecute(null));
            Assert.Equal(1, raised);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
            DeleteRoot(root);
        }
    }

    [Fact]
    public void DisablingTheVault_MakesTheLockCommandUnavailable_AndRaisesCanExecuteChanged()
    {
        string root = NewRoot();
        try
        {
            CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
            using var lifecycle = new VaultLifecycleService(new ConfigManager(root));
            using var service = new WorkspaceLockService(lifecycle);
            service.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: false);
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: service);
            Assert.True(harness.Main.LockWorkspaceCommand.CanExecute(null));
            var raised = 0;
            harness.Main.LockWorkspaceCommand.CanExecuteChanged += (_, _) => raised++;

            service.Configure(vaultEnabled: false, autoLockIdleMinutes: 0, disconnectOnLock: false);

            Assert.False(harness.Main.LockWorkspaceCommand.CanExecute(null));
            Assert.False(service.IsWorkspaceLocked);
            Assert.Equal(1, raised);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task EnableAndDisableThroughTheVaultService_ReachSettingsChangedWithTheVaultFlag_AndFlipTheCommand()
    {
        string root = NewRoot();
        try
        {
            CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
            var configManager = new ConfigManager(root);
            await configManager.InitializeAsync();
            using var lifecycle = new VaultLifecycleService(configManager);
            using var service = new WorkspaceLockService(lifecycle);
            service.Configure(vaultEnabled: false, autoLockIdleMinutes: 0, disconnectOnLock: false);
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: service);
            // The same re-application the application root performs on every settings change.
            configManager.SettingsChanged += changed =>
                service.Configure(changed.VaultEnabled, changed.AutoLockIdleMinutes, changed.DisconnectOnLock);

            var raised = 0;
            harness.Main.LockWorkspaceCommand.CanExecuteChanged += (_, _) => raised++;

            await lifecycle.EnableAsync(Password.ToCharArray(), FastParameters);
            Assert.True(harness.Main.LockWorkspaceCommand.CanExecute(null));
            Assert.Equal(1, raised);

            await lifecycle.DisableAsync(Password.ToCharArray());
            Assert.False(harness.Main.LockWorkspaceCommand.CanExecute(null));
            Assert.Equal(2, raised);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
            DeleteRoot(root);
        }
    }

    [Fact]
    public void ConfigureWithTheSameVaultState_DoesNotRaiseCanExecuteChanged()
    {
        string root = NewRoot();
        try
        {
            CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
            using var lifecycle = new VaultLifecycleService(new ConfigManager(root));
            using var service = new WorkspaceLockService(lifecycle);
            service.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: false);
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: service);
            var raised = 0;
            harness.Main.LockWorkspaceCommand.CanExecuteChanged += (_, _) => raised++;

            service.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: false);
            service.Configure(vaultEnabled: true, autoLockIdleMinutes: 5, disconnectOnLock: true);

            Assert.Equal(0, raised);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
            DeleteRoot(root);
        }
    }

    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "Heimdall.LockAvail." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteRoot(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
