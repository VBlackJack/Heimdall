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

using System.Globalization;
using System.IO;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The network cartography and the SecNumCloud audit word their counts, durations and certificate
/// lines by their number and in the shell's language: French takes the singular for 0 and 1,
/// English and Spanish for 1 only, and no unit or word order is fixed in code.
/// </summary>
public sealed class CartographyAndAuditCountWordingTests
{
    private static readonly TimeSpan QuickScan = TimeSpan.FromSeconds(1.5);

    [Theory]
    [InlineData("en", 1, "1 new host")]
    [InlineData("en", 3, "3 new hosts")]
    [InlineData("fr", 0, "0 nouvel hôte")]
    [InlineData("fr", 1, "1 nouvel hôte")]
    [InlineData("fr", 3, "3 nouveaux hôtes")]
    [InlineData("es", 1, "1 host nuevo")]
    [InlineData("es", 3, "3 hosts nuevos")]
    public async Task Diff_WordsTheNewHostCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, NetworkCartographyViewModel.DescribeDiffNew(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, "1 removed host")]
    [InlineData("en", 3, "3 removed hosts")]
    [InlineData("fr", 0, "0 hôte disparu")]
    [InlineData("fr", 1, "1 hôte disparu")]
    [InlineData("fr", 3, "3 hôtes disparus")]
    [InlineData("es", 1, "1 host eliminado")]
    [InlineData("es", 3, "3 hosts eliminados")]
    public async Task Diff_WordsTheRemovedHostCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, NetworkCartographyViewModel.DescribeDiffRemoved(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, "1 change")]
    [InlineData("en", 3, "3 changes")]
    [InlineData("fr", 0, "0 modification")]
    [InlineData("fr", 1, "1 modification")]
    [InlineData("fr", 3, "3 modifications")]
    [InlineData("es", 1, "1 cambio")]
    [InlineData("es", 3, "3 cambios")]
    public async Task Diff_WordsTheChangedHostCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, NetworkCartographyViewModel.DescribeDiffChanged(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, "Scan complete: 1 host, 1 service, 1 role in 1.5 s")]
    [InlineData("en", 3, "Scan complete: 3 hosts, 3 services, 3 roles in 1.5 s")]
    [InlineData("fr", 0, "Scan terminé : 0 hôte, 0 service, 0 rôle en 1.5 s")]
    [InlineData("fr", 1, "Scan terminé : 1 hôte, 1 service, 1 rôle en 1.5 s")]
    [InlineData("fr", 3, "Scan terminé : 3 hôtes, 3 services, 3 rôles en 1.5 s")]
    [InlineData("es", 1, "Escaneo completo: 1 host, 1 servicio, 1 rol en 1.5 s")]
    [InlineData("es", 3, "Escaneo completo: 3 hosts, 3 servicios, 3 roles en 1.5 s")]
    public async Task Scan_WordsEachCountOfTheCompletionLineByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            NetworkCartographyViewModel.DescribeComplete(
                localizer, count, count, count, QuickScan, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("en", "Scan complete: 2 hosts, 4 services, 1 role in 1 min 30 s")]
    [InlineData("fr", "Scan terminé : 2 hôtes, 4 services, 1 rôle en 1 min 30 s")]
    [InlineData("es", "Escaneo completo: 2 hosts, 4 servicios, 1 rol en 1 min 30 s")]
    public async Task Scan_WritesALongDurationWithTheUnitsOfTheLanguage(string locale, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            NetworkCartographyViewModel.DescribeComplete(
                localizer, 2, 4, 1, TimeSpan.FromSeconds(90), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("en", 1, "1 host | 1 open port | 1 service")]
    [InlineData("en", 3, "3 hosts | 3 open ports | 3 services")]
    [InlineData("fr", 0, "0 hôte | 0 port ouvert | 0 service")]
    [InlineData("fr", 1, "1 hôte | 1 port ouvert | 1 service")]
    [InlineData("fr", 3, "3 hôtes | 3 ports ouverts | 3 services")]
    [InlineData("es", 1, "1 host | 1 puerto abierto | 1 servicio")]
    [InlineData("es", 3, "3 hosts | 3 puertos abiertos | 3 servicios")]
    public async Task Scan_WordsEachCountOfTheStatisticsByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, NetworkCartographyViewModel.DescribeStats(localizer, count, count, count));
    }

    [Theory]
    [InlineData("en", 1, "KB: 1 host | Updated 5m ago")]
    [InlineData("en", 3, "KB: 3 hosts | Updated 5m ago")]
    [InlineData("fr", 0, "BC : 0 hôte | MAJ 5m ago")]
    [InlineData("fr", 1, "BC : 1 hôte | MAJ 5m ago")]
    [InlineData("fr", 3, "BC : 3 hôtes | MAJ 5m ago")]
    [InlineData("es", 1, "BC: 1 host | Actualizado 5m ago")]
    [InlineData("es", 3, "BC: 3 hosts | Actualizado 5m ago")]
    public async Task KnowledgeBase_WordsTheHostCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, NetworkCartographyViewModel.DescribeKbStats(localizer, count, "5m ago"));
    }

    [Theory]
    [InlineData("en", true, false, "Expired!")]
    [InlineData("en", false, true, "TLS 1.3 (Expiring 2030-01-02)")]
    [InlineData("en", false, false, "TLS 1.3 (Valid until 2030-01-02)")]
    [InlineData("fr", true, false, "Expiré !")]
    [InlineData("fr", false, true, "TLS 1.3 (expire bientôt le 2030-01-02)")]
    [InlineData("fr", false, false, "TLS 1.3 (valide jusqu'au 2030-01-02)")]
    [InlineData("es", true, false, "¡Caducado!")]
    [InlineData("es", false, true, "TLS 1.3 (caduca pronto el 2030-01-02)")]
    [InlineData("es", false, false, "TLS 1.3 (válido hasta el 2030-01-02)")]
    public async Task Certificate_PlacesTheVersionAndDateInTheWordOrderOfTheLanguage(
        string locale, bool expired, bool expiresSoon, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);
        var certificate = new CertificateInfo(
            "CN=host",
            "CN=issuer",
            new DateTime(2029, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2030, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            expired,
            expiresSoon,
            "RSA",
            "sha256RSA",
            [],
            "TLS 1.3",
            "AB");

        Assert.Equal(expected, NetworkCartographyView.DescribeTlsStatus(localizer, certificate));
    }

    [Theory]
    [InlineData("en", "3d 4h")]
    [InlineData("fr", "3 j 4 h")]
    [InlineData("es", "3 d 4 h")]
    public async Task Uptime_WritesTheUnitsOfTheLanguage(string locale, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            NetworkCartographyView.DescribeUptime(localizer, new TimeSpan(3, 4, 5, 6)));
    }

    [Theory]
    [InlineData("en", 1, "1 check performed")]
    [InlineData("en", 3, "3 checks performed")]
    [InlineData("fr", 0, "0 contrôle effectué")]
    [InlineData("fr", 1, "1 contrôle effectué")]
    [InlineData("fr", 3, "3 contrôles effectués")]
    [InlineData("es", 1, "1 comprobación realizada")]
    [InlineData("es", 3, "3 comprobaciones realizadas")]
    public async Task Audit_WordsTheCheckCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, SecNumCloudAuditView.DescribeCheckCount(localizer, count));
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
