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
using Heimdall.Core.Network;

namespace Heimdall.Core.Tests;

/// <summary>
/// A listener on the IPv4 wildcard address is reachable from the network, so it is never the
/// loopback endpoint a tunnel asked for.
/// </summary>
public sealed class TcpListenerOwnershipProbeBeyondBindTests
{
    private const int Port = 13389;
    private static readonly IPAddress Alias = IPAddress.Parse("127.0.0.2");

    [Fact]
    public void Classify_WildcardListenerOfAnotherProcess_IsDifferentProcess()
    {
        IReadOnlyList<Tcp4RawRow> rows = [Row(IPAddress.Any, 99)];

        TcpListenerOwnership result = WindowsTcpListenerOwnershipProbe.Classify(Alias, Port, 42, rows, []);

        Assert.Equal(TcpListenerOwnership.OwnedByDifferentProcess, result);
    }

    [Fact]
    public void Classify_ExactListenerBesideAWildcardOfTheExpectedProcess_IsBeyondBind()
    {
        IReadOnlyList<Tcp4RawRow> rows = [Row(Alias, 42), Row(IPAddress.Any, 42)];

        TcpListenerOwnership result = WindowsTcpListenerOwnershipProbe.Classify(Alias, Port, 42, rows, []);

        Assert.Equal(TcpListenerOwnership.ListeningBeyondBindAddress, result);
    }

    [Fact]
    public void Classify_OtherProcessExactAndExpectedProcessWildcard_IsBeyondBind()
    {
        IReadOnlyList<Tcp4RawRow> rows = [Row(Alias, 99), Row(IPAddress.Any, 42)];

        TcpListenerOwnership result = WindowsTcpListenerOwnershipProbe.Classify(Alias, Port, 42, rows, []);

        Assert.Equal(TcpListenerOwnership.ListeningBeyondBindAddress, result);
    }

    private static Tcp4RawRow Row(IPAddress address, uint owningPid)
    {
        uint rawAddress = BitConverter.ToUInt32(address.GetAddressBytes());
        uint networkPort = unchecked((uint)(ushort)IPAddress.HostToNetworkOrder((short)Port));
        return new Tcp4RawRow(rawAddress, networkPort, 0, 0, TcpConnectionStateTable.ListeningState, owningPid);
    }
}
