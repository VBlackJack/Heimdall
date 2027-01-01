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

using System;
using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Ssh;

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

public sealed class RdpLostTunnelDiagnosticTests
{
    // A lost tunnel says nothing about the target: the message must not blame it.
    [Theory]
    [InlineData(true, "RdpDisconnectGatewayTunnelLost")]
    [InlineData(false, "RdpDisconnectGatewayTargetUnreachable")]
    public void TheDiagnostic_SaysWhetherTheTunnelWasLost(bool tunnelLost, string expectedKey)
    {
        TunnelForwardedPortFailure failure = new(45000, "target.internal", 3389, DateTimeOffset.UtcNow)
        {
            TunnelLost = tunnelLost,
        };

        Assert.Equal(expectedKey, RdpHostDiagnosticFactory.FromTunnelForwardedPortFailure(failure, 516).MessageKey);
    }
}
