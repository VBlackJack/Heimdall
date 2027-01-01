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

using System.Net;
using System.Net.Sockets;
using Heimdall.Core.Discovery;

namespace Heimdall.Core.Tests;

/// <summary>A scanned address is live only when something at that address answered.</summary>
public sealed class CartographyAnswerTests
{
    private const string Loopback = "127.0.0.1";
    private const int ShortTimeoutMs = 200;

    [Fact]
    public async Task Scan_AnAddressKnownByItsNameOnly_IsListedAsNotAnswering()
    {
        NetworkScanSnapshot result = await new CartographyEngine().ScanAsync(Profile([], reverseDns: true));

        HostScanResult host = Assert.Single(result.Hosts);
        Assert.NotNull(host.Hostname);
        Assert.False(host.IsAlive);
    }

    [Fact]
    public async Task Scan_AnAddressThatOnlyRefusesConnections_IsListedAsLive()
    {
        NetworkScanSnapshot result = await new CartographyEngine().ScanAsync(
            Profile([ClosedPort()], reverseDns: false));

        HostScanResult host = Assert.Single(result.Hosts);
        Assert.True(host.IsAlive);
        Assert.Empty(host.Services);
        Assert.True(host.AnsweredByRefusalOnly);
    }

    [Fact]
    public void Diagram_AHostThatDidNotAnswer_IsMarkedSo()
    {
        var snapshot = new NetworkScanSnapshot(
            "id",
            DateTime.UtcNow,
            Profile([], reverseDns: true),
            null,
            TimeSpan.Zero,
            [new HostScanResult(Loopback, "printer.example.com", false, 0, [], null, [])]);

        string diagram = DrawIoExporter.Generate(snapshot, key => key);

        Assert.Contains(DrawIoExporter.LabelNoAnswerKey, diagram, StringComparison.Ordinal);
    }

    private static ScanProfile Profile(int[] ports, bool reverseDns) => new(
        Subnet: Loopback + "/32",
        Depth: ScanDepth.Quick,
        CustomPorts: ports,
        MaxConcurrency: 1,
        TimeoutMs: ShortTimeoutMs,
        SkipPing: true,
        ReverseDns: reverseDns);

    private static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
