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
using Renci.SshNet;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The certificate is only judged if it was captured from the handshake: each place that opens a
/// client is driven through a real key exchange with a loopback server.
/// </summary>
public sealed class HostCertificateCaptureWiringTests : IDisposable
{
    private const string Loopback = "127.0.0.1";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private readonly TestHostAuthority _authority = new();
    private readonly FakeSshCertificateServer _server;
    private readonly HostKeyStore _store = new();

    public HostCertificateCaptureWiringTests()
    {
        _server = new FakeSshCertificateServer(key => _authority.Certify(key, Loopback));
        _store.AddCertAuthority("*", _authority.Fingerprint);
    }

    public void Dispose() => _server.Dispose();

    private SshConnectionParams Parameters() => new()
    {
        Host = Loopback,
        Port = _server.Port,
        Username = "audit",
        Password = "not-used",
        ConnectTimeout = Budget,
    };

    [Fact]
    public async Task Probe_ReportsTheCertificateTheServerPresented()
    {
        SshConnectionFactory.HostKeyPresentation presentation =
            await SshConnectionFactory.ProbeHostKeyAsync(Parameters(), Loopback, _server.Port);

        Assert.Equal(_server.Certificate, presentation.CertificateBlob);
        Assert.Equal(_server.Fingerprint, presentation.Fingerprint);
    }

    [Fact]
    public async Task PinnedConnect_JudgesTheCapturedCertificate()
    {
        using SshClient client = SshConnectionFactory.CreateSshClient(Parameters());
        SshConnectionFactory.AttachPinnedHostKeyVerification(
            client,
            Loopback,
            _server.Port,
            new PinnedFingerprintVerifier(Loopback, _server.Port, "SHA256:another-key")
            {
                CertificateRules = HostCertificateRules.FromStore(_store),
            });

        Exception? ended = await Record.ExceptionAsync(() => client.ConnectAsync(CancellationToken.None));

        // The server drops after the key exchange: anything but a host key refusal.
        Assert.NotNull(ended);
        Assert.IsNotType<HostKeyRejectedException>(ended);
    }

    [Fact]
    public async Task Scan_JudgesTheCapturedCertificate()
    {
        HostKeyTrustService trust = new(_store);
        trust.Trust(Loopback, _server.Port, "SHA256:another-key", "ecdsa-sha2-nistp256", HostKeySource.UserConfirmed);
        ScanHostKeyPins pins = new(trust);
        using SshClient client = SshConnectionFactory.CreateSshClient(Parameters());
        pins.Attach(client, Loopback, _server.Port);

        await Record.ExceptionAsync(() => client.ConnectAsync(CancellationToken.None));

        Assert.Null(pins.TryGetRefusal(Loopback, _server.Port));
        Assert.Equal(_server.Fingerprint, pins.Recorded(Loopback, _server.Port)?.Fingerprint);
    }
}
