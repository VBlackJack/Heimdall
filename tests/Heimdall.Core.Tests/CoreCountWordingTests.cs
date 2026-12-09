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
using Heimdall.Core.CronJob;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// The wording of the counts the Core engines build themselves: a cron interval of one minute and
/// the days left on a certificate in the copied details text. Both are checked against the shipped
/// catalogues, in English and in French (where zero takes the singular).
/// </summary>
public sealed class CoreCountWordingTests
{
    private const string English = "en";
    private const string French = "fr";

    [Theory]
    [InlineData(English, "*/1", "Runs every minute")]
    [InlineData(English, "*/15", "Runs every 15 minutes")]
    [InlineData(French, "*/1", "S'exécute chaque minute")]
    [InlineData(French, "*/15", "S'exécute toutes les 15 minutes")]
    public void CronEveryNMinutesIsWordedByItsInterval(string locale, string minuteField, string expected)
    {
        Func<string, string> localize = Catalogue(locale);

        string description = CronDescriber.Describe([minuteField, "*", "*", "*", "*"], localize);

        Assert.Equal(expected, description);
    }

    [Theory]
    [InlineData(English, 2, "(2 days remaining)")]
    [InlineData(English, 1, "(1 day remaining)")]
    [InlineData(English, 0, "(0 days remaining)")]
    [InlineData(English, -1, "(expired 1 day ago)")]
    [InlineData(English, -12, "(expired 12 days ago)")]
    [InlineData(French, 2, "(2 jours restants)")]
    [InlineData(French, 1, "(1 jour restant)")]
    [InlineData(French, 0, "(0 jour restant)")]
    [InlineData(French, -1, "(expiré depuis 1 jour)")]
    [InlineData(French, -12, "(expiré depuis 12 jours)")]
    public void CertificateDetailsTextWordsTheDaysLeftAsTheScreenDoes(string locale, int days, string expected)
    {
        Func<string, string> localize = Catalogue(locale);
        ICountLocalizer counts = new DelegateCountLocalizer(localize, () => locale);

        string details = CertInspectorEngine.BuildDetailsText(CreateSummary(days), "host.example", localize, counts);

        string validToLine = details
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.StartsWith(localize("ToolCertValidTo") + ":", StringComparison.Ordinal));
        Assert.EndsWith(expected, validToLine, StringComparison.Ordinal);
    }

    private static CertInspectionSummary CreateSummary(int daysRemaining) => new()
    {
        Subject = "CN=host.example",
        Issuer = "CN=Test CA",
        NotBefore = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        NotAfter = new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        DaysRemaining = daysRemaining,
        Serial = "ABC123",
        Thumbprint = "DEADBEEF",
        SigAlgorithm = "sha256RSA",
        KeySizeBits = 2048,
        Sans = ["host.example"],
        TlsVersion = "TLS 1.3",
        HostnameMatches = true,
        ExpirationStatus = CertExpirationStatus.Valid,
        Chain = [],
        Port = 443,
    };

    private static Func<string, string> Catalogue(string locale)
    {
        string path = Path.Combine(FindRepoRoot(), "locales", locale + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String)
                values[property.Name] = property.Value.GetString() ?? string.Empty;
        }

        return key => values.TryGetValue(key, out string? value) ? value : key;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Heimdall.slnx")))
                return dir;

            dir = Path.GetDirectoryName(dir);
        }

        throw new DirectoryNotFoundException(
            $"Cannot find repository root containing Heimdall.slnx from test binary directory: {AppContext.BaseDirectory}");
    }
}
