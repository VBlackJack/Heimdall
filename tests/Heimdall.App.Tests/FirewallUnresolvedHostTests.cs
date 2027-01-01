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
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;
using Renci.SshNet;

namespace Heimdall.App.Tests;

/// <summary>A port is called blocked only when a connection to it was refused.</summary>
public sealed class FirewallUnresolvedHostTests
{
    // The .invalid domain is reserved and never resolves.
    private const string UnknownHost = "heimdall-no-such-host.invalid";

    [Fact]
    public async Task Direct_AnUnresolvedName_IsAnErrorNotABlockedRow()
    {
        FirewallUnresolvedHostsException failure = await Assert.ThrowsAsync<FirewallUnresolvedHostsException>(
            () => new FirewallTesterService().TestMatrixAsync(
                ["127.0.0.1", UnknownHost], [1], null, CancellationToken.None));

        Assert.Equal(UnknownHost, Assert.Single(failure.Hosts));
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, ProbeStatus.Closed)]
    [InlineData(SocketError.NetworkUnreachable, ProbeStatus.Timeout)]
    [InlineData(SocketError.HostUnreachable, ProbeStatus.Timeout)]
    [InlineData(SocketError.TimedOut, ProbeStatus.Timeout)]
    public void OnlyARefusedConnection_IsBlocked(SocketError error, ProbeStatus expected)
    {
        Assert.Equal(expected, FirewallTesterService.ReadConnectError(error));
    }

    [Fact]
    public async Task ViewModel_NamesTheHostsThatDoNotResolve()
    {
        var vm = new FirewallTesterViewModel(new UnresolvedService());

        await vm.TestAsync([UnknownHost], [443]);

        Assert.True(vm.ShowError);
        Assert.Equal("ToolFwErrorUnresolved " + UnknownHost, vm.ErrorText);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    [InlineData(127, true)]
    public void Gateway_OnlyAnUnknownName_IsUnresolved(int exitStatus, bool resolves)
    {
        Assert.Equal(resolves, TunnelProbeCommands.ReadResolveResult(exitStatus));
        Assert.Equal("getent hosts 'host' >/dev/null 2>&1", TunnelProbeCommands.BuildResolveCommand("host"));
    }

    // A command on a client that is not connected throws, as one that times out does.
    [Fact]
    public void Gateway_ALookupThatCannotRun_DoesNotStopTheMatrix()
    {
        MethodInfo lookup = typeof(FirewallTesterService).GetMethod(
            "ResolvesOnGateway", BindingFlags.NonPublic | BindingFlags.Static)!;
        using var client = new SshClient("127.0.0.1", "user", "unused");

        Assert.Equal(true, lookup.Invoke(null, [client, "switch.example.com"]));
    }

    private sealed class UnresolvedService : IFirewallTesterService
    {
        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task<IReadOnlyList<FwProbeResult>> TestMatrixAsync(
            IReadOnlyList<string> hosts,
            IReadOnlyList<int> ports,
            Action<FwProbeProgress>? onProgress,
            CancellationToken ct)
            => Task.FromException<IReadOnlyList<FwProbeResult>>(new FirewallUnresolvedHostsException(hosts));
    }
}
