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

using System.Text.Json.Nodes;
using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests;

/// <summary>
/// The background probes are off unless chosen under the current key: every file written before
/// stores the old key as true, chosen or not, so it is ignored, and kept for an older version.
/// </summary>
public sealed class SessionHealthProbesSettingTests : IDisposable
{
    private const string OldKey = "sessionHealthMonitorEnabled";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-probe-setting-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task TheOldKeyLoadsOff_AndATickedBoxSurvivesLaterSaves_WithTheOldKeyKept()
    {
        ConfigManager manager = await WithSettingsFileAsync("""{"sessionHealthMonitorEnabled":true}""");

        AppSettings settings = await manager.LoadSettingsAsync();
        Assert.False(settings.SessionHealthProbesEnabled);

        settings.SessionHealthProbesEnabled = true;
        await manager.SaveSettingsAsync(settings);

        AppSettings ticked = await manager.LoadSettingsAsync();
        ticked.TerminalFontSize = 18;
        await manager.SaveSettingsAsync(ticked);

        AppSettings reloaded = await new ConfigManager(_root).LoadSettingsAsync();
        Assert.True(reloaded.SessionHealthProbesEnabled);
        Assert.Equal(18, reloaded.TerminalFontSize);
        JsonObject stored = JsonNode.Parse(await File.ReadAllTextAsync(manager.SettingsPath))!.AsObject();
        Assert.True(stored[OldKey]!.GetValue<bool>());
    }

    [Fact]
    public async Task TheNewKeyWinsOverAnOldKeySayingOff()
    {
        ConfigManager manager = await WithSettingsFileAsync(
            """{"sessionHealthMonitorEnabled":false,"sessionHealthProbesEnabled":true}""");

        Assert.True((await manager.LoadSettingsAsync()).SessionHealthProbesEnabled);
    }

    private async Task<ConfigManager> WithSettingsFileAsync(string json)
    {
        ConfigManager manager = new(_root);
        await manager.InitializeAsync();
        await File.WriteAllTextAsync(manager.SettingsPath, json);
        return manager;
    }
}
