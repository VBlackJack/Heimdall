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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A mislabelled entry that reaches the importer without going through the parser (a hand-built parse result)
/// is refused and counted, and never stored, whether the host is new or already holds a key.
/// </summary>
public sealed class KnownHostsImportMislabelledEntryTests
{
    private const string Rsa = "ssh-rsa";
    private const string Ed25519 = "ssh-ed25519";
    private static readonly DateTimeOffset ImportedAt = DateTimeOffset.Parse("2026-12-03T10:00:00Z");

    [Fact]
    public void ANewHostWithAMislabelledEntry_IsCountedAsRefusedAndNothingIsStored()
    {
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);

        var report = new KnownHostsImporter(service).Import(Parse(Entry("new.test", Rsa, Ed25519)), ImportedAt);

        Assert.Equal(1, report.RefusedKeyTypeLabelMismatches);
        Assert.Equal(0, report.Imported);
        Assert.Empty(report.Conflicts);
        Assert.Empty(store.GetAllEntries());
        Assert.Empty(store.GetAllAdditionalEntries());
    }

    [Fact]
    public void AKnownHostWithAMislabelledEntryOfANewType_StoresNoAdditionalPin()
    {
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);
        var primary = Blob(Ed25519, 1);
        store.TrustEntry("known.test", 22, new HostKeyEntry(
            HostKeyFormats.ComputeSha256Fingerprint(primary), ImportedAt, ImportedAt, Ed25519, HostKeySource.UserConfirmed));

        var report = new KnownHostsImporter(service).Import(Parse(Entry("known.test", Rsa, Ed25519)), ImportedAt);

        Assert.Equal(0, report.Imported);
        Assert.Empty(report.Conflicts);
        Assert.Equal(1, report.RefusedKeyTypeLabelMismatches);
        Assert.Empty(store.GetAllAdditionalEntries());
    }

    private static KnownHostsParseResult Parse(KnownHostsRawEntry entry) => new([entry], []);

    private static KnownHostsRawEntry Entry(string host, string label, string blobType) => new()
    {
        Host = host,
        Port = 22,
        KeyType = label,
        Base64Key = Blob(blobType, 2),
        SourceLineNumber = 1
    };

    private static byte[] Blob(string type, byte tail)
    {
        var name = Encoding.ASCII.GetBytes(type);
        return [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, tail];
    }
}
