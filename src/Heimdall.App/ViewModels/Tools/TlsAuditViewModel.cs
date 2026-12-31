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
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;
using Renci.SshNet;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// Probe abstraction for TLS audits. Tests can inject a fake implementation
/// to exercise the ViewModel without network I/O.
/// </summary>
internal interface ITlsProber
{
    Task<TlsProbeStatus> TestProtocolAsync(string host, int port, SslProtocols protocol, CancellationToken ct);

    Task<TlsProbeStatus> TestCipherSuiteAsync(string host, int port, TlsCipherSuite suite, CancellationToken ct);

    Task<TlsWeakCipherProbeResult> ProbeWeakCipherSuitesAsync(string host, int port, SslProtocols protocol, CancellationToken ct);

    Task<X509Certificate2?> RetrieveCertificateAsync(string host, int port, CancellationToken ct);
}

/// <summary>
/// Thin ViewModel for the TLS audit tool. It validates input, coordinates direct
/// or tunneled probing, delegates analysis/reporting to <see cref="TlsAuditEngine"/>,
/// and exposes bindable state for the view.
/// </summary>
public sealed partial class TlsAuditViewModel : ObservableObject, IDisposable
{
    private LocalizationManager? _localizer;
    private CancellationTokenSource? _cts;
    private SshGatewayDto? _gateway;
    private ITlsProber? _prober;
    private bool _disposed;

    [ObservableProperty] private string _host = string.Empty;
    [ObservableProperty] private string _port = TlsAuditEngine.DefaultTlsPort.ToString();
    [ObservableProperty] private bool _isAuditing;
    [ObservableProperty] private TlsGrade _grade = TlsGrade.T;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _showResults;
    [ObservableProperty] private bool _showError;
    [ObservableProperty] private bool _showEmptyState = true;
    [ObservableProperty] private bool _showProgress;
    [ObservableProperty] private bool _showCipherPanel;
    [ObservableProperty] private bool _showCertPanel;
    [ObservableProperty] private bool _showFindingsPanel;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private string _reportText = string.Empty;
    [ObservableProperty] private IReadOnlyList<TlsProtocolTestResult> _protocols = [];
    [ObservableProperty] private IReadOnlyList<TlsCipherInfo> _ciphers = [];
    [ObservableProperty] private IReadOnlyList<TlsAuditFinding> _findings = [];
    [ObservableProperty] private TlsCertificateSummary? _certificateSummary;

    public void Initialize(LocalizationManager? localizer)
    {
        _localizer = localizer;
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gateway = gateway;
    }

    internal void SetProber(ITlsProber prober)
    {
        _prober = prober;
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
    }

    [RelayCommand]
    private async Task RunAuditAsync()
    {
        if (_disposed || IsAuditing)
            return;

        var trimmedHost = Host.Trim();
        if (string.IsNullOrWhiteSpace(trimmedHost))
        {
            SetError(L("ToolValidationHostRequired"));
            return;
        }

        if (!InputValidator.Validate(trimmedHost, "Address"))
        {
            SetError(L("ErrorInvalidHost"));
            return;
        }

        if (!int.TryParse(Port.Trim(), out var parsedPort) || !InputValidator.ValidatePortRange(parsedPort))
        {
            SetError(L("ToolCertErrorInvalidPort"));
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ClearError();
        ClearResults();
        ShowEmptyState = false;
        ShowProgress = true;
        ProgressPercent = 0;
        ProgressText = string.Empty;
        IsAuditing = true;

        var prober = _prober ?? new DefaultProber(_gateway);
        var ownsProber = _prober is null;

        try
        {
            var protocolResults = new List<TlsProtocolTestResult>();
            var totalSteps = TlsAuditEngine.ProtocolDefinitions.Count + 2;
            var currentStep = 0;

            foreach (var definition in TlsAuditEngine.ProtocolDefinitions)
            {
                ct.ThrowIfCancellationRequested();
                ProgressText = string.Format(L("ToolTlsAuditProgress"), definition.Name);
                ProgressPercent = ++currentStep * 100.0 / totalSteps;

                var status = await prober.TestProtocolAsync(trimmedHost, parsedPort, definition.Protocol, ct);
                protocolResults.Add(new TlsProtocolTestResult
                {
                    Name = definition.Name,
                    Status = status,
                    Rating = definition.Rating
                });
            }

            var cipherResults = new List<TlsCipherInfo>();
            var ciphersTested = true;
            var tls12Supported = protocolResults.Any(p => p is { Name: "TLS 1.2", Supported: true });
            var tls12NotTested = protocolResults.Any(p => p is { Name: "TLS 1.2", Status: TlsProbeStatus.NotTested });
            var tls13Supported = protocolResults.Any(p => p is { Name: "TLS 1.3", Supported: true });
            var weakProbeProtocol = GetHighestWeakProbeProtocol(protocolResults);

            if (tls12Supported)
            {
                ProgressText = L("ToolTlsAuditProgressCiphers");
                ProgressPercent = ++currentStep * 100.0 / totalSteps;

                var anyCipherNotTested = false;
                foreach (var suite in TlsAuditEngine.KnownTls12CipherSuites)
                {
                    ct.ThrowIfCancellationRequested();
                    var suiteStatus = await prober.TestCipherSuiteAsync(trimmedHost, parsedPort, suite, ct);
                    if (suiteStatus == TlsProbeStatus.Supported)
                        cipherResults.Add(TlsAuditEngine.BuildCipherInfo(suite));
                    else if (suiteStatus == TlsProbeStatus.NotTested)
                        anyCipherNotTested = true;
                }

                ciphersTested = !anyCipherNotTested && cipherResults.Count > 0;
            }
            else
            {
                if (weakProbeProtocol is not null)
                    ProgressText = L("ToolTlsAuditProgressCiphers");

                ProgressPercent = ++currentStep * 100.0 / totalSteps;
                var anyProtocolSupported = protocolResults.Any(p => p.Supported);
                if (tls12NotTested || anyProtocolSupported)
                    ciphersTested = false;
            }

            if (weakProbeProtocol is { } targetProtocol)
            {
                ct.ThrowIfCancellationRequested();
                var weakProbeResult = await prober.ProbeWeakCipherSuitesAsync(trimmedHost, parsedPort, targetProtocol, ct);
                var existingSuites = new HashSet<string>(cipherResults.Select(c => c.SuiteName), StringComparer.Ordinal);
                foreach (var suiteCode in weakProbeResult.AcceptedSuites)
                {
                    if (TlsHelloProbe.WeakSuites.TryGetValue(suiteCode, out var suiteName)
                        && existingSuites.Add(suiteName))
                    {
                        cipherResults.Add(TlsAuditEngine.BuildWeakCipherInfo(suiteName));
                    }
                }

                if (!weakProbeResult.Completed)
                    ciphersTested = false;
                else if (!tls12Supported && !tls12NotTested && !tls13Supported)
                    ciphersTested = true;
            }

            ProgressPercent = ++currentStep * 100.0 / totalSteps;
            TlsCertificateSummary? summary = null;
            X509Certificate2? certificate = null;
            try
            {
                certificate = await prober.RetrieveCertificateAsync(trimmedHost, parsedPort, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && protocolResults.Any(p => p.Supported))
            {
                // A server limited to old protocols or suites has no handshake in common with
                // Windows: that is a finding of the audit, not a reason to discard it.
                Core.Logging.FileLogger.Debug($"TlsAudit certificate unavailable: {ex.GetType().Name} 0x{ex.HResult:X8}");
            }

            try
            {
                if (certificate is not null)
                    summary = TlsAuditEngine.ExtractCertificateSummary(certificate);
            }
            finally
            {
                certificate?.Dispose();
            }

            var findings = TlsAuditEngine.BuildFindings(protocolResults, cipherResults, Localize, ciphersTested);
            if (summary is null)
            {
                findings.Add(new TlsAuditFinding
                {
                    Severity = TlsFindingSeverity.Warning,
                    Message = L("ToolTlsAuditFindingNoCertificate")
                });
            }

            var grade = TlsAuditEngine.CalculateGrade(protocolResults, cipherResults, ciphersTested);
            var report = TlsAuditEngine.BuildReportText(
                grade,
                protocolResults,
                cipherResults,
                summary,
                findings,
                trimmedHost,
                parsedPort,
                Localize);

            Protocols = protocolResults;
            Ciphers = cipherResults;
            Findings = findings;
            CertificateSummary = summary;
            Grade = grade;
            ReportText = report;
            ShowCipherPanel = Ciphers.Count > 0;
            ShowCertPanel = CertificateSummary is not null;
            ShowFindingsPanel = Findings.Count > 0;
            ShowResults = true;
        }
        catch (OperationCanceledException)
        {
            SetError(L("ToolCertErrorTimeout"));
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"TlsAudit failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            var template = _gateway is null ? L("ToolTlsAuditErrorConnection") : L("ToolTunnelFailed");
            SetError(string.Format(template, ex.Message));
        }
        finally
        {
            if (ownsProber && prober is IDisposable disposable)
                disposable.Dispose();

            ShowProgress = false;
            IsAuditing = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        if (_prober is IDisposable disposable)
            disposable.Dispose();

        GC.SuppressFinalize(this);
    }

    private void SetError(string message)
    {
        ClearResults();
        ErrorMessage = message;
        ShowError = true;
        ShowResults = false;
        ShowEmptyState = false;
        ShowProgress = false;
    }

    private void ClearError()
    {
        ErrorMessage = string.Empty;
        ShowError = false;
    }

    private void ClearResults()
    {
        ShowResults = false;
        ShowCipherPanel = false;
        ShowCertPanel = false;
        ShowFindingsPanel = false;
        Grade = TlsGrade.T;
        Protocols = [];
        Ciphers = [];
        Findings = [];
        CertificateSummary = null;
        ReportText = string.Empty;
    }

    private string L(string key) => _localizer?[key] ?? key;

    private string Localize(string key) => L(key);

    private static SslProtocols? GetHighestWeakProbeProtocol(IReadOnlyList<TlsProtocolTestResult> protocolResults)
    {
        if (protocolResults.Any(p => p is { Name: "TLS 1.2", Supported: true }))
            return SslProtocols.Tls12;
#pragma warning disable CA5397, CS0618, SYSLIB0039
        if (protocolResults.Any(p => p is { Name: "TLS 1.1", Supported: true }))
            return SslProtocols.Tls11;
        if (protocolResults.Any(p => p is { Name: "TLS 1.0", Supported: true }))
            return SslProtocols.Tls;
        if (protocolResults.Any(p => p is { Name: "SSL 3.0", Supported: true }))
            return SslProtocols.Ssl3;
#pragma warning restore CA5397, CS0618, SYSLIB0039
        return null;
    }

    private sealed class DefaultProber : ITlsProber, IDisposable
    {
        private readonly SshGatewayDto? _gateway;
        private SshClient? _sshClient;

        public DefaultProber(SshGatewayDto? gateway)
        {
            _gateway = gateway;
        }

        public Task<TlsProbeStatus> TestProtocolAsync(string host, int port, SslProtocols protocol, CancellationToken ct)
        {
            if (_gateway is null)
                return TlsAuditEngine.TestProtocolAsync(host, port, protocol, ct);

            return Task.Run(() => TestProtocolViaTunnel(host, port, protocol, ct), ct);
        }

        public Task<TlsProbeStatus> TestCipherSuiteAsync(string host, int port, TlsCipherSuite suite, CancellationToken ct)
        {
            if (_gateway is null)
                return TlsAuditEngine.TestCipherSuiteAsync(host, port, suite, ct);

            return Task.Run(() => TestCipherSuiteViaTunnel(host, port, suite, ct), ct);
        }

        /// <summary>
        /// Probes weak cipher suites at the requested protocol version. Through an SSH gateway
        /// tunnel this always returns <see cref="TlsWeakCipherProbeResult.NotTested"/> because
        /// current OpenSSL builds cannot offer DES, NULL, or EXPORT suites for an honest probe.
        /// </summary>
        public Task<TlsWeakCipherProbeResult> ProbeWeakCipherSuitesAsync(
            string host, int port, SslProtocols protocol, CancellationToken ct)
        {
            if (_gateway is null)
                return TlsAuditEngine.ProbeWeakCipherSuitesAsync(host, port, protocol, ct);

            return Task.FromResult(TlsWeakCipherProbeResult.NotTested);
        }

        public Task<X509Certificate2?> RetrieveCertificateAsync(string host, int port, CancellationToken ct)
        {
            if (_gateway is null)
                return TlsAuditEngine.RetrieveCertificateAsync(host, port, ct);

            return Task.Run(() => RetrieveCertificateViaTunnel(host, port, ct), ct);
        }

        public void Dispose()
        {
            if (_sshClient is null)
                return;

            try
            {
                if (_sshClient.IsConnected)
                    _sshClient.Disconnect();
            }
            catch
            {
                // Best effort disconnect.
            }

            _sshClient.Dispose();
            _sshClient = null;
        }

        private async Task<TlsProbeStatus> TestProtocolViaTunnel(string host, int port, SslProtocols protocol, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var flag = protocol switch
            {
#pragma warning disable CA5397, CS0618, SYSLIB0039
                SslProtocols.Ssl3 => "-ssl3",
                SslProtocols.Tls => "-tls1",
                SslProtocols.Tls11 => "-tls1_1",
#pragma warning restore CA5397, CS0618, SYSLIB0039
                SslProtocols.Tls12 => "-tls1_2",
                SslProtocols.Tls13 => "-tls1_3",
                _ => string.Empty
            };

            if (string.IsNullOrEmpty(flag))
                return TlsProbeStatus.NotTested;

            try
            {
                var escapedHost = InputValidator.EscapeShellArg(host);
                using var command = (await EnsureTunnelClientAsync(ct).ConfigureAwait(false)).CreateCommand(
                    $"echo | openssl s_client -connect {escapedHost}:{port} {flag} 2>&1");
                command.CommandTimeout = TlsAuditEngine.ConnectionTimeout;
                command.Execute();
                var output = command.Result ?? string.Empty;

                return TlsAuditEngine.ParseOpenSslProtocolOutput(output, protocol);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return TlsProbeStatus.NotTested;
            }
        }

        private async Task<TlsProbeStatus> TestCipherSuiteViaTunnel(string host, int port, TlsCipherSuite suite, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (!TlsAuditEngine.OpenSslCipherNames.TryGetValue(suite, out var opensslName))
                return TlsProbeStatus.NotTested;

            try
            {
                var escapedHost = InputValidator.EscapeShellArg(host);
                using var command = (await EnsureTunnelClientAsync(ct).ConfigureAwait(false)).CreateCommand(
                    $"echo | openssl s_client -connect {escapedHost}:{port} -tls1_2 -cipher {opensslName} 2>&1");
                command.CommandTimeout = TlsAuditEngine.ConnectionTimeout;
                command.Execute();
                var output = command.Result ?? string.Empty;

                return TlsAuditEngine.ParseOpenSslCipherOutput(output, opensslName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return TlsProbeStatus.NotTested;
            }
        }

        private async Task<X509Certificate2?> RetrieveCertificateViaTunnel(string host, int port, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var escapedHost = InputValidator.EscapeShellArg(host);
            using var command = (await EnsureTunnelClientAsync(ct).ConfigureAwait(false)).CreateCommand(
                $"echo | openssl s_client -connect {escapedHost}:{port} -servername {escapedHost} 2>/dev/null");
            command.CommandTimeout = TlsAuditEngine.ConnectionTimeout;
            command.Execute();
            var pemOutput = command.Result ?? string.Empty;

            const string beginMarker = "-----BEGIN CERTIFICATE-----";
            const string endMarker = "-----END CERTIFICATE-----";

            var beginIndex = pemOutput.IndexOf(beginMarker, StringComparison.Ordinal);
            var endIndex = pemOutput.IndexOf(endMarker, StringComparison.Ordinal);
            if (beginIndex < 0 || endIndex < 0)
                return null;

            var pemBlock = pemOutput[beginIndex..(endIndex + endMarker.Length)];
            var base64 = pemBlock
                .Replace(beginMarker, string.Empty, StringComparison.Ordinal)
                .Replace(endMarker, string.Empty, StringComparison.Ordinal)
                .Replace("\r", string.Empty, StringComparison.Ordinal)
                .Replace("\n", string.Empty, StringComparison.Ordinal);

            var certBytes = Convert.FromBase64String(base64);
            return X509CertificateLoader.LoadCertificate(certBytes);
        }

        private async Task<SshClient> EnsureTunnelClientAsync(CancellationToken ct)
        {
            if (_sshClient is { IsConnected: true })
                return _sshClient;

            if (_gateway is null)
                throw new InvalidOperationException("No gateway is configured.");

            _sshClient?.Dispose();
            _sshClient = await ToolGatewayConnector.ConnectAsync(_gateway, ct).ConfigureAwait(false);
            return _sshClient;
        }
    }
}
