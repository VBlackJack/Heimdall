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

using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

public class TlsAuditViewModelTests
{
    [Fact]
    public async Task RunAudit_EmptyHost_ShowsError()
    {
        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.Host = "   ";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.False(vm.ShowResults);
    }

    [Fact]
    public async Task RunAudit_InvalidHost_ShowsError()
    {
        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.Host = "../../etc/passwd";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.False(vm.ShowResults);
    }

    [Fact]
    public async Task RunAudit_InvalidPort_ShowsError()
    {
        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.Host = "example.com";
        vm.Port = "99999";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowError);
        Assert.False(vm.ShowResults);
    }

    [Fact]
    public async Task RunAudit_WithFakeProber_Success_PopulatesResults()
    {
        using var cert = CreateCertificate();
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            supportedCiphers:
            [
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
            ],
            cert: new X509Certificate2(cert));

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.APlus, vm.Grade);
        Assert.Equal(TlsAuditEngine.ProtocolDefinitions.Count, vm.Protocols.Count);
        Assert.Single(vm.Ciphers);
        Assert.NotEmpty(vm.Findings);
        Assert.NotNull(vm.CertificateSummary);
        Assert.False(string.IsNullOrEmpty(vm.ReportText));
        Assert.False(vm.IsAuditing);
    }

    [Fact]
    public async Task RunAudit_WithFakeProber_WeakConfig_GradeF()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Ssl3] = TlsProbeStatus.Supported,
#pragma warning restore CS0618, SYSLIB0039
                [SslProtocols.Tls12] = TlsProbeStatus.Supported
            });

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "vulnerable.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.F, vm.Grade);
        Assert.Contains(vm.Findings, finding => finding.Severity == TlsFindingSeverity.Critical);
    }

    [Fact]
    public async Task RunAudit_WhenCiphersNotTested_CapsGradeAtAAndAddsFinding()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            defaultCipherStatus: TlsProbeStatus.NotTested);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "untested-ciphers.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.A, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls12SupportedButZeroSuitesAccepted_CapsGradeAndAddsFinding()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            defaultCipherStatus: TlsProbeStatus.NotSupported);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "strict-ems.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.NotEqual(TlsGrade.APlus, vm.Grade);
        Assert.Equal(TlsGrade.A, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls12NotTested_MarksCiphersNotTested()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.NotTested
            });

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "tls12-timeout.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls12NotSupportedAndTls10WeakProbeIncomplete_MarksCiphersNotTested()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Tls] = TlsProbeStatus.Supported
#pragma warning restore CS0618, SYSLIB0039
            },
            weakProbeCompleted: false);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "legacy-tls10.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.C, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls12NotSupportedAndTls10WeakProbeCompletesClean_CountsLegacyCiphersTested()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Tls] = TlsProbeStatus.Supported
#pragma warning restore CS0618, SYSLIB0039
            },
            weakProbeCompleted: true);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "legacy-tls10-clean.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.C, vm.Grade);
#pragma warning disable CS0618, SYSLIB0039
        Assert.Equal(SslProtocols.Tls, prober.LastWeakProbeProtocol);
#pragma warning restore CS0618, SYSLIB0039
        Assert.DoesNotContain(vm.Findings, finding =>
            finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenOnlyTls13Supported_MarksCiphersNotTested()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            });

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "tls13-only.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.A, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls12NotTestedAndTls11SupportedWithCompletedWeakProbe_MarksCiphersNotTested()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Tls11] = TlsProbeStatus.Supported,
#pragma warning restore CS0618, SYSLIB0039
                [SslProtocols.Tls12] = TlsProbeStatus.NotTested
            },
            weakProbeCompleted: true);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "tls12-timeout-tls11.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.NotEqual(TlsGrade.APlus, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls10AndTls13SupportedWithCompletedWeakProbe_MarksCiphersNotTested()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Tls] = TlsProbeStatus.Supported,
#pragma warning restore CS0618, SYSLIB0039
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            weakProbeCompleted: true);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "tls10-and-tls13.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.NotEqual(TlsGrade.APlus, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenWeakCipherSupported_AppliesPenaltyGradeD()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            supportedCiphers:
            [
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
                TlsCipherSuite.TLS_RSA_WITH_3DES_EDE_CBC_SHA
            ]);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "weak-cipher.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.D, vm.Grade);
        Assert.True(vm.ShowCipherPanel);
        Assert.Contains(vm.Findings, finding => finding.Severity == TlsFindingSeverity.Critical);
    }

    [Fact]
    public async Task RunAudit_WhenWeakProbeAcceptsEcdhe3DesOnTls12_AppliesWeakSuitePenalty()
    {
        const ushort ecdhe3Des = 0xC012;
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            supportedCiphers:
            [
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
            ],
            weakSuitesByProtocol: new()
            {
                [SslProtocols.Tls12] = [ecdhe3Des]
            });

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "weak-ecdhe-3des.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.D, vm.Grade);
        Assert.Equal(SslProtocols.Tls12, prober.LastWeakProbeProtocol);
        Assert.Contains(vm.Ciphers, cipher =>
            cipher.SuiteName == "TLS_ECDHE_RSA_WITH_3DES_EDE_CBC_SHA"
            && cipher.Strength == CipherStrength.Weak);
        Assert.Contains(vm.Findings, finding => finding.Severity == TlsFindingSeverity.Critical);
    }

    [Fact]
    public async Task RunAudit_WhenTls12NotSupportedAndWeakProbeAcceptsWeakSuiteOnTls10_AppliesPenalty()
    {
        const ushort rsaDes = 0x0009;
        var prober = new FakeProber(
            protocolResults: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Tls] = TlsProbeStatus.Supported
#pragma warning restore CS0618, SYSLIB0039
            },
            weakSuitesByProtocol: new()
            {
#pragma warning disable CS0618, SYSLIB0039
                [SslProtocols.Tls] = [rsaDes]
#pragma warning restore CS0618, SYSLIB0039
            });

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "legacy-weak-des.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.D, vm.Grade);
#pragma warning disable CS0618, SYSLIB0039
        Assert.Equal(SslProtocols.Tls, prober.LastWeakProbeProtocol);
#pragma warning restore CS0618, SYSLIB0039
        Assert.Contains(vm.Ciphers, cipher =>
            cipher.SuiteName == "TLS_RSA_WITH_DES_CBC_SHA"
            && cipher.Strength == CipherStrength.Weak);
        Assert.Contains(vm.Findings, finding => finding.Severity == TlsFindingSeverity.Critical);
    }

    [Fact]
    public async Task RunAudit_WhenWeakProbeEndsUnreadOnTls12_CapsGradeAtAAndAddsFinding()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            supportedCiphers:
            [
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
            ],
            weakProbeCompleted: false);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "weak-probe-unread.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.A, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls13NotTested_RecordsNotTestedStatusAndGradesAWithoutTls13()
    {
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.NotTested
            },
            supportedCiphers:
            [
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
            ]);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "tls13-untested.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Equal(TlsGrade.A, vm.Grade);
        var tls13 = Assert.Single(vm.Protocols, p => p.Name == "TLS 1.3");
        Assert.Equal(TlsProbeStatus.NotTested, tls13.Status);
        Assert.False(tls13.Supported);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingTls13NotTested");
    }

    [Fact]
    public async Task RunAudit_WhenTls12AndTls13SupportedWithStrongCipherAndPartialCipherFailure_CapsAPlusAtA()
    {
        using var cert = CreateCertificate();
        var prober = new FakeProber(
            protocolResults: new()
            {
                [SslProtocols.Tls12] = TlsProbeStatus.Supported,
                [SslProtocols.Tls13] = TlsProbeStatus.Supported
            },
            cipherResults: new()
            {
                [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384] = TlsProbeStatus.Supported,
                [TlsCipherSuite.TLS_RSA_WITH_3DES_EDE_CBC_SHA] = TlsProbeStatus.NotTested
            },
            cert: new X509Certificate2(cert));

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(prober);
        vm.Host = "partial-cipher-probe.example.com";
        vm.Port = "443";

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.True(vm.ShowResults);
        Assert.Single(vm.Ciphers);
        Assert.Equal(TlsGrade.A, vm.Grade);
        Assert.Contains(vm.Findings, finding =>
            finding.Severity == TlsFindingSeverity.Warning
            && finding.Message == "ToolTlsAuditFindingCiphersNotTested");
    }

    [Fact]
    public async Task Cancel_DuringAudit_StopsGracefully()
    {
        var taskCompletionSource = new TaskCompletionSource<TlsProbeStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingProber = new BlockingProber(taskCompletionSource.Task);

        var vm = new TlsAuditViewModel();
        vm.Initialize(null);
        vm.SetProber(blockingProber);
        vm.Host = "slow.example.com";
        vm.Port = "443";

        var auditTask = vm.RunAuditCommand.ExecuteAsync(null);

        await Task.Delay(50);
        Assert.True(vm.IsAuditing);

        vm.CancelCommand.Execute(null);
        taskCompletionSource.TrySetCanceled();

        await auditTask;

        Assert.False(vm.IsAuditing);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        return request.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
    }

    private sealed class FakeProber : ITlsProber
    {
        private readonly Dictionary<SslProtocols, TlsProbeStatus> _protocolResults;
        private readonly Dictionary<TlsCipherSuite, TlsProbeStatus> _cipherResults;
        private readonly Dictionary<SslProtocols, IReadOnlyList<ushort>> _weakSuitesByProtocol;
        private readonly TlsProbeStatus _defaultCipherStatus;
        private readonly bool _weakProbeCompleted;
        private readonly X509Certificate2? _cert;

        public SslProtocols? LastWeakProbeProtocol { get; private set; }

        public FakeProber(
            Dictionary<SslProtocols, TlsProbeStatus>? protocolResults = null,
            HashSet<TlsCipherSuite>? supportedCiphers = null,
            Dictionary<TlsCipherSuite, TlsProbeStatus>? cipherResults = null,
            TlsProbeStatus defaultCipherStatus = TlsProbeStatus.NotSupported,
            Dictionary<SslProtocols, IReadOnlyList<ushort>>? weakSuitesByProtocol = null,
            bool weakProbeCompleted = true,
            X509Certificate2? cert = null)
        {
            _protocolResults = protocolResults ?? new Dictionary<SslProtocols, TlsProbeStatus>();
            _cipherResults = cipherResults ?? new Dictionary<TlsCipherSuite, TlsProbeStatus>();
            if (supportedCiphers is not null)
            {
                foreach (var suite in supportedCiphers)
                    _cipherResults[suite] = TlsProbeStatus.Supported;
            }

            _weakSuitesByProtocol = weakSuitesByProtocol ?? new Dictionary<SslProtocols, IReadOnlyList<ushort>>();
            _defaultCipherStatus = defaultCipherStatus;
            _weakProbeCompleted = weakProbeCompleted;
            _cert = cert;
        }

        public Task<TlsProbeStatus> TestProtocolAsync(string host, int port, SslProtocols protocol, CancellationToken ct)
            => Task.FromResult(_protocolResults.GetValueOrDefault(protocol, TlsProbeStatus.NotSupported));

        public Task<TlsProbeStatus> TestCipherSuiteAsync(string host, int port, TlsCipherSuite suite, CancellationToken ct)
            => Task.FromResult(_cipherResults.GetValueOrDefault(suite, _defaultCipherStatus));

        public Task<TlsWeakCipherProbeResult> ProbeWeakCipherSuitesAsync(
            string host, int port, SslProtocols protocol, CancellationToken ct)
        {
            LastWeakProbeProtocol = protocol;
            var accepted = _weakSuitesByProtocol.GetValueOrDefault(protocol, []);
            return Task.FromResult(new TlsWeakCipherProbeResult(accepted, _weakProbeCompleted));
        }

        public Task<X509Certificate2?> RetrieveCertificateAsync(string host, int port, CancellationToken ct)
            => Task.FromResult<X509Certificate2?>(_cert is null ? null : new X509Certificate2(_cert));
    }

    private sealed class BlockingProber : ITlsProber
    {
        private readonly Task<TlsProbeStatus> _blockingTask;

        public BlockingProber(Task<TlsProbeStatus> blockingTask)
        {
            _blockingTask = blockingTask;
        }

        public async Task<TlsProbeStatus> TestProtocolAsync(string host, int port, SslProtocols protocol, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return await _blockingTask.WaitAsync(ct);
        }

        public Task<TlsProbeStatus> TestCipherSuiteAsync(string host, int port, TlsCipherSuite suite, CancellationToken ct)
            => Task.FromResult(TlsProbeStatus.NotSupported);

        public Task<TlsWeakCipherProbeResult> ProbeWeakCipherSuitesAsync(
            string host, int port, SslProtocols protocol, CancellationToken ct)
            => Task.FromResult(TlsWeakCipherProbeResult.NotTested);

        public Task<X509Certificate2?> RetrieveCertificateAsync(string host, int port, CancellationToken ct)
            => Task.FromResult<X509Certificate2?>(null);
    }
}
