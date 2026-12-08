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

using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The Operations checks are informational, and a DNS lookup that fails is reported as not read,
/// never as a missing record.
/// </summary>
public sealed class SecNumCloudOperationsChecksTests
{
    private const string Ip = "10.0.0.1";

    [Fact]
    public async Task Ops01_WhenTheDnsLookupFails_IsNotReadInsteadOfMissing()
    {
        var engine = new SecNumCloudAuditEngine { DnsProbe = (_, _, _) => Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.Failed)) };
        AuditCheck check = NewCheck("OPS-01");

        await engine.CheckEmailAuthRecordsAsync(check, [HostWithCertificate("www.example.test")], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal("AuditEvidenceDnsLookupFailed", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Ops01_ReadsSpfAndDmarcOfTheOrganizationalDomain()
    {
        var asked = new List<string>();
        var engine = new SecNumCloudAuditEngine
        {
            DnsProbe = (name, _, _) =>
            {
                asked.Add(name);
                string record = name.StartsWith("_dmarc.", StringComparison.Ordinal) ? "v=DMARC1; p=reject" : "v=spf1 -all";
                return Task.FromResult(new DnsLookupResult(DnsLookupOutcome.Found, [record]));
            },
        };
        AuditCheck check = NewCheck("OPS-01");

        await engine.CheckEmailAuthRecordsAsync(check, [HostWithCertificate("www.example.test")], CancellationToken.None);

        Assert.Equal(["example.test", "_dmarc.example.test"], asked);
        Assert.Equal(AuditStatus.Pass, check.Status);
    }

    [Fact]
    public async Task Ops01_ARecordProvenAbsent_IsMissing()
    {
        var engine = new SecNumCloudAuditEngine { DnsProbe = (_, _, _) => Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.NoRecord)) };
        AuditCheck check = NewCheck("OPS-01");

        await engine.CheckEmailAuthRecordsAsync(check, [HostWithCertificate("example.test")], CancellationToken.None);

        Assert.Equal(AuditStatus.Warning, check.Status);
        Assert.Equal("AuditEvidenceMissingEmailAuth", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Ops02_ACaaRecordOnTheParent_CoversTheName()
    {
        var engine = new SecNumCloudAuditEngine
        {
            DnsProbe = (name, _, _) => Task.FromResult(name == "example.test"
                ? new DnsLookupResult(DnsLookupOutcome.Found, ["0 issue \"ca.example\""])
                : DnsLookupResult.Of(DnsLookupOutcome.NoRecord)),
        };
        AuditCheck check = NewCheck("OPS-02");

        await engine.CheckCaaRecordsAsync(check, [HostWithCertificate("www.example.test")], CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Empty(check.Evidence);
    }

    [Fact]
    public async Task Ops02_WhenTheDnsLookupFails_IsNotReadInsteadOfMissing()
    {
        var engine = new SecNumCloudAuditEngine { DnsProbe = (_, _, _) => Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.Failed)) };
        AuditCheck check = NewCheck("OPS-02");

        await engine.CheckCaaRecordsAsync(check, [HostWithCertificate("www.example.test")], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal("AuditEvidenceDnsLookupFailed", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Ops02_WithNoCaaUpToTheOrganizationalDomain_IsMissing()
    {
        var asked = new List<string>();
        var engine = new SecNumCloudAuditEngine
        {
            DnsProbe = (name, _, _) =>
            {
                asked.Add(name);
                return Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.NoRecord));
            },
        };
        AuditCheck check = NewCheck("OPS-02");

        await engine.CheckCaaRecordsAsync(check, [HostWithCertificate("a.b.example.test")], CancellationToken.None);

        Assert.Equal(["a.b.example.test", "b.example.test", "example.test"], asked);
        Assert.Equal(AuditStatus.Warning, check.Status);
    }

    [Fact]
    public async Task TheOperationsChecks_AreInformational()
    {
        var engine = new SecNumCloudAuditEngine { DnsProbe = (_, _, _) => Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.NoRecord)) };
        var options = new AuditOptions(AuditDepth.Quick, CheckNetwork: false, CheckCrypto: false, CheckAccess: false, CheckOperations: true);

        // A loopback address with nothing listening: discovery finds no service, the chapter is still built.
        AuditReport report = await engine.RunAuditAsync(new AuditScope(["127.0.0.3"], Subnet: null, GatewayId: null), options, CancellationToken.None);

        Assert.All(report.Chapters.Single().Checks, c => Assert.True(c.IsInformational));
    }

    [Fact]
    public void TheHtmlReport_ShowsNoScoreWhenNothingWasScored_AndTagsInformationalChecks()
    {
        var report = new AuditReport
        {
            Scope = new AuditScope(["10.0.0.1"], Subnet: null, GatewayId: null),
            Chapters =
            [
                new AuditChapter
                {
                    Id = "OPS",
                    Name = "OPS",
                    SecNumCloudRef = "12",
                    Checks =
                    [
                        new AuditCheck { Id = "NET-01", Name = "n", SecNumCloudClause = "9", Status = AuditStatus.Skipped },
                        new AuditCheck { Id = "OPS-04", Name = "o", SecNumCloudClause = "12", Status = AuditStatus.Pass, IsInformational = true },
                    ],
                },
            ],
        };

        string html = HtmlReportGenerator.Generate(report);

        Assert.Contains(";\">-</div>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("0%</div>", html, StringComparison.Ordinal);
        Assert.Contains("AuditCheckInformational", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("www.example.test", "example.test")]
    [InlineData("example.test", "example.test")]
    [InlineData("a.b.example.test.", "example.test")]
    public void OrganizationalDomain_KeepsTheLastTwoLabels(string name, string expected)
    {
        Assert.Equal(expected, SecNumCloudAuditEngine.OrganizationalDomain(name));
    }

    private static AuditCheck NewCheck(string id) => new() { Id = id, Name = id, SecNumCloudClause = "0" };

    private static HostScanResult HostWithCertificate(string name)
    {
        var certificate = new CertificateInfo(
            $"CN={name}", "CN=ca", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(90),
            false, false, "RSA", "sha256RSA", [name], "TLS 1.3", "00");
        return new HostScanResult(Ip, null, true, 1, [new ServiceResult(443, true, "https", null, null, 1, certificate)], null, []);
    }
}
