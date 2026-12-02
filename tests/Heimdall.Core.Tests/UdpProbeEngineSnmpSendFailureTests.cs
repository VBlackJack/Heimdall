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
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// A socket error while the SNMP community is connected or sent never means the community was tried:
/// the check is a connect failure that stops the port, not a failure after the credential.
/// </summary>
public class UdpProbeEngineSnmpSendFailureTests
{
    private const int SnmpPort = 161;

    // The unspecified address is no destination: the socket refuses it itself, so the datagram never leaves the machine.
    private static readonly IPAddress RefusedSendAddress = IPAddress.Any;

    [Fact]
    public async Task ASendSideSocketError_IsAConnectFailure_ThatStopsThePort()
    {
        CredCheckResult result = await UdpProbeEngine.QuerySnmpCommunityAsync(
            RefusedSendAddress, SnmpPort, "public", 500, CancellationToken.None);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.ConnectFailed, result.Reason);
        Assert.True(result.StopsPort);
    }
}
