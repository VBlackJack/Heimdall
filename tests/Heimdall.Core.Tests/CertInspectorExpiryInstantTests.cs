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

using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>A certificate is expired from the instant it ends, not from the next full day.</summary>
public sealed class CertInspectorExpiryInstantTests
{
    private const int KeySizeBits = 2048;

    [Fact]
    public void ACertificateThatEndedAnHourAgo_IsExpired()
    {
        using RSA key = RSA.Create(KeySizeBits);
        var request = new CertificateRequest(
            "CN=expired.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddHours(-1));
        using var probe = new CertProbeResult
        {
            Certificate = X509CertificateLoader.LoadCertificate(certificate.RawData),
            Protocol = SslProtocols.Tls12,
            Chain = [],
        };

        CertInspectionSummary summary = CertInspectorEngine.BuildSummary(probe, "expired.example.com", 443);

        Assert.Equal(CertExpirationStatus.Expired, summary.ExpirationStatus);
        Assert.Equal(-1, summary.DaysRemaining);
    }
}
