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
using Heimdall.App.Views.Tools;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The audit scope is refused when it cannot be read as hosts or as one subnet, and the HTML report
/// summary counts the scored checks only, so its rows agree with its percentage.
/// </summary>
public sealed class SecNumCloudScopeAndSummaryTests
{
    private const string SubnetErrorKey = "ToolAuditErrorSubnet";
    private const string MixedErrorKey = "ToolAuditErrorMixedScope";
    private const string TargetErrorKey = "ToolAuditErrorTarget";

    [Fact]
    public void ParseScope_AcceptsASingleHostSubnetAlone()
    {
        var result = SecNumCloudAuditView.ParseScope("192.168.1.10/32");

        Assert.Null(result.ErrorKey);
        Assert.Equal("192.168.1.10/32", result.Subnet);
        Assert.Empty(result.Targets);
    }

    [Theory]
    [InlineData("192.168.1.0/99")]
    [InlineData("not-a-subnet/24")]
    [InlineData("10.0.0.0/8")]
    [InlineData("fe80::/64")]
    [InlineData("10.0.0.0/24/")]
    [InlineData("10.0.0.0/ 24")]
    [InlineData("10.0.0.0/")]
    public void ParseScope_RefusesASubnetItCannotRead(string line)
    {
        var result = SecNumCloudAuditView.ParseScope(line);

        Assert.Equal(SubnetErrorKey, result.ErrorKey);
    }

    [Theory]
    [InlineData("https://example.com/x")]
    [InlineData("https://example.com")]
    [InlineData("server.example.test/")]
    [InlineData("\\\\server\\share")]
    [InlineData("host:443")]
    [InlineData("[::1]:443")]
    [InlineData("[::1]")]
    [InlineData("fe80::1%12")]
    [InlineData("[fe80::1%eth0]")]
    [InlineData("/")]
    public void ParseScope_RefusesAnEntryThatIsNotAHost(string line)
    {
        var result = SecNumCloudAuditView.ParseScope(line);

        Assert.Equal(TargetErrorKey, result.ErrorKey);
    }

    [Theory]
    [InlineData("2001:db8::1")]
    [InlineData("fe80::1")]
    [InlineData("server.example.test")]
    public void ParseScope_AcceptsAnIpv6AddressOrHostNameAsTarget(string line)
    {
        var result = SecNumCloudAuditView.ParseScope(line);

        Assert.Null(result.ErrorKey);
        Assert.Equal([line], result.Targets);
    }

    [Fact]
    public void ParseScope_ReportsTheTargetErrorBeforeTheMixedScopeError()
    {
        var result = SecNumCloudAuditView.ParseScope("192.168.1.0/24\nhttps://example.com/x");

        Assert.Equal(TargetErrorKey, result.ErrorKey);
    }

    [Fact]
    public void ParseScope_RefusesASubnetMixedWithHosts()
    {
        var result = SecNumCloudAuditView.ParseScope("192.168.1.0/24\nserver.example.test");

        Assert.Equal(MixedErrorKey, result.ErrorKey);
    }

    [Fact]
    public void ParseScope_RefusesTwoSubnets()
    {
        var result = SecNumCloudAuditView.ParseScope("192.168.1.0/24\r\n192.168.2.0/24");

        Assert.Equal(MixedErrorKey, result.ErrorKey);
    }

    [Fact]
    public void ParseScope_AcceptsHostLinesOnly()
    {
        var result = SecNumCloudAuditView.ParseScope("host-a.example.test\nhost-b.example.test");

        Assert.Null(result.ErrorKey);
        Assert.Null(result.Subnet);
        Assert.Equal(["host-a.example.test", "host-b.example.test"], result.Targets);
    }

    [Fact]
    public void ParseScope_IgnoresBlankLines()
    {
        var result = SecNumCloudAuditView.ParseScope("\n  \nhost-a.example.test\r\n\t\n");

        Assert.Null(result.ErrorKey);
        Assert.Equal(["host-a.example.test"], result.Targets);
    }

    [Fact]
    public void Generate_SummaryRowsCountScoredChecksOnly()
    {
        var start = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
        var report = new AuditReport
        {
            StartTime = start,
            EndTime = start.AddMinutes(1),
            Scope = new AuditScope([], Subnet: null, GatewayId: null),
            Chapters =
            [
                new AuditChapter
                {
                    Id = "C1",
                    Name = "Chapter",
                    SecNumCloudRef = "1",
                    Checks =
                    [
                        new AuditCheck { Id = "A", Name = "A", SecNumCloudClause = "1", Status = AuditStatus.Pass },
                        new AuditCheck { Id = "B", Name = "B", SecNumCloudClause = "1", Status = AuditStatus.Warning, IsInformational = true },
                    ],
                },
            ],
        };

        var html = HtmlReportGenerator.Generate(report);

        Assert.Contains("badge-pass\">AuditStatusPass</span></td><td>1 AuditReportChecks", html, StringComparison.Ordinal);
        Assert.Contains("badge-warning\">AuditStatusWarn</span></td><td>0 AuditReportChecks", html, StringComparison.Ordinal);
        Assert.Contains("AuditCheckInformational</span></td><td>1 AuditReportChecks", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_SummaryCountsInformationalSkippedCheckOnlyOnce()
    {
        var start = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
        var report = new AuditReport
        {
            StartTime = start,
            EndTime = start.AddMinutes(1),
            Scope = new AuditScope([], Subnet: null, GatewayId: null),
            Chapters =
            [
                new AuditChapter
                {
                    Id = "C1",
                    Name = "Chapter",
                    SecNumCloudRef = "1",
                    Checks =
                    [
                        new AuditCheck { Id = "A", Name = "A", SecNumCloudClause = "1", Status = AuditStatus.Skipped, IsInformational = true },
                        new AuditCheck { Id = "B", Name = "B", SecNumCloudClause = "1", Status = AuditStatus.Skipped },
                    ],
                },
            ],
        };

        var html = HtmlReportGenerator.Generate(report);

        Assert.Contains("badge-skipped\">AuditStatusSkip</span></td><td>1 AuditReportChecks", html, StringComparison.Ordinal);
        Assert.Contains("AuditCheckInformational</span></td><td>1 AuditReportChecks", html, StringComparison.Ordinal);
    }
}
