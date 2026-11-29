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

using System.Net;
using Heimdall.App.Services;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The default-credential scanner decides on the SSH host key during key exchange: a host whose key
/// contradicts the trust store is refused before any credential, the scan pins the key of an unknown
/// host, and nothing is ever written to the trust store.
/// </summary>
public class DefaultCredentialScannerHostKeyTests
{
    private const string Loopback = "127.0.0.1";
    private const string RefusedMarker = "host-key-refused:";

    private readonly HostKeyStore _store = new();
    private readonly HostKeyTrustService _trust;

    public DefaultCredentialScannerHostKeyTests()
    {
        _trust = new HostKeyTrustService(_store);
    }

    [Fact]
    public async Task HostWhoseKeyContradictsTheStore_IsRefused_AndLaterPairsAreSkipped()
    {
        using var server = new FakeSshHostKeyServer();
        TrustInStore(server.Port, "SHA256:someOtherKeyThanTheServerOne", server.Algorithm);
        var scanner = NewScanner();

        CredTestResultDto first = await Test(scanner, server.Port, "root", "root");
        CredTestResultDto second = await Test(scanner, server.Port, "admin", "admin");

        Assert.Equal(CredTestStatus.Error, first.Status);
        Assert.Equal(RefusedMarker + server.Fingerprint, first.ErrorDetail);
        Assert.Equal(server.Fingerprint, first.HostKeyFingerprint);
        Assert.Equal(CredTestStatus.Error, second.Status);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task HostWhoseKeyIsRevoked_IsReportedAsAHostKeyRefusal_NotAsARejectedCredential()
    {
        using var server = new FakeSshHostKeyServer();
        _trust.AddRevokedKey($"[{Loopback}]:{server.Port}", server.Fingerprint);
        var scanner = NewScanner();

        CredTestResultDto result = await Test(scanner, server.Port, "root", "root");

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.Equal(RefusedMarker + server.Fingerprint, result.ErrorDetail);
        Assert.NotEqual(CredTestStatus.Changed, result.Status);
    }

    [Fact]
    public async Task UnknownHost_HasItsKeyPinnedForTheScan_RecordedInTheResult_AndNothingIsStored()
    {
        using var server = new FakeSshHostKeyServer();
        int storeEvents = 0;
        _trust.EntryTrusted += (_, _) => storeEvents++;
        _trust.EntryReplaced += (_, _, _) => storeEvents++;
        _trust.AdditionalEntryTrusted += (_, _) => storeEvents++;
        var scanner = NewScanner();

        CredTestResultDto first = await Test(scanner, server.Port, "root", "root");

        Assert.NotEqual(CredTestStatus.Error, first.Status);
        Assert.Equal(server.Fingerprint, first.HostKeyFingerprint);
        Assert.Equal(0, storeEvents);
        Assert.Empty(_trust.GetAllEntries());
        Assert.Null(_trust.GetEntry(Loopback, server.Port));
    }

    [Fact]
    public async Task KeyPinnedEarlierInTheScan_RefusesAnotherKeyOfTheSameHostPort()
    {
        using var server = new FakeSshHostKeyServer();
        var scanner = NewScanner();
        CredTestResultDto first = await Test(scanner, server.Port, "root", "root");
        string firstFingerprint = server.Fingerprint;
        server.RotateHostKey();

        CredTestResultDto second = await Test(scanner, server.Port, "admin", "admin");

        Assert.Equal(firstFingerprint, first.HostKeyFingerprint);
        Assert.Equal(CredTestStatus.Error, second.Status);
        Assert.Equal(RefusedMarker + server.Fingerprint, second.ErrorDetail);
        Assert.Empty(_trust.GetAllEntries());
    }

    [Fact]
    public async Task HostWhoseKeyMatchesTheStore_IsNotRefused()
    {
        using var server = new FakeSshHostKeyServer();
        TrustInStore(server.Port, server.Fingerprint, server.Algorithm);
        var scanner = NewScanner();

        CredTestResultDto result = await Test(scanner, server.Port, "root", "root");

        Assert.NotEqual(CredTestStatus.Error, result.Status);
        Assert.Equal(server.Fingerprint, result.HostKeyFingerprint);
    }

    private DefaultCredentialScanner NewScanner()
        => new(
            gateway: null,
            hostKeyTrust: _trust,
            localize: key => key == DefaultCredentialScanner.HostKeyRefusedDetailKey ? RefusedMarker + "{0}" : key);

    private void TrustInStore(int port, string fingerprint, string algorithm)
    {
        var now = DateTimeOffset.UtcNow;
        _store.TrustEntry(Loopback, port, new HostKeyEntry(fingerprint, now, now, algorithm, HostKeySource.UserConfirmed));
    }

    private static Task<CredTestResultDto> Test(DefaultCredentialScanner scanner, int port, string user, string pass)
        => scanner.TestCredentialAsync(
            IPAddress.Loopback.ToString(), port, "SSH", user, pass, CancellationToken.None);
}
