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
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The certificate and SSH audit tabs word their counts by their number in the shell's
/// language, and word a certificate that already expired as expired rather than as a negative
/// number of days left.
/// </summary>
public sealed class CertificateAndSshAuditCountWordingTests
{
    [Theory]
    [InlineData("en", 2, "2 days remaining")]
    [InlineData("en", 1, "1 day remaining")]
    [InlineData("en", 0, "0 days remaining")]
    [InlineData("en", -1, "expired 1 day ago")]
    [InlineData("en", -12, "expired 12 days ago")]
    [InlineData("fr", 2, "2 jours restants")]
    [InlineData("fr", 1, "1 jour restant")]
    [InlineData("fr", 0, "0 jour restant")]
    [InlineData("fr", -1, "expiré depuis 1 jour")]
    [InlineData("fr", -12, "expiré depuis 12 jours")]
    [InlineData("es", 1, "1 día restante")]
    [InlineData("es", -1, "caducado hace 1 día")]
    [InlineData("es", -12, "caducado hace 12 días")]
    public async Task CertInspector_WordsTheDaysLeftByTheirNumberAndSign(string locale, int days, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, CertInspectorView.DescribeDaysRemaining(localizer, days));
    }

    [Theory]
    [InlineData("en", 2, "2027-01-05 10:30:00 UTC (2 days remaining)")]
    [InlineData("en", 1, "2027-01-05 10:30:00 UTC (1 day remaining)")]
    [InlineData("en", 0, "2027-01-05 10:30:00 UTC (0 days remaining)")]
    [InlineData("en", -1, "2027-01-05 10:30:00 UTC (expired 1 day ago)")]
    [InlineData("en", -12, "2027-01-05 10:30:00 UTC (expired 12 days ago)")]
    [InlineData("fr", 1, "2027-01-05 10:30:00 UTC (1 jour restant)")]
    [InlineData("fr", 0, "2027-01-05 10:30:00 UTC (0 jour restant)")]
    [InlineData("fr", -12, "2027-01-05 10:30:00 UTC (expiré depuis 12 jours)")]
    public async Task TlsAudit_WordsTheExpiryLineLikeTheInspector(string locale, int days, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        string text = TlsAuditView.FormatCertificateExpiry(
            new DateTime(2027, 1, 5, 10, 30, 0, DateTimeKind.Utc), days, localizer);

        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("en", 1, "Quick (1 port)")]
    [InlineData("en", 3, "Quick (3 ports)")]
    [InlineData("fr", 1, "Quick (1 port)")]
    [InlineData("fr", 3, "Quick (3 ports)")]
    [InlineData("es", 1, "Quick (1 puerto)")]
    [InlineData("es", 3, "Quick (3 puertos)")]
    public async Task CertInspector_WordsTheCipherProfilePortCountByItsNumber(string locale, int ports, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, CertInspectorView.DescribeScanProfile(localizer, "Quick", ports));
    }

    [Theory]
    [InlineData("en", 1, "Certificate expires in 1 day")]
    [InlineData("en", 12, "Certificate expires in 12 days")]
    [InlineData("fr", 1, "Le certificat expire dans 1 jour")]
    [InlineData("fr", 12, "Le certificat expire dans 12 jours")]
    [InlineData("es", 1, "El certificado caduca en 1 día")]
    public async Task CertInspector_WordsTheExpiringSoonBannerByItsNumber(string locale, int days, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, CertInspectorView.DescribeExpiringSoon(localizer, days));
    }

    [Theory]
    [InlineData("en", 1, "(1 loaded)")]
    [InlineData("en", 2, "(2 loaded)")]
    [InlineData("fr", 1, "(1 chargée)")]
    [InlineData("fr", 0, "(0 chargée)")]
    [InlineData("fr", 2, "(2 chargées)")]
    [InlineData("es", 1, "(1 cargada)")]
    [InlineData("es", 2, "(2 cargadas)")]
    public async Task SshKeyAudit_WordsTheLoadedAgentKeyCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, SshKeyAuditView.DescribeAgentInspectorSummary(localizer, count));
    }

    [Theory]
    [InlineData("en", "Score: 80/100 (1 profile, 2 gateways, 1 host key, 1 finding)")]
    [InlineData("fr", "Score : 80/100 (1 profil, 2 passerelles, 1 clé d'hôte, 1 constat)")]
    [InlineData("es", "Puntuación: 80/100 (1 perfil, 2 pasarelas, 1 clave de host, 1 hallazgo)")]
    public async Task SshKeyAudit_WordsEachFleetCountByItsNumber(string locale, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, SshKeyAuditView.DescribeFleetSummary(localizer, 80, 1, 2, 1, 1));
    }

    [Theory]
    [InlineData("en", "Drift vs last scan: +1 improved, -0 regressed, 2 unchanged, 1 new")]
    [InlineData("fr", "Dérive vs dernier audit : +1 amélioré, -0 régression, 2 stables, 1 nouveau")]
    [InlineData("es", "Deriva vs último análisis: +1 mejorado, -0 regresiones, 2 sin cambios, 1 nuevo")]
    public async Task SshServerAudit_WordsEachFleetDriftCountByItsNumber(string locale, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, SshServerAuditViewModel.DescribeFleetDriftSummary(localizer, 1, 0, 2, 1));
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
