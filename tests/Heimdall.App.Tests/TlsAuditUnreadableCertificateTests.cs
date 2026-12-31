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

using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>A certificate that Windows cannot negotiate does not discard the protocol results.</summary>
public sealed class TlsAuditUnreadableCertificateTests
{
    [Fact]
    public async Task RunAudit_OnlySsl3_AndNoHandshakeForTheCertificate_StillGrades()
    {
#pragma warning disable CS0618, SYSLIB0039
        var vm = Audit(SslProtocols.Ssl3);
#pragma warning restore CS0618, SYSLIB0039

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.False(vm.ShowError);
        Assert.Equal(TlsGrade.F, vm.Grade);
        Assert.Null(vm.CertificateSummary);
    }

    [Fact]
    public async Task RunAudit_CertificateNotRead_SaysSoInTheFindingsAndTheReport()
    {
        var vm = Audit(SslProtocols.Tls12);

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.Contains(vm.Findings, finding =>
            finding is { Severity: TlsFindingSeverity.Warning, Message: "ToolTlsAuditFindingNoCertificate" });
        Assert.Contains("ToolTlsAuditFindingNoCertificate", vm.ReportText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAudit_NoProtocolSupported_AndNoHandshake_ShowsTheError()
    {
        var vm = Audit(null);

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.False(vm.ShowResults);
    }

    private static TlsAuditViewModel Audit(SslProtocols? supported)
    {
        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(new UnreadableCertificateProber(supported));
        vm.Host = "appliance.example.com";
        vm.Port = "443";
        return vm;
    }

    private sealed class UnreadableCertificateProber(SslProtocols? supported) : ITlsProber
    {
        public Task<TlsProbeStatus> TestProtocolAsync(string host, int port, SslProtocols protocol, CancellationToken ct)
            => Task.FromResult(protocol == supported ? TlsProbeStatus.Supported : TlsProbeStatus.NotSupported);

        public Task<TlsProbeStatus> TestCipherSuiteAsync(string host, int port, System.Net.Security.TlsCipherSuite suite, CancellationToken ct)
            => Task.FromResult(TlsProbeStatus.NotSupported);

        public Task<TlsWeakCipherProbeResult> ProbeWeakCipherSuitesAsync(
            string host, int port, SslProtocols protocol, CancellationToken ct)
            => Task.FromResult(new TlsWeakCipherProbeResult([], true));

        public Task<X509Certificate2?> RetrieveCertificateAsync(string host, int port, CancellationToken ct)
            => Task.FromException<X509Certificate2?>(new AuthenticationException("no common protocol"));
    }
}
