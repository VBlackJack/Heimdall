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
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The certificate text the inspector copies words the days left by their number in the shell's
/// language, as the screen does: French takes the singular for 0, and an expired certificate reads
/// "expired N days ago".
/// </summary>
public sealed class CertInspectorCopiedTextWordingTests
{
    [Theory]
    [InlineData("en", 0, "(0 days remaining)")]
    [InlineData("en", 1, "(1 day remaining)")]
    [InlineData("en", -12, "(expired 12 days ago)")]
    [InlineData("fr", 0, "(0 jour restant)")]
    [InlineData("fr", 2, "(2 jours restants)")]
    [InlineData("fr", -1, "(expiré depuis 1 jour)")]
    [InlineData("fr", -12, "(expiré depuis 12 jours)")]
    public async Task CopiedScanText_WordsTheDaysLeftByTheirNumber(string locale, int days, string expected)
    {
        var vm = new CertInspectorViewModel();
        vm.Initialize(await CreateLocalizerAsync(locale));
        vm.Host = "host.example";
        vm.ScanResults = [CreateSummary(days)];

        string text = vm.BuildAllDetailsText();

        Assert.Contains(expected, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fr", 0.5, "(0 jour restant)")]
    [InlineData("fr", -12.5, "(expiré depuis 12 jours)")]
    [InlineData("en", 0.5, "(0 days remaining)")]
    public async Task CopiedSingleText_WordsTheDaysLeftByTheirNumber(string locale, double offsetDays, string expected)
    {
        var vm = new CertInspectorViewModel();
        vm.Initialize(await CreateLocalizerAsync(locale));
        vm.SetProber(new FixedProber(offsetDays));
        vm.Host = "host.example";
        vm.Port = "443";

        await vm.CheckCommand.ExecuteAsync(null);

        Assert.Contains(expected, vm.SingleDetailsText, StringComparison.Ordinal);
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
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

    /// <summary>A prober that answers with a certificate expiring offsetDays from now.</summary>
    private sealed class FixedProber(double offsetDays) : ICertProber
    {
        public Task<CertProbeResult?> ProbeAsync(string host, int port, CancellationToken ct)
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=host.example", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            DateTimeOffset notAfter = DateTimeOffset.UtcNow.AddDays(offsetDays);
            using X509Certificate2 cert = request.CreateSelfSigned(notAfter.AddDays(-30), notAfter);
            var copy = new X509Certificate2(cert);
            return Task.FromResult<CertProbeResult?>(new CertProbeResult
            {
                Certificate = copy,
                Protocol = SslProtocols.Tls13,
                Chain = CertInspectorEngine.BuildChain(copy),
            });
        }

        public void Cleanup()
        {
        }
    }
}
