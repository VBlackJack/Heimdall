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

using System.Collections.Concurrent;
using System.Net;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A host whose SSH key was not accepted is marked on its result, and the scan tries it once: the
/// remaining credentials of that port would be refused the same way.
/// </summary>
public class DefaultCredentialHostKeyRefusedScanTests
{
    private const string Loopback = "127.0.0.1";

    [Fact]
    public async Task AKeyThatContradictsTheStore_MarksTheResultAsHostKeyRefused()
    {
        using var server = new FakeSshHostKeyServer();
        var store = new HostKeyStore();
        var now = DateTimeOffset.UtcNow;
        store.TrustEntry(Loopback, server.Port, new HostKeyEntry("SHA256:someOtherKeyThanTheServerOne", now, now, server.Algorithm, HostKeySource.UserConfirmed));
        var scanner = new DefaultCredentialScanner(gateway: null, hostKeyTrust: new HostKeyTrustService(store), localize: key => key);

        CredTestResultDto result = await TestSsh(scanner, server.Port);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.HostKeyRefused);
    }

    [Fact]
    public async Task AnUnknownHost_IsNotMarkedAsHostKeyRefused()
    {
        using var server = new FakeSshHostKeyServer();
        var scanner = new DefaultCredentialScanner(
            gateway: null,
            hostKeyTrust: new HostKeyTrustService(new HostKeyStore()),
            localize: key => key);

        CredTestResultDto result = await TestSsh(scanner, server.Port);

        Assert.False(result.HostKeyRefused);
    }

    [Fact]
    public async Task AHostKeyCheckThatFails_IsMarkedAsHostKeyRefused()
    {
        using var server = new FakeSshHostKeyServer();
        var scanner = new DefaultCredentialScanner(
            gateway: null,
            hostKeyTrust: new UnavailableTrustService(),
            localize: key => key);

        CredTestResultDto result = await TestSsh(scanner, server.Port);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.HostKeyRefused);
    }

    [Fact]
    public async Task ARefusedPort_IsTestedOnce_AndTheOtherPortsOfTheServiceAreStillScanned()
    {
        var calls = new ConcurrentBag<(string Service, int Port)>();
        var scanner = new RefusingScanner(
            calls,
            refuses: (service, port) => (service == "SSH" && port == 22) || (service == "VNC" && port == 5900));
        var vm = new DefaultCredentialViewModel();
        vm.Initialize(null);
        vm.SetScanner(scanner);
        vm.SetDelayProvider(_ => Task.CompletedTask);
        vm.Host = "10.0.0.1";
        vm.AutoDetect = true;

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(1, calls.Count(call => call is { Service: "SSH", Port: 22 }));
        Assert.Equal(1, calls.Count(call => call is { Service: "VNC", Port: 5900 }));
        Assert.True(
            calls.Count(call => call is { Service: "VNC", Port: 5901 }) > 1,
            "the second VNC port was not scanned after the first one was refused");
    }

    private static Task<CredTestResultDto> TestSsh(DefaultCredentialScanner scanner, int port)
        => scanner.TestCredentialAsync(
            IPAddress.Loopback.ToString(), port, "SSH", "root", "root", CancellationToken.None);

    private sealed class RefusingScanner : ICredentialScanner
    {
        private readonly ConcurrentBag<(string Service, int Port)> _calls;
        private readonly Func<string, int, bool> _refuses;

        public RefusingScanner(ConcurrentBag<(string Service, int Port)> calls, Func<string, int, bool> refuses)
        {
            _calls = calls;
            _refuses = refuses;
        }

        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
            => Task.FromResult(port is 22 or 5900 or 5901);

        public Task<CredTestResultDto> TestCredentialAsync(
            string host,
            int port,
            string service,
            string user,
            string pass,
            CancellationToken ct)
        {
            _calls.Add((service, port));
            bool refused = _refuses(service, port);
            return Task.FromResult(new CredTestResultDto
            {
                Service = service,
                Port = port,
                Username = user,
                Password = pass,
                Status = refused ? CredTestStatus.Error : CredTestStatus.Changed,
                HostKeyRefused = refused,
            });
        }

        public void Cleanup()
        {
        }
    }

    private sealed class UnavailableTrustService : IHostKeyTrustService
    {
        public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

        public event Action<string>? EntryRemoved { add { } remove { } }

        public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

        public bool IsRevoked(string host, int port, string fingerprint) => throw new InvalidOperationException("store unavailable");

        public HostKeyEntry? GetEntry(string host, int port) => throw new InvalidOperationException("store unavailable");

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
