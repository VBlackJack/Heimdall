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
/// The tab menu sits next to the terminal recording entry: the macro entries say "macro", so the
/// two recordings cannot be confused.
/// </summary>
public class MacroRecordingLabelWordingTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheMacroRecordingEntries_NameTheMacro(string locale)
    {
        using JsonDocument catalogue = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", locale + ".json")));

        foreach (string key in new[] { "MacroStartRecording", "MacroStopRecording" })
        {
            string text = catalogue.RootElement.GetProperty(key).GetString()!;

            Assert.Contains("macro", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
