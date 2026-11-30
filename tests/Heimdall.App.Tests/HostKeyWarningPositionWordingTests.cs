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
/// The host key prompt shows the fingerprint above its warning card, so the warning points up.
/// </summary>
public class HostKeyWarningPositionWordingTests
{
    [Theory]
    [InlineData("en", "above", "below")]
    [InlineData("fr", "ci-dessus", "ci-dessous")]
    [InlineData("es", "de arriba", "de abajo")]
    public void TheWarnings_PointToTheFingerprintAbove(string locale, string expected, string forbidden)
    {
        using JsonDocument catalogue = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", locale + ".json")));

        foreach (string key in new[] { "HostKeyFirstUseWarning", "HostKeyNewAlgorithmWarning" })
        {
            string text = catalogue.RootElement.GetProperty(key).GetString()!;

            Assert.Contains(expected, text, StringComparison.Ordinal);
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }
}
