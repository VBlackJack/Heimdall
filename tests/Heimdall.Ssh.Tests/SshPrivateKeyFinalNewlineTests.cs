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

using System.Runtime.Versioning;
using System.Text;
using Heimdall.Core.Security;
using Renci.SshNet;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// OpenSSH refuses an OpenSSH-format private key whose closing marker has no line feed, and a
/// PEM file is one line break at the end, never zero and never two.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SshPrivateKeyFinalNewlineTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(
        Path.GetTempPath(),
        "heimdall-ssh-key-newline",
        Guid.NewGuid().ToString("N"));

    public SshPrivateKeyFinalNewlineTests()
    {
        Directory.CreateDirectory(_rootPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }

    public static TheoryData<SshKeyAlgorithm, SshPrivateKeyFormat, string?> Cases()
    {
        TheoryData<SshKeyAlgorithm, SshPrivateKeyFormat, string?> cases = new();
        foreach (SshKeyAlgorithm algorithm in Enum.GetValues<SshKeyAlgorithm>())
        {
            foreach (SshPrivateKeyFormat format in new[] { SshPrivateKeyFormat.OpenSsh, SshPrivateKeyFormat.Pkcs8Pem })
            {
                cases.Add(algorithm, format, null);
                cases.Add(algorithm, format, "correct horse");
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Generate_WrittenPrivateKey_EndsWithExactlyOneLineFeed(
        SshKeyAlgorithm algorithm,
        SshPrivateKeyFormat format,
        string? passphrase)
    {
        GeneratedSshKeyPair pair = SshKeyPairGenerator.Generate(algorithm, "newline@test", passphrase, format);
        string path = Path.Combine(_rootPath, "id_key");

        SshKeyFileWriter.WritePrivateKey(path, pair.PrivateKey);

        string text = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.EndsWith("PRIVATE KEY-----\n", text, StringComparison.Ordinal);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        if (format == SshPrivateKeyFormat.OpenSsh)
        {
            Assert.EndsWith("-----END OPENSSH PRIVATE KEY-----\n", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(SshKeyAlgorithm.Ed25519, null)]
    [InlineData(SshKeyAlgorithm.Ed25519, "correct horse")]
    [InlineData(SshKeyAlgorithm.Rsa2048, null)]
    [InlineData(SshKeyAlgorithm.EcdsaP256, null)]
    public void Generate_WrittenPpkKey_EndsWithExactlyOneLineFeedAfterItsMac(
        SshKeyAlgorithm algorithm,
        string? passphrase)
    {
        GeneratedSshKeyPair pair = SshKeyPairGenerator.Generate(
            algorithm, "newline@test", passphrase, SshPrivateKeyFormat.PuttyPpkV3);
        string path = Path.Combine(_rootPath, "id_key.ppk");

        SshKeyFileWriter.WritePrivateKey(path, pair.PrivateKey);

        string text = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.StartsWith("Private-MAC: ", text.TrimEnd('\n').Split('\n')[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("correct horse")]
    public void Generate_OpenSshPrivateKeyText_EndsWithOneLineBreakAndStillLoads(string? passphrase)
    {
        // The text is also copied to the clipboard and pasted into a file by hand.
        GeneratedSshKeyPair pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, "newline@test", passphrase);

        string normalized = pair.PrivateKey.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.EndsWith("-----END OPENSSH PRIVATE KEY-----\n", normalized, StringComparison.Ordinal);
        Assert.False(normalized.EndsWith("\n\n", StringComparison.Ordinal));

        using MemoryStream stream = new(Encoding.ASCII.GetBytes(pair.PrivateKey));
        using PrivateKeyFile keyFile = passphrase is null
            ? new PrivateKeyFile(stream)
            : new PrivateKeyFile(stream, passphrase);
    }
}
