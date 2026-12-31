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
using System.Net;
using System.Net.Sockets;
using System.Text;
using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;
using Xunit.Abstractions;

namespace Heimdall.App.Tests;

/// <summary>
/// ACC-03 asks every listed target by UDP, whatever its TCP ports say, and never states that a
/// silent target has no SNMP service.
/// </summary>
/// <remarks>
/// The agent listens on the SNMP port of a loopback address. A test returns early, with an output
/// line, when the port cannot be bound.
/// </remarks>
[Collection(SecNumCloudLoopbackPortsCollection.Name)]
public sealed class SecNumCloudSnmpCommunityTests
{
    private const int SnmpPort = 161;
    private const byte OidTag = 0x06;
    private const byte OctetStringTag = 0x04;
    private const byte SequenceTag = 0x30;
    private const byte IntegerTag = 0x02;
    private const byte GetResponseTag = 0xA2;

    private readonly ITestOutputHelper _output;

    public SecNumCloudSnmpCommunityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData("127.0.0.2", "127.0.0.2")]
    [InlineData("127.0.0.1", "localhost")]
    public async Task AnAgentThatOnlyTakesPrivate_IsFound(string listen, string target)
    {
        using FakeAgent? agent = TryStart(IPAddress.Parse(listen), "private");
        if (agent is null) return;

        AuditCheck check = await RunAcc03Async(target);

        Assert.Equal(AuditStatus.Fail, check.Status);
        AuditEvidence evidence = Assert.Single(check.Evidence);
        Assert.Contains("\"private\"", evidence.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASilentTarget_IsReportedAsNotTested()
    {
        using FakeAgent? agent = TryStart(IPAddress.Parse("127.0.0.2"), "none-of-the-defaults");
        if (agent is null) return;

        AuditCheck check = await RunAcc03Async("127.0.0.2");

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Equal(
            "No SNMP agent answered the default communities (public, private, community), so SNMP was not tested.",
            check.Summary);
    }

    private FakeAgent? TryStart(IPAddress address, string acceptedCommunity)
    {
        try
        {
            return new FakeAgent(address, acceptedCommunity);
        }
        catch (SocketException ex)
        {
            _output.WriteLine($"UDP port {SnmpPort} cannot be bound on {address}: {ex.SocketErrorCode}");
            return null;
        }
    }

    private static async Task<AuditCheck> RunAcc03Async(string target)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var engine = new SecNumCloudAuditEngine(localizer.GetString, localizer);
        var scope = new AuditScope([target], Subnet: null, GatewayId: null);
        var options = new AuditOptions(
            AuditDepth.Standard,
            CheckNetwork: false,
            CheckCrypto: false,
            CheckAccess: true,
            CheckOperations: false);

        AuditReport report = await engine.RunAuditAsync(scope, options, CancellationToken.None);

        return report.Chapters.Single().Checks.Single(check => check.Id == "ACC-03");
    }

    private static byte[] Reply(long requestId)
    {
        byte[] oid = Tlv(OidTag, 0x2B, 0x06, 0x01, 0x02, 0x01, 0x01, 0x01, 0x00);
        byte[] value = Tlv(OctetStringTag, (byte)'h', (byte)'i');
        byte[] varbind = Tlv(SequenceTag, [.. oid, .. value]);
        byte[] varbindList = Tlv(SequenceTag, varbind);
        byte[] pdu = Tlv(
            GetResponseTag,
            [.. Tlv(IntegerTag, EncodeInteger(requestId)), .. Tlv(IntegerTag, 0), .. Tlv(IntegerTag, 0), .. varbindList]);
        return Tlv(SequenceTag, [.. Tlv(IntegerTag, 1), .. Tlv(OctetStringTag, (byte)'p'), .. pdu]);
    }

    private static byte[] EncodeInteger(long value)
    {
        var bytes = new List<byte>();
        do
        {
            bytes.Insert(0, (byte)(value & 0xFF));
            value >>= 8;
        }
        while (value > 0);

        if ((bytes[0] & 0x80) != 0)
        {
            bytes.Insert(0, 0);
        }

        return [.. bytes];
    }

    private static byte[] Tlv(byte tag, params byte[] content) => [tag, (byte)content.Length, .. content];

    /// <summary>Answers a request that carries the accepted community and drops every other one.</summary>
    private sealed class FakeAgent : IDisposable
    {
        private readonly UdpClient _udp;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public FakeAgent(IPAddress address, string acceptedCommunity)
        {
            _udp = new UdpClient(new IPEndPoint(address, SnmpPort));
            byte[] accepted = Encoding.ASCII.GetBytes(acceptedCommunity);
            _loop = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        UdpReceiveResult datagram = await _udp.ReceiveAsync(_stop.Token);
                        if (datagram.Buffer.AsSpan().IndexOf(accepted) < 0)
                        {
                            continue;
                        }

                        long requestId = UdpProbeEngine.ReadSnmpRequestId(datagram.Buffer) ?? 0;
                        await _udp.SendAsync(Reply(requestId), datagram.RemoteEndPoint, _stop.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    // The test is over.
                }
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.Wait(TimeSpan.FromSeconds(5));
            _udp.Dispose();
            _stop.Dispose();
        }
    }
}
