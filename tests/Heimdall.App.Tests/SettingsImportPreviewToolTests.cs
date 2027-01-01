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
using System.Text.Json.Nodes;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// What an external tool runs is also its arguments, its working directory and whether its window
/// shows: the confirmation of a settings file names all three.
/// </summary>
public sealed class SettingsImportPreviewToolTests
{
    [Theory]
    [InlineData("Arguments", "shell32.dll,Control_RunDLL evil.cpl")]
    [InlineData("WorkingDirectory", @"C:\staging")]
    public async Task AChangedToolValue_IsShownInTheNewText(string property, string value)
    {
        LocalizationManager localizer = await LoadLocalizerAsync();
        JsonObject after = Tool();
        after[property] = value;

        string beforeText = Describe(localizer, Tool());
        string afterText = Describe(localizer, after);

        Assert.NotEqual(beforeText, afterText);
        Assert.Contains(value, afterText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHiddenWindow_IsSaid()
    {
        LocalizationManager localizer = await LoadLocalizerAsync();
        JsonObject after = Tool();
        after["RunHidden"] = true;

        Assert.Contains("hidden window", Describe(localizer, after), StringComparison.Ordinal);
        Assert.Equal(@"Run (C:\Windows\System32\rundll32.exe)", Describe(localizer, Tool()));
    }

    [Fact]
    public async Task ArgumentsWithALineBreak_AreEscaped()
    {
        LocalizationManager localizer = await LoadLocalizerAsync();
        JsonObject tool = Tool();
        tool["Arguments"] = "a\nb";
        tool["WorkingDirectory"] = "c\nd";

        string text = Describe(localizer, tool);

        Assert.DoesNotContain("\n", text, StringComparison.Ordinal);
        Assert.Contains("a\\u{000a}b", text, StringComparison.Ordinal);
        Assert.Contains("c\\u{000a}d", text, StringComparison.Ordinal);
    }

    private static JsonObject Tool() => new()
    {
        ["Name"] = "Run",
        ["ExecutablePath"] = @"C:\Windows\System32\rundll32.exe",
        ["Arguments"] = string.Empty,
        ["WorkingDirectory"] = string.Empty,
        ["RunHidden"] = false,
    };

    private static string Describe(LocalizationManager localizer, JsonObject tool)
        => SettingsImportPreview.DescribeFullValue(
            localizer,
            new JsonArray(tool.DeepClone()),
            nameof(AppSettings.ExternalTools));

    private static async Task<LocalizationManager> LoadLocalizerAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }
}
