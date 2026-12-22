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

using System.IO;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Network;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The texts the ARP monitor, banner grabber, certificate inspector and default-credential
/// scanner already hold are written again after a language change, and nothing else moves.
/// </summary>
public sealed class NetworkToolLanguageChangeTests
{
    private const string Host = "test.example.com";

    [Fact]
    public async Task Arp_TotalsRowsAndAlertFollow_AndTheAlertIsNotRaisedAsNew()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using var vm = new ArpMonitorViewModel(
            new InlineDispatcher(),
            new SequenceReader("00-50-56-AA-BB-CC", "08-00-27-11-22-33"));
        vm.Initialize(localizer);
        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.DismissAlertCommand.Execute(null);
        ArpEntry entry = Assert.Single(vm.Entries);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(ArpMonitorViewModel.DescribeTotal(localizer, 1), vm.TotalText);
        Assert.StartsWith(localizer["ToolArpLastRefresh"].Split('{')[0], vm.LastRefreshText, StringComparison.Ordinal);
        Assert.Equal(localizer["ToolArpStatusChanged"], entry.StatusDisplay);
        Assert.Equal(localizer["ToolArpAlertTitle"], vm.AlertTitle);
        Assert.Equal(
            string.Format(localizer["ToolArpAlertMacChanged"], "192.168.1.10", "00-50-56-AA-BB-CC", "08-00-27-11-22-33"),
            vm.AlertMessage);
        Assert.DoesNotContain(nameof(ArpMonitorViewModel.AlertMessage), raised);
        Assert.False(vm.IsAlertVisible);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task Arp_AShownReadErrorFollows()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using var vm = new ArpMonitorViewModel(new InlineDispatcher(), new SequenceReader());
        vm.Initialize(localizer);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(localizer["ToolArpErrorReadFailed"], vm.ErrorMessage);

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        Assert.True(vm.HasError);
        Assert.Equal(localizer["ToolArpErrorReadFailed"], vm.ErrorMessage);
    }

    [Fact]
    public async Task Banner_ErrorAndProgressFollow()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using var vm = new BannerGrabViewModel(new EmptyGrabService());
        vm.Initialize(localizer);
        await vm.GrabAsync("10.0.0.1", "22,80");
        string progress = vm.ProgressCountText;

        // Spanish: the French wording of this count is the English one.
        await SwitchAsync(localizer, "es");
        vm.RefreshLocalizedTexts();

        Assert.NotEqual(progress, vm.ProgressCountText);
        Assert.Equal(string.Format(localizer["ToolBannerProgress"], vm.Completed, vm.Total), vm.ProgressCountText);

        await vm.GrabAsync(" ", "22");
        await SwitchAsync(localizer, "en");
        vm.RefreshLocalizedTexts();

        Assert.Equal(localizer["ToolValidationHostRequired"], vm.ErrorText);
        Assert.False(vm.IsGrabbing);
    }

    [Fact]
    public async Task ARouteSentence_IsNeverReplacedByAnOlderError()
    {
        const string Sentence = "gateway removed";
        LocalizationManager localizer = await LoadAsync("en");
        using var banner = new BannerGrabViewModel(new EmptyGrabService());
        using var cert = new CertInspectorViewModel();
        using var credentials = new DefaultCredentialViewModel();
        banner.Initialize(localizer);
        cert.Initialize(localizer);
        credentials.Initialize(localizer);
        await banner.GrabAsync(" ", "22");
        await cert.CheckCommand.ExecuteAsync(null);
        await credentials.ScanCommand.ExecuteAsync(null);

        banner.ShowRouteStatus(Sentence);
        cert.ShowRouteStatus(Sentence);
        credentials.ShowRouteStatus(Sentence);
        await SwitchAsync(localizer, "fr");
        banner.RefreshLocalizedTexts();
        cert.RefreshLocalizedTexts();
        credentials.RefreshLocalizedTexts();

        Assert.Equal(Sentence, banner.ErrorText);
        Assert.Equal(Sentence, cert.ErrorMessage);
        Assert.Equal(Sentence, credentials.ErrorMessage);
    }

    [Fact]
    public async Task Cert_DetailsFollow_WithTheHostOfTheCheck()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using X509Certificate2 certificate = CreateCertificate();
        using var vm = new CertInspectorViewModel();
        vm.Initialize(localizer);
        vm.SetProber(new FixedProber(certificate));
        vm.Host = Host;
        vm.Port = "443";
        await vm.CheckCommand.ExecuteAsync(null);
        CertInspectionSummary summary = vm.SingleResult!;
        vm.Host = "typed.afterwards.example";

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(
            CertInspectorEngine.BuildDetailsText(summary, Host, key => localizer[key], localizer),
            vm.SingleDetailsText);
        Assert.Same(summary, vm.SingleResult);
        Assert.True(vm.ShowSingleResult);
        Assert.False(vm.ShowError);
    }

    [Fact]
    public async Task Cert_ScanSummaryAndProgressFollow()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using X509Certificate2 certificate = CreateCertificate();
        using var vm = new CertInspectorViewModel();
        vm.Initialize(localizer);
        vm.SetProber(new FixedProber(certificate));
        vm.Host = Host;
        vm.Port = string.Empty;
        vm.SelectedProfile = "custom";
        vm.CustomPorts = "443,8443";
        // The progress reports are posted: they are run here, in the order the UI thread runs
        // them, instead of on pool threads in any order and after the assertions.
        await QueuedSynchronizationContext.RunAndDrainAsync(() => vm.CheckCommand.ExecuteAsync(null));
        IReadOnlyList<CertInspectionSummary> results = vm.ScanResults;
        string progress = vm.ProgressCount;

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal("2 certificats trouvés sur 2 ports scannés", vm.ScanSummaryText);
        Assert.Same(results, vm.ScanResults);

        // Spanish for the progress: the French wording of this count is the English one.
        await SwitchAsync(localizer, "es");
        vm.RefreshLocalizedTexts();

        Assert.NotEqual(progress, vm.ProgressCount);
        Assert.Equal(string.Format(localizer["ToolCertScanProgress"], 2, 2), vm.ProgressCount);
    }

    [Fact]
    public async Task Cert_TheScanReportNamesTheScannedHost()
    {
        const string Typed = "typed.afterwards.example";
        LocalizationManager localizer = await LoadAsync("en");
        using X509Certificate2 certificate = CreateCertificate();
        using var vm = new CertInspectorViewModel();
        vm.Initialize(localizer);
        vm.SetProber(new FixedProber(certificate));
        vm.Host = Host;
        vm.Port = string.Empty;
        vm.SelectedProfile = "custom";
        vm.CustomPorts = "443";
        await vm.CheckCommand.ExecuteAsync(null);
        CertInspectionSummary result = Assert.Single(vm.ScanResults);
        vm.Host = Typed;

        string report = vm.BuildAllDetailsText();

        Assert.Equal(Host, vm.ScannedHost);
        Assert.Contains(
            CertInspectorEngine.BuildDetailsText(result, Host, key => localizer[key], localizer),
            report,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Typed, report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cert_AShownErrorFollows_AroundTheSameDetail()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using var vm = new CertInspectorViewModel();
        vm.Initialize(localizer);
        vm.SetProber(new FailingProber("socket closed"));
        vm.Host = Host;
        vm.Port = "443";
        await vm.CheckCommand.ExecuteAsync(null);

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        Assert.True(vm.ShowError);
        Assert.Equal(string.Format(localizer["ToolCertErrorConnection"], "socket closed"), vm.ErrorMessage);
    }

    [Fact]
    public async Task Cert_AResultCardIsRewrittenInPlace()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using X509Certificate2 certificate = CreateCertificate();
        using CertProbeResult probe = Probe(certificate);
        var card = new CertScanResultItem(
            CertInspectorEngine.BuildSummary(probe, Host, 443), Brushes.Green, Brushes.Green);
        card.Localize(localizer);
        IReadOnlyList<CertChainElement> chain = card.Chain;
        var raised = new List<string?>();
        card.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        await SwitchAsync(localizer, "fr");
        card.Localize(localizer);

        Assert.Equal(localizer["ToolCertSubject"], card.SubjectLabel);
        Assert.Equal($"{localizer["ToolCertChainTitle"]} (0)", card.ChainHeader);
        Assert.Contains(localizer["ToolCertHostnameMatch"], card.HostnameMatchText, StringComparison.Ordinal);
        Assert.Same(chain, card.Chain);
        Assert.Equal([string.Empty], raised);
    }

    /// <summary>A stopped scan has not tested every service: no wording of it may read as finished.</summary>
    [Fact]
    public async Task DefaultCredential_AStoppedScanWithNoFinding_StillSaysItDidNotFinish()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using var vm = new DefaultCredentialViewModel();
        vm.Initialize(localizer);
        vm.SetScanner(new StoppingScanner(() => vm.CancelCommand.Execute(null)));
        vm.Host = "10.0.0.1";
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Empty(vm.ScanResults);

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        string stopped = DefaultCredentialEngine.BuildSummaryText(
            [], key => localizer[key], localizer, scanFinished: false);
        Assert.NotEqual(DefaultCredentialEngine.BuildSummaryText([], key => localizer[key], localizer), stopped);
        Assert.Equal(stopped, vm.SummaryText);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task DefaultCredential_AShownValidationErrorFollows()
    {
        LocalizationManager localizer = await LoadAsync("en");
        using var vm = new DefaultCredentialViewModel();
        vm.Initialize(localizer);
        await vm.ScanCommand.ExecuteAsync(null);

        await SwitchAsync(localizer, "fr");
        vm.RefreshLocalizedTexts();

        Assert.Equal(localizer["ToolValidationHostRequired"], vm.ErrorMessage);
    }

    [Fact]
    public async Task DefaultCredential_ARowIsRewrittenInPlace_DetailIncluded()
    {
        LocalizationManager localizer = await LoadAsync("en");
        var result = new CredTestResultDto
        {
            Service = "FTP",
            Port = 21,
            Username = "root",
            Password = "root",
            Status = CredTestStatus.Error,
            ErrorDetailRecipe = () => localizer["ToolDefCredStatusError"] + " detail",
        };
        var row = new DefaultCredentialResultRow(result, "***", Brushes.Red);
        row.Localize(key => localizer[key]);
        var raised = new List<string?>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        await SwitchAsync(localizer, "fr");
        row.Localize(key => localizer[key]);

        Assert.Equal(localizer["ToolDefCredStatusError"], row.StatusText);
        Assert.Equal(localizer["ToolDefCredStatusError"] + " detail", row.Detail);
        Assert.Equal([string.Empty], raised);
    }

    [Fact]
    public async Task TheScannersRowDetails_FollowTheLanguage()
    {
        string language = "en";
        using var server = new ScriptedTcpServer((_, _) => Task.CompletedTask);
        var direct = new DefaultCredentialScanner(localize: key => $"{language}:{key}");
        var throughGateway = new DefaultCredentialScanner(
            new SshGatewayDto { Host = "127.0.0.1", Port = server.Port },
            localize: key => $"{language}:{key}");

        CredTestResultDto notTested = await direct.TestCredentialAsync(
            "127.0.0.1", server.Port, "FTP", "root", "root", CancellationToken.None);
        CredTestResultDto unsupported = await throughGateway.TestCredentialAsync(
            "10.0.0.5", 443, "HTTP", "root", "root", CancellationToken.None);
        Assert.StartsWith("en:", notTested.ErrorDetail, StringComparison.Ordinal);
        Assert.StartsWith("en:", unsupported.ErrorDetail, StringComparison.Ordinal);
        language = "fr";

        Assert.StartsWith("fr:", notTested.ErrorDetail, StringComparison.Ordinal);
        Assert.StartsWith("fr:", unsupported.ErrorDetail, StringComparison.Ordinal);
        direct.Cleanup();
        throughGateway.Cleanup();
    }

    private static async Task<LocalizationManager> LoadAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await SwitchAsync(localizer, locale);
        return localizer;
    }

    private static Task SwitchAsync(LocalizationManager localizer, string locale)
        => localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));
    }

    private static CertProbeResult Probe(X509Certificate2 certificate) => new()
    {
        Certificate = X509CertificateLoader.LoadCertificate(certificate.RawData),
        Protocol = SslProtocols.Tls13,
        Chain = [],
    };

    private sealed class FixedProber(X509Certificate2 certificate) : ICertProber
    {
        public Task<CertProbeResult?> ProbeAsync(string host, int port, CancellationToken ct)
            => Task.FromResult<CertProbeResult?>(Probe(certificate));

        public void Cleanup()
        {
        }
    }

    private sealed class FailingProber(string message) : ICertProber
    {
        public Task<CertProbeResult?> ProbeAsync(string host, int port, CancellationToken ct)
            => throw new InvalidOperationException(message);

        public void Cleanup()
        {
        }
    }

    private sealed class StoppingScanner(Action stop) : ICredentialScanner
    {
        public Task<bool> ProbePortAsync(string host, int port, CancellationToken ct)
        {
            stop();
            throw new OperationCanceledException(ct);
        }

        public Task<CredTestResultDto> TestCredentialAsync(
            string host, int port, string service, string user, string pass, CancellationToken ct)
            => throw new InvalidOperationException("A stopped detection tests nothing.");

        public void Cleanup()
        {
        }
    }

    private sealed class EmptyGrabService : IBannerGrabService
    {
        public void SetGateway(SshGatewayDto? gateway)
        {
        }

        public Task<IReadOnlyList<BannerProbeResult>> GrabAsync(
            string host, IReadOnlyList<int> ports, Action<BannerGrabProgress>? progress, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<BannerProbeResult>>(
                [.. ports.Select(port => new BannerProbeResult(port, "svc", "1 ms", "hello"))]);
    }

    /// <summary>Gives one MAC per read, and fails once they are used up.</summary>
    private sealed class SequenceReader(params string[] macs) : IArpTableReader
    {
        private int _reads;

        public Task<IReadOnlyDictionary<string, string>> ReadAsync(CancellationToken cancellationToken)
        {
            if (_reads >= macs.Length)
            {
                throw new IOException("no table");
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string> { ["192.168.1.10"] = macs[_reads++] });
        }
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();

        public T Invoke<T>(Func<T> callback) => callback();

        public Task InvokeAsync(Func<Task> callback) => callback();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
