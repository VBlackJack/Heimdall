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
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>Pins what the Git sync reads from Heimdall's settings.</summary>
public sealed class TwinShellSettingsBridgeTests
{
    // A value stored with a space before Save trimmed it must work without a new save.
    [Fact]
    public async Task TheBridge_TrimsTheUrlAndBranchAlreadyStored()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall_bridge_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var configManager = new ConfigManager(root);
            await configManager.InitializeAsync();
            await configManager.MergeSettingAsync(settings =>
            {
                settings.CmdLibGitSyncUrl = " https://host/repo.git ";
                settings.CmdLibGitSyncBranch = "main ";
            });

            var services = new ServiceCollection();
            services.AddSingleton<IConfigManager>(configManager);
            TwinShellBootstrapper.RegisterServices(services);
            using ServiceProvider provider = services.BuildServiceProvider();

            UserSettings mapped = await provider.GetRequiredService<ISettingsService>().LoadSettingsAsync();

            Assert.Equal("https://host/repo.git", mapped.GitRemoteUrl);
            Assert.Equal("main", mapped.GitBranch);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
