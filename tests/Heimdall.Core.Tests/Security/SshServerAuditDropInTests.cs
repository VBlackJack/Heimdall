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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests.Security;

public sealed class SshServerAuditDropInTests
{
    private static string[] DropInLines(
        string[] kex,
        string[] hostKeys,
        string[] cipherC2S,
        string[] cipherS2C,
        string[] macC2S,
        string[] macS2C)
    {
        var snap = new SshKexInitSnapshot(
            "srv.corp",
            22,
            "SSH-2.0-OpenSSH_9.9",
            kex,
            hostKeys,
            cipherC2S,
            cipherS2C,
            macC2S,
            macS2C,
            ["none"],
            ["none"]);
        string text = SshServerAuditEngine.GenerateHardeningDropIn(SshServerAuditEngine.Evaluate(snap));
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    }

    private static string? Directive(string[] lines, string keyword) =>
        lines.FirstOrDefault(l => l.StartsWith(keyword + " ", StringComparison.Ordinal));

    [Fact]
    public void DropIn_IsNamedWithZeroZeroPrefixAndExplainsFirstValueWins()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"], ["ssh-ed25519"], ["aes256-gcm@openssh.com"], ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"], ["hmac-sha2-512-etm@openssh.com"]);

        Assert.Equal("# /etc/ssh/sshd_config.d/00-heimdall-hardening.conf", lines[0]);
        Assert.DoesNotContain(lines, l => l.Contains("99-heimdall", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("# sshd keeps the first value it obtains", StringComparison.Ordinal));
        Assert.Contains(
            "# Requires /etc/ssh/sshd_config to Include sshd_config.d/*.conf before it sets these keywords (Debian, Ubuntu, RHEL 9 default).",
            lines);
        Assert.Contains(
            "# KexAlgorithms, Ciphers and MACs list only the recommended algorithms this server offered when audited.",
            lines);
    }

    [Fact]
    public void DropIn_KeepsRecommendedOrderWhateverOrderTheServerAnnounces()
    {
        string[] lines = DropInLines(
            ["diffie-hellman-group18-sha512", "curve25519-sha256", "mlkem768x25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes128-ctr", "chacha20-poly1305@openssh.com"],
            ["aes128-ctr", "chacha20-poly1305@openssh.com"],
            ["umac-128-etm@openssh.com", "hmac-sha2-512-etm@openssh.com"],
            ["umac-128-etm@openssh.com", "hmac-sha2-512-etm@openssh.com"]);

        Assert.Equal(
            "KexAlgorithms mlkem768x25519-sha256,curve25519-sha256,diffie-hellman-group18-sha512",
            Directive(lines, "KexAlgorithms"));
        Assert.Equal("Ciphers chacha20-poly1305@openssh.com,aes128-ctr", Directive(lines, "Ciphers"));
        Assert.Equal(
            "MACs hmac-sha2-512-etm@openssh.com,umac-128-etm@openssh.com",
            Directive(lines, "MACs"));
    }

    [Fact]
    public void DropIn_EmptyIntersectionWritesACommentAndNoDirectiveLine()
    {
        string[] lines = DropInLines(
            ["diffie-hellman-group1-sha1"], ["ssh-rsa"], ["3des-cbc"], ["3des-cbc"], ["hmac-md5"], ["hmac-md5"]);

        foreach (string keyword in new[] { "KexAlgorithms", "Ciphers", "MACs" })
        {
            Assert.DoesNotContain(lines, l => l.StartsWith(keyword, StringComparison.Ordinal));
            Assert.Contains(
                $"# {keyword} not set: none of the recommended algorithms is offered by this server",
                lines);
        }
    }

    [Fact]
    public void DropIn_NeverEmitsPseudoAlgorithmsOrUnknownServerNames()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256", "kex-strict-s-v00@openssh.com", "ext-info-s", "made-up-kex"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"]);

        Assert.Equal("KexAlgorithms curve25519-sha256", Directive(lines, "KexAlgorithms"));
        Assert.DoesNotContain(lines, l => l.Contains("kex-strict", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("ext-info", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("made-up-kex", StringComparison.Ordinal));
    }

    [Fact]
    public void DropIn_NeverCopiesAHostileServerAlgorithmName()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"],
            ["ssh-ed25519"],
            ["aes256-ctr,evil\nPermitRootLogin yes"],
            ["aes256-ctr,evil\nPermitRootLogin yes"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"]);

        Assert.DoesNotContain(lines, l => l.StartsWith("PermitRootLogin", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("evil", StringComparison.Ordinal));
        Assert.Contains("# Ciphers not set: none of the recommended algorithms is offered by this server", lines);
    }

    [Fact]
    public void DropIn_MatchesAlgorithmNamesCaseSensitively()
    {
        string[] lines = DropInLines(
            ["CURVE25519-SHA256"], ["ssh-ed25519"], ["AES256-GCM@openssh.com"], ["AES256-GCM@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"], ["hmac-sha2-512-etm@openssh.com"]);

        Assert.DoesNotContain(lines, l => l.StartsWith("KexAlgorithms", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("Ciphers", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("CURVE25519", StringComparison.Ordinal));
    }

    [Fact]
    public void DropIn_CipherAndMacListsAreTheUnionOfBothDirections()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["chacha20-poly1305@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["umac-128-etm@openssh.com"]);

        Assert.Equal(
            "Ciphers chacha20-poly1305@openssh.com,aes256-gcm@openssh.com",
            Directive(lines, "Ciphers"));
        Assert.Equal(
            "MACs hmac-sha2-512-etm@openssh.com,umac-128-etm@openssh.com",
            Directive(lines, "MACs"));
    }

    [Fact]
    public void DropIn_PubkeyAcceptedAlgorithmsIncludesEcdsaAndRsaCertificateTypes()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"], ["ssh-ed25519"], ["aes256-gcm@openssh.com"], ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"], ["hmac-sha2-512-etm@openssh.com"]);

        string directive = Directive(lines, "PubkeyAcceptedAlgorithms")!;
        string[] names = directive["PubkeyAcceptedAlgorithms ".Length..].Split(',');

        string[] required =
        [
            "ssh-ed25519",
            "ssh-ed25519-cert-v01@openssh.com",
            "sk-ssh-ed25519@openssh.com",
            "sk-ssh-ed25519-cert-v01@openssh.com",
            "ecdsa-sha2-nistp256",
            "ecdsa-sha2-nistp384",
            "ecdsa-sha2-nistp521",
            "ecdsa-sha2-nistp256-cert-v01@openssh.com",
            "ecdsa-sha2-nistp384-cert-v01@openssh.com",
            "ecdsa-sha2-nistp521-cert-v01@openssh.com",
            "sk-ecdsa-sha2-nistp256@openssh.com",
            "sk-ecdsa-sha2-nistp256-cert-v01@openssh.com",
            "rsa-sha2-512",
            "rsa-sha2-256",
            "rsa-sha2-512-cert-v01@openssh.com",
            "rsa-sha2-256-cert-v01@openssh.com"
        ];

        foreach (string name in required)
        {
            Assert.Contains(name, names);
        }

        Assert.Equal(required.Length, names.Length);
        Assert.DoesNotContain("ssh-rsa", names);
    }

    private static string[] HostKeyDropIn(params string[] hostKeys) =>
        DropInLines(
            ["curve25519-sha256"], hostKeys, ["aes256-gcm@openssh.com"], ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"], ["hmac-sha2-512-etm@openssh.com"]);

    private const string HostKeyCommentLine =
        "# HostKeyAlgorithms not set: this server offers no Ed25519 or RSA SHA-2 host key algorithm";

    [Fact]
    public void DropIn_EcdsaOnlyHostWritesNoHostKeyDirectiveAndTheComment()
    {
        string[] lines = HostKeyDropIn("ecdsa-sha2-nistp256");

        Assert.DoesNotContain(lines, l => l.StartsWith("HostKeyAlgorithms ", StringComparison.Ordinal));
        Assert.Contains(HostKeyCommentLine, lines);
    }

    [Fact]
    public void DropIn_Ed25519HostListsTheKeyAndItsCertificate()
    {
        string[] lines = HostKeyDropIn("ssh-ed25519", "ssh-ed25519-cert-v01@openssh.com");

        Assert.Equal(
            "HostKeyAlgorithms ssh-ed25519-cert-v01@openssh.com,ssh-ed25519",
            Directive(lines, "HostKeyAlgorithms"));
    }

    [Fact]
    public void DropIn_RsaHostListsOnlyTheSha2Names()
    {
        string[] lines = HostKeyDropIn("ssh-rsa", "rsa-sha2-256", "rsa-sha2-512");

        Assert.Equal("HostKeyAlgorithms rsa-sha2-512,rsa-sha2-256", Directive(lines, "HostKeyAlgorithms"));
    }

    [Fact]
    public void DropIn_HostKeyAlgorithmsFollowTheRecommendedOrderWhateverTheServerAnnounces()
    {
        string[] recommended =
        [
            "ssh-ed25519-cert-v01@openssh.com",
            "ecdsa-sha2-nistp256-cert-v01@openssh.com",
            "ecdsa-sha2-nistp384-cert-v01@openssh.com",
            "ecdsa-sha2-nistp521-cert-v01@openssh.com",
            "rsa-sha2-512-cert-v01@openssh.com",
            "rsa-sha2-256-cert-v01@openssh.com",
            "ssh-ed25519",
            "ecdsa-sha2-nistp256",
            "ecdsa-sha2-nistp384",
            "ecdsa-sha2-nistp521",
            "rsa-sha2-512",
            "rsa-sha2-256"
        ];

        string[] lines = HostKeyDropIn(recommended.Reverse().ToArray());

        Assert.Equal("HostKeyAlgorithms " + string.Join(',', recommended), Directive(lines, "HostKeyAlgorithms"));
    }

    [Fact]
    public void DropIn_NeverCopiesAHostileHostKeyName()
    {
        string[] lines = HostKeyDropIn("ssh-ed25519,evil\nPermitRootLogin yes", "SSH-ED25519");

        Assert.DoesNotContain(lines, l => l.StartsWith("HostKeyAlgorithms ", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("PermitRootLogin", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("evil", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("SSH-ED25519", StringComparison.Ordinal));
        Assert.Contains(HostKeyCommentLine, lines);
    }

    [Fact]
    public void DropIn_MixedHostKeepsTheEcdsaNameBesideEd25519AndRsa()
    {
        string[] lines = HostKeyDropIn("ecdsa-sha2-nistp256", "ssh-ed25519", "rsa-sha2-512");

        Assert.Equal(
            "HostKeyAlgorithms ssh-ed25519,ecdsa-sha2-nistp256,rsa-sha2-512",
            Directive(lines, "HostKeyAlgorithms"));
    }

    [Fact]
    public void DropIn_ExplainsThatHostKeyAlgorithmsAreLimitedToTheOfferedOnes()
    {
        string[] lines = HostKeyDropIn("ssh-ed25519");

        Assert.Contains(
            "# HostKeyAlgorithms lists only the recommended host key algorithms this server offered when audited.",
            lines);
    }
    [Fact]
    public void DropIn_WithoutStrictKex_LeavesChaChaOutAndSaysToUpdateOpenSsh()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"],
            ["ssh-ed25519"],
            ["chacha20-poly1305@openssh.com", "aes256-gcm@openssh.com", "aes128-ctr"],
            ["chacha20-poly1305@openssh.com", "aes256-gcm@openssh.com", "aes128-ctr"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"]);

        Assert.Equal("Ciphers aes256-gcm@openssh.com,aes128-ctr", Directive(lines, "Ciphers"));
        Assert.Contains(lines, l => l.StartsWith("# chacha20-poly1305@openssh.com left out", StringComparison.Ordinal)
            && l.Contains("CVE-2023-48795", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("# Update OpenSSH to 9.6 or later", StringComparison.Ordinal));
    }

    [Fact]
    public void DropIn_WithoutStrictKex_OnlyChaChaOffered_WritesNoCipherDirective()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"],
            ["ssh-ed25519"],
            ["chacha20-poly1305@openssh.com"],
            ["chacha20-poly1305@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"]);

        Assert.Null(Directive(lines, "Ciphers"));
        Assert.Contains("# Ciphers not set: none of the recommended algorithms is offered by this server", lines);
        Assert.Contains(lines, l => l.StartsWith("# chacha20-poly1305@openssh.com left out", StringComparison.Ordinal));
    }

    [Fact]
    public void DropIn_WithoutStrictKex_OnlyChaChaOffered_DoesNotProposeRemovingTheOnlyCipher()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"],
            ["ssh-ed25519"],
            ["chacha20-poly1305@openssh.com"],
            ["chacha20-poly1305@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"]);

        Assert.Contains(lines, l => l.Contains("only recommended cipher this server offers", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("First make the server offer another cipher", StringComparison.Ordinal)
            && l.Contains("enable strict KEX", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("# Update OpenSSH to 9.6 or later", StringComparison.Ordinal));
    }

    [Fact]
    public void DropIn_WithoutStrictKexAndWithoutChaCha_WritesNoTerrapinComment()
    {
        string[] lines = DropInLines(
            ["curve25519-sha256"], ["ssh-ed25519"], ["aes256-gcm@openssh.com"], ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"], ["hmac-sha2-512-etm@openssh.com"]);

        Assert.Equal("Ciphers aes256-gcm@openssh.com", Directive(lines, "Ciphers"));
        Assert.DoesNotContain(lines, l => l.Contains("CVE-2023-48795", StringComparison.Ordinal));
    }

    [Fact]
    public void DropIn_WithoutStrictKex_HardenedServerIsNoLongerTerrapinExposed()
    {
        // Applying the proposed Ciphers and MACs must clear the Terrapin warning on the next audit.
        string[] offeredCiphers = ["chacha20-poly1305@openssh.com", "aes256-gcm@openssh.com", "aes128-cbc"];
        string[] offeredMacs = ["hmac-sha2-512-etm@openssh.com", "hmac-sha1"];
        string[] lines = DropInLines(
            ["curve25519-sha256"], ["ssh-ed25519"], offeredCiphers, offeredCiphers, offeredMacs, offeredMacs);

        string[] ciphers = Directive(lines, "Ciphers")!["Ciphers ".Length..].Split(',');
        string[] macs = Directive(lines, "MACs")!["MACs ".Length..].Split(',');
        var hardened = new SshKexInitSnapshot(
            "srv.corp", 22, "SSH-2.0-OpenSSH_9.3", ["curve25519-sha256"], ["ssh-ed25519"],
            ciphers, ciphers, macs, macs, ["none"], ["none"]);

        SshServerAuditReport report = SshServerAuditEngine.Evaluate(hardened);

        Assert.DoesNotContain(report.Findings, f => f.Code == "TERRAPIN_EXPOSED");
    }
}
