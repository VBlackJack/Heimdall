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

namespace Heimdall.App.Tests;

/// <summary>The gateway ping is read whatever the language of the gateway.</summary>
public sealed class PingGatewayCommandTests
{
    [Fact]
    public void TheCommand_RunsUnderTheCLocale()
    {
        Assert.Equal("env LC_ALL=C ping -c 1 -W 2 'host'", PingService.BuildTunnelPingCommand("'host'", 2));
    }

    [Theory]
    [InlineData("64 bytes from 10.0.0.1: icmp_seq=1 ttl=64 time=12.3 ms", 0, 12L)]
    [InlineData("64 octets de 10.0.0.1 : icmp_seq=1 ttl=64 temps=12,3 ms", 0, 0L)]
    [InlineData("1 packets transmitted, 0 received, 100% packet loss", 1, null)]
    public void AReply_IsProvedByItsTimeOrByTheExitStatus(string output, int exitStatus, long? expected)
    {
        Assert.Equal(expected, PingService.ReadTunnelPingLatency(output, exitStatus));
    }
}
