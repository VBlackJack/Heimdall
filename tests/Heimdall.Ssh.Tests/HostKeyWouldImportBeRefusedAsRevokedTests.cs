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
using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The pure revoked check a preview asks before anything is imported: the interface default fails closed,
/// the real service answers with the very expression the import takes first, and the import itself calls it.
/// </summary>
public sealed class HostKeyWouldImportBeRefusedAsRevokedTests
{
    private const string Ed25519 = "ssh-ed25519";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Fact]
    public void TheInterfaceDefault_IsFalse()
    {
        IHostKeyTrustService service = new DefaultOnlyTrustService();

        Assert.False(service.WouldImportBeRefusedAsRevoked("server.example", 22, Fp(2)));
    }

    [Fact]
    public void ThePlainCheck_FollowsTheExactHostAndPortOfTheRule()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[server.example]:2222", Fp(2));

        Assert.True(service.WouldImportBeRefusedAsRevoked("server.example", 2222, Fp(2)));
        Assert.False(service.WouldImportBeRefusedAsRevoked("server.example", 22, Fp(2)));
        Assert.False(service.WouldImportBeRefusedAsRevoked("server.example", 2222, Fp(3)));
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void AHashedToken_IsAskedOnAnyPort()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[server.example]:2222", Fp(2));
        var token = HashedTokenOf("[server.example]:2222");

        Assert.True(service.WouldImportBeRefusedAsRevoked(token, 22, Fp(2)));
        Assert.False(service.WouldImportBeRefusedAsRevoked(token, 22, Fp(3)));
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    [InlineData(true, true, 3)]
    public void TheImport_RefusesExactlyWhatTheCheckAnswersAsRevoked(bool hashed, bool plainPortScopedRule, byte seed)
    {
        var (store, service) = Create();
        store.AddRevokedKey(plainPortScopedRule ? "[server.example]:2222" : "[other.example]:2222", Fp(2));
        var host = hashed ? HashedTokenOf("[server.example]:2222") : "server.example";
        var port = hashed ? 22 : 2222;

        var revoked = service.WouldImportBeRefusedAsRevoked(host, port, Fp(seed));
        var result = service.TryImportNew(host, port, Fp(seed), Ed25519, Seen);

        Assert.Equal(revoked, result.Status == HostKeyImportStatus.Refused);
        Assert.Equal(!revoked, result.Status == HostKeyImportStatus.Imported);
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint([seed, seed, (byte)(seed + 1)]);

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    /// <summary>Implements only what the interface requires, so every default member stays the interface's own.</summary>
    private sealed class DefaultOnlyTrustService : IHostKeyTrustService
    {
        public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

        public event Action<string>? EntryRemoved { add { } remove { } }

        public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

        public bool IsRevoked(string host, int port, string fingerprint) => false;

        public HostKeyEntry? GetEntry(string host, int port) => null;

        public HostKeyEntry? GetEffectiveEntry(string host, int port) => null;

        public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries() => [];

        public HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm) => throw new NotSupportedException();

        public void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null) => throw new NotSupportedException();

        public void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null) => throw new NotSupportedException();

        public void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null) => throw new NotSupportedException();

        public bool Remove(string host, int port) => false;

        public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent) => 0;
    }
}
