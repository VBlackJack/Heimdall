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

using Heimdall.Ssh;
using Xunit;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// What a tunnel row reads as in a grid and to assistive technology: the local endpoint with its
/// bind address, the gateway route, and a description that never carries the last error.
/// </summary>
public sealed class TunnelInfoDisplayTests
{
    private static TunnelInfo Local(string bindHost, int port = 8080) =>
        new("gw.example.test", port, "target.example.test", 3389, DateTime.UtcNow, IsAlive: true)
        {
            LocalBindHost = bindHost
        };

    // Mutants: LocalDisplay always the bare port (the 127.0.0.2 and ::1 rows lose the address);
    // the IPv6 brackets dropped ("::1:22" is ambiguous).
    [Theory]
    [InlineData("127.0.0.1", 8080, "8080")]
    [InlineData("127.0.0.2", 8080, "127.0.0.2:8080")]
    [InlineData("::1", 22, "[::1]:22")]
    public void TheLocalEndpoint_ShowsTheBindAddressUnlessItIsTheDefault(string bindHost, int port, string expected)
    {
        Assert.Equal(expected, Local(bindHost, port).LocalDisplay);
    }

    // Mutant: the remote-only guard removed (a -R row would show an address it never binds).
    [Fact]
    public void ARemoteOnlyTunnel_ShowsTheBarePort()
    {
        TunnelInfo remoteOnly = new("gw.example.test", 22, string.Empty, 0, DateTime.UtcNow, IsAlive: true)
        {
            RemoteBindPort = 9000,
            LocalBindHost = "127.0.0.2"
        };

        Assert.True(remoteOnly.IsRemoteOnly);
        Assert.Equal("22", remoteOnly.LocalDisplay);
    }

    // Mutant: GatewayDisplay always the final host (the route of a chain is never shown).
    [Fact]
    public void TheGateway_IsTheRouteWhenOneWasRecorded_ElseTheHost()
    {
        TunnelInfo withRoute = Local("127.0.0.1") with { GatewayRoute = "bastion > inner" };
        TunnelInfo blankRoute = Local("127.0.0.1") with { GatewayRoute = "  " };

        Assert.Equal("bastion > inner", withRoute.GatewayDisplay);
        Assert.Equal("gw.example.test", Local("127.0.0.1").GatewayDisplay);
        Assert.Equal("gw.example.test", blankRoute.GatewayDisplay);
    }

    // Mutant: the ToString override removed (the generated one lists LastError and every property).
    [Fact]
    public void TheDescription_NamesTheTunnelAndNeverCarriesTheLastError()
    {
        TunnelInfo tunnel = Local("127.0.0.2") with { Label = "db", LastError = "secret-failure-detail" };

        string text = tunnel.ToString();

        Assert.Equal("db 127.0.0.2:8080 -> target.example.test:3389", text);
        Assert.DoesNotContain("secret-failure-detail", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDescription_FallsBackToTheServerWhenThereIsNoLabel()
    {
        Assert.Equal("gw.example.test 8080 -> target.example.test:3389", Local("127.0.0.1").ToString());
    }
}
