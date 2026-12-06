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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Pins the bind host a session forward or a profile <c>LocalForward</c> may use: the IPv4
/// loopback range the registry already accepts, plus <c>::1</c>, and nothing else.
/// </summary>
/// <remarks>
/// <b>It used to fail the whole connect.</b> A profile <c>LocalForward</c> bound to <c>::1</c>
/// reached <c>TunnelManager.BuildTunnelInfo</c>, whose bind host check knew only IPv4 loopback
/// addresses, and threw outside the forward's own error handling. The widening is a separate
/// method on purpose: the gateway tunnel registry, the Plink runner and the ownership probe rely
/// on <see cref="LoopbackBinding.TryNormalizeHost"/> staying IPv4-only.
/// </remarks>
public sealed class LoopbackBindingForwardBindTests
{
    [Theory]
    [InlineData("::1", "::1")]
    [InlineData("[::1]", "::1")]
    [InlineData("  [::1]  ", "::1")]
    [InlineData("0:0:0:0:0:0:0:1", "::1")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("127.0.0.7", "127.0.0.7")]
    [InlineData("", "127.0.0.1")]
    [InlineData(null, "127.0.0.1")]
    public void LoopbackHosts_AreAccepted(string? host, string expected)
    {
        Assert.True(LoopbackBinding.TryNormalizeForwardBindHost(host, out string normalized));
        Assert.Equal(expected, normalized);
        Assert.Equal(expected, LoopbackBinding.NormalizeForwardBindHost(host));
    }

    [Theory]
    [InlineData("fe80::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::1%3")]
    [InlineData("::")]
    [InlineData("::2")]
    [InlineData("2001:db8::1")]
    [InlineData("[::2]")]
    [InlineData("[::1")]
    [InlineData("::1]")]
    [InlineData("[[::1]]")]
    [InlineData("[::1]:22")]
    [InlineData("[::1]:")]
    [InlineData("[::1]:99999")]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.5")]
    [InlineData("127.0.1.1")]
    [InlineData("localhost")]
    public void AnythingElse_IsRefused(string host)
    {
        Assert.False(LoopbackBinding.TryNormalizeForwardBindHost(host, out _));
        Assert.Throws<ArgumentException>(() => LoopbackBinding.NormalizeForwardBindHost(host));
    }

    /// <summary>
    /// The registry's check must not widen: a tunnel registered on <c>::1</c> would reach the
    /// alias reservation and the Plink runner, which only know IPv4 addresses.
    /// </summary>
    [Theory]
    [InlineData("::1")]
    [InlineData("[::1]")]
    public void TheRegistryCheck_StaysIpv4Only(string host)
    {
        Assert.False(LoopbackBinding.TryNormalizeHost(host, out _));
        Assert.Throws<ArgumentException>(() => LoopbackBinding.NormalizeHost(host));
    }

    [Fact]
    public void ABuiltTunnelInfo_KeepsTheIpv6LoopbackBindHost()
    {
        TunnelInfo info = TunnelManager.BuildTunnelInfo(
            "bastion.corp",
            localPort: 8443,
            remoteHost: "db.internal",
            remotePort: 5432,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0,
            gatewayRoute: null,
            localBindHost: "[::1]");

        Assert.Equal("::1", info.LocalBindHost);
    }

    [Fact]
    public void ABuiltTunnelInfo_RefusesAnotherIpv6Address()
    {
        Assert.Throws<ArgumentException>(() => TunnelManager.BuildTunnelInfo(
            "bastion.corp",
            localPort: 8443,
            remoteHost: "db.internal",
            remotePort: 5432,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0,
            gatewayRoute: null,
            localBindHost: "fe80::1"));
    }

    [Theory]
    [InlineData(SshSessionForwardKind.Local)]
    [InlineData(SshSessionForwardKind.DynamicSocks)]
    public void ASessionForwardOnTheIpv6Loopback_BuildsInsteadOfThrowing(SshSessionForwardKind kind)
    {
        var request = new SshSessionForwardRequest(
            kind,
            LocalPort: 8443,
            RemoteHost: kind == SshSessionForwardKind.Local ? "db.internal" : string.Empty,
            RemotePort: kind == SshSessionForwardKind.Local ? 5432 : 0,
            LocalBindHost: "::1",
            Label: "v6");

        bool ok = SshShellSession.TryBuildSessionForward(
            request, "bastion.corp", out _, out var info, out _, out var error);

        Assert.True(ok, error);
        Assert.NotNull(info);
        Assert.Equal("::1", info.LocalBindHost);
    }
}
