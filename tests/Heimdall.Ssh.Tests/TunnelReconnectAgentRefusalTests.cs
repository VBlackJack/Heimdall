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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// An SSH agent that refuses to sign is a deliberate answer, not a transient drop: a tunnel does
/// not reconnect on it, and the user reconnects manually. Any other exception keeps its verdict.
/// </summary>
public sealed class TunnelReconnectAgentRefusalTests
{
    [Fact]
    public void AnAgentRefusal_IsNotRetriable()
    {
        Assert.False(TunnelReconnectPolicy.ShouldRetry(new SshAgentRefusedException()));
    }

    [Fact]
    public void AnAgentRefusal_IsNotRetriable_WhenWrapped()
    {
        var wrapped = new InvalidOperationException("tunnel failed", new IOException("sign-in", new SshAgentRefusedException()));

        Assert.False(TunnelReconnectPolicy.ShouldRetry(wrapped));
    }

    [Fact]
    public void APlainInvalidOperationException_KeepsItsVerdict()
    {
        Assert.True(TunnelReconnectPolicy.ShouldRetry(new InvalidOperationException("no agent refusal here")));
        Assert.True(TunnelReconnectPolicy.ShouldRetry(new InvalidOperationException("outer", new IOException("inner"))));
    }
}
