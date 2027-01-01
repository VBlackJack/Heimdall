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
using Heimdall.App.Services;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>An OID written with a leading dot walks the same tree as one written without.</summary>
public sealed class SnmpWalkerLeadingDotTests
{
    // A loopback address of its own, so the fake agent does not meet a local SNMP service.
    private const string AgentAddress = "127.0.0.161";
    private const int WalkTimeoutMs = 5000;

    [Theory]
    [InlineData(".1.3.6.1.2.1.1")]
    [InlineData("1.3.6.1.2.1.1")]
    public async Task WalkDirect_ReturnsTheEntriesOfTheSubtree(string startOid)
    {
        using var agent = new UdpClient(new IPEndPoint(IPAddress.Parse(AgentAddress), SnmpCodec.DefaultPort));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task answering = AnswerAsync(agent, stop.Token);

        IReadOnlyList<SnmpEntry> entries = await new SnmpWalkerService().WalkDirectAsync(
            AgentAddress, "public", startOid, WalkTimeoutMs, null, CancellationToken.None);

        Assert.Equal("1.3.6.1.2.1.1.1.0", Assert.Single(entries).Oid);
        await answering;
    }

    // One entry inside the subtree, then one past it, which ends the walk.
    private static async Task AnswerAsync(UdpClient agent, CancellationToken ct)
    {
        foreach (int[] oid in new[] { new[] { 1, 3, 6, 1, 2, 1, 1, 1, 0 }, [1, 3, 6, 1, 2, 1, 2, 1, 0] })
        {
            UdpReceiveResult request = await agent.ReceiveAsync(ct);
            byte[] response = Response(oid);
            await agent.SendAsync(response, request.RemoteEndPoint, ct);
        }
    }

    private static byte[] Response(int[] oid)
    {
        byte[] varBind = SnmpCodec.Asn1Wrap(
            0x30, [.. SnmpCodec.Asn1EncodeOid(oid), .. SnmpCodec.Asn1Wrap(0x04, [0x78])]);
        byte[] pdu = SnmpCodec.Asn1Wrap(0xA2,
        [
            .. SnmpCodec.Asn1EncodeInteger(1),
            .. SnmpCodec.Asn1EncodeInteger(0),
            .. SnmpCodec.Asn1EncodeInteger(0),
            .. SnmpCodec.Asn1Wrap(0x30, varBind),
        ]);
        return SnmpCodec.Asn1Wrap(0x30,
        [
            .. SnmpCodec.Asn1EncodeInteger(1),
            .. SnmpCodec.Asn1EncodeOctetString("public"),
            .. pdu,
        ]);
    }
}
