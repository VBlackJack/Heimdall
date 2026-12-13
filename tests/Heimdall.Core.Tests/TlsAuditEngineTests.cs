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
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

public class TlsAuditEngineTests
{
    private static readonly TimeSpan LoopbackServerTimeout = TimeSpan.FromSeconds(15);

    [Theory]
    [MemberData(nameof(GradeTestCases))]
    public void CalculateGrade_ReturnsExpected(
        List<TlsProtocolTestResult> protocols,
        List<TlsCipherInfo> ciphers,
        TlsGrade expected)
    {
        var result = TlsAuditEngine.CalculateGrade(protocols, ciphers);
        Assert.Equal(expected, result);
    }

    public static IEnumerable<object[]> GradeTestCases()
    {
        yield return
        [
            MakeProtocols(ssl3: true, tls10: false, tls11: false, tls12: true, tls13: true),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384"),
            TlsGrade.F
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: false),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384", "TLS_RSA_WITH_3DES_EDE_CBC_SHA"),
            TlsGrade.D
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: true, tls11: false, tls12: true, tls13: false),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384"),
            TlsGrade.C
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: false, tls11: true, tls12: true, tls13: false),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384"),
            TlsGrade.C
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: false),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384", "TLS_RSA_WITH_AES_256_CBC_SHA256"),
            TlsGrade.B
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: true),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384"),
            TlsGrade.APlus
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: false),
            MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384"),
            TlsGrade.A
        ];

        yield return
        [
            MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: false, tls13: false),
            new List<TlsCipherInfo>(),
            TlsGrade.T
        ];
    }

    [Fact]
    public void ClassifyCipher_EcdheAesGcm_ReturnsStrong()
    {
        var (strength, kx, auth, enc) = TlsAuditEngine.ClassifyCipher(
            TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384);

        Assert.Equal(CipherStrength.Strong, strength);
        Assert.Equal("ECDHE", kx);
        Assert.Equal("RSA", auth);
        Assert.Equal("AES-256-GCM", enc);
    }

    [Fact]
    public void ClassifyCipher_RsaCbc_ReturnsAcceptable()
    {
        var (strength, kx, _, enc) = TlsAuditEngine.ClassifyCipher(
            TlsCipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA256);

        Assert.Equal(CipherStrength.Acceptable, strength);
        Assert.Equal("RSA", kx);
        Assert.Equal("AES-256-CBC", enc);
    }

    [Fact]
    public void ClassifyCipher_3Des_ReturnsWeak()
    {
        var (strength, _, _, _) = TlsAuditEngine.ClassifyCipher(
            TlsCipherSuite.TLS_RSA_WITH_3DES_EDE_CBC_SHA);

        Assert.Equal(CipherStrength.Weak, strength);
    }

    [Fact]
    public void ClassifyCipher_Rc4_ReturnsWeak()
    {
        var (strength, _, _, _) = TlsAuditEngine.ClassifyCipher(
            TlsCipherSuite.TLS_RSA_WITH_RC4_128_SHA);

        Assert.Equal(CipherStrength.Weak, strength);
    }

    [Theory]
    [InlineData("TLS_RSA_WITH_DES_CBC_SHA")]
    [InlineData("TLS_RSA_WITH_NULL_SHA256")]
    [InlineData("TLS_RSA_EXPORT_WITH_DES40_CBC_SHA")]
    [InlineData("TLS_DH_anon_WITH_AES_256_CBC_SHA")]
    [InlineData("TLS_DH_anon_WITH_AES_128_GCM_SHA256")]
    public void ClassifyCipher_DesNullExportAnon_ReturnsWeak(string suiteName)
    {
        var (strength, _, _, encryption) = TlsAuditEngine.ClassifyCipher(suiteName);

        Assert.Equal(CipherStrength.Weak, strength);
        if (!suiteName.Contains("AES", StringComparison.Ordinal))
            Assert.NotEqual("AES", encryption);
    }

    [Fact]
    public void ClassifyCipher_AllKnownWeakSuites_ReturnWeak()
    {
        foreach (var suiteName in TlsHelloProbe.WeakSuites.Values)
        {
            var (strength, _, _, _) = TlsAuditEngine.ClassifyCipher(suiteName);
            Assert.Equal(CipherStrength.Weak, strength);
        }
    }

    [Fact]
    public void BuildFindings_Ssl3Enabled_ReturnsCriticalFinding()
    {
        var protocols = MakeProtocols(ssl3: true, tls10: false, tls11: false, tls12: true, tls13: true);
        var ciphers = MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384");

        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers);

        Assert.Contains(findings, f => f.Severity == TlsFindingSeverity.Critical);
    }

    [Fact]
    public void BuildFindings_NoTls13_ReturnsInfoFinding()
    {
        var protocols = MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: false);
        var ciphers = MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384");

        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers);

        Assert.Contains(findings, f => f.Severity == TlsFindingSeverity.Info);
    }

    [Fact]
    public void BuildFindings_AllClean_ReturnsPassOnly()
    {
        var protocols = MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: true);
        var ciphers = MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384");

        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers);

        Assert.Single(findings);
        Assert.Equal(TlsFindingSeverity.Pass, findings[0].Severity);
    }

    [Fact]
    public void BuildFindings_WithLocalize_UsesLocalizedText()
    {
        var protocols = MakeProtocols(ssl3: true, tls10: false, tls11: false, tls12: true, tls13: true);
        var ciphers = new List<TlsCipherInfo>();

        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers, key => $"[{key}]");

        Assert.All(findings, finding => Assert.StartsWith("[", finding.Message));
    }

    [Fact]
    public void BuildReportText_ContainsGradeAndHost()
    {
        var protocols = MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: true);
        var ciphers = MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384");
        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers);
        var localize = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ToolTlsAuditReportTitle"] = "TLS report for {0}:{1}",
            ["ToolTlsAuditReportGrade"] = "Grade: {0}",
            ["ToolTlsAuditReportProtocols"] = "Protocols",
            ["ToolTlsAuditSupported"] = "Supported",
            ["ToolTlsAuditNotSupported"] = "Not supported",
            ["ToolTlsAuditReportCiphers"] = "Ciphers",
            ["ToolTlsAuditReportFindings"] = "Findings"
        };

        var report = TlsAuditEngine.BuildReportText(
            TlsGrade.APlus,
            protocols,
            ciphers,
            null,
            findings,
            "example.com",
            443,
            key => localize.TryGetValue(key, out var value) ? value : key);

        Assert.Contains("A+", report);
        Assert.Contains("example.com", report);
        Assert.Contains("443", report);
    }

    [Fact]
    public void GetPublicKeySize_RsaCert_ReturnsCorrectSize()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));

        var keySize = TlsAuditEngine.GetPublicKeySize(cert);

        Assert.Equal(2048, keySize);
    }

    [Fact]
    public void GetPublicKeySize_EcdsaCert_ReturnsCorrectSize()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(
            "CN=Test",
            ecdsa,
            HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));

        var keySize = TlsAuditEngine.GetPublicKeySize(cert);

        Assert.Equal(256, keySize);
    }

    [Theory]
    [InlineData(TlsGrade.APlus, "A+")]
    [InlineData(TlsGrade.A, "A")]
    [InlineData(TlsGrade.B, "B")]
    [InlineData(TlsGrade.F, "F")]
    public void GradeToString_ReturnsExpected(TlsGrade grade, string expected)
    {
        Assert.Equal(expected, TlsAuditEngine.GradeToString(grade));
    }

    [Fact]
    public void CalculateGrade_WhenCiphersNotTested_CapsGradeAtA()
    {
        var protocols = MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: true);
        var emptyCiphers = new List<TlsCipherInfo>();
        var strongCiphers = MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384");

        Assert.Equal(TlsGrade.A, TlsAuditEngine.CalculateGrade(protocols, emptyCiphers, ciphersTested: false));
        Assert.Equal(TlsGrade.A, TlsAuditEngine.CalculateGrade(protocols, strongCiphers, ciphersTested: false));
    }

    [Fact]
    public void BuildFindings_WhenCiphersNotTested_AddsWarningFinding()
    {
        var protocols = MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: true);
        var ciphers = new List<TlsCipherInfo>();

        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers, ciphersTested: false);

        Assert.Contains(findings, f =>
            f.Severity == TlsFindingSeverity.Warning
            && f.Message == "ToolTlsAuditFindingCiphersNotTested");
        Assert.DoesNotContain(findings, f => f.Severity == TlsFindingSeverity.Pass);
    }

    [Fact]
    public void BuildFindings_WhenTls13NotTested_AddsNotTestedWarningInsteadOfUnsupportedInfo()
    {
        var protocols = new List<TlsProtocolTestResult>
        {
            new() { Name = "SSL 3.0", Status = TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Critical },
            new() { Name = "TLS 1.0", Status = TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Weak },
            new() { Name = "TLS 1.1", Status = TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Weak },
            new() { Name = "TLS 1.2", Status = TlsProbeStatus.Supported, Rating = TlsProtocolRating.Strong },
            new() { Name = "TLS 1.3", Status = TlsProbeStatus.NotTested, Rating = TlsProtocolRating.Strong }
        };
        var ciphers = MakeCiphers("TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384");

        var findings = TlsAuditEngine.BuildFindings(protocols, ciphers);

        Assert.Contains(findings, f =>
            f.Severity == TlsFindingSeverity.Warning
            && f.Message == "ToolTlsAuditFindingTls13NotTested");
        Assert.DoesNotContain(findings, f => f.Message == "ToolTlsAuditFindingNoTls13");
    }

    [Fact]
    public void BuildReportText_WhenProtocolNotTested_UsesNotTestedLabel()
    {
        var protocols = new List<TlsProtocolTestResult>
        {
            new() { Name = "TLS 1.2", Status = TlsProbeStatus.Supported, Rating = TlsProtocolRating.Strong },
            new() { Name = "TLS 1.3", Status = TlsProbeStatus.NotTested, Rating = TlsProtocolRating.Strong }
        };
        var localize = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ToolTlsAuditReportTitle"] = "TLS report for {0}:{1}",
            ["ToolTlsAuditReportGrade"] = "Grade: {0}",
            ["ToolTlsAuditReportProtocols"] = "Protocols",
            ["ToolTlsAuditSupported"] = "Supported",
            ["ToolTlsAuditNotSupported"] = "Not supported",
            ["ToolTlsAuditNotTested"] = "Not tested",
            ["ToolTlsAuditReportFindings"] = "Findings"
        };

        var report = TlsAuditEngine.BuildReportText(
            TlsGrade.A,
            protocols,
            [],
            null,
            [],
            "example.com",
            443,
            key => localize.TryGetValue(key, out var value) ? value : key);

        Assert.Contains("TLS 1.3: Not tested", report);
    }

    [Fact]
    public async Task TestCipherSuiteAsync_WhenServerSelectsWeakSuite_ReturnsSupportedAndAppliesGradePenalty()
    {
        const TlsCipherSuite weakSuite = TlsCipherSuite.TLS_RSA_WITH_3DES_EDE_CBC_SHA;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerClientHelloAsync(listener, BuildServerHello(TlsHelloProbe.Tls12, (ushort)weakSuite));

        TlsProbeStatus status = await TlsAuditEngine.TestCipherSuiteAsync(
            "127.0.0.1", port, weakSuite, CancellationToken.None);
        await server.WaitAsync(LoopbackServerTimeout);

        Assert.Equal(TlsProbeStatus.Supported, status);

        var protocols = MakeProtocols(ssl3: false, tls10: false, tls11: false, tls12: true, tls13: true);
        var ciphers = new List<TlsCipherInfo> { TlsAuditEngine.BuildCipherInfo(weakSuite) };

        Assert.Equal(TlsGrade.D, TlsAuditEngine.CalculateGrade(protocols, ciphers, ciphersTested: true));
        Assert.Contains(
            TlsAuditEngine.BuildFindings(protocols, ciphers, ciphersTested: true),
            f => f.Severity == TlsFindingSeverity.Critical);
    }

    [Fact]
    public async Task TestCipherSuiteAsync_WhenServerSendsAlert_ReturnsNotSupported()
    {
        byte[] handshakeFailureAlert = [21, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28];
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerClientHelloAsync(listener, handshakeFailureAlert);

        TlsProbeStatus status = await TlsAuditEngine.TestCipherSuiteAsync(
            "127.0.0.1", port, TlsCipherSuite.TLS_RSA_WITH_RC4_128_SHA, CancellationToken.None);
        await server.WaitAsync(LoopbackServerTimeout);

        Assert.Equal(TlsProbeStatus.NotSupported, status);
    }

    [Fact]
    public async Task TestCipherSuiteAsync_WhenUnreachable_ReturnsNotTested()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        TlsProbeStatus status = await TlsAuditEngine.TestCipherSuiteAsync(
            "127.0.0.1", port, TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384, CancellationToken.None);

        Assert.Equal(TlsProbeStatus.NotTested, status);
    }

    [Fact]
    public async Task ProbeWeakCipherSuitesAsync_WhenServerAcceptsEcdhe3DesThenRefuses_ReturnsSuiteAndCompleted()
    {
        const ushort ecdhe3Des = 0xC012;
        byte[] handshakeFailureAlert = [21, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28];

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task server = Task.Run(async () =>
        {
            await AnswerClientHelloAsync(listener, BuildServerHello(TlsHelloProbe.Tls12, ecdhe3Des));
            await AnswerClientHelloAsync(listener, handshakeFailureAlert);
        });

        var result = await TlsAuditEngine.ProbeWeakCipherSuitesAsync(
            "127.0.0.1", port, SslProtocols.Tls12, CancellationToken.None);
        await server.WaitAsync(LoopbackServerTimeout);

        Assert.True(result.Completed);
        Assert.Equal([ecdhe3Des], result.AcceptedSuites);
    }

    [Fact]
    public async Task ProbeWeakCipherSuitesAsync_WhenUnreachable_ReturnsIncomplete()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await TlsAuditEngine.ProbeWeakCipherSuitesAsync(
            "127.0.0.1", port, SslProtocols.Tls12, CancellationToken.None);

        Assert.False(result.Completed);
        Assert.Empty(result.AcceptedSuites);
    }

    [Fact]
    public async Task TestProtocolAsync_Tls10ServerHello_ReturnsSupported()
    {
        const ushort rsaAes128CbcSha = 0x002F;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerClientHelloAsync(listener, BuildServerHello(TlsHelloProbe.Tls10, rsaAes128CbcSha));

#pragma warning disable CS0618, SYSLIB0039
        TlsProbeStatus status = await TlsAuditEngine.TestProtocolAsync(
            "127.0.0.1", port, SslProtocols.Tls, CancellationToken.None);
#pragma warning restore CS0618, SYSLIB0039
        await server.WaitAsync(LoopbackServerTimeout);

        Assert.Equal(TlsProbeStatus.Supported, status);
    }

    [Fact]
    public async Task TestProtocolAsync_Tls10Alert_ReturnsNotSupported()
    {
        byte[] protocolVersionAlert = [21, 0x03, 0x01, 0x00, 0x02, 0x02, 0x46];
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = AnswerClientHelloAsync(listener, protocolVersionAlert);

#pragma warning disable CS0618, SYSLIB0039
        TlsProbeStatus status = await TlsAuditEngine.TestProtocolAsync(
            "127.0.0.1", port, SslProtocols.Tls, CancellationToken.None);
#pragma warning restore CS0618, SYSLIB0039
        await server.WaitAsync(LoopbackServerTimeout);

        Assert.Equal(TlsProbeStatus.NotSupported, status);
    }

    [Fact]
    public async Task TestProtocolAsync_Tls10UnreachablePort_ReturnsNotTested()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

#pragma warning disable CS0618, SYSLIB0039
        TlsProbeStatus status = await TlsAuditEngine.TestProtocolAsync(
            "127.0.0.1", port, SslProtocols.Tls, CancellationToken.None);
#pragma warning restore CS0618, SYSLIB0039

        Assert.Equal(TlsProbeStatus.NotTested, status);
    }

    [Fact]
    public void ParseOpenSslProtocolOutput_SuccessWithSelfSignedVerifyError_ReturnsSupported()
    {
        const string output = """
            CONNECTED(00000003)
            depth=0 CN = internal.example.local
            verify error:num=18:self-signed certificate
            verify return:1
            ---
            New, TLSv1.2, Cipher is ECDHE-RSA-AES256-GCM-SHA384
            SSL-Session:
                Protocol  : TLSv1.2
                Cipher    : ECDHE-RSA-AES256-GCM-SHA384
                Verify return code: 18 (self-signed certificate)
            ---
            DONE
            """;

        Assert.Equal(TlsProbeStatus.Supported, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls12));
        Assert.Equal(TlsProbeStatus.NotSupported, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls13));
    }

    [Fact]
    public void ParseOpenSslProtocolOutput_Tls13Success_ReturnsSupported()
    {
        const string output = """
            CONNECTED(00000003)
            ---
            New, TLSv1.3, Cipher is TLS_AES_256_GCM_SHA384
            SSL-Session:
                Protocol  : TLSv1.3
                Cipher    : TLS_AES_256_GCM_SHA384
                Verify return code: 0 (ok)
            ---
            DONE
            """;

        Assert.Equal(TlsProbeStatus.Supported, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls13));
    }

    [Theory]
    [InlineData("unknown option -tls1_3\nusage: s_client args")]
    [InlineData("s_client: Unknown option: -ssl3\ns_client: Use -help for summary.")]
    [InlineData("s_client: Unrecognized flag tls1_3\ns_client: Use -help for summary.")]
    public void ParseOpenSslProtocolOutput_UnknownOption_ReturnsNotTested(string output)
    {
        Assert.Equal(TlsProbeStatus.NotTested, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls13));
    }

    [Theory]
    [InlineData("connect: Connection refused\nconnect:errno=111")]
    [InlineData("40D7346B2E7F0000:error:8000006F:system library:BIO_connect:Connection refused:../crypto/bio/bio_sock2.c:125:calling connect()\nconnect:errno=111")]
    [InlineData("BIO_lookup_ex:system library:Name or service not known\nconnect:errno=0")]
    [InlineData("")]
    public void ParseOpenSslProtocolOutput_ConnectFailure_ReturnsNotTested(string output)
    {
        Assert.Equal(TlsProbeStatus.NotTested, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls12));
    }

    [Fact]
    public void ParseOpenSslProtocolOutput_HandshakeFailureAfterConnect_ReturnsNotSupported()
    {
        const string output = """
            CONNECTED(00000003)
            140234567890:error:1409442E:SSL routines:ssl3_read_bytes:tlsv1 alert protocol version:../ssl/record/rec_layer_s3.c:1544:SSL alert number 70
            ---
            no peer certificate available
            ---
            New, (NONE), Cipher is (NONE)
            ---
            """;

#pragma warning disable CS0618, SYSLIB0039
        Assert.Equal(TlsProbeStatus.NotSupported, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls));
#pragma warning restore CS0618, SYSLIB0039
    }

    [Fact]
    public void ParseOpenSslProtocolOutput_SslChooseClientVersion_ReturnsNotSupported()
    {
        const string output = """
            CONNECTED(00000003)
            140234567890:error:1425F102:SSL routines:ssl_choose_client_version:unsupported protocol:../ssl/statem/statem_lib.c:1929:
            ---
            no peer certificate available
            ---
            New, (NONE), Cipher is (NONE)
            ---
            """;

#pragma warning disable CS0618, SYSLIB0039
        Assert.Equal(TlsProbeStatus.NotSupported, TlsAuditEngine.ParseOpenSslProtocolOutput(output, SslProtocols.Tls));
#pragma warning restore CS0618, SYSLIB0039
    }

    [Fact]
    public void ParseOpenSslCipherOutput_SuccessUnknownOptionAndConnectFailure_ReturnExpectedStatuses()
    {
        const string successOutput = """
            CONNECTED(00000003)
            depth=0 CN = internal.example.local
            verify error:num=18:self-signed certificate
            verify return:1
            ---
            SSL-Session:
                Protocol  : TLSv1.2
                Cipher    : DES-CBC3-SHA
                Verify return code: 18 (self-signed certificate)
            ---
            DONE
            """;

        const string refusedOutput = """
            CONNECTED(00000003)
            140234567890:error:14094410:SSL routines:ssl3_read_bytes:sslv3 alert handshake failure:../ssl/record/rec_layer_s3.c:1544:SSL alert number 40
            ---
            SSL-Session:
                Protocol  : TLSv1.2
                Cipher    : 0000
            ---
            """;

        const string unknownOptionOutput = """
            s_client: Unknown option: -cipher
            s_client: Use -help for summary.
            """;

        const string connectFailureOutput = """
            connect: Connection timed out
            connect:errno=110
            """;

        Assert.Equal(TlsProbeStatus.Supported, TlsAuditEngine.ParseOpenSslCipherOutput(successOutput, "DES-CBC3-SHA"));
        Assert.Equal(TlsProbeStatus.NotSupported, TlsAuditEngine.ParseOpenSslCipherOutput(refusedOutput, "DES-CBC3-SHA"));
        Assert.Equal(TlsProbeStatus.NotTested, TlsAuditEngine.ParseOpenSslCipherOutput(unknownOptionOutput, "DES-CBC3-SHA"));
        Assert.Equal(TlsProbeStatus.NotTested, TlsAuditEngine.ParseOpenSslCipherOutput(connectFailureOutput, "DES-CBC3-SHA"));
    }

    private static async Task AnswerClientHelloAsync(TcpListener listener, byte[] reply)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();

        var header = new byte[5];
        await stream.ReadExactlyAsync(header);
        var body = new byte[(header[3] << 8) | header[4]];
        await stream.ReadExactlyAsync(body);

        if (reply.Length > 0)
            await stream.WriteAsync(reply);

        client.Client.Shutdown(SocketShutdown.Send);
    }

    private static byte[] BuildServerHello(ushort version, ushort suite)
    {
        const byte handshakeRecordType = 22;
        const byte serverHelloHandshakeType = 2;
        const int serverRandomLength = 32;

        var body = new List<byte>
        {
            (byte)(version >> 8),
            (byte)version
        };
        body.AddRange(new byte[serverRandomLength]);
        body.Add(0);
        body.Add((byte)(suite >> 8));
        body.Add((byte)suite);
        body.Add(0);

        var handshake = new List<byte> { serverHelloHandshakeType, 0, (byte)(body.Count >> 8), (byte)body.Count };
        handshake.AddRange(body);

        var record = new List<byte> { handshakeRecordType, 0x03, 0x03, (byte)(handshake.Count >> 8), (byte)handshake.Count };
        record.AddRange(handshake);
        return [.. record];
    }

    private static List<TlsProtocolTestResult> MakeProtocols(
        bool ssl3,
        bool tls10,
        bool tls11,
        bool tls12,
        bool tls13)
    {
        return
        [
            new() { Name = "SSL 3.0", Status = ssl3 ? TlsProbeStatus.Supported : TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Critical },
            new() { Name = "TLS 1.0", Status = tls10 ? TlsProbeStatus.Supported : TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Weak },
            new() { Name = "TLS 1.1", Status = tls11 ? TlsProbeStatus.Supported : TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Weak },
            new() { Name = "TLS 1.2", Status = tls12 ? TlsProbeStatus.Supported : TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Strong },
            new() { Name = "TLS 1.3", Status = tls13 ? TlsProbeStatus.Supported : TlsProbeStatus.NotSupported, Rating = TlsProtocolRating.Strong }
        ];
    }

    private static List<TlsCipherInfo> MakeCiphers(params string[] suiteNames)
    {
        return suiteNames.Select(name =>
        {
            var strength = CipherStrength.Acceptable;
            if (name.Contains("ECDHE", StringComparison.Ordinal) && name.Contains("GCM", StringComparison.Ordinal))
                strength = CipherStrength.Strong;
            else if (name.Contains("3DES", StringComparison.Ordinal) || name.Contains("RC4", StringComparison.Ordinal))
                strength = CipherStrength.Weak;

            var encryption = name.Contains("AES_256_GCM", StringComparison.Ordinal)
                ? "AES-256-GCM"
                : name.Contains("AES_128_GCM", StringComparison.Ordinal)
                    ? "AES-128-GCM"
                    : name.Contains("AES_256_CBC", StringComparison.Ordinal)
                        ? "AES-256-CBC"
                        : name.Contains("AES_128_CBC", StringComparison.Ordinal)
                            ? "AES-128-CBC"
                            : name.Contains("3DES", StringComparison.Ordinal)
                                ? "3DES-CBC"
                                : "RC4";

            return new TlsCipherInfo
            {
                SuiteName = name,
                Strength = strength,
                KeyExchange = name.Contains("ECDHE", StringComparison.Ordinal)
                    ? "ECDHE"
                    : name.Contains("DHE", StringComparison.Ordinal)
                        ? "DHE"
                        : "RSA",
                Authentication = name.Contains("ECDSA", StringComparison.Ordinal) ? "ECDSA" : "RSA",
                Encryption = encryption
            };
        }).ToList();
    }
}
