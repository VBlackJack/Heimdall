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

using System.Security.Cryptography;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A key a profile only inherits is dropped when it cannot be loaded and something else can sign in.
/// </summary>
[Collection(PlinkStderrLogCollection.Name)]
public sealed class SshInheritedKeyFallbackTests : IDisposable
{
    private const string Passphrase = "key-passphrase";

    private readonly string _missingKey = Path.Combine(
        Path.GetTempPath(), "heimdall-inherited-" + Guid.NewGuid().ToString("N"));

    private readonly string _lockedKey = PuttyPrivateKeyFileWriter.WriteTemporaryFile(Passphrase);
    private readonly string _garbageKey = Path.GetTempFileName();
    private readonly string _pkcs8Key = Path.GetTempFileName();
    private readonly string _truncatedKey = Path.GetTempFileName();

    public SshInheritedKeyFallbackTests()
    {
        File.WriteAllText(_garbageKey, "not a key");

        using RSA rsa = RSA.Create(2048);
        File.WriteAllText(_pkcs8Key, rsa.ExportEncryptedPkcs8PrivateKeyPem(
            Passphrase, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));

        // The armour and the base64 are sound, the structure inside stops half way.
        byte[] der = rsa.ExportRSAPrivateKey();
        File.WriteAllText(_truncatedKey, new string(PemEncoding.Write("RSA PRIVATE KEY", der.AsSpan(0, der.Length / 2))));
    }

    public void Dispose()
    {
        File.Delete(_lockedKey);
        File.Delete(_garbageKey);
        File.Delete(_pkcs8Key);
        File.Delete(_truncatedKey);
    }

    public enum BrokenKey
    {
        Missing,
        PassphraseNeeded,
        NotAKey,
        Folder,
        Pkcs8WithoutPassphrase,
        Pkcs8WrongPassphrase,
        TruncatedPem
    }

    [Theory]
    [InlineData(BrokenKey.Missing)]
    [InlineData(BrokenKey.PassphraseNeeded)]
    [InlineData(BrokenKey.NotAKey)]
    [InlineData(BrokenKey.Folder)]
    [InlineData(BrokenKey.Pkcs8WithoutPassphrase)]
    [InlineData(BrokenKey.Pkcs8WrongPassphrase)]
    [InlineData(BrokenKey.TruncatedPem)]
    public void APasswordStillSignsIn(BrokenKey broken)
    {
        using SshClient client = Build(Params(broken, password: "typed"));

        Assert.Contains(client.ConnectionInfo.AuthenticationMethods, m => m is PasswordAuthenticationMethod);
        Assert.DoesNotContain(client.ConnectionInfo.AuthenticationMethods, m => m is PrivateKeyAuthenticationMethod);
    }

    [Fact]
    public void TheSkip_IsLoggedWithItsExceptionTypeAndNoPath()
    {
        string directory = Directory.CreateTempSubdirectory("heimdall-inherited-log-").FullName;
        bool previousEnabled = FileLogger.IsEnabled;
        try
        {
            FileLogger.SetEnabled(true);
            FileLogger.Initialize(directory, flushIntervalMs: 60000);

            Build(Params(BrokenKey.Missing, password: "typed")).Dispose();

            FileLogger.Flush();
            using FileStream stream = new(
                Assert.Single(Directory.GetFiles(directory, "heimdall_*.log")),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new(stream);
            string log = reader.ReadToEnd();

            Assert.Contains("(FileNotFoundException HResult=0x", log, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.GetFileName(_missingKey), log, StringComparison.Ordinal);
            Assert.DoesNotContain("host.example.test", log, StringComparison.Ordinal);
        }
        finally
        {
            FileLogger.SetEnabled(previousEnabled);
        }
    }

    [Fact]
    public void AKeyboardInteractiveAnswerStillSignsIn()
    {
        using SshClient client = Build(Params(BrokenKey.Missing, responder: _ => "answer"));

        Assert.IsAssignableFrom<KeyboardInteractiveAuthenticationMethod>(
            Assert.Single(client.ConnectionInfo.AuthenticationMethods));
    }

    [Fact]
    public void AnAgentKeyStillSignsIn()
    {
        using SshClient client = Build(Params(BrokenKey.Missing), new FakeKey());

        Assert.IsType<SshAgentAuthenticationMethod>(Assert.Single(client.ConnectionInfo.AuthenticationMethods));
    }

    [Fact]
    public void WithNothingElse_AMissingKeyIsStillReported() =>
        Assert.Throws<FileNotFoundException>(() => Build(Params(BrokenKey.Missing)));

    [Fact]
    public void WithNothingElse_ALockedKeyIsStillReported() =>
        Assert.Throws<SshPassPhraseNullOrEmptyException>(() => Build(Params(BrokenKey.PassphraseNeeded)));

    [Fact]
    public void AKeyOfTheProfileItself_IsReportedDespiteAPassword() =>
        Assert.Throws<FileNotFoundException>(
            () => Build(Params(BrokenKey.Missing, password: "typed", inherited: false)));

    // The new key of a rotation is verified alone: skipping it would verify nothing.
    [Fact]
    public void TheVerificationOfARotation_NeverSkipsItsNewKey()
    {
        SshConnectionParams verification = SshKeyRotator.BuildIsolatedVerificationParams(
            Params(BrokenKey.Missing, password: "typed"), _missingKey, newKeyPassphrase: null);

        Assert.False(verification.KeyIsInherited);
        Assert.Throws<FileNotFoundException>(() => Build(verification));
    }

    private SshConnectionParams Params(
        BrokenKey broken,
        string? password = null,
        Func<string, string?>? responder = null,
        bool inherited = true) => new()
        {
            Host = "host.example.test",
            Username = "user",
            KeyPath = broken switch
            {
                BrokenKey.Missing => _missingKey,
                BrokenKey.PassphraseNeeded => _lockedKey,
                BrokenKey.NotAKey => _garbageKey,
                BrokenKey.Pkcs8WithoutPassphrase or BrokenKey.Pkcs8WrongPassphrase => _pkcs8Key,
                BrokenKey.TruncatedPem => _truncatedKey,
                _ => Path.GetTempPath()
            },
            KeyPassphrase = broken == BrokenKey.Pkcs8WrongPassphrase ? "another-passphrase" : null,
            KeyIsInherited = inherited,
            Password = password,
            KeyboardInteractiveResponder = responder
        };

    private static SshClient Build(SshConnectionParams connectionParams, params ISshAgentKey[] agentKeys) =>
        SshConnectionFactory.CreateSshClient(
            connectionParams, new SshAgentRegistry([new FakeAgent(agentKeys)]));

    private sealed class FakeAgent(IReadOnlyList<ISshAgentKey> identities) : ISshAgent
    {
        public string Name => "Test agent";

        public bool IsAvailable() => true;

        public IReadOnlyList<ISshAgentKey> GetIdentities() => identities;
    }

    private sealed class FakeKey : ISshAgentKey
    {
        public string Comment => "agent key";

        public string KeyType => "ssh-ed25519";

        public byte[] PublicKeyBlob => [1, 2, 3];

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => throw new NotSupportedException();
    }
}
