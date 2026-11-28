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

using Renci.SshNet;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// What a lost tunnel reports about itself: the key it was registered under, and the port
/// the user knows it by.
/// </summary>
public sealed class TunnelLossNoticeTests
{
    private const int RemoteBindPort = 45390;
    private const int RemoteTrackingKey = -41;

    // A remote-only tunnel is registered under a negative key and shown by its remote bind port.
    // The supervisor looks a lost tunnel up by the key, so a notice that carried the bind port in
    // its place would find the wrong tunnel, or none. Proved against the mutant that raises the
    // bind port as the tracking key: the key assertion goes red.
    [Fact]
    public void LosingARemoteOnlyTunnel_NamesItsTrackingKeyAndItsRemoteBindPort()
    {
        using TunnelManager manager = new(
            static (_, _, _, _, _, _) => throw new InvalidOperationException("no dial expected"),
            static _ => throw new InvalidOperationException("no dial expected"),
            static (_, _, _, _, _, _) => throw new InvalidOperationException("no dial expected"),
            static (_, _, _, _) => throw new InvalidOperationException("no dial expected"),
            Timeout.InfiniteTimeSpan);
        TunnelInfo info = new(
            ServerName: "gw.example.com",
            LocalPort: 0,
            RemoteHost: string.Empty,
            RemotePort: 0,
            StartedAt: DateTime.UtcNow,
            IsAlive: true)
        {
            TrackingKey = RemoteTrackingKey,
            RemoteBindPort = RemoteBindPort,
            EffectiveRemoteLocalPort = 5000
        };
        Assert.True(info.IsRemoteOnly);

        using DeadClient client = new();
        TunnelResult registered = manager.RegisterTunnelSession(
            new TunnelSession(client, forwardedPort: null, info),
            RemoteTrackingKey,
            info);
        Assert.True(registered.Success);

        List<TunnelLossNotice> notices = [];
        List<int> lostPorts = [];
        manager.TunnelLossNoticed += notices.Add;
        manager.TunnelLost += lostPorts.Add;

        manager.SweepDeadTunnels();

        TunnelLossNotice notice = Assert.Single(notices);
        Assert.Equal(RemoteTrackingKey, notice.TrackingKey);
        Assert.Equal(RemoteBindPort, notice.ReportedPort);
        Assert.Equal([RemoteBindPort], lostPorts);
        Assert.False(manager.HasTunnel(RemoteTrackingKey));
    }

    private sealed class DeadClient : SshClient
    {
        public DeadClient()
            : base("127.0.0.1", "u", "p")
        {
        }

        public override bool IsConnected => false;
    }
}
