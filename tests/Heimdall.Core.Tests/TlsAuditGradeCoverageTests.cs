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

using System.Net.Security;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>A+ needs every CBC suite to have been looked for and every old version to have been tested.</summary>
public sealed class TlsAuditGradeCoverageTests
{
    [Theory]
    [InlineData("SSL 3.0")]
    [InlineData("TLS 1.0")]
    [InlineData("TLS 1.1")]
    public void AnOldVersionThatWasNotTested_CapsTheGradeAtAAndSaysSo(string version)
    {
        List<TlsProtocolTestResult> protocols =
        [
            Result(version, TlsProbeStatus.NotTested),
            Result("TLS 1.2", TlsProbeStatus.Supported),
            Result("TLS 1.3", TlsProbeStatus.Supported),
        ];

        Assert.Equal(TlsGrade.A, TlsAuditEngine.CalculateGrade(protocols, []));
        Assert.Contains(
            TlsAuditEngine.BuildFindings(protocols, []),
            f => f.Severity == TlsFindingSeverity.Warning
                && f.Message == "ToolTlsAuditFindingOldVersionsNotTested");
    }

    [Theory]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA384, "ECDHE-ECDSA-AES256-SHA384")]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256, "ECDHE-ECDSA-AES128-SHA256")]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA, "ECDHE-ECDSA-AES256-SHA")]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA, "ECDHE-ECDSA-AES128-SHA")]
    [InlineData(TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_CBC_SHA256, "DHE-RSA-AES256-SHA256")]
    [InlineData(TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_CBC_SHA256, "DHE-RSA-AES128-SHA256")]
    [InlineData(TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_CBC_SHA, "DHE-RSA-AES256-SHA")]
    [InlineData(TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_CBC_SHA, "DHE-RSA-AES128-SHA")]
    public void ACbcSuite_IsProbedOnBothRoutes(TlsCipherSuite suite, string openSslName)
    {
        Assert.Contains(suite, TlsAuditEngine.KnownTls12CipherSuites);
        Assert.Equal(openSslName, TlsAuditEngine.OpenSslCipherNames[suite]);
    }

    private static TlsProtocolTestResult Result(string name, TlsProbeStatus status) =>
        new() { Name = name, Status = status, Rating = TlsProtocolRating.Strong };
}
