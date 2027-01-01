/*
 * Copyright 2027 Julien Bombled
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
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.Views;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// A remote program's clipboard write is refused while the workspace is locked. The predicate is
/// the one the view's constructor hands to its writer; it is asked directly, so the clipboard of
/// whoever runs the tests is never written.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class EmbeddedSshViewOsc52LockTests
{
    private const string LockTestPassword = "LockTest2026!Pass";

    private static readonly Argon2idParameters FastLockParameters = new(MemoryKib: 256, Iterations: 1, Parallelism: 1);

    [Fact]
    public async Task ALockedWorkspace_RefusesARemoteClipboardWrite()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-osc52-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Heimdall.Core.Configuration.ConfigManager configManager = new(root);
            await configManager.InitializeAsync();
            CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
            VaultLifecycleService lifecycle = new(configManager);
            await lifecycle.EnableAsync(LockTestPassword.ToCharArray(), FastLockParameters);
            using WorkspaceLockService workspaceLock = new(lifecycle);
            workspaceLock.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: false);
            using ServiceProvider services = new ServiceCollection()
                .AddSingleton(workspaceLock)
                .BuildServiceProvider();

            EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
            {
                ((App)System.Windows.Application.Current).HostServices = services;
                view.Osc52ClipboardAllowedProvider = static () => true;
                Func<bool> mayWrite = MayWriteOf(view);
                Assert.True(mayWrite());

                workspaceLock.Lock();

                Assert.True(workspaceLock.IsWorkspaceLocked);
                Assert.False(mayWrite());
            });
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

    private static Func<bool> MayWriteOf(EmbeddedSshView view)
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        object writer = typeof(EmbeddedSshView).GetField("_osc52Writer", PrivateInstance)!.GetValue(view)!;
        return (Func<bool>)writer.GetType().GetField("_mayWrite", PrivateInstance)!.GetValue(writer)!;
    }
}
