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
using Heimdall.App.Services;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// An audit report follows a language change: each of its texts is worded again in the new
/// language, the fragments inside a sentence included, so no export mixes two languages.
/// </summary>
public sealed class SecNumCloudReportLanguageTests
{
    private const string EnglishMark = "[en]";
    private const string FrenchMark = "[fr]";

    [Fact]
    public async Task AReport_IsWordedEntirelyInTheCurrentLanguage()
    {
        var language = new MarkedLanguage();
        AuditReport report = await SecNumCloudReportSample.BuildAsync(language.Localize);
        List<string> english = SecNumCloudReportSample.Texts(report);
        AssertMarked(english, EnglishMark, FrenchMark);

        language.Mark = FrenchMark;
        List<string> french = SecNumCloudReportSample.Texts(report);
        AssertMarked(french, FrenchMark, EnglishMark);

        language.Mark = EnglishMark;
        Assert.Equal(english, SecNumCloudReportSample.Texts(report));
    }

    [Fact]
    public async Task TheExports_AreInTheLanguageOfTheExport()
    {
        var language = new MarkedLanguage();
        AuditReport report = await SecNumCloudReportSample.BuildAsync(language.Localize);

        language.Mark = FrenchMark;

        foreach (string export in new[]
        {
            HtmlReportGenerator.Generate(report, language.Localize),
            CsvEvidenceExporter.Generate(report),
        })
        {
            Assert.Contains(FrenchMark, export, StringComparison.Ordinal);
            Assert.DoesNotContain(EnglishMark, export, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ALanguageChangeDuringTheAudit_LeavesNoTextInTheEarlierLanguage()
    {
        var language = new MarkedLanguage();
        var engine = new SecNumCloudAuditEngine(language.Localize);
        engine.CheckCompleted += _ => language.Mark = FrenchMark;

        AuditReport report = await engine.RunAuditAsync(
            new AuditScope(["0.0.0.0"], Subnet: null, GatewayId: null),
            new AuditOptions(),
            CancellationToken.None);

        AssertMarked(SecNumCloudReportSample.Texts(report), FrenchMark, EnglishMark);
    }

    /// <summary>
    /// Every translated text carries the current mark and none the other. Some raw data is not a
    /// translation (headers, SNMP identity): it carries no mark at all.
    /// </summary>
    private static void AssertMarked(List<string> texts, string current, string other)
    {
        Assert.Contains(texts, t => t.Contains(current, StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains(other, StringComparison.Ordinal));
        Assert.DoesNotContain(
            texts,
            t => t.Length > 0
                && !t.Contains(current, StringComparison.Ordinal)
                && t is not ("X" or "CRY-01" or "CRY-02" or "CRY-03" or "CRY-04" or "NET-03" or "ACC-01" or "ACC-02"
                    or "OPS-01" or "OPS-02" or "OPS-03" or "OPS-04" or "Server: test"));
    }

    /// <summary>The English catalog, each value prefixed by the mark of the current language.</summary>
    private sealed class MarkedLanguage
    {
        private readonly Dictionary<string, string> _catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "locales", "en.json")))!;

        public string Mark { get; set; } = EnglishMark;

        public string Localize(string key) => Mark + (_catalog.TryGetValue(key, out string? text) ? text : key);
    }
}
