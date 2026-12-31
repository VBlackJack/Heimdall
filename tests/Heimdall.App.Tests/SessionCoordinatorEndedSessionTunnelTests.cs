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

using System.Reflection;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

public sealed partial class SessionCoordinatorPreMountTests
{
    // An ended or failed session still holds its tunnel reference until its pane closes, but it
    // must not be counted as a session using the tunnel when the user closes that tunnel.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CountSessionsOnTunnel_SkipsAPaneWhoseSessionHasEnded(bool failed)
    {
        const int Port = 45993;
        using TestHarness harness = TestHarness.Create();
        SessionTabViewModel tab = harness.Main.Connection.AddSession("ended-session", "Ended", "SSH");
        tab.PrimaryPane.ServerId = "ended-session";
        Assert.True(harness.StateMachine.TryTransition("ended-session", ConnectionState.Initializing));
        Assert.True(harness.StateMachine.TryTransition("ended-session", ConnectionState.ValidatingConfig));
        Assert.True(harness.StateMachine.TryTransition("ended-session", ConnectionState.LaunchingSsh));
        harness.StateMachine.SetTunnelInfo("ended-session", Port, 0, leaseId: 3);
        Assert.True(harness.StateMachine.TryTransition("ended-session", ConnectionState.Connected));
        MethodInfo count = typeof(TunnelsViewModel).GetMethod(
            "CountSessionsOnTunnel",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(1, count.Invoke(harness.Main.Tunnels, [Port]));

        Assert.True(harness.StateMachine.TryEndSession("ended-session", failed ? "lost" : null));

        Assert.Equal(0, count.Invoke(harness.Main.Tunnels, [Port]));
    }
}
