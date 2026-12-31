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

namespace Heimdall.App.Tests;

/// <summary>A new install, and a reset to factory values, leave the background probes off.</summary>
public sealed class SessionHealthProbesDefaultTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(
        Path.GetTempPath(),
        "heimdall-probe-default-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot))
        {
            Directory.Delete(_dataRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FirstRunAndFactoryDefaults_FromTheShippedFile_LeaveTheProbesOff()
    {
        string shipped = Path.Combine(AppContext.BaseDirectory, "config", "settings.default.json");
        Assert.True(File.Exists(shipped), $"settings.default.json not found at {shipped}");
        ConfigManager manager = new(AppContext.BaseDirectory, _dataRoot);
        await manager.InitializeAsync();

        AppSettings firstRun = await manager.LoadSettingsAsync();

        Assert.False(firstRun.SessionHealthProbesEnabled);
        Assert.False(SettingsViewModel.FactoryDefaults.SessionHealthProbesEnabled);
    }
}
