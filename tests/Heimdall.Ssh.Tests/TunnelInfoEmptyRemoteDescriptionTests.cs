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

/// <summary>A tunnel with no remote host (SOCKS proxy, remote forward) is named without an empty target.</summary>
public sealed class TunnelInfoEmptyRemoteDescriptionTests
{
    // Mutant: the empty-remote branch removed (the row reads "... -> :0").
    [Fact]
    public void ASocksTunnel_IsNamedWithoutATarget()
    {
        TunnelInfo socks = new("gw.example.test", 1080, string.Empty, 0, DateTime.UtcNow, IsAlive: true)
        {
            SocksProxyPort = 1080,
            Label = "proxy"
        };

        Assert.Equal("proxy 1080", socks.ToString());
    }

    [Fact]
    public void ARemoteOnlyTunnel_IsNamedWithoutATarget()
    {
        TunnelInfo remote = new("gw.example.test", 22, string.Empty, 0, DateTime.UtcNow, IsAlive: true)
        {
            RemoteBindPort = 9000
        };

        Assert.Equal("gw.example.test 22", remote.ToString());
    }

    // Mutant: LocalDisplay compares the bind host with a plain string equality, so a spelling the
    // loopback binding normalizes to the default (here with surrounding spaces) shows as a
    // different address.
    [Fact]
    public void ASpellingOfTheDefaultBindHost_IsRecognizedThroughTheLoopbackBinding()
    {
        const string spelling = " 127.0.0.1 ";
        TunnelInfo tunnel = new("gw.example.test", 8080, "t.example.test", 80, DateTime.UtcNow, IsAlive: true)
        {
            LocalBindHost = spelling
        };

        Assert.True(LoopbackBinding.IsDefaultHost(spelling));
        Assert.Equal("8080", tunnel.LocalDisplay);
    }
}
