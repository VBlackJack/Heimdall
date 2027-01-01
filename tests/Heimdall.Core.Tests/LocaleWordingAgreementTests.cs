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

using System.Text.Json;

namespace Heimdall.Core.Tests;

/// <summary>Wording rules of single texts that no general catalogue guard can state.</summary>
public sealed class LocaleWordingAgreementTests
{
    // The placeholder receives one version or several joined ones: a verb agreeing with it
    // would be wrong for one of the two.
    [Theory]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheUntestedTlsVersionsText_DoesNotAgreeWithItsList(string locale)
    {
        string value = Read(locale)["ToolTlsAuditFindingOldVersionsNotTested"];

        Assert.Contains(": {0}.", value, StringComparison.Ordinal);
    }

    // One object, one name, and one form of address in the Spanish gateway diagnostic.
    [Fact]
    public void TheSpanishGatewayDiagnostic_NamesTheGatewayOnceAndKeepsOneFormOfAddress()
    {
        List<KeyValuePair<string, string>> texts = Read("es")
            .Where(pair => pair.Key.StartsWith("GatewayDiagnostic", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(texts, pair => pair.Key == "GatewayDiagnosticHint");

        foreach ((string key, string value) in texts)
        {
            Assert.False(value.Contains("puerta de enlace", StringComparison.OrdinalIgnoreCase), key);
            Assert.False(value.Contains("autenticarle", StringComparison.OrdinalIgnoreCase), key);
            Assert.False(value.Contains(" su agente", StringComparison.OrdinalIgnoreCase), key);
        }
    }

    private static Dictionary<string, string> Read(string locale)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Heimdall.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(directory, "locales", locale + ".json")))!;
    }
}
