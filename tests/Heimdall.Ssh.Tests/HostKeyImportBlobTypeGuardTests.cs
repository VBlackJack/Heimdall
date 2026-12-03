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
/// Defence in depth behind the parser: the trust service never stores a key blob whose own type name differs
/// from the key type it is imported under.
/// </summary>
public sealed class HostKeyImportBlobTypeGuardTests
{
    private const string Rsa = "ssh-rsa";
    private const string Ed25519 = "ssh-ed25519";
    private static readonly DateTimeOffset Seen = DateTimeOffset.Parse("2026-12-03T00:00:00Z");

    [Fact]
    public void TryImportNew_ABlobOfAnotherTypeThanTheLabel_IsRefusedAndNothingIsWritten()
    {
        var (store, service) = Create();
        var blob = Blob(Ed25519);

        var result = service.TryImportNew("host.test", 22, Fp(blob), Rsa, Seen, Convert.ToBase64String(blob));

        Assert.Equal(HostKeyImportStatus.RefusedKeyTypeMismatch, result.Status);
        Assert.Null(result.ConflictingFingerprint);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void TryImportNew_ABlobOfTheLabelledType_IsImportedWithItsBlob()
    {
        var (store, service) = Create();
        var blob = Blob(Ed25519);

        var result = service.TryImportNew("host.test", 22, Fp(blob), Ed25519, Seen, Convert.ToBase64String(blob));

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
        Assert.Equal(Convert.ToBase64String(blob), Assert.Single(store.GetAllEntries()).Value.PublicKeyBase64);
    }

    [Fact]
    public void Import_ABlobOfAnotherTypeThanTheLabel_StoresNothing()
    {
        var (store, service) = Create();
        var blob = Blob(Ed25519);

        service.Import("host.test", 22, Fp(blob), Rsa, Seen, Convert.ToBase64String(blob));

        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public void TrustNewAlgorithm_ABlobOfAnotherTypeThanTheLabel_IsRefusedAndNothingIsStored()
    {
        var (store, service) = Create();
        store.TrustEntry("host.test", 22, new HostKeyEntry(Fp(Blob(Ed25519)), Seen, Seen, Ed25519, HostKeySource.UserConfirmed));
        var blob = Blob(Ed25519, 9);

        var trusted = service.TrustNewAlgorithm(
            "host.test", 22, Fp(blob), Rsa, HostKeySource.ImportedKnownHosts, Convert.ToBase64String(blob));

        Assert.False(trusted);
        Assert.Empty(store.GetAllAdditionalEntries());
    }

    [Fact]
    public void TrustNewAlgorithm_AnRsaSha2LabelWithAnSshRsaBlob_StillTrusts()
    {
        var (store, service) = Create();
        store.TrustEntry("host.test", 22, new HostKeyEntry(Fp(Blob(Ed25519)), Seen, Seen, Ed25519, HostKeySource.UserConfirmed));
        var blob = Blob(Rsa);

        var trusted = service.TrustNewAlgorithm(
            "host.test", 22, Fp(blob), "rsa-sha2-256", HostKeySource.ImportedKnownHosts, Convert.ToBase64String(blob));

        Assert.True(trusted);
        Assert.Single(store.GetAllAdditionalEntries());
    }

    [Fact]
    public void TryImportNew_ACertificateAlgorithmLabel_IsNotJudgedAgainstTheBlob()
    {
        var (store, service) = Create();
        var blob = Blob(Ed25519);

        var result = service.TryImportNew(
            "host.test", 22, Fp(blob), "ssh-ed25519-cert-v01@openssh.com", Seen, Convert.ToBase64String(blob));

        Assert.Equal(HostKeyImportStatus.Imported, result.Status);
        Assert.Single(store.GetAllEntries());
    }

    private static (HostKeyStore Store, HostKeyTrustService Service) Create()
    {
        var store = new HostKeyStore();
        return (store, new HostKeyTrustService(store));
    }

    private static byte[] Blob(string type, byte tail = 4)
    {
        var name = Encoding.ASCII.GetBytes(type);
        return [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, tail];
    }

    private static string Fp(byte[] blob) => HostKeyFormats.ComputeSha256Fingerprint(blob);
}
