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
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Utilities;
using static Heimdall.App.Tests.RecoveredEditsTestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// The two links that tie the kept edits to the rest of the shell: a lock of the workspace reaches
/// the open dialog through the main view model, and an edit that is kept reaches the command that
/// opens the dialog through the session coordinator. A link missing from either leaves the dialog
/// open over the lock overlay, or the menu entry greyed out after an edit was kept.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class RecoveredEditsWiringTests
{
    private const string LockTestPassword = "LockTest2026!Pass";

    private static readonly Argon2idParameters FastLockParameters = new(MemoryKib: 256, Iterations: 1, Parallelism: 1);

    [Fact]
    public async Task ARealLockOfTheWorkspace_ClosesTheOpenDialog_ThroughTheMainViewModel()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-recovered-wiring-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        WorkspaceLockService workspaceLock = await CreateEnabledWorkspaceLockAsync(root);
        try
        {
            using SessionCoordinatorPreMountTests.TestHarness harness = SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: workspaceLock);
            RecoveredEditStore store = new(root);
            Assert.True(store.TryWrite(Request("kept text"), out _));
            RecordingDialogs dialogs = new();
            TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int closeRequests = 0;
            dialogs.RecoveredEditsBehavior = vm =>
            {
                vm.CloseRequested += (_, _) => closeRequests++;
                return open.Task;
            };
            harness.Main.RecoveredEdits = new RecoveredEditsService(
                store,
                new FakeFileDialogs(),
                dialogs,
                LoadEnglish(),
                harness.Dispatcher,
                () => workspaceLock.IsWorkspaceLocked);

            Task running = harness.Main.RecoveredEdits.OpenAsync();
            Assert.True(harness.Main.RecoveredEdits.IsOpen);

            workspaceLock.Lock();

            Assert.Equal(1, closeRequests);
            open.SetResult();
            await running;
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a temporary folder the next run cleans up.
            }
        }
    }

    [Fact]
    public void TheCoordinator_TellsTheOpenCommandWhenAnEditIsKept_WhereItPointsTheNotice()
    {
        string constructor = Regex.Replace(
            SourceStatements.Method(
                SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
                "private SessionCoordinator("),
            @"\s+",
            string.Empty);

        SourceStatements.AssertStatementChain(
            constructor,
            "if(_embeddedSessionManagerisEmbeddedSessionManagerconcreteSessionManager)",
            "if(concreteSessionManager.EditRecoveryis{}editRecovery)",
            "editRecovery.KeptCountChanged=_main.RefreshRecoveredEditsAvailability;");
    }

    private static async Task<WorkspaceLockService> CreateEnabledWorkspaceLockAsync(string root)
    {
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
