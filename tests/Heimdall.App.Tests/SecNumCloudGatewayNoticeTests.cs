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

using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.Json;
using Heimdall.App.Services;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The SecNumCloud audit opens every connection from the computer that runs it; a selected
/// gateway only suggests subnets. The screen, the help and the report must say so, or a remote
/// subnet reads as audited through the gateway.
/// </summary>
public sealed class SecNumCloudGatewayNoticeTests
{
    private static readonly DateTime ReportStart = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheReportSaysWhereTheChecksRanFrom(string language)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), language);
        string expected = localizer[HtmlReportGenerator.ChecksRunLocallyKey];
        Assert.NotEqual(HtmlReportGenerator.ChecksRunLocallyKey, expected);

        string html = SecNumCloudAuditView.BuildHtmlReport(NewReport(gatewayId: "gw-1"), localizer);

        Assert.Contains("<p>" + WebUtility.HtmlEncode(expected) + "</p>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheReportSaysItWithoutAGatewayToo()
    {
        string html = HtmlReportGenerator.Generate(NewReport(gatewayId: null));

        Assert.Contains("<p>" + HtmlReportGenerator.ChecksRunLocallyKey + "</p>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", SecNumCloudAuditView.GatewayChecksLocalKey)]
    [InlineData("fr", SecNumCloudAuditView.GatewayChecksLocalKey)]
    [InlineData("es", SecNumCloudAuditView.GatewayChecksLocalKey)]
    [InlineData("en", SecNumCloudAuditView.SubnetsFromKey)]
    [InlineData("fr", SecNumCloudAuditView.SubnetsFromKey)]
    [InlineData("es", SecNumCloudAuditView.SubnetsFromKey)]
    public void TheOnScreenTextHasAMessageInEveryLanguage(string language, string key)
    {
        IReadOnlyDictionary<string, JsonElement> locale = ReadLocale(language);

        Assert.True(locale.TryGetValue(key, out JsonElement value), $"'{key}' is missing from {language}.json");
        Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"'{key}' is blank in {language}.json");
    }

    /// <summary>
    /// The help no longer promises an audit through the gateway, and says where the checks run
    /// and what an unreachable host looks like in the results.
    /// </summary>
    [Theory]
    [InlineData("en", "to audit internal networks", "still run from this computer", "without being tested")]
    [InlineData("fr", "pour auditer les réseaux internes", "partent toujours de cet ordinateur", "sans avoir été testés")]
    [InlineData("es", "para auditar redes internas", "ejecutando desde este equipo", "sin haberse probado")]
    public void TheHelpSaysWhereTheChecksRun(
        string language,
        string formerPromise,
        string whereTheyRun,
        string unreachableHosts)
    {
        string help = ReadLocale(language)["ToolHelpSECNUMCLOUD"].GetString() ?? string.Empty;

        Assert.True(help.Length > 200, $"the {language} help did not load");
        Assert.DoesNotContain(formerPromise, help, StringComparison.Ordinal);
        Assert.Contains(whereTheyRun, help, StringComparison.Ordinal);
        Assert.Contains(unreachableHosts, help, StringComparison.Ordinal);
    }

    private static AuditReport NewReport(string? gatewayId) => new()
    {
        StartTime = ReportStart,
        EndTime = ReportStart.AddMinutes(1),
        Scope = new AuditScope([], Subnet: "10.0.1.0/24", GatewayId: gatewayId),
    };

    private static IReadOnlyDictionary<string, JsonElement> ReadLocale(string language)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "locales", $"{language}.json");
        Dictionary<string, JsonElement>? parsed =
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path));

        Assert.NotNull(parsed);
        Assert.True(parsed.Count > 1000, "the locale file did not load");
        return parsed;
    }
}
