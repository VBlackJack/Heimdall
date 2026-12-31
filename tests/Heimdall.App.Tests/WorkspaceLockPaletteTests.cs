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
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.Tests;

/// <summary>
/// The command palette is a popup in its own window, above the lock overlay: the lock closes it,
/// and nothing chosen in it acts while the workspace is locked.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class WorkspaceLockPaletteTests
{
    private const string LockTestPassword = "LockTest2026!Pass";
    private const string ToolQuery = "ping";
    private const string ToolIdPrefix = "tool-";

    private static readonly Argon2idParameters FastLockParameters = new(MemoryKib: 256, Iterations: 1, Parallelism: 1);

    [Fact]
    public async Task LockWorkspace_ClosesTheCommandPalette()
    {
        WorkspaceLockService workspaceLock = await CreateEnabledWorkspaceLockAsync();
        try
        {
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: workspaceLock);
            harness.Main.CommandPalette.IsOpen = true;

            workspaceLock.Lock();

            Assert.False(harness.Main.CommandPalette.IsOpen);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowChosenWhileLocked_OpensNothing(bool doubleClick)
    {
        WorkspaceLockService workspaceLock = await CreateEnabledWorkspaceLockAsync();
        try
        {
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: workspaceLock);
            CommandPaletteViewModel palette = harness.Main.CommandPalette;
            palette.SearchText = ToolQuery;
            ServerItemViewModel row = palette.Results.First(
                result => result.Id.StartsWith(ToolIdPrefix, StringComparison.Ordinal));
            workspaceLock.Lock();

            if (doubleClick)
            {
                palette.ExecuteSelection(row);
            }
            else
            {
                await palette.ConnectFromPaletteCommand.ExecuteAsync(row);
            }

            Assert.Empty(harness.Main.Connection.ActiveSessions);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
        }
    }

    private static async Task<WorkspaceLockService> CreateEnabledWorkspaceLockAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-lock-palette-tests", Guid.NewGuid().ToString("N"));
        Heimdall.Core.Configuration.ConfigManager configManager = new(root);
        await configManager.InitializeAsync();
        CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
        VaultLifecycleService lifecycle = new(configManager);
        await lifecycle.EnableAsync(LockTestPassword.ToCharArray(), FastLockParameters);
        WorkspaceLockService workspaceLock = new(lifecycle);
        workspaceLock.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: false);
        return workspaceLock;
    }
}
