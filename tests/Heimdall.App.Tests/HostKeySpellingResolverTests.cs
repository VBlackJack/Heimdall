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

using System.IO;
using System.Security.Cryptography;
using Heimdall.App.Services;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the native OpenSSH resolver and the decider when spellings of one host disagree or only
/// an additional pin is left: a session-only trust must not rewrite the store, and an orphan pin
/// is never a first use.
/// </summary>
public sealed class HostKeySpellingResolverTests
{
    private const string FpOther = "SHA256:OTHEROTHEROTHEROTHEROTHEROTHEROTHEROTHEROTH";
    private static readonly DateTimeOffset Old = DateTimeOffset.UtcNow.AddDays(-30);

    private sealed class FakeProbe(PlinkHostKeyPresentation? presentation) : IOpenSshHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string host,
            int port,
            SshCryptoPolicy cryptoPolicy,
            int timeoutMs,
            CancellationToken ct)
            => Task.FromResult(presentation);
    }

    private sealed class RecordingVerifier(HostKeyDecision decision) : IHostKeyVerifier
    {
        public int Calls { get; private set; }

        public int NewAlgorithmCalls { get; private set; }

        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(decision);
        }

        public Task<HostKeyDecision> VerifyNewAlgorithmAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            IReadOnlyList<string> knownAlgorithms,
            string storedFingerprint,
            ReadOnlyMemory<byte> hostKeyBlob,
            bool isViaGateway = false,
            CancellationToken ct = default)
        {
            NewAlgorithmCalls++;
            return Task.FromResult(decision);
        }
    }

    private static byte[] Ed25519Blob()
    {
        using var ms = new MemoryStream();
        WriteString(ms, "ssh-ed25519");
        WriteString(ms, RandomNumberGenerator.GetBytes(32));
        return ms.ToArray();
    }

    private static void WriteString(MemoryStream ms, string value) => WriteString(ms, System.Text.Encoding.ASCII.GetBytes(value));

    private static void WriteString(MemoryStream ms, byte[] value)
    {
        byte[] length = [(byte)(value.Length >> 24), (byte)(value.Length >> 16), (byte)(value.Length >> 8), (byte)value.Length];
        ms.Write(length);
        ms.Write(value);
    }

    [Fact]
    public async Task Resolve_TrustOnceWhileSpellingsDisagree_NeverRewritesTheStore()
    {
        byte[] blob = Ed25519Blob();
        string fingerprint = HostKeyFormats.ComputeSha256Fingerprint(blob);
        HostKeyStore store = new();
        store.TrustEntry("WEB01.corp", 22, new HostKeyEntry(fingerprint, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));
        store.TrustEntry("web01.corp", 22, new HostKeyEntry(FpOther, Old, Old, "ssh-ed25519", HostKeySource.ImportedKnownHosts));
        HostKeyTrustService trust = new(store);
        List<string> removed = [];
        trust.EntryRemoved += removed.Add;
        string[] keysBefore = [.. store.GetAllEntries().Keys.OrderBy(static k => k, StringComparer.Ordinal)];
        OpenSshHostKeyResolver resolver = new(
            store,
            trust,
            new RecordingVerifier(HostKeyDecision.TrustOnce),
            new FakeProbe(new PlinkHostKeyPresentation("ssh-ed25519", fingerprint, Convert.ToBase64String(blob))));

        OpenSshHostKeyResolution result = await resolver.ResolveAsync(
            "WEB01.corp",
            22,
            "WEB01.corp",
            22,
            SshCryptoPolicy.Standard,
            1000,
            CancellationToken.None);

        Assert.True(result.Succeeded);
        string[] keysAfter = [.. store.GetAllEntries().Keys.OrderBy(static k => k, StringComparer.Ordinal)];
        Assert.Equal(keysBefore, keysAfter);
        Assert.Empty(removed);
        Assert.Null(store.GetEntry("WEB01.corp", 22)!.PublicKeyBase64);
    }

    [Fact]
    public async Task Decide_AnOrphanPinOfAnotherType_GetsTheNewKeyTypePrompt_AndAcceptKeepsIt()
    {
        HostKeyStore store = new();
        const string rsaFingerprint = "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";
        const string edFingerprint = "SHA256:EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";
        store.TrustAdditionalAlgorithm("web01.corp", 22, rsaFingerprint, "ssh-rsa", HostKeySource.UserConfirmed);
        HostKeyTrustService trust = new(store);
        RecordingVerifier verifier = new(HostKeyDecision.Accept);

        PlinkHostKeyDecision decision = await PlinkHostKeyDecider.DecideAsync(
            "web01.corp",
            22,
            isViaGateway: false,
            storedFingerprint: null,
            _ => Task.FromResult<PlinkHostKeyPresentation?>(new PlinkHostKeyPresentation("ssh-ed25519", edFingerprint, null)),
            verifier,
            trust,
            CancellationToken.None);

        Assert.True(decision.ShouldProceed);
        Assert.Equal(1, verifier.NewAlgorithmCalls);
        Assert.Equal(0, verifier.Calls);
        Assert.Equal(rsaFingerprint, store.GetAdditionalEntry("web01.corp", 22, "ssh-rsa")?.Fingerprint);
        Assert.Equal(edFingerprint, store.GetAdditionalEntry("web01.corp", 22, "ssh-ed25519")?.Fingerprint);
    }

    [Fact]
    public async Task Decide_AnOrphanAdditionalPin_IsNotAFirstUse()
    {
        HostKeyStore store = new();
        const string fingerprint = "SHA256:RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR";
        store.TrustAdditionalAlgorithm("web01.corp", 22, fingerprint, "ssh-rsa", HostKeySource.UserConfirmed);
        HostKeyTrustService trust = new(store);
        RecordingVerifier verifier = new(HostKeyDecision.Reject);

        PlinkHostKeyDecision decision = await PlinkHostKeyDecider.DecideAsync(
            "web01.corp",
            22,
            isViaGateway: false,
            storedFingerprint: null,
            _ => Task.FromResult<PlinkHostKeyPresentation?>(new PlinkHostKeyPresentation("ssh-rsa", fingerprint, null)),
            verifier,
            trust,
            CancellationToken.None);

        Assert.True(decision.ShouldProceed);
        Assert.Equal(0, verifier.Calls);
    }
}
