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

/// <summary>A subnet address known by its DNS record only is no host: it is counted, not audited.</summary>
/// <remarks>Without a localizer the engine returns the keys, so the assertions name the keys.</remarks>
public sealed class SecNumCloudNameOnlyAddressTests
{
    private const string NameOnlyOneKey = "AuditCheckNet01NameOnlyOne";
    private const string NoHostFoundKey = "AuditSummaryNoHostFound";
    private const string ReachedIp = "10.0.0.1";
    private const string NameOnlyIp = "10.0.0.2";

    [Fact]
    public async Task Net01_InASubnet_LeavesANameOnlyAddressOutAndCountsIt()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();

        await engine.RunNetworkChecksAsync(
            chapter, [Host(ReachedIp, true), Host(NameOnlyIp, false)], Snapshot(), CancellationToken.None);

        AuditCheck net01 = chapter.Checks[0];
        Assert.Equal(AuditStatus.Pass, net01.Status);
        Assert.Contains(NameOnlyOneKey, net01.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(net01.Evidence, e => e.Host == NameOnlyIp);
    }

    [Fact]
    public async Task Net01_InASubnetOfNameOnlyAddresses_IsSkippedAndCountsThem()
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();

        await engine.RunNetworkChecksAsync(
            chapter, [Host(NameOnlyIp, false)], Snapshot(), CancellationToken.None);

        AuditCheck net01 = chapter.Checks[0];
        Assert.Equal(AuditStatus.Skipped, net01.Status);
        Assert.Contains(NoHostFoundKey, net01.Summary, StringComparison.Ordinal);
        Assert.Contains(NameOnlyOneKey, net01.Summary, StringComparison.Ordinal);
        Assert.Empty(net01.Evidence);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Net01_InASubnetThatOnlyRefuses_SaysAFirewallMayBeAnswering(bool refusedOnly, bool said)
    {
        var engine = new SecNumCloudAuditEngine();
        var chapter = engine.BuildNetworkChapter();

        await engine.RunNetworkChecksAsync(
            chapter,
            [Host(ReachedIp, true) with { AnsweredByRefusalOnly = refusedOnly }],
            Snapshot(),
            CancellationToken.None);

        Assert.Equal(said, chapter.Checks[0].Summary.Contains("AuditCheckNet01OnlyRefusals", StringComparison.Ordinal));
    }

    private static HostScanResult Host(string ip, bool alive) =>
        new(ip, "printer.example.com", alive, 0, [], null, []);

    private static NetworkScanSnapshot Snapshot() => new(
        "id",
        DateTime.UtcNow,
        new ScanProfile("10.0.0.0/30", ScanDepth.Quick, null, 1, 1, false, true),
        null,
        TimeSpan.Zero,
        []);
}
