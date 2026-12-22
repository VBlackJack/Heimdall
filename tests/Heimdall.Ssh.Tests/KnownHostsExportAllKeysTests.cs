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
using Heimdall.TestSupport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The export carries every key the user approved for a host, not only the first one.
/// </summary>
public sealed class KnownHostsExportAllKeysTests : IDisposable
{
    private const string Host = "web01.corp.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";

    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;
    private readonly byte[] _ed25519 = TestHostAuthority.NewEd25519HostKey();
    private readonly byte[] _rsa = Convert.FromBase64String(
        SshKeyPairGenerator.Generate(SshKeyAlgorithm.Rsa2048, comment: string.Empty).PublicKeyOpenSsh.Split(' ')[1]);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string FilePath => Path.Combine(_directory, "known_hosts");

    private string Line(string type, byte[] key) => $"{Host} {type} {Convert.ToBase64String(key)}";

    private HostKeyTrustService TwoApprovedKeys()
    {
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(_rsa),
            Rsa,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(_rsa));
        store.TrustAdditionalAlgorithm(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(_ed25519),
            Ed25519,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(_ed25519));
        return trust;
    }

    [Fact]
    public void ExportFile_WritesOneLinePerApprovedKeyType_InTypeOrder()
    {
        KnownHostsExportReport report = new KnownHostsExporter(TwoApprovedKeys()).ExportFile(FilePath);

        Assert.Equal(2, report.Written);
        Assert.Equal(0, report.SkippedWithoutPublicKey);
        Assert.Equal([Line(Ed25519, _ed25519), Line(Rsa, _rsa)], File.ReadAllLines(FilePath));
    }

    [Fact]
    public void ExportFile_Twice_GivesTheSameFile()
    {
        KnownHostsExporter exporter = new(TwoApprovedKeys());
        exporter.ExportFile(FilePath);
        byte[] first = File.ReadAllBytes(FilePath);

        KnownHostsExportReport second = exporter.ExportFile(FilePath);

        Assert.Equal(2, second.Written);
        Assert.Equal(first, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public void ImportingTheExportedFile_GivesTheSameTrust()
    {
        new KnownHostsExporter(TwoApprovedKeys()).ExportFile(FilePath);
        HostKeyTrustService imported = new(new HostKeyStore());

        new KnownHostsImporter(imported).ImportFile(FilePath);

        Assert.True(imported.Verify(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(_rsa), Rsa).Trusted);
        Assert.True(imported.Verify(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(_ed25519), Ed25519).Trusted);
        Assert.False(imported.Verify(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(TestHostAuthority.NewEd25519HostKey()),
            Ed25519).Trusted);
    }

    [Fact]
    public void ExportFile_ExistingFile_RemovesTheLineOfAHostWhoseOnlyKeyIsRevoked()
    {
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(_ed25519),
            Ed25519,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(_ed25519));
        KnownHostsExporter exporter = new(trust);
        exporter.ExportFile(FilePath);
        trust.AddRevokedKey(Host, HostKeyFormats.ComputeSha256Fingerprint(_ed25519));

        KnownHostsExportReport report = exporter.ExportFile(FilePath);

        Assert.Equal(0, report.Written);
        Assert.Equal(0, report.Preserved);
        Assert.DoesNotContain(Convert.ToBase64String(_ed25519), File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void ExportFile_KeepsAnUnknownKeyOfAHostWhoseOnlyPinIsRevoked()
    {
        byte[] rekeyed = TestHostAuthority.NewEd25519HostKey();
        HostKeyTrustService trust = RevokedOnlyPin(Host);
        File.WriteAllLines(FilePath, [Line(Ed25519, _ed25519), Line(Ed25519, rekeyed)]);

        KnownHostsExportReport report = new KnownHostsExporter(trust).ExportFile(FilePath);

        Assert.Equal([Line(Ed25519, rekeyed)], File.ReadAllLines(FilePath));
        Assert.Equal(0, report.Written);
        Assert.Equal(1, report.Preserved);
    }

    [Fact]
    public void ExportFile_KeepsTheUnknownKeyOfOneHostOnALineSharedWithAWrittenHost()
    {
        const string Other = "web02.corp.example.com";
        byte[] stale = TestHostAuthority.NewEd25519HostKey();
        HostKeyTrustService trust = RevokedOnlyPin(Other);
        trust.Trust(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(_ed25519),
            Ed25519,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(_ed25519));
        File.WriteAllText(FilePath, $"{Host},{Other} {Ed25519} {Convert.ToBase64String(stale)}");

        new KnownHostsExporter(trust).ExportFile(FilePath);

        Assert.Equal(
            [Line(Ed25519, _ed25519), $"{Other} {Ed25519} {Convert.ToBase64String(stale)}"],
            File.ReadAllLines(FilePath));
    }

    [Fact]
    public void ExportFile_KeepsTheLineOfAnApprovedKeyItCannotWrite()
    {
        HostKeyTrustService trust = UnwritablePrimaryAndRsa(out _);
        File.WriteAllText(FilePath, Line(Ed25519, _ed25519));

        KnownHostsExportReport report = new KnownHostsExporter(trust).ExportFile(FilePath);

        Assert.Equal([Line(Ed25519, _ed25519), Line(Rsa, _rsa)], File.ReadAllLines(FilePath));
        Assert.Equal(1, report.Written);
        Assert.Equal(1, report.Preserved);
        Assert.Equal(0, report.SkippedWithoutPublicKey);
    }

    [Fact]
    public void ExportFile_RemovesTheLineOfARevokedKeyItCouldNotHaveWritten()
    {
        HostKeyTrustService trust = UnwritablePrimaryAndRsa(out HostKeyStore store);
        store.AddRevokedKey(Host, HostKeyFormats.ComputeSha256Fingerprint(_ed25519));
        File.WriteAllText(FilePath, Line(Ed25519, _ed25519));

        new KnownHostsExporter(trust).ExportFile(FilePath);

        Assert.Equal([Line(Rsa, _rsa)], File.ReadAllLines(FilePath));
    }

    [Fact]
    public void ExportFile_RemovesTheRevokedLineOfAHostWithNoWritableKeyAtAll()
    {
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(_ed25519), Ed25519, HostKeySource.UserConfirmed);
        store.AddRevokedKey(Host, HostKeyFormats.ComputeSha256Fingerprint(_ed25519));
        File.WriteAllText(FilePath, Line(Ed25519, _ed25519));

        new KnownHostsExporter(trust).ExportFile(FilePath);

        Assert.DoesNotContain(Convert.ToBase64String(_ed25519), File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    private HostKeyTrustService RevokedOnlyPin(string host)
    {
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(
            host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(_rsa),
            Rsa,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(_rsa));
        store.AddRevokedKey(host, HostKeyFormats.ComputeSha256Fingerprint(_rsa));
        store.AddRevokedKey(host, HostKeyFormats.ComputeSha256Fingerprint(_ed25519));
        return trust;
    }

    private HostKeyTrustService UnwritablePrimaryAndRsa(out HostKeyStore store)
    {
        store = new HostKeyStore();
        HostKeyTrustService trust = new(store);
        trust.Trust(Host, Port, HostKeyFormats.ComputeSha256Fingerprint(_ed25519), Ed25519, HostKeySource.UserConfirmed);
        store.TrustAdditionalAlgorithm(
            Host,
            Port,
            HostKeyFormats.ComputeSha256Fingerprint(_rsa),
            Rsa,
            HostKeySource.UserConfirmed,
            Convert.ToBase64String(_rsa));
        return trust;
    }

    [Fact]
    public void ExportFile_CountsAKeyDroppedForAnotherOfTheSameTypeUnderTheOtherSpelling()
    {
        const string Address = "2001:db8::1";
        byte[] other = TestHostAuthority.NewEd25519HostKey();
        HostKeyStore store = new();
        store.LoadEntriesFromConfig(
        [
            (Address, Port, Pinned(_ed25519)),
            ($"[{Address}]", Port, Pinned(other)),
        ]);

        KnownHostsExportReport report = new KnownHostsExporter(new HostKeyTrustService(store)).ExportFile(FilePath);

        Assert.Equal(1, report.Written);
        Assert.Equal(1, report.SkippedConflicting);
        Assert.Equal(0, report.SkippedWithoutPublicKey);
    }

    private static HostKeyEntry Pinned(byte[] key)
        => new(
            HostKeyFormats.ComputeSha256Fingerprint(key),
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            Ed25519,
            HostKeySource.UserConfirmed)
        {
            PublicKeyBase64 = Convert.ToBase64String(key),
        };

    [Fact]
    public void ExportFile_LeavesARevokedKeyOut()
    {
        HostKeyTrustService trust = TwoApprovedKeys();
        trust.AddRevokedKey(Host, HostKeyFormats.ComputeSha256Fingerprint(_ed25519));

        KnownHostsExportReport report = new KnownHostsExporter(trust).ExportFile(FilePath);

        Assert.Equal(1, report.Written);
        Assert.Equal(0, report.SkippedWithoutPublicKey);
        Assert.Equal([Line(Rsa, _rsa)], File.ReadAllLines(FilePath));
    }
}
