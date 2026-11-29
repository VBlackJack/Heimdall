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

using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests.Configuration;

/// <summary>
/// A remote forward lets the far end reach a port on this machine, so a profile that came from a
/// file must be confirmed before it opens one, and a shared profile is asked every time.
/// </summary>
public sealed class ProfileExecutionTrustRemoteForwardTests
{
    [Theory]
    [InlineData("SSH")]
    [InlineData("RDP")]
    [InlineData("LOCAL")]
    public void CarriesRemoteForwardPayload_AnyProtocolWithABindPort_IsTrue(string protocol)
    {
        ServerProfileDto profile = new() { ConnectionType = protocol, RemoteBindPort = 2222, RemoteLocalPort = 8080 };

        Assert.True(ProfileExecutionTrust.CarriesRemoteForwardPayload(profile));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void CarriesRemoteForwardPayload_BindPortOutsideTheRange_IsFalse(int bindPort)
    {
        ServerProfileDto profile = new() { ConnectionType = "SSH", RemoteBindPort = bindPort, RemoteLocalPort = 8080 };

        Assert.False(ProfileExecutionTrust.CarriesRemoteForwardPayload(profile));
    }

    [Fact]
    public void RequiresRemoteForwardConfirmation_UnconfirmedForwardOnlyProfile_IsTrue()
    {
        ServerProfileDto profile = new() { ConnectionType = "SSH", RemoteBindPort = 2222, ExecutionConfirmed = false };

        Assert.True(ProfileExecutionTrust.RequiresRemoteForwardConfirmation(profile));
        Assert.False(ProfileExecutionTrust.RequiresPostConnectConfirmation(profile));
    }

    [Fact]
    public void RequiresRemoteForwardConfirmation_ConfirmedProfile_IsFalse()
    {
        ServerProfileDto profile = new() { ConnectionType = "SSH", RemoteBindPort = 2222, ExecutionConfirmed = true };

        Assert.False(ProfileExecutionTrust.RequiresRemoteForwardConfirmation(profile));
    }

    [Fact]
    public void RequiresRemoteForwardConfirmation_NoForward_IsFalse()
    {
        ServerProfileDto profile = new() { ConnectionType = "SSH", RemoteBindPort = 0, ExecutionConfirmed = false };

        Assert.False(ProfileExecutionTrust.RequiresRemoteForwardConfirmation(profile));
    }

    [Fact]
    public void RequiresRemoteForwardConfirmation_SharedProfileEvenWhenFlagged_IsTrue()
    {
        ServerProfileDto profile = new()
        {
            Id = SharedSessionIds.PrefixFor("source1") + "one",
            ConnectionType = "SSH",
            RemoteBindPort = 2222,
            ExecutionConfirmed = true
        };

        Assert.True(SharedSessionIds.IsSharedProfile(profile));
        Assert.True(ProfileExecutionTrust.RequiresRemoteForwardConfirmation(profile));
    }

    [Fact]
    public void WithoutUnconfirmedRemoteForward_Unconfirmed_ReturnsACopyWithTheForwardClearedAndLeavesTheOriginal()
    {
        ServerProfileDto profile = new()
        {
            Id = "srv-1",
            DisplayName = "App",
            ConnectionType = "SSH",
            RemoteBindPort = 2222,
            RemoteLocalPort = 8080
        };

        ServerProfileDto safe = ProfileExecutionTrust.WithoutUnconfirmedRemoteForward(profile);

        Assert.NotSame(profile, safe);
        Assert.Equal(0, safe.RemoteBindPort);
        Assert.Equal(0, safe.RemoteLocalPort);
        Assert.Equal("srv-1", safe.Id);
        Assert.Equal(2222, profile.RemoteBindPort);
        Assert.Equal(8080, profile.RemoteLocalPort);
    }

    [Fact]
    public void WithoutUnconfirmedRemoteForward_Confirmed_ReturnsTheSameProfile()
    {
        ServerProfileDto profile = new()
        {
            ConnectionType = "SSH",
            RemoteBindPort = 2222,
            RemoteLocalPort = 8080,
            ExecutionConfirmed = true
        };

        Assert.Same(profile, ProfileExecutionTrust.WithoutUnconfirmedRemoteForward(profile));
    }
}
