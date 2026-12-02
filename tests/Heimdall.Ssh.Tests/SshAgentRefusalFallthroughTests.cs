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

using System.Text;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.OpenSsh;
using Heimdall.Ssh.Pageant;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// What happens when the agent itself answers a signing request with SSH_AGENT_FAILURE: the
/// parsers name it, the connection moves on like after a decline, and it is never a decline.
/// </summary>
/// <remarks>
/// The library's own pass over the sources is replaced by a copy of what it does (sign each
/// offered algorithm in order until the server accepts one), because a pass needs a live
/// session. The loop under test, the ledger, the sources and the recorder are the shipped ones.
/// </remarks>
public sealed class SshAgentRefusalFallthroughTests
{
    private const string Rsa = "ssh-rsa";
    private const string Host = "bastion.example.test";
    private const int Port = 22;

    private const byte AgentFailureType = 5;

    [Fact]
    public void Pageant_AFailureReply_IsTheAgentsRefusal()
    {
        byte[] response = [0, 0, 0, 1, AgentFailureType];

        Assert.Throws<SshAgentRefusedException>(() => PageantClient.ParseSignResponse(response));
    }

    [Fact]
    public void Pageant_AnyOtherUnexpectedReply_KeepsTheUnexpectedReplyFailure()
    {
        byte[] response = [0, 0, 0, 1, 99];

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => PageantClient.ParseSignResponse(response));
        Assert.IsNotType<SshAgentRefusedException>(ex);
    }

    [Fact]
    public void OpenSsh_AFailureReply_IsTheAgentsRefusal()
    {
        byte[] response = OpenSshAgentProtocol.BuildMessage(OpenSshAgentProtocol.SshAgentFailure, static _ => { });

        Assert.Throws<SshAgentRefusedException>(() => OpenSshAgentProtocol.ParseSignResponse(response));
    }

    [Fact]
    public void OpenSsh_AnyOtherUnexpectedReply_KeepsTheUnexpectedReplyFailure()
    {
        byte[] response = OpenSshAgentProtocol.BuildMessage(
            OpenSshAgentProtocol.SshAgentSuccess,
            static _ => { });

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => OpenSshAgentProtocol.ParseSignResponse(response));
        Assert.IsNotType<SshAgentRefusedException>(ex);
    }

    /// <summary>
    /// A refusal with a password still to try: the connection moves on with a failure, and the
    /// parameter set never learns of a decline.
    /// </summary>
    [Fact]
    public void ARefusal_WithAPasswordLeft_MovesOn_AndIsNeverADecline()
    {
        FakeKey refusing = new("ssh-ed25519", "refusing", refuses: true);
        Run run = new([refusing]);
        run.Recorder.Track(new PasswordAuthenticationMethod("user", "secret"));

        AuthenticationResult result = run.Authenticate(_ => true);

        Assert.Equal(AuthenticationResult.Failure, result);
        Assert.Equal(1, refusing.SignCalls);
        Assert.Equal(1, run.SignInCalls);
        Assert.False(run.Observation.AnyDeclined);
        Assert.Null(run.Ledger.LastDecline);
        Assert.NotNull(run.Ledger.LastRefusal);
    }

    /// <summary>
    /// A refusal with nothing left to fall back to: the refusal is what the caller sees, and
    /// it is classified as the unexpected-reply failure it was before this change.
    /// </summary>
    [Fact]
    public void ARefusal_WithNothingElseLeft_IsRethrown_WithTheCodeItAlwaysHad()
    {
        FakeKey refusing = new("ssh-ed25519", "refusing", refuses: true);
        Run run = new([refusing]);

        SshAgentRefusedException thrown = Assert.Throws<SshAgentRefusedException>(
            () => run.Authenticate(_ => true));

        Assert.Same(run.Ledger.LastRefusal, thrown);
        Assert.IsAssignableFrom<InvalidOperationException>(thrown);
        Assert.False(run.Observation.AnyDeclined);
        SshConnectionParams parameters = new() { Host = Host, Username = "user" };
        SshFailureInfo now = FailureClassifier.Classify(thrown, parameters);
        SshFailureInfo before = FailureClassifier.Classify(
            new InvalidOperationException("Unexpected agent response type: 5."),
            parameters);
        Assert.Equal(before.Code, now.Code);
        Assert.NotEqual(SshFailureCode.AgentSigningDeclined, now.Code);
    }

    /// <summary>
    /// Every key refused, another method already run: no method is left, so it is rethrown.
    /// </summary>
    [Fact]
    public void ARefusal_AfterTheOtherMethodsAlreadyRan_IsRethrown()
    {
        FakeKey refusing = new("ssh-ed25519", "refusing", refuses: true);
        Run run = new([refusing]);
        PasswordAuthenticationMethod ran = new("user", "secret");
        run.Recorder.Track(ran);
        run.Recorder.MarkInvoked(ran);

        Assert.Throws<SshAgentRefusedException>(() => run.Authenticate(_ => true));
    }

    /// <summary>
    /// A refused key is not asked again in the later algorithm passes, and the next key signs in.
    /// </summary>
    [Fact]
    public void ARefusedKey_IsNeverAskedAgain_AndTheNextKeyStillSignsIn()
    {
        FakeKey refusing = new(Rsa, "refusing", refuses: true);
        FakeKey accepted = new(Rsa, "accepted", refuses: false);
        Run run = new([refusing, accepted]);

        AuthenticationResult result = run.Authenticate(
            algorithm => algorithm.Name == Rsa && algorithm.Data.SequenceEqual(accepted.PublicKeyBlob));

        Assert.Equal(AuthenticationResult.Success, result);
        Assert.Equal(1, refusing.SignCalls);
        Assert.Equal(3, accepted.SignCalls);
        Assert.False(run.Observation.AnyDeclined);
    }

    /// <summary>
    /// A refusal the ledger did not record does not loop: with no progress the exception
    /// travels on instead of asking the same question again.
    /// </summary>
    [Fact]
    public void ARefusalThatSpentNoAttempt_IsRethrownInsteadOfLooping()
    {
        SshAgentDeclineLedger ledger = new(new SshAgentSigningObservation());
        SshAuthenticationRecorder recorder = new();
        int calls = 0;

        Assert.Throws<SshAgentRefusedException>(() =>
            SshAgentAuthenticationMethod.Authenticate(
                () =>
                {
                    // A loop that kept asking would end here instead of never ending.
                    if (++calls > 3)
                    {
                        throw new InvalidOperationException("The refusal was asked again and again.");
                    }

                    throw new SshAgentRefusedException();
                },
                () => null,
                () => true,
                ledger,
                recorder,
                Host,
                Port));

        Assert.Equal(1, calls);
    }

    /// <summary>
    /// Through the factory: the agent's refusal spends the key, and the parameter set stays
    /// free of any decline, so no retry is blocked because of it.
    /// </summary>
    [Fact]
    public void TheFactory_ARefusal_SpendsTheKey_AndLeavesTheParameterSetWithoutADecline()
    {
        FakeKey key = new("ssh-ed25519", "k", refuses: true);
        SshConnectionParams connectionParams = new()
        {
            Host = Host,
            Port = Port,
            Username = "user",
            Password = "secret",
        };

        ConnectionInfo info = SshConnectionFactory.Create(
            connectionParams,
            new SshAgentRegistry([new FakeAgent(key)]));
        var method = (PrivateKeyAuthenticationMethod)Assert.Single(
            info.AuthenticationMethods, m => m.Name == "publickey");
        IPrivateKeySource source = Assert.Single(method.KeyFiles);

        Assert.Throws<SshAgentRefusedException>(() => Assert.Single(source.HostKeyAlgorithms).Sign([1]));

        Assert.False(connectionParams.AgentSigning.AnyDeclined);
        Assert.Empty(source.HostKeyAlgorithms);
    }

    /// <summary>
    /// With a password set, the password method is built and runs before the agent method, so
    /// it is there to fall back to after a refusal.
    /// </summary>
    [Fact]
    public void TheFactory_WithAPassword_PutsAPasswordMethodAheadOfTheAgentMethod()
    {
        SshConnectionParams connectionParams = new()
        {
            Host = Host,
            Port = Port,
            Username = "user",
            Password = "secret",
        };

        ConnectionInfo info = SshConnectionFactory.Create(
            connectionParams,
            new SshAgentRegistry([new FakeAgent(new FakeKey("ssh-ed25519", "k", refuses: true))]));

        List<AuthenticationMethod> methods = [.. info.AuthenticationMethods];
        int agent = methods.FindIndex(m => m is SshAgentAuthenticationMethod);
        int password = methods.FindIndex(m => m.Name == "password");
        Assert.True(agent >= 0);
        Assert.True(password >= 0);
        Assert.True(password < agent);
    }

    /// <summary>
    /// Drives the loop with a copy of the library's pass over the sources.
    /// </summary>
    private sealed class Run
    {
        private readonly IPrivateKeySource[] _sources;

        public Run(IReadOnlyList<FakeKey> keys)
        {
            Observation = new SshAgentSigningObservation();
            Ledger = new SshAgentDeclineLedger(Observation);
            Recorder = new SshAuthenticationRecorder();
            _sources = SshAgentAlgorithmSource.BuildSources(
                [.. keys],
                targetHost: Host,
                targetPort: Port,
                declineLedger: Ledger);
        }

        public SshAgentSigningObservation Observation { get; }

        public SshAgentDeclineLedger Ledger { get; }

        public SshAuthenticationRecorder Recorder { get; }

        public int SignInCalls { get; private set; }

        public AuthenticationResult Authenticate(Func<HostAlgorithm, bool> serverAccepts) =>
            SshAgentAuthenticationMethod.Authenticate(
                () => Pass(serverAccepts),
                () => null,
                () => _sources.Any(source => source.HostKeyAlgorithms.Count > 0),
                Ledger,
                Recorder,
                Host,
                Port);

        // What the library does for one call: sign every offered algorithm in order and stop
        // at the first the server takes. A refusal travels out of the signing, as it does there.
        private AuthenticationResult Pass(Func<HostAlgorithm, bool> serverAccepts)
        {
            SignInCalls++;
            foreach (IPrivateKeySource source in _sources)
            {
                foreach (HostAlgorithm algorithm in source.HostKeyAlgorithms)
                {
                    algorithm.Sign([1, 2, 3]);
                    if (serverAccepts(algorithm))
                    {
                        return AuthenticationResult.Success;
                    }
                }
            }

            return AuthenticationResult.Failure;
        }
    }

    private sealed class FakeAgent(params ISshAgentKey[] identities) : ISshAgent
    {
        public string Name => "agent";

        public bool IsAvailable() => true;

        public IReadOnlyList<ISshAgentKey> GetIdentities() => identities;
    }

    private sealed class FakeKey(string keyType, string id, bool refuses) : ISshAgentKey
    {
        public int SignCalls { get; private set; }

        public string Comment => id;

        public string KeyType => keyType;

        // Distinct per key so the fingerprint, and so the ledger, can tell the keys apart.
        public byte[] PublicKeyBlob { get; } =
            [.. Encoding.ASCII.GetBytes(keyType), .. Encoding.ASCII.GetBytes(id)];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags)
        {
            SignCalls++;
            return refuses ? throw new SshAgentRefusedException() : [4, 5, 6];
        }
    }
}
