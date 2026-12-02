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
/// A hashed known_hosts row cannot reveal its port, so the import refuses it when a <c>@revoked</c> rule
/// holding the same key could match the host on any port. A plain row keeps its exact host:port check.
/// </summary>
public sealed class HostKeyImportHashedRevocationTests
{
    private const string Ed25519 = "ssh-ed25519";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-11-01T00:00:00Z");

    [Theory]
    [InlineData("[*]:2222")]
    [InlineData("*")]
    [InlineData("[*]:*")]
    [InlineData("[*]:22?2")]
    [InlineData("*.example")]
    [InlineData("[server.example]:2222")]
    [InlineData("[server.example]:*")]
    [InlineData("[SERVER.example]:2222")]
    [InlineData("other.example,[server.example]:2222")]
    [InlineData("*.example,!server.example")]
    [InlineData("[server.example]:22?2")]
    public void AHashedRow_IsRefusedWhenARevokedRuleOfTheSameKeyCouldMatchAnyPort(string rulePatterns)
    {
        var (store, service) = Create();
        store.AddRevokedKey(rulePatterns, Fp(2));
        var token = HashedTokenOf("[server.example]:2222");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void AHashedRow_IsImportedWhenTheRevokedRuleHoldsAnotherKey()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[*]:2222", Fp(3));
        var token = HashedTokenOf("[server.example]:2222");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
        Assert.Single(store.GetAllEntries());
    }

    [Fact]
    public void AHashedRow_IsImportedWhenTheRevokedRuleNamesAnotherHost()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[other.example]:2222", Fp(2));
        var token = HashedTokenOf("[server.example]:2222");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
    }

    [Fact]
    public void AHashedDefaultPortRow_IsRefusedByAPlainRevokedRuleOfTheSameHost()
    {
        var (store, service) = Create();
        store.AddRevokedKey("server.example", Fp(2));
        var token = HashedTokenOf("server.example");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
    }

    [Fact]
    public void AHashedRow_IsNotRefusedBecauseOfANegatedToken()
    {
        var (store, service) = Create();
        store.AddRevokedKey("![server.example]:2222", Fp(2));
        var token = HashedTokenOf("[server.example]:2222");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
    }

    [Fact]
    public void AHashedDefaultPortRow_IsRefusedByARuleOfTheSameHostOnAnotherPort()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[server.example]:2222", Fp(2));
        var token = HashedTokenOf("server.example");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
    }

    [Fact]
    public void AHashedIpv6Row_IsRefusedByARuleOfTheSameAddress()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[::1]:2222", Fp(2));
        var token = HashedTokenOf("[::1]:2222");

        var result = service.TryImportNew(token, 22, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Refused, result.Status);
    }

    [Fact]
    public void APlainRow_KeepsItsExactPortCheck()
    {
        var (store, service) = Create();
        store.AddRevokedKey("[*]:2222", Fp(2));

        var onDefaultPort = service.TryImportNew("server.example", 22, Fp(2), Ed25519, Seen);
        var onRuledPort = service.TryImportNew("other.example", 2222, Fp(2), Ed25519, Seen);

        Assert.Equal(HostKeyImportStatus.Imported, onDefaultPort.Status);
        Assert.Equal(HostKeyImportStatus.Refused, onRuledPort.Status);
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
}
