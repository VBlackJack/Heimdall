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
using Renci.SshNet;
using Renci.SshNet.Security;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// What the agent authentication method does when the user declines a signing confirmation:
/// it moves on to the next key and the profile's other methods, never asks about the same key
/// twice, and never leaves a connection hanging on nothing.
/// </summary>
/// <remarks>
/// The library's own pass over the sources is replaced by a copy of what it does (sign each
/// offered algorithm in order until the server accepts one), because a pass needs a live
/// session. The loop under test, the ledger, the sources and the recorder are the shipped ones.
/// </remarks>
public sealed class SshAgentDeclineFallthroughTests
{
    private const string Rsa = "ssh-rsa";
    private const string Host = "bastion.example.test";
    private const int Port = 22;

    /// <summary>
    /// A declined key is never asked about again, and the next key still signs in.
    /// </summary>
    /// <remarks>
    /// Two RSA keys make three passes each, so the declined one would come back twice more
    /// (once per later algorithm) if only the attempt that was declined were skipped.
    /// </remarks>
    [Fact]
    public void ADeclinedKey_IsNeverAskedAgain_AndTheNextKeyStillSignsIn()
    {
        FakeKey declinedKey = new(Rsa, "declined");
        FakeKey acceptedKey = new(Rsa, "accepted");
        Run run = new([declinedKey, acceptedKey], declined: [declinedKey]);

        AuthenticationResult result = run.Authenticate(
            algorithm => algorithm.Name == Rsa && algorithm.Data.SequenceEqual(acceptedKey.PublicKeyBlob));

        Assert.Equal(AuthenticationResult.Success, result);
        Assert.Equal(1, run.Confirmations[declinedKey]);
        Assert.Equal(3, run.Confirmations[acceptedKey]);
        Assert.True(run.Observation.AnyDeclined);
    }

    /// <summary>
    /// Every key declined, and another method of the profile still to run: the connection
    /// moves on to it with a failure, and the library is not asked to sign over nothing.
    /// </summary>
    [Fact]
    public void EveryKeyDeclined_WithAnotherMethodLeft_ReturnsAFailureAndAsksTheLibraryOnce()
    {
        FakeKey key = new("ssh-ed25519", "only");
        Run run = new([key], declined: [key]);
        PasswordAuthenticationMethod untried = new("user", "secret");
        run.Recorder.Track(untried);

        AuthenticationResult result = run.Authenticate(_ => true);

        Assert.Equal(AuthenticationResult.Failure, result);
        Assert.Equal(1, run.SignInCalls);
        Assert.Equal(1, run.Confirmations[key]);
    }

    /// <summary>
    /// Every key declined and no other method left: the decline itself is what the caller
    /// sees, unchanged, so its report still names the key.
    /// </summary>
    [Fact]
    public void EveryKeyDeclined_WithNothingElseLeft_RethrowsTheRecordedDecline()
    {
        FakeKey key = new("ssh-ed25519", "only");
        Run run = new([key], declined: [key]);

        SshAgentSigningDeclinedException thrown = Assert.Throws<SshAgentSigningDeclinedException>(
            () => run.Authenticate(_ => true));

        Assert.Same(run.Ledger.LastDecline, thrown);
        Assert.Equal(SshAgentKeyFingerprints.Compute(key.PublicKeyBlob), thrown.Fingerprint);
        Assert.Contains($"{Host}:{Port}", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(1, run.SignInCalls);
    }

    /// <summary>
    /// A method of the profile that already ran is not a method left to fall back to.
    /// </summary>
    [Fact]
    public void EveryKeyDeclined_AfterTheOtherMethodsAlreadyRan_RethrowsTheDecline()
    {
        FakeKey key = new("ssh-ed25519", "only");
        Run run = new([key], declined: [key]);
        PasswordAuthenticationMethod ran = new("user", "secret");
        run.Recorder.Track(ran);
        run.Recorder.MarkInvoked(ran);

        Assert.Throws<SshAgentSigningDeclinedException>(() => run.Authenticate(_ => true));
    }

    /// <summary>
    /// A key the server will not look at is never put in front of the user.
    /// </summary>
    [Fact]
    public void WhenTheServerNoLongerOffersPublicKeys_NoConfirmationIsAsked_AndNothingIsRecordedAsDeclined()
    {
        FakeKey key = new("ssh-ed25519", "only");
        Run run = new([key], declined: []);
        run.Recorder.RecordAllowed(["password", "keyboard-interactive"]);

        AuthenticationResult result = run.Authenticate(_ => true);

        Assert.Equal(AuthenticationResult.Failure, result);
        Assert.Equal(0, run.SignInCalls);
        Assert.Equal(0, run.Confirmations[key]);
        Assert.False(run.Observation.AnyDeclined);
    }

    /// <summary>
    /// With no recorded server answer, the key is offered as before.
    /// </summary>
    [Fact]
    public void WithoutAServerAnswer_TheKeyIsStillOffered()
    {
        FakeKey key = new("ssh-ed25519", "only");
        Run run = new([key], declined: []);

        AuthenticationResult result = run.Authenticate(_ => true);

        Assert.Equal(AuthenticationResult.Success, result);
        Assert.Equal(1, run.Confirmations[key]);
    }

    /// <summary>
    /// The server's answer after a refused pass is read back for the methods that follow.
    /// </summary>
    [Fact]
    public void AfterARefusedPass_TheServersAnswerIsRecordedForTheNextMethods()
    {
        FakeKey key = new("ssh-ed25519", "only");
        Run run = new([key], declined: []);
        run.AllowedAfterPass = ["password"];

        AuthenticationResult result = run.Authenticate(_ => false);

        Assert.Equal(AuthenticationResult.Failure, result);
        Assert.False(run.Recorder.PublicKeyAllowed);
    }

    /// <summary>
    /// A decline the ledger did not record does not loop: with no progress the exception
    /// travels on instead of asking the same question again.
    /// </summary>
    [Fact]
    public void ADeclineThatSpentNoAttempt_IsRethrownInsteadOfLooping()
    {
        SshAgentDeclineLedger ledger = new(new SshAgentSigningObservation());
        SshAuthenticationRecorder recorder = new();
        int calls = 0;

        Assert.Throws<SshAgentSigningDeclinedException>(() =>
            SshAgentAuthenticationMethod.Authenticate(
                () =>
                {
                    // A loop that kept asking would end here instead of never ending.
                    if (++calls > 3)
                    {
                        throw new InvalidOperationException("The decline was asked again and again.");
                    }

                    throw new SshAgentSigningDeclinedException(Host, Port, "SHA256:x");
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
    /// The sources stop offering what a decline spent, and only that.
    /// </summary>
    [Fact]
    public void ADecline_SpendsEveryAttemptUpToIt_AndEveryLaterAttemptOfTheSameKey_ButNoOtherKeysLaterPasses()
    {
        FakeKey rsaKey = new(Rsa, "rsa");
        FakeKey edKey = new("ssh-ed25519", "ed");
        SshAgentDeclineLedger ledger = new();
        IPrivateKeySource[] sources = SshAgentAlgorithmSource.BuildSources(
            [rsaKey, edKey],
            declineLedger: ledger);

        // Order: rsa-sha2-512 (0), ed25519 (1), rsa-sha2-256 (2), ssh-rsa (3).
        Assert.All(sources, source => Assert.Single(source.HostKeyAlgorithms));

        ledger.RecordDecline(
            1,
            SshAgentKeyFingerprints.Compute(edKey.PublicKeyBlob),
            new SshAgentSigningDeclinedException(Host, Port, "SHA256:ed"));

        Assert.Empty(sources[0].HostKeyAlgorithms);
        Assert.Empty(sources[1].HostKeyAlgorithms);
        Assert.Single(sources[2].HostKeyAlgorithms);
        Assert.Single(sources[3].HostKeyAlgorithms);
    }

    /// <summary>
    /// The index rule alone, with a fingerprint that matches no source: the attempt a decline
    /// is recorded at is spent too.
    /// </summary>
    [Fact]
    public void ARecordedDecline_SpendsTheAttemptItIsRecordedAt()
    {
        FakeKey first = new("ssh-ed25519", "first");
        FakeKey second = new("ssh-ed25519", "second");
        FakeKey third = new("ssh-ed25519", "third");
        SshAgentDeclineLedger ledger = new();
        IPrivateKeySource[] sources = SshAgentAlgorithmSource.BuildSources(
            [first, second, third],
            declineLedger: ledger);

        ledger.RecordDecline(
            1,
            "SHA256:matches-no-source",
            new SshAgentSigningDeclinedException(Host, Port, "SHA256:other"));

        Assert.Empty(sources[0].HostKeyAlgorithms);
        Assert.Empty(sources[1].HostKeyAlgorithms);
        Assert.Single(sources[2].HostKeyAlgorithms);
    }

    /// <summary>
    /// Sources built without a ledger offer everything, as before the change.
    /// </summary>
    [Fact]
    public void SourcesWithoutALedger_AlwaysOfferTheirAlgorithm()
    {
        FakeKey key = new("ssh-ed25519", "only");

        IPrivateKeySource[] sources = SshAgentAlgorithmSource.BuildSources([key]);

        Assert.Single(Assert.Single(sources).HostKeyAlgorithms);
    }

    /// <summary>
    /// Drives the loop with a copy of the library's pass over the sources.
    /// </summary>
    private sealed class Run
    {
        private readonly IPrivateKeySource[] _sources;

        public Run(IReadOnlyList<FakeKey> keys, IReadOnlyList<FakeKey> declined)
        {
            Observation = new SshAgentSigningObservation();
            Ledger = new SshAgentDeclineLedger(Observation);
            Recorder = new SshAuthenticationRecorder();
            foreach (FakeKey key in keys)
            {
                Confirmations[key] = 0;
            }

            _sources = SshAgentAlgorithmSource.BuildSources(
                [.. keys],
                confirmSign: asked =>
                {
                    FakeKey key = keys.Single(k => k.PublicKeyBlob.SequenceEqual(asked.PublicKeyBlob));
                    Confirmations[key]++;
                    return !declined.Contains(key);
                },
                targetHost: Host,
                targetPort: Port,
                declineLedger: Ledger);
        }

        public SshAgentSigningObservation Observation { get; }

        public SshAgentDeclineLedger Ledger { get; }

        public SshAuthenticationRecorder Recorder { get; }

        public Dictionary<FakeKey, int> Confirmations { get; } = [];

        public int SignInCalls { get; private set; }

        /// <summary>What the simulated server says can continue after a refused pass.</summary>
        public string[]? AllowedAfterPass { get; set; }

        public AuthenticationResult Authenticate(Func<HostAlgorithm, bool> serverAccepts) =>
            SshAgentAuthenticationMethod.Authenticate(
                () => Pass(serverAccepts),
                () => AllowedAfterPass,
                () => _sources.Any(source => source.HostKeyAlgorithms.Count > 0),
                Ledger,
                Recorder,
                Host,
                Port);

        // What the library does for one call: sign every offered algorithm in order and stop
        // at the first the server takes. A decline travels out of the signing, as it does there.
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

    private sealed class FakeKey(string keyType, string id) : ISshAgentKey
    {
        public string Comment => id;

        public string KeyType => keyType;

        // Distinct per key so the fingerprint, and so the ledger, can tell the keys apart.
        public byte[] PublicKeyBlob { get; } =
            [.. Encoding.ASCII.GetBytes(keyType), .. Encoding.ASCII.GetBytes(id)];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => [4, 5, 6];
    }
}
