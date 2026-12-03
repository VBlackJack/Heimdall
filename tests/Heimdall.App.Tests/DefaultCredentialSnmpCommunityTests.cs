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
using Heimdall.Core.Discovery;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The direct SNMP community check tells silence from refusal: a valid reply is a default
/// credential, another datagram is a changed community, the host's ICMP unreachable stops the
/// port, and silence is not a verdict unless the host already answered another community.
/// </summary>
public class DefaultCredentialSnmpCommunityTests
{
    private const byte OidTag = 0x06;
    private const byte OctetStringTag = 0x04;
    private const byte SequenceTag = 0x30;
    private const byte IntegerTag = 0x02;
    private const byte GetResponseTag = 0xA2;

    /// <summary>A scanner whose details print the key and the service.</summary>
    private static DefaultCredentialScanner NewScanner()
        => new(gateway: null, hostKeyTrust: null, localize: key =>
            key is DefaultCredentialScanner.SnmpNoReplyDetailKey ? key + "|{0}" : key + "|{0}|{1}");

    private static Task<CredTestResultDto> Test(DefaultCredentialScanner scanner, int port, string community)
        => scanner.TestCredentialAsync(
            CredentialScanTestScanner.Loopback, port, "SNMP", community, string.Empty, CancellationToken.None);

    private static byte[] Tlv(byte tag, params byte[] content) => [tag, (byte)content.Length, .. content];

    /// <summary>The content bytes of a non-negative BER INTEGER.</summary>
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

    /// <summary>A GetResponse that carries sysDescr "hi": what an agent answers to a valid community.</summary>
    private static byte[] ValidReply(long requestId = 1)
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

    /// <summary>
    /// A loopback UDP agent that answers each datagram with what the script returns, or not at all.
    /// The script is given the request id of the datagram it answers, as a real agent echoes it.
    /// </summary>
    private sealed class FakeAgent : IDisposable
    {
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public FakeAgent(Func<int, long, byte[]?> answer)
        {
            Port = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
            _loop = Task.Run(async () =>
            {
                var received = 0;
                try
                {
                    while (true)
                    {
                        UdpReceiveResult datagram = await _udp.ReceiveAsync(_stop.Token);
                        long requestId = UdpProbeEngine.ReadSnmpRequestId(datagram.Buffer) ?? 0;
                        byte[]? reply = answer(received++, requestId);
                        if (reply is not null)
                        {
                            await _udp.SendAsync(reply, datagram.RemoteEndPoint, _stop.Token);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // The test is over.
                }
            });
        }

        public int Port { get; }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.Wait(TimeSpan.FromSeconds(5));
            _udp.Dispose();
            _stop.Dispose();
        }
    }

    [Fact]
    public async Task AValidSnmpReply_IsADefaultCommunity()
    {
        using var agent = new FakeAgent((_, id) => ValidReply(id));

        CredTestResultDto result = await Test(NewScanner(), agent.Port, "public");

        Assert.Equal(CredTestStatus.Default, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task AnyOtherDatagram_IsAChangedCommunity()
    {
        using var agent = new FakeAgent((_, _) => [0x01, 0x02, 0x03]);

        CredTestResultDto result = await Test(NewScanner(), agent.Port, "public");

        Assert.Equal(CredTestStatus.Changed, result.Status);
        Assert.False(result.ConnectionFailed);
    }

    [Fact]
    public async Task Silence_IsNotTested_AndDoesNotStopThePort()
    {
        using var agent = new FakeAgent((_, _) => null);

        CredTestResultDto result = await Test(NewScanner(), agent.Port, "public");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Contains(DefaultCredentialScanner.SnmpNoReplyDetailKey, result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SilenceAfterTheSameHostAnswered_IsAChangedCommunity()
    {
        // The agent answers the first community and drops the second one, as a real agent does.
        using var agent = new FakeAgent((index, id) => index == 0 ? ValidReply(id) : null);
        DefaultCredentialScanner scanner = NewScanner();

        CredTestResultDto first = await Test(scanner, agent.Port, "public");
        CredTestResultDto second = await Test(scanner, agent.Port, "private");

        Assert.Equal(CredTestStatus.Default, first.Status);
        Assert.Equal(CredTestStatus.Changed, second.Status);
    }

    [Fact]
    public async Task AClosedUdpPort_IsAConnectFailure_ThatStopsThePort()
    {
        // A bound socket that is then closed leaves a loopback UDP port that answers with an ICMP unreachable.
        int closedPort;
        using (var bound = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            closedPort = ((IPEndPoint)bound.Client.LocalEndPoint!).Port;
        }

        CredTestResultDto result = await Test(NewScanner(), closedPort, "public");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Contains(DefaultCredentialScanner.ConnectFailedDetailKey, result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SilenceOnAnotherPortOfTheSameHost_IsStillNotTested()
    {
        using var answering = new FakeAgent((_, id) => ValidReply(id));
        using var silent = new FakeAgent((_, _) => null);
        DefaultCredentialScanner scanner = NewScanner();

        CredTestResultDto first = await Test(scanner, answering.Port, "public");
        CredTestResultDto second = await Test(scanner, silent.Port, "public");

        Assert.Equal(CredTestStatus.Default, first.Status);
        Assert.Equal(CredTestStatus.Error, second.Status);
        Assert.Contains(DefaultCredentialScanner.SnmpNoReplyDetailKey, second.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SilenceAfterAGarbageDatagramFromTheSameHostAndPort_IsAChangedCommunity()
    {
        using var agent = new FakeAgent((index, _) => index == 0 ? [0x01, 0x02, 0x03] : null);
        DefaultCredentialScanner scanner = NewScanner();

        CredTestResultDto first = await Test(scanner, agent.Port, "public");
        CredTestResultDto second = await Test(scanner, agent.Port, "private");

        Assert.Equal(CredTestStatus.Changed, first.Status);
        Assert.Equal(CredTestStatus.Changed, second.Status);
    }

    [Fact]
    public async Task AnAnswerSeenByOneScanner_IsNotKnownToAFreshScanner()
    {
        using var agent = new FakeAgent((index, id) => index == 0 ? ValidReply(id) : null);

        CredTestResultDto first = await Test(NewScanner(), agent.Port, "public");
        CredTestResultDto second = await Test(NewScanner(), agent.Port, "private");

        Assert.Equal(CredTestStatus.Default, first.Status);
        Assert.Equal(CredTestStatus.Error, second.Status);
        Assert.Contains(DefaultCredentialScanner.SnmpNoReplyDetailKey, second.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReplyWithAnotherRequestId_IsIgnored_AndDoesNotMarkTheHostAlive()
    {
        // The agent answers the first community with an id that is not the one sent, then drops the second one.
        using var agent = new FakeAgent((index, id) => index == 0 ? ValidReply(id + 1) : null);
        DefaultCredentialScanner scanner = NewScanner();

        CredTestResultDto first = await Test(scanner, agent.Port, "public");
        CredTestResultDto second = await Test(scanner, agent.Port, "private");

        Assert.Equal(CredTestStatus.Error, first.Status);
        Assert.Contains(DefaultCredentialScanner.SnmpNoReplyDetailKey, first.ErrorDetail, StringComparison.Ordinal);
        Assert.Equal(CredTestStatus.Error, second.Status);
        Assert.Contains(DefaultCredentialScanner.SnmpNoReplyDetailKey, second.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReplyWithTheRequestIdThatWasSent_IsAccepted()
    {
        using var agent = new FakeAgent((_, id) => ValidReply(id));

        CredTestResultDto result = await Test(NewScanner(), agent.Port, "public");

        Assert.Equal(CredTestStatus.Default, result.Status);
    }
}
