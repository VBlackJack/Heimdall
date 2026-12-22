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

using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>What the SSH audit tools show must come from the locale files.</summary>
public sealed class SshAuditViewTextTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task EveryKeyRating_HasItsOwnTextInEveryLanguage(string locale)
    {
        LocalizationManager localizer = await LoadLocalizerAsync(locale);
        string[] keys = Enum.GetValues<SecurityRating>().Select(SshKeyAuditView.RatingTextKey).ToArray();

        Assert.All(keys, key => Assert.True(localizer.HasKey(key), $"{locale}: '{key}'"));
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }

    [Theory]
    [InlineData("WEAK_KEY_ALGORITHM", "RSA", 1024)]
    [InlineData("HOSTKEY_WEAK_ALGO", "ssh-dss")]
    [InlineData("HOSTKEY_SHORT_RSA_KEY", 1024, 2048)]
    [InlineData("CERT_EXPIRED", "2026-01-02")]
    [InlineData("CERT_EXPIRING_SOON", 1, "2026-01-02")]
    [InlineData("CERT_EXPIRING_SOON", 5, "2026-01-02")]
    public async Task AFleetFindingWithValues_IsWordedInTheInterfaceLanguage(string code, params object[] values)
    {
        foreach (string locale in new[] { "fr", "es" })
        {
            LocalizationManager localizer = await LoadLocalizerAsync(locale);
            SshFleetFinding finding = new(
                SshFleetFindingSeverity.Warning, "target", "Profile", code, "English summary", values);

            string text = SshKeyAuditView.DescribeFleetFindingSummary(localizer, finding);

            Assert.NotEqual(finding.Summary, text);
            Assert.All(values, value => Assert.Contains(value.ToString()!, text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task FleetVerdictCells_AreWordedInTheInterfaceLanguage()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("fr");
        SshServerAuditReport report = SshServerAuditEngine.Evaluate(new SshKexInitSnapshot(
            "host", 22, "SSH-2.0-test", ["diffie-hellman-group1-sha1"], ["ssh-dss"],
            ["3des-cbc"], ["3des-cbc"], ["hmac-sha1"], ["hmac-sha1"], ["none"], ["none"]));

        (string anssi, string postQuantum, string strictKex) =
            SshServerAuditView.DescribeComplianceCells(localizer, report);

        Assert.Equal(localizer["AuditStatusFail"], anssi);
        Assert.Equal("Non", postQuantum);
        Assert.Equal("Non", strictKex);
    }

    private static async Task<LocalizationManager> LoadLocalizerAsync(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
