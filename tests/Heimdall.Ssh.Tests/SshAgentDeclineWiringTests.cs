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
using System.Text;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// How a declined agent signature is wired through the factory, the failure classification and
/// the places that copy a parameter set: a new connection asks again, a decline outlives the
/// connection attempt, and no later retry can sign a key the user refused.
/// </summary>
public sealed class SshAgentDeclineWiringTests
{
    private const string Rsa = "ssh-rsa";

    private static readonly BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public void TheFactory_BuildsTheDeclineAwareAgentMethod_ForEveryAgentKey()
    {
        FakeKey key = new(Rsa, "agent-key");

        ConnectionInfo info = SshConnectionFactory.Create(Parameters(), Registry(key));

        AuthenticationMethod method = Assert.Single(info.AuthenticationMethods, m => m.Name == "publickey");
        Assert.IsType<SshAgentAuthenticationMethod>(method);
    }

    [Fact]
    public void TheFactory_BuildsTheDeclineAwareAgentMethod_ForAChosenAgentKey()
    {
        FakeKey key = new(Rsa, "chosen-key");
        SshConnectionParams connectionParams = Parameters(fingerprint: SshAgentKeyFingerprints.Compute(key.PublicKeyBlob));

        ConnectionInfo info = SshConnectionFactory.Create(connectionParams, Registry(key));

        AuthenticationMethod method = Assert.Single(info.AuthenticationMethods, m => m.Name == "publickey");
        Assert.IsType<SshAgentAuthenticationMethod>(method);
    }

    /// <summary>
    /// With only the agent to sign in, a declined key has nothing to fall back to.
    /// </summary>
    [Fact]
    public void AnAgentOnlyProfile_HasNoOtherMethodToFallBackTo()
    {
        ConnectionInfo info = SshConnectionFactory.Create(Parameters(), Registry(new FakeKey(Rsa, "k")));

        Assert.False(RecorderOf(info).HasUntriedMethod);
    }

    /// <summary>
    /// With a password (and its keyboard-interactive twin) ahead of the agent, there is.
    /// </summary>
    [Fact]
    public void AProfileWithAPassword_HasAMethodToFallBackTo()
    {
        ConnectionInfo info = SshConnectionFactory.Create(
            Parameters(password: "secret"),
            Registry(new FakeKey(Rsa, "k")));

        Assert.True(RecorderOf(info).HasUntriedMethod);
    }

    [Fact]
    public void AProfileWithAKeyboardInteractiveResponder_HasAMethodToFallBackTo()
    {
        ConnectionInfo info = SshConnectionFactory.Create(
            Parameters(responder: _ => "answer"),
            Registry(new FakeKey(Rsa, "k")));

        Assert.True(RecorderOf(info).HasUntriedMethod);
    }

    /// <summary>
    /// A new connection starts clean: the user is asked again about a key they declined before.
    /// </summary>
    [Fact]
    public void ANewConnection_AsksAgainAboutAKeyDeclinedByAnEarlierOne()
    {
        FakeKey key = new("ssh-ed25519", "k");
        SshConnectionParams connectionParams = Parameters(confirm: _ => false);
        SshAgentRegistry registry = Registry(key);

        ConnectionInfo first = SshConnectionFactory.Create(connectionParams, registry);
        HostAlgorithm algorithm = Assert.Single(Sources(first).Single().HostKeyAlgorithms);
        Assert.Throws<SshAgentSigningDeclinedException>(() => algorithm.Sign([1]));
        Assert.Empty(Sources(first).Single().HostKeyAlgorithms);

        ConnectionInfo second = SshConnectionFactory.Create(connectionParams, registry);

        Assert.Single(Sources(second).Single().HostKeyAlgorithms);
    }

    /// <summary>
    /// The decline reaches the parameter set, and a later connection built from the same
    /// parameters does not clear it.
    /// </summary>
    [Fact]
    public void ADecline_OutlivesTheConnectionAttemptThatSawIt()
    {
        FakeKey key = new("ssh-ed25519", "k");
        SshConnectionParams connectionParams = Parameters(confirm: _ => false);
        SshAgentRegistry registry = Registry(key);
        Assert.False(connectionParams.AgentSigning.AnyDeclined);

        ConnectionInfo first = SshConnectionFactory.Create(connectionParams, registry);
        Assert.Throws<SshAgentSigningDeclinedException>(
            () => Sources(first).Single().HostKeyAlgorithms.Single().Sign([1]));
        Assert.True(connectionParams.AgentSigning.AnyDeclined);

        SshConnectionFactory.Create(connectionParams, registry);

        Assert.True(connectionParams.AgentSigning.AnyDeclined);
    }

    [Fact]
    public void ARecordedDecline_IsNeverTakenBack()
    {
        SshAgentSigningObservation observation = new();

        observation.RecordDeclined();
        observation.RecordDeclined();

        Assert.True(observation.AnyDeclined);
    }

    [Fact]
    public void ANewParameterSet_StartsWithoutADecline()
    {
        Assert.False(new SshConnectionParams { Host = "h", Username = "u" }.AgentSigning.AnyDeclined);
    }

    /// <summary>
    /// After a decline, every authentication refusal is reported as the decline, so no retry
    /// that signs without a prompt is offered.
    /// </summary>
    [Theory]
    [InlineData("Permission denied (publickey).")]
    [InlineData("Permission denied (password).")]
    [InlineData("Permission denied (keyboard-interactive).")]
    [InlineData("Permission denied.")]
    [InlineData("No suitable authentication method found to complete authentication (publickey,password).")]
    public void AnAuthenticationRefusalAfterADecline_IsClassifiedAsTheDecline(string refusal)
    {
        SshConnectionParams declined = Parameters(password: "secret");
        declined.AgentSigning.RecordDeclined();

        SshFailureInfo info = FailureClassifier.Classify(new SshAuthenticationException(refusal), declined);
        SshFailureInfo untouched = FailureClassifier.Classify(
            new SshAuthenticationException(refusal),
            Parameters(password: "secret"));

        Assert.Equal(SshFailureCode.AgentSigningDeclined, info.Code);
        Assert.True(info.IsFatal);
        Assert.NotEqual(SshFailureCode.AgentSigningDeclined, untouched.Code);
    }

    [Fact]
    public void AFailureThatIsNotAnAuthenticationRefusal_KeepsItsCodeAfterADecline()
    {
        SshConnectionParams declined = Parameters();
        declined.AgentSigning.RecordDeclined();

        SshFailureInfo info = FailureClassifier.Classify(new SshOperationTimeoutException("timed out"), declined);

        Assert.Equal(SshFailureCode.NetworkTimedOut, info.Code);
    }

    /// <summary>
    /// The tunnel path builds its own result for an authentication refusal; it must not give
    /// the Plink fallback a plain refusal to retry.
    /// </summary>
    [Fact]
    public void TheGatewayFailureResult_AfterADecline_IsTheDecline()
    {
        SshConnectionParams gateway = Parameters();
        gateway.AgentSigning.RecordDeclined();

        TunnelResult declined = TunnelManager.ClassifyAndBuildFailureResult(
            new SshAuthenticationException("Permission denied."),
            () => { },
            isChained: false,
            gateway);
        TunnelResult plain = TunnelManager.ClassifyAndBuildFailureResult(
            new SshAuthenticationException("Permission denied."),
            () => { },
            isChained: false,
            Parameters());

        Assert.Equal(SshFailureCode.AgentSigningDeclined, declined.FailureCode);
        Assert.Equal(SshFailureCode.AuthRejected, plain.FailureCode);
    }

    [Fact]
    public void TheLoopbackHopOfAChain_SharesTheDeclineWithItsGateway()
    {
        SshConnectionParams gateway = Parameters();
        MethodInfo create = typeof(TunnelManager).GetMethod(
            "CreateLoopbackHopParams",
            BindingFlags.NonPublic | BindingFlags.Static)!;

        var hop = (SshConnectionParams)create.Invoke(null, [gateway, 2222])!;

        Assert.Same(gateway.AgentSigning, hop.AgentSigning);
    }

    [Fact]
    public void TheDiagnosticLoopbackHop_SharesTheDeclineWithItsGateway()
    {
        SshConnectionParams gateway = Parameters();

        SshConnectionParams hop = SshGatewayDiagnosticSession.BuildLoopbackHopParams(gateway, 2222);

        Assert.Same(gateway.AgentSigning, hop.AgentSigning);
    }

    [Fact]
    public void TheRecorder_SaysAMethodIsLeft_OnlyWhileItHasNotRunAndTheServerStillListsIt()
    {
        PasswordAuthenticationMethod password = new("u", "p");
        SshAuthenticationRecorder recorder = new();
        recorder.Track(password);

        Assert.True(recorder.HasUntriedMethod);

        recorder.RecordAllowed(["publickey"]);
        Assert.False(recorder.HasUntriedMethod);

        recorder.RecordAllowed(["publickey", "password"]);
        Assert.True(recorder.HasUntriedMethod);

        recorder.MarkInvoked(password);
        Assert.False(recorder.HasUntriedMethod);
    }

    [Fact]
    public void TheRecorder_KeepsTheLatestServerAnswer_AndIgnoresAnEmptyOne()
    {
        SshAuthenticationRecorder recorder = new();
        Assert.True(recorder.PublicKeyAllowed);

        recorder.RecordAllowed(["publickey", "password"]);
        recorder.RecordAllowed([]);
        recorder.RecordAllowed(null);
        Assert.True(recorder.PublicKeyAllowed);

        recorder.RecordAllowed(["password"]);
        Assert.False(recorder.PublicKeyAllowed);

        recorder.RecordAllowed(["publickey"]);
        Assert.True(recorder.PublicKeyAllowed);
    }

    [Fact]
    public void TheRecorder_ReadsMethodNamesCaseSensitively_AsTheLibraryDoes()
    {
        SshAuthenticationRecorder recorder = new();

        recorder.RecordAllowed(["PublicKey"]);

        Assert.False(recorder.PublicKeyAllowed);
    }

    private static SshAuthenticationRecorder RecorderOf(ConnectionInfo info)
    {
        SshAgentAuthenticationMethod method = Assert.IsType<SshAgentAuthenticationMethod>(
            Assert.Single(info.AuthenticationMethods, m => m.Name == "publickey"));
        FieldInfo field = typeof(SshAgentAuthenticationMethod).GetField("_recorder", NonPublicInstance)!;
        return (SshAuthenticationRecorder)field.GetValue(method)!;
    }

    private static IPrivateKeySource[] Sources(ConnectionInfo info)
    {
        var method = (PrivateKeyAuthenticationMethod)Assert.Single(
            info.AuthenticationMethods, m => m.Name == "publickey");
        return [.. method.KeyFiles];
    }

    private static SshAgentRegistry Registry(params FakeKey[] keys) =>
        new([new FakeAgent("agent", keys)]);

    private static SshConnectionParams Parameters(
        string? password = null,
        Func<ISshAgentKey, bool>? confirm = null,
        Func<string, string?>? responder = null,
        string? fingerprint = null) =>
        new()
        {
            Host = "host.example.test",
            Port = 22,
            Username = "user",
            Password = password,
            ConfirmAgentSign = confirm,
            KeyboardInteractiveResponder = responder,
            AgentKeyFingerprint = fingerprint,
        };

    private sealed class FakeAgent(string name, IReadOnlyList<ISshAgentKey> identities) : ISshAgent
    {
        public string Name { get; } = name;

        public bool IsAvailable() => true;

        public IReadOnlyList<ISshAgentKey> GetIdentities() => identities;
    }

    private sealed class FakeKey(string keyType, string id) : ISshAgentKey
    {
        public string Comment => id;

        public string KeyType => keyType;

        public byte[] PublicKeyBlob { get; } =
            [.. Encoding.ASCII.GetBytes(keyType), .. Encoding.ASCII.GetBytes(id)];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [4, 5, 6];
    }
}
