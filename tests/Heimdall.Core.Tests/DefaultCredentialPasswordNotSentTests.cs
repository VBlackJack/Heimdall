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

using System.Net.Sockets;
using System.Text;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// A server that asks for a password the scanner never sends, or an HTTP port that answers a
/// request with no credential as it answers one with a credential, is not a tested credential:
/// the scanner must not say it refused one (PostgreSQL, VNC) or accepted one (HTTP).
/// </summary>
public class DefaultCredentialPasswordNotSentTests
{
    private const byte PostgresAuthenticationMessage = (byte)'R';
    private const int PostgresAuthenticationLength = 8;

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    public void APostgresPasswordRequest_IsNotTested_AndDoesNotStopThePort(int code)
    {
        byte[] reply = [PostgresAuthenticationMessage, 0, 0, 0, PostgresAuthenticationLength, 0, 0, 0, (byte)code];

        CredCheckResult result = DefaultCredentialEngine.ClassifyPostgresReply(reply, reply.Length);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.PasswordNotSent, result.Reason);
        Assert.False(result.StopsPort);
    }

    [Theory]
    [InlineData(new byte[] { 2, 2, 16 }, 8)]
    [InlineData(new byte[] { 1, 2 }, 7)]
    [InlineData(new byte[] { 0, 0, 0, 2 }, 3)]
    public void AVncServerThatRequiresAuthentication_IsNotTested_AndStopsThePort(byte[] reply, int minor)
    {
        // The port is stopped whatever the caller passes for a reply that says nothing.
        CredCheckResult result = DefaultCredentialEngine.ClassifyVncHandshake(reply, reply.Length, minor, stopsPort: false);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.PasswordNotSent, result.Reason);
        Assert.True(result.StopsPort);
    }

    [Theory]
    [InlineData(new byte[] { 2, 1, 2 }, 8)]
    [InlineData(new byte[] { 2, 2, 1 }, 7)]
    [InlineData(new byte[] { 0, 0, 0, 1 }, 3)]
    public void AVncServerThatOffersNone_IsAccepted_EvenWhenItAlsoOffersAuthentication(byte[] reply, int minor)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyVncHandshake(reply, reply.Length, minor, stopsPort: true);

        Assert.Equal(CredCheckOutcome.Accepted, result.Outcome);
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\n", true)]
    [InlineData("HTTP/1.0 204 No Content\r\n", true)]
    [InlineData("HTTP/1.1 299 Odd\r\n", true)]
    [InlineData("HTTP/1.1 302 Found\r\nLocation: /login\r\n", false)]
    [InlineData("HTTP/1.1 401 Unauthorized\r\n", false)]
    [InlineData("HTTP/1.1 403 Forbidden\r\n", false)]
    [InlineData("HTTP/1.1 500 Internal Server Error\r\n", false)]
    [InlineData("SSH-2.0-OpenSSH_9.6 200 ok\r\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyA2xxAnswerToARequestWithNoCredential_MeansNoCredentialIsNeeded(string? reply, bool expected)
    {
        Assert.Equal(expected, DefaultCredentialEngine.IsHttpUnauthenticatedSuccess(reply));
    }

    [Theory]
    [InlineData(SocketError.ConnectionReset, true)]
    [InlineData(SocketError.HostUnreachable, true)]
    [InlineData(SocketError.NetworkReset, true)]
    [InlineData(SocketError.TimedOut, false)]
    [InlineData(SocketError.AccessDenied, false)]
    [InlineData(SocketError.Success, false)]
    public void OnlyAnIcmpUnreachable_SaysAUdpPortIsClosed(SocketError error, bool expected)
    {
        Assert.Equal(expected, DefaultCredentialEngine.IsUdpPortUnreachable(error));
    }

    [Fact]
    public void TheSnmpProbeDatagram_IsAnSnmpV2cGetCarryingTheCommunity()
    {
        byte[] datagram = DefaultCredentialEngine.BuildSnmpProbeDatagram("c0ffee", 0x01020304);

        Assert.Equal(0x30, datagram[0]);
        Assert.Equal(datagram.Length - 2, datagram[1]);
        Assert.Equal(new byte[] { 0x02, 0x01, 0x01 }, datagram[2..5]);
        Assert.Equal(0x04, datagram[5]);
        Assert.Equal("c0ffee", Encoding.ASCII.GetString(datagram, 7, datagram[6]));
        int pdu = 7 + datagram[6];
        Assert.Equal(0xA0, datagram[pdu]);
        Assert.Equal(datagram.Length - pdu - 2, datagram[pdu + 1]);
    }

    [Fact]
    public void TheSnmpProbeDatagram_RefusesACommunityThatWouldOverflowItsLengths()
    {
        string tooLong = new('x', DefaultCredentialEngine.SnmpProbeMaxCommunityLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => DefaultCredentialEngine.BuildSnmpProbeDatagram(tooLong, 1));
    }

    [Fact]
    public void ARunningScan_NeverSaysTheTestedServicesAppearSecured()
    {
        string interim = DefaultCredentialEngine.BuildSummaryText([], key => "[" + key + "]", scanFinished: false);
        string finished = DefaultCredentialEngine.BuildSummaryText([], key => "[" + key + "]", scanFinished: true);

        Assert.DoesNotContain("[ToolDefCredNoDefaults]", interim, StringComparison.Ordinal);
        Assert.Contains("[ToolDefCredNoDefaultsYet]", interim, StringComparison.Ordinal);
        Assert.Contains("[ToolDefCredNoDefaults]", finished, StringComparison.Ordinal);
    }

    [Fact]
    public void AFinishedScan_IsTheDefault_SoAnExistingCallerKeepsItsVerdict()
    {
        string summary = DefaultCredentialEngine.BuildSummaryText([], key => "[" + key + "]");

        Assert.Contains("[ToolDefCredNoDefaults]", summary, StringComparison.Ordinal);
    }
}
