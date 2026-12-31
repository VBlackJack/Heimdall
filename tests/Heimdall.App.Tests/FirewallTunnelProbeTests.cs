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
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>A gateway probe tells a dropped port from a refused one, and a missing tool from both.</summary>
public sealed class FirewallTunnelProbeTests
{
    [Fact]
    public void FirewallProbeCommand_LeavesTheExitStatusOfTheProbe()
    {
        string command = TunnelProbeCommands.BuildFirewallProbeCommand("example.com", 443);

        Assert.Equal("timeout 2 bash -c 'echo >/dev/tcp/\"$1\"/\"$2\"' _ 'example.com' '443'", command);
    }

    [Theory]
    [InlineData(0, ProbeStatus.Open)]
    [InlineData(1, ProbeStatus.Closed)]
    [InlineData(124, ProbeStatus.Timeout)]
    [InlineData(143, ProbeStatus.Timeout)]
    public void ExitStatus_IsReadAsTheProbeStatus(int exitStatus, ProbeStatus expected)
    {
        Assert.Equal(expected, TunnelProbeCommands.ReadFirewallProbeStatus(exitStatus));
    }

    [Theory]
    [InlineData(126)]
    [InlineData(127)]
    public void ExitStatus_ToolThatCannotRun_IsNotAPortState(int exitStatus)
    {
        Assert.Throws<TunnelProbeToolMissingException>(
            () => TunnelProbeCommands.ReadFirewallProbeStatus(exitStatus));
    }

    [Fact]
    public async Task ViewModel_ToolMissing_SaysSo()
    {
        var vm = new FirewallTesterViewModel(new ToolMissingService());

        await vm.TestAsync(["192.0.2.1"], [443]);

        Assert.True(vm.ShowError);
        Assert.Equal("ToolFwErrorProbeToolMissing", vm.ErrorText);
    }

    private sealed class ToolMissingService : IFirewallTesterService
    {
        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task<IReadOnlyList<FwProbeResult>> TestMatrixAsync(
            IReadOnlyList<string> hosts,
            IReadOnlyList<int> ports,
            Action<FwProbeProgress>? onProgress,
            CancellationToken ct)
            => Task.FromException<IReadOnlyList<FwProbeResult>>(new TunnelProbeToolMissingException());
    }
}
