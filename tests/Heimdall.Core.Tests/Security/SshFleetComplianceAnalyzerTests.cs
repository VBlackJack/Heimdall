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

using System.Buffers.Binary;
using System.Security.Cryptography;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Security;

public sealed class SshFleetComplianceAnalyzerTests
{
    [Fact]
    public void Analyze_FlagsLegacyPolicyPasswordOnlyRevokedAndWeakHostKey()
    {
        var profiles = new List<ServerProfileDto>
        {
            new()
            {
                Id = "1",
                DisplayName = "legacy-switch",
                ConnectionType = "SSH",
                RemoteServer = "10.0.0.1",
                SshCryptoPolicy = SshCryptoPolicy.LegacyCompatible,
                SshPasswordEncrypted = "enc"
            },
            new()
            {
                Id = "2",
                DisplayName = "modern-srv",
                ConnectionType = "SSH",
                RemoteServer = "10.0.0.2",
                SshAgentKeyFingerprint = "SHA256:abc"
            }
        };

        var hostKeys = new List<SshFleetHostKeySnapshot>
        {
            new("10.0.0.1", 22, "ssh-rsa", "SHA256:weak", IsRevoked: false),
            new("10.0.0.3", 22, "ssh-ed25519", "SHA256:revoked", IsRevoked: true)
        };

        var report = SshFleetComplianceAnalyzer.Analyze(
            profiles,
            [],
            hostKeys,
            SshCryptoPolicy.Standard,
            fileTextReader: _ => null);

        Assert.Equal(2, report.ProfilesAudited);
        Assert.Equal(2, report.HostKeysAudited);
        Assert.Contains(report.Findings, f => f.Code == "LEGACY_CRYPTO_POLICY");
        Assert.Contains(report.Findings, f => f.Code == "PASSWORD_ONLY_AUTH");
        Assert.Contains(report.Findings, f => f.Code == "HOSTKEY_WEAK_ALGO");
        Assert.Contains(report.Findings, f => f.Code == "HOSTKEY_REVOKED" && f.Severity == SshFleetFindingSeverity.Critical);
        Assert.True(report.ScorePercent < 100);
    }

    [Theory]
    [InlineData("ssh-rsa")]
    [InlineData("rsa-sha2-512")]
    public void Analyze_ShortRsaHostKey_IsWeakForItsSizeNotItsAlgorithm(string algorithm)
    {
        SshFleetComplianceReport report = AnalyzeHostKey(new("10.0.0.1", 22, algorithm, "SHA256:a", false, 1024));

        SshFleetFinding finding = Assert.Single(report.Findings);
        Assert.Equal("HOSTKEY_SHORT_RSA_KEY", finding.Code);
        Assert.Equal(SshFleetFindingSeverity.Warning, finding.Severity);
        Assert.DoesNotContain("legacy", finding.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(4096)]
    public void Analyze_RsaHostKeyOfSufficientSize_HasNoFinding(int bits)
    {
        SshFleetComplianceReport report = AnalyzeHostKey(new("10.0.0.1", 22, "ssh-rsa", "SHA256:a", false, bits));

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Analyze_DsaHostKey_StaysWeakWhateverItsSize()
    {
        SshFleetComplianceReport report = AnalyzeHostKey(new("10.0.0.1", 22, "ssh-dss", "SHA256:a", false, 4096));

        Assert.Equal("HOSTKEY_WEAK_ALGO", Assert.Single(report.Findings).Code);
    }

    [Theory]
    [InlineData("ssh-rsa", 1024)]
    [InlineData("rsa-sha2-256", 2048)]
    public void ReadRsaKeySizeBits_ReadsTheStoredPublicKey(string algorithm, int bits)
    {
        Assert.Equal(bits, SshFleetComplianceAnalyzer.ReadRsaKeySizeBits(algorithm, RsaPublicKeyBase64(bits)));
    }

    [Theory]
    [InlineData("ssh-rsa", null)]
    [InlineData("ssh-rsa", "not base64")]
    [InlineData("ssh-rsa", "AAAA")]
    [InlineData("ssh-ed25519", "AAAA")]
    public void ReadRsaKeySizeBits_UnknownSize_IsNull(string algorithm, string? publicKeyBase64)
    {
        Assert.Null(SshFleetComplianceAnalyzer.ReadRsaKeySizeBits(algorithm, publicKeyBase64));
    }

    private static SshFleetComplianceReport AnalyzeHostKey(SshFleetHostKeySnapshot hostKey)
        => SshFleetComplianceAnalyzer.Analyze([], [], [hostKey], SshCryptoPolicy.Standard, fileTextReader: _ => null);

    private static string RsaPublicKeyBase64(int bits)
    {
        using RSA rsa = RSA.Create(bits);
        RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: false);
        using MemoryStream blob = new();
        WriteField(blob, System.Text.Encoding.ASCII.GetBytes("ssh-rsa"));
        WriteField(blob, parameters.Exponent!);
        WriteField(blob, [0, .. parameters.Modulus!]);
        return Convert.ToBase64String(blob.ToArray());
    }

    private static void WriteField(Stream stream, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
        stream.Write(length);
        stream.Write(value);
    }

    [Fact]
    public void FormatCsvReport_NeutralizesFormulaInjection()
    {
        var report = new SshFleetComplianceReport(
            1, 0, 0, 80,
            [new SshFleetFinding(SshFleetFindingSeverity.Warning, "=cmd|' /C calc'!A0", "Profile", "LEGACY_CRYPTO_POLICY", "Legacy")]);

        string csv = SshFleetComplianceAnalyzer.FormatCsvReport(report);

        Assert.Contains("\"'=cmd|' /C calc'!A0\"", csv, StringComparison.Ordinal);
    }
}
