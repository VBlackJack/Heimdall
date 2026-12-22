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

using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>A fleet result must say which gateway it went through, or two machines share a baseline.</summary>
public sealed class SshServerAuditFleetRouteTests
{
    private const string Host = "10.0.0.5";

    [Fact]
    public async Task FleetResults_CarryTheGatewayOfTheirRoute()
    {
        using SshServerAuditViewModel viewModel = new(
            (host, port, gateway, ct) => throw new TimeoutException());
        AppSettings settings = new();
        settings.SshGateways.Add(new SshGatewayDto { Id = "g1", Name = "one", Host = "gw1" });

        await viewModel.RunFleetAuditAsync(
            [Server("a", "g1"), Server("b", "gone"), Server("c", null)],
            settings);

        Assert.Equal(["g1", "gone", null], viewModel.FleetResults.Select(entry => entry.GatewayId));
    }

    [Fact]
    public async Task AnAuditedServerBehindAGateway_CarriesTheGatewayId()
    {
        using SshServerAuditViewModel viewModel = new(
            (host, port, gateway, ct) => Task.FromResult(new SshKexInitSnapshot(
                host, port, "SSH-2.0-test", ["curve25519-sha256"], ["ssh-ed25519"],
                ["aes256-gcm@openssh.com"], ["aes256-gcm@openssh.com"],
                ["hmac-sha2-512-etm@openssh.com"], ["hmac-sha2-512-etm@openssh.com"], ["none"], ["none"])));
        AppSettings settings = new();
        settings.SshGateways.Add(new SshGatewayDto { Id = "g1", Name = "one", Host = "gw1" });

        await viewModel.RunFleetAuditAsync([Server("a", "g1")], settings);

        SshFleetServerAuditEntry entry = Assert.Single(viewModel.FleetResults);
        Assert.NotNull(entry.Report);
        Assert.Equal("g1", entry.GatewayId);
    }

    private static ServerProfileDto Server(string id, string? gatewayId) => new()
    {
        Id = id,
        DisplayName = id,
        ConnectionType = "SSH",
        RemoteServer = Host,
        SshGatewayId = gatewayId
    };
}
