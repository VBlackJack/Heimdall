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

using Heimdall.Ssh.Agents;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A silent agent is not a transient drop: a tunnel that reconnected on it would ask the agent to sign,
/// and reopen its confirmation window, at every attempt.
/// </summary>
public sealed class TunnelReconnectAgentTimeoutTests
{
    [Fact]
    public void AnAuthenticationTimeoutCode_IsNotRetriable()
    {
        Assert.False(TunnelReconnectPolicy.ShouldRetry(null, SshFailureCode.AuthTimeout));
    }

    [Fact]
    public void ASilentAgent_IsNotRetriable_EvenWrapped()
    {
        var silent = new SshAgentTimeoutException(new TimeoutException());

        Assert.False(TunnelReconnectPolicy.ShouldRetry(silent));
        Assert.False(TunnelReconnectPolicy.ShouldRetry(new InvalidOperationException("outer", silent)));
    }

    [Fact]
    public void AnotherTimeout_IsStillRetried()
    {
        Assert.True(TunnelReconnectPolicy.ShouldRetry(new TimeoutException()));
    }
}
