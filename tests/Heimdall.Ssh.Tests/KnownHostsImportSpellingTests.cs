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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The startup-sync and Settings known_hosts importer treats two spellings of one host as one host.
/// </summary>
public sealed class KnownHostsImportSpellingTests
{
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");
    private static readonly DateTimeOffset ImportedAt = DateTimeOffset.Parse("2026-11-29T10:00:00Z");

    [Fact]
    public void AnOrphanPinOfTheSameTypeUnderTheSameSpelling_IsAConflictAndIsKept()
    {
        var (store, service) = Create();
        store.TrustAdditionalAlgorithm("localhost", 22, Fp(1), Ed25519, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(Parse($"localhost {Ed25519} {Key(2)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(Fp(1), conflict.ExistingFingerprint);
        Assert.Equal(Fp(2), conflict.ImportedFingerprint);
        Assert.Empty(store.GetAllEntries());
        Assert.Equal(Fp(1), store.GetAdditionalEntry("localhost", 22, Ed25519)?.Fingerprint);
    }

    [Fact]
    public void AnOrphanPinOfAnotherTypeUnderAnotherSpelling_AllowsTheNewTypeAsAnAdditionalPin()
    {
        var (store, service) = Create();
        store.TrustAdditionalAlgorithm("LOCALHOST.", 22, Fp(1), Rsa, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(Parse($"localhost {Ed25519} {Key(2)}"), ImportedAt);

        Assert.Equal(1, report.Imported);
        Assert.Empty(report.Conflicts);
        Assert.Equal(Fp(1), store.GetAdditionalEntry("LOCALHOST.", 22, Rsa)?.Fingerprint);
        Assert.Equal(Fp(2), store.GetAdditionalEntry("localhost", 22, Ed25519)?.Fingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void TwoSpellingsOfOneHostWithTwoKeyTypes_AreBothImportedWithoutAConflict()
    {
        var (store, service) = Create();
        var content = $"web01 {Rsa} {Key(1)}\nWEB01. {Ed25519} {Key(2)}\n";

        var report = new KnownHostsImporter(service).Import(Parse(content), ImportedAt);

        Assert.Equal(2, report.Imported);
        Assert.Empty(report.Conflicts);
        Assert.Equal(Fp(1), store.GetFingerprint("web01", 22));
        Assert.True(service.Verify("WEB01.", 22, Fp(2), Ed25519).Trusted);
    }

    [Fact]
    public void AHostStoredUnderTwoDisagreeingSpellings_IsAConflictWhateverTheFileHolds()
    {
        var (store, service) = Create();
        store.TrustEntry("WEB01", 22, Entry(1, Rsa));
        store.TrustEntry("web01", 22, Entry(2, Rsa));

        var report = new KnownHostsImporter(service).Import(Parse($"WEB01 {Rsa} {Key(1)}"), ImportedAt);

        Assert.Equal(0, report.Matched);
        Assert.Equal(0, report.Imported);
        Assert.Single(report.Conflicts);
    }

    [Fact]
    public void AnOrphanPinHoldingTheSameKey_IsAMatchNotAConflict()
    {
        var (store, service) = Create();
        store.TrustAdditionalAlgorithm("h", 22, Fp(1), Ed25519, HostKeySource.UserConfirmed);

        var report = new KnownHostsImporter(service).Import(Parse($"h {Ed25519} {Key(1)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Equal(1, report.Matched);
        Assert.Empty(report.Conflicts);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void ARevokedKeyOfANewHost_IsNeitherImportedNorOfferedAsAConflict()
    {
        var (store, service) = Create();
        store.AddRevokedKey("*", Fp(2));

        var report = new KnownHostsImporter(service).Import(Parse($"newhost {Ed25519} {Key(2)}"), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Equal(0, report.Matched);
        Assert.Empty(report.Conflicts);
        Assert.Empty(store.GetAllEntries());
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

    private static KnownHostsParseResult Parse(string content) => KnownHostsParser.Parse(content);

    private static byte[] Blob(byte seed) => [seed, seed, (byte)(seed + 1)];

    private static string Key(byte seed) => Convert.ToBase64String(Blob(seed));

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint(Blob(seed));

    private static HostKeyEntry Entry(byte seed, string algorithm)
        => new(Fp(seed), Seen, Seen, algorithm, HostKeySource.UserConfirmed);
}
