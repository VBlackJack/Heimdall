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
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// Read from the real catalogues (English, French, Spanish): a check that ended with status Error
/// stops the summary from clearing the services, names the port, and starts its own sentence.
/// </summary>
public class DefaultCredentialSummaryErrorRowsCatalogueTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void AnErrorRow_WithNoDefaults_DoesNotClearTheServicesAndNamesThePort(string language)
    {
        using JsonDocument catalogue = Load(language);
        var results = new List<CredTestResultDto> { Make("MySQL", 3306, CredTestStatus.Error) };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, key => Text(catalogue, key));

        Assert.DoesNotContain(Text(catalogue, "ToolDefCredNoDefaults"), summary, StringComparison.Ordinal);
        Assert.Contains("3306", summary, StringComparison.Ordinal);
        Assert.Contains(
            Text(catalogue, "ToolDefCredSummaryErrorPortsOne").Replace("{0}", "3306", StringComparison.Ordinal),
            summary,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void WhenDefaultsAreFound_TheErrorSentenceStartsAfterAFullStop(string language)
    {
        using JsonDocument catalogue = Load(language);
        var results = new List<CredTestResultDto>
        {
            Make("FTP", 21, CredTestStatus.Default),
            Make("MySQL", 3306, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, key => Text(catalogue, key));

        string errorSentence = Text(catalogue, "ToolDefCredSummaryErrorPortsOne").Replace("{0}", "3306", StringComparison.Ordinal);
        Assert.EndsWith(". " + errorSentence, summary, StringComparison.Ordinal);
    }

    private static JsonDocument Load(string language)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json")));

    private static string Text(JsonDocument catalogue, string key)
        => catalogue.RootElement.GetProperty(key).GetString()!;

    private static CredTestResultDto Make(string service, int port, CredTestStatus status)
        => new()
        {
            Service = service,
            Port = port,
            Username = "root",
            Password = "root",
            Status = status,
        };
}
