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
using System.Text.Json;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The message shown after importing a recipe while the Recipes pack is off names the settings
/// path with the labels that are on screen in each language.
/// </summary>
public class RecipeImportPackOffTextTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void PackOffMessage_NamesTheRealSettingsPath(string language)
    {
        using JsonDocument catalogue = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json")));
        string Localize(string key) => catalogue.RootElement.GetProperty(key).GetString()!;

        string message = Localize("RecipeImportDonePackOff");

        string path = string.Join(
            " > ",
            Localize("NavTabSettings"),
            Localize("SettingsTabAdvanced"),
            Localize("SettingsAdvancedSubTabTools"),
            Localize("SettingsSectionToolPacks"));

        Assert.Contains(path, message, StringComparison.Ordinal);
    }
}
