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

using Heimdall.Core.Discovery;

namespace Heimdall.Core.Tests;

/// <summary>The same private address on two networks is two different hosts.</summary>
public sealed class KnowledgeBaseNetworkKeyTests
{
    private const string Address = "127.0.0.77";
    private const string ForeignName = "other-site-host";

    [Fact]
    public async Task Scan_DoesNotReuseAHostStoredWithoutANetworkIdentity()
    {
        NetworkKnowledgeBase kb = KnowledgeBaseManager.MergeSnapshot(
            KnowledgeBaseManager.CreateEmpty(), Snapshot(null));
        var profile = new ScanProfile(
            Subnet: Address + "/32",
            Depth: ScanDepth.Quick,
            CustomPorts: [1],
            MaxConcurrency: 1,
            TimeoutMs: 200,
            SkipPing: true,
            ReverseDns: false);

        NetworkScanSnapshot result = await new CartographyEngine().ScanAsync(profile, kb);

        Assert.DoesNotContain(result.Hosts, host => host.Hostname == ForeignName);
    }

    [Fact]
    public void Lookup_FindsAHostOnlyOnTheNetworkItWasSeenOn()
    {
        NetworkKnowledgeBase kb = KnowledgeBaseManager.MergeSnapshot(
            KnowledgeBaseManager.CreateEmpty(), Snapshot("gateway:a"));

        Assert.NotNull(KnowledgeBaseManager.Lookup(kb, Address, "gateway:a"));
        Assert.Null(KnowledgeBaseManager.Lookup(kb, Address, "direct:mac:aa-bb-cc-dd-ee-ff"));
        Assert.Null(KnowledgeBaseManager.Lookup(kb, Address));
    }

    [Fact]
    public void MergeSnapshot_WithANetworkIdentity_ReplacesTheEntryKeptUnderTheBareAddress()
    {
        NetworkKnowledgeBase kb = KnowledgeBaseManager.MergeSnapshot(
            KnowledgeBaseManager.CreateEmpty(), Snapshot(null));

        kb = KnowledgeBaseManager.MergeSnapshot(kb, Snapshot("gateway:a"));

        Assert.Equal(1, KnowledgeBaseManager.HostCount(kb));
        Assert.NotNull(KnowledgeBaseManager.Lookup(kb, Address, "gateway:a"));
    }

    [Theory]
    [InlineData("AA-BB-CC-DD-EE-FF", "corp.example.com", "direct:mac:aa-bb-cc-dd-ee-ff")]
    [InlineData(null, "Corp.Example.Com", "direct:dns:corp.example.com")]
    [InlineData(null, "", null)]
    public void NetworkKey_PrefersTheGatewayMacThenTheDnsSuffix(string? mac, string? suffix, string? expected)
    {
        Assert.Equal(expected, CartographyEngine.BuildDirectNetworkKey(mac, suffix));
    }

    [Theory]
    [InlineData("00-00-5e-00-01-0a", null, "192.168.1.1", 24, null)]
    [InlineData("00:00:5E:00:02:0A", "home", "192.168.1.1", 24, null)]
    [InlineData("00-00-0c-07-ac-01", "lan", "192.168.1.1", 24, null)]
    [InlineData("00-00-0c-9f-f0-01", "localdomain", "192.168.1.1", 24, null)]
    [InlineData("00-07-b4-00-01-02", "home.arpa", "192.168.1.1", 24, null)]
    [InlineData(null, "home", "192.168.1.1", 24, null)]
    [InlineData(null, "LocalDomain", null, null, null)]
    [InlineData("00-00-5e-00-01-0a", "site-a.example.com", "192.168.1.1", 24, "direct:dns:site-a.example.com|192.168.1.1/24")]
    [InlineData("AA-BB-CC-DD-EE-FF", "lan", "192.168.1.1", 24, "direct:mac:aa-bb-cc-dd-ee-ff|192.168.1.1/24")]
    public void NetworkKey_NeverRestsOnAVirtualRouterOrAGenericSuffix(
        string? mac, string? suffix, string? gatewayIp, int? prefixLength, string? expected)
    {
        Assert.Equal(expected, CartographyEngine.BuildDirectNetworkKey(mac, suffix, gatewayIp, prefixLength));
    }

    private static NetworkScanSnapshot Snapshot(string? networkKey) => new(
        "id",
        DateTime.UtcNow,
        new ScanProfile(Address + "/32", ScanDepth.Quick, null, 1, 200, true, false),
        null,
        TimeSpan.Zero,
        [new HostScanResult(Address, ForeignName, true, 0, [new ServiceResult(1, true, null, null, null, 0)], null, [])],
        NetworkKey: networkKey);
}
