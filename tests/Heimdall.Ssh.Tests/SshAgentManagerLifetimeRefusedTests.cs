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

using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// An agent that supports time limits but refuses a timed key is reported as having refused the
/// lifetime, distinct from a refused key and from an agent without time limits; the key is never
/// silently added without its limit.
/// </summary>
public sealed class SshAgentManagerLifetimeRefusedTests
{
    private sealed class RefusingTimedAgent : IMutableSshAgent
    {
        public string Name => "Refusing";
        public bool SupportsLifetimeConstraint => true;
        public int AddCalls { get; private set; }
        public bool IsAvailable() => true;
        public IReadOnlyList<ISshAgentKey> GetIdentities() => [];

        public bool AddIdentity(byte[] addIdentityWireMessage)
        {
            AddCalls++;
            return false;
        }

        public bool RemoveIdentity(byte[] publicKeyBlob) => false;
        public bool RemoveAllIdentities() => true;
    }

    [Fact]
    public void TimedAddRefusedByAnAgentThatSupportsLifetimes_IsLifetimeRefused()
    {
        RefusingTimedAgent agent = new();
        SshAgentRegistry registry = new([agent]);
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, "ttl@host", "", SshPrivateKeyFormat.OpenSsh);

        SshAgentOperationResult timed = SshAgentManager.AddKey(registry, pair.PrivateKey, null, "ttl@host", lifetimeSeconds: 3600);

        Assert.False(timed.Success);
        Assert.Equal(SshAgentOperationErrorCode.LifetimeRefused, timed.ErrorCode);
        Assert.Equal(1, agent.AddCalls);
    }

    [Fact]
    public void UntimedAddRefused_IsKeyRefused()
    {
        RefusingTimedAgent agent = new();
        SshAgentRegistry registry = new([agent]);
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, "ttl@host", "", SshPrivateKeyFormat.OpenSsh);

        SshAgentOperationResult untimed = SshAgentManager.AddKey(registry, pair.PrivateKey, null, "ttl@host", lifetimeSeconds: null);

        Assert.False(untimed.Success);
        Assert.Equal(SshAgentOperationErrorCode.KeyRefused, untimed.ErrorCode);
    }
}
