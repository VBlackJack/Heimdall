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

using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A host-list audit reads the certificate of each open TLS port itself, and a SAN that is an IP
/// address is never taken for a domain.
/// </summary>
public sealed class SecNumCloudCertificateAttachmentTests
{
    private const string Host = "10.0.0.1";
    private const int TlsPort = 443;
    private const int SshPort = 22;

    private static readonly CertificateInfo Cert = new(
        "CN=www.example.test", "CN=ca", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(90),
        false, false, "RSA", "sha256RSA", ["www.example.test"], "TLS 1.3", "00");

    [Fact]
    public async Task AnOpenTlsPort_GetsTheCertificate()
    {
        var engine = new SecNumCloudAuditEngine { CertificateProbe = (_, _, _) => Task.FromResult<CertificateInfo?>(Cert) };
        List<ServiceResult> services = [Service(TlsPort)];

        await engine.AttachCertificatesAsync(Host, services, CancellationToken.None);

        Assert.Same(Cert, Assert.Single(services).Certificate);
        Assert.Equal(TlsPort, services[0].Port);
    }

    [Fact]
    public async Task ThePortAndHostGivenToTheProbe_AreTheOnesOfTheService()
    {
        var asked = new List<(string Host, int Port)>();
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (host, port, _) =>
            {
                asked.Add((host, port));
                return Task.FromResult<CertificateInfo?>(Cert);
            },
        };

        await engine.AttachCertificatesAsync(Host, [Service(TlsPort)], CancellationToken.None);

        Assert.Equal([(Host, TlsPort)], asked);
    }

    [Fact]
    public async Task ANonTlsPort_IsNotProbed()
    {
        var calls = 0;
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (_, _, _) =>
            {
                calls++;
                return Task.FromResult<CertificateInfo?>(Cert);
            },
        };
        List<ServiceResult> services = [Service(SshPort)];

        await engine.AttachCertificatesAsync(Host, services, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Null(services[0].Certificate);
    }

    [Fact]
    public async Task AClosedTlsPort_IsNotProbed()
    {
        var calls = 0;
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (_, _, _) =>
            {
                calls++;
                return Task.FromResult<CertificateInfo?>(Cert);
            },
        };

        await engine.AttachCertificatesAsync(Host, [Service(TlsPort, isOpen: false)], CancellationToken.None);

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task AServiceThatAlreadyHasACertificate_IsNotProbed()
    {
        var calls = 0;
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (_, _, _) =>
            {
                calls++;
                return Task.FromResult<CertificateInfo?>(Cert with { Thumbprint = "other" });
            },
        };
        List<ServiceResult> services = [Service(TlsPort) with { Certificate = Cert }];

        await engine.AttachCertificatesAsync(Host, services, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Same(Cert, services[0].Certificate);
    }

    [Fact]
    public async Task ANullProbeResult_LeavesTheServiceUnchanged()
    {
        var engine = new SecNumCloudAuditEngine { CertificateProbe = (_, _, _) => Task.FromResult<CertificateInfo?>(null) };
        ServiceResult original = Service(TlsPort);
        List<ServiceResult> services = [original];

        await engine.AttachCertificatesAsync(Host, services, CancellationToken.None);

        Assert.Same(original, services[0]);
    }

    [Fact]
    public async Task AProbeThatThrows_LeavesTheServiceUnchanged()
    {
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (_, _, _) => throw new InvalidOperationException("probe failed"),
        };
        ServiceResult original = Service(TlsPort);
        List<ServiceResult> services = [original];

        await engine.AttachCertificatesAsync(Host, services, CancellationToken.None);

        Assert.Same(original, services[0]);
    }

    [Fact]
    public async Task ATimeoutOfTheProbe_WhileTheCallerIsNotCancelled_LeavesTheServiceUnchanged()
    {
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (_, _, _) => throw new TaskCanceledException("probe timed out"),
        };
        ServiceResult original = Service(TlsPort);
        List<ServiceResult> services = [original];

        await engine.AttachCertificatesAsync(Host, services, CancellationToken.None);

        Assert.Same(original, services[0]);
    }

    [Fact]
    public async Task CallerCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var engine = new SecNumCloudAuditEngine
        {
            CertificateProbe = (_, _, token) =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult<CertificateInfo?>(Cert);
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.AttachCertificatesAsync(Host, [Service(TlsPort)], cts.Token));
    }

    [Fact]
    public async Task ASanThatIsAnIpAddress_IsNeverTakenForADomain()
    {
        var asked = new List<string>();
        var engine = new SecNumCloudAuditEngine
        {
            DnsProbe = (name, _, _) =>
            {
                asked.Add(name);
                return Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.NoRecord));
            },
        };
        var certificate = Cert with { Subject = "CN=host", SubjectAltNames = ["::ffff:1.2.3.4", "2001:db8::1"] };
        var host = new HostScanResult(
            Host, null, true, 1, [Service(TlsPort) with { Certificate = certificate }], null, []);
        var check = new AuditCheck { Id = "OPS-02", Name = "OPS-02", SecNumCloudClause = "0" };

        await engine.CheckCaaRecordsAsync(check, [host], CancellationToken.None);

        Assert.Empty(asked);
        Assert.Equal(AuditStatus.Skipped, check.Status);
    }

    private static ServiceResult Service(int port, bool isOpen = true) =>
        new(port, isOpen, "svc", null, null, 1);
}
