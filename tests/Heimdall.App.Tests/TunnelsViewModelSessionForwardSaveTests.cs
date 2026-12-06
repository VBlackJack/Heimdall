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

using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that saving a session forward to its profile keeps the bind address the forward used.
/// </summary>
/// <remarks>
/// The save wrote <c>127.0.0.1</c> whatever the forward bound, so a forward opened on <c>::1</c>
/// came back from the profile on the IPv4 loopback, where the service the operator had pointed
/// at the IPv6 address was not listening.
/// </remarks>
public sealed class TunnelsViewModelSessionForwardSaveTests
{
    [Fact]
    public void AForwardBoundToTheIpv6Loopback_IsSavedWithThatBindAddress()
    {
        var profile = new ServerProfileDto { Id = "srv-1", DisplayName = "App" };
        var forward = Forward("::1");

        Assert.True(TunnelsViewModel.ApplyTunnelToServerProfile(profile, forward));

        Assert.Equal(["[::1]:8443:api.internal:443"], profile.SshLocalForwards);
    }

    [Fact]
    public void AForwardOnTheIpv4Loopback_IsStillSavedInTheCompactForm()
    {
        var profile = new ServerProfileDto { Id = "srv-1", DisplayName = "App" };
        var forward = Forward("127.0.0.1");

        Assert.True(TunnelsViewModel.ApplyTunnelToServerProfile(profile, forward));

        Assert.Equal(["8443:api.internal:443"], profile.SshLocalForwards);
    }

    [Fact]
    public void TheSameForwardOnBothLoopbacks_IsSavedTwice()
    {
        var profile = new ServerProfileDto { Id = "srv-1", DisplayName = "App" };

        Assert.True(TunnelsViewModel.ApplyTunnelToServerProfile(profile, Forward("127.0.0.1")));
        Assert.True(TunnelsViewModel.ApplyTunnelToServerProfile(profile, Forward("::1")));
        Assert.True(TunnelsViewModel.ApplyTunnelToServerProfile(profile, Forward("::1")));

        Assert.Equal(2, profile.SshLocalForwards.Count);
    }

    private static TunnelInfo Forward(string bindHost) =>
        new("App", LocalPort: 8443, RemoteHost: "api.internal", RemotePort: 443, StartedAt: DateTime.UnixEpoch, IsAlive: true)
        {
            LocalBindHost = bindHost,
            SessionForwardId = "fwd-" + bindHost
        };
}
