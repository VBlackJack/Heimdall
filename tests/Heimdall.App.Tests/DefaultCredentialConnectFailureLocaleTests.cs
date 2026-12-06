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
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>The detail texts of a check that could not be tested exist in every language, with the same placeholders.</summary>
public class DefaultCredentialConnectFailureLocaleTests
{
    public static TheoryData<string> Keys => new()
    {
        DefaultCredentialScanner.ConnectFailedDetailKey,
        DefaultCredentialScanner.TimedOutDetailKey,
        DefaultCredentialScanner.ConnectionLostDetailKey,
        DefaultCredentialScanner.UnexpectedReplyDetailKey,
        DefaultCredentialScanner.UnexpectedDetailKey,
        DefaultCredentialScanner.GatewayTimedOutDetailKey,
        DefaultCredentialScanner.CheckFailedDetailKey,
    };

    [Theory]
    [MemberData(nameof(Keys))]
    public void TheDetailKey_ExistsInEveryLanguage_WithTheSamePlaceholders(string key)
    {
        string en = Text("en", key);
        string fr = Text("fr", key);
        string es = Text("es", key);

        Assert.Equal(Placeholders(en), Placeholders(fr));
        Assert.Equal(Placeholders(en), Placeholders(es));
        Assert.False(string.IsNullOrWhiteSpace(en));
    }

    private static string Text(string language, string key)
    {
        using JsonDocument catalogue = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json")));
        Assert.True(catalogue.RootElement.TryGetProperty(key, out JsonElement value), $"{key} is missing from {language}.json");
        return value.GetString()!;
    }

    private static string Placeholders(string text)
        => string.Join(",", Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Distinct().Order());
}
