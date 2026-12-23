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

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// ViewModel for the default credential scanner tool.
/// </summary>
public sealed partial class DefaultCredentialViewModel : ObservableObject, IDisposable
{
    private sealed class ScanProgressUpdate
    {
        public required LocalizedText Status { get; init; }

        public required bool IsIndeterminate { get; init; }

        public required int Completed { get; init; }

        public required int Total { get; init; }

        public IReadOnlyList<CredTestResultDto>? ResultsSnapshot { get; init; }
    }

    /// <summary>
    /// One scan's completion flag. Once set, the scan's late progress callbacks are ignored.
    /// </summary>
    private sealed class ScanRun
    {
        private int _completed;

        public bool IsCompleted => Volatile.Read(ref _completed) != 0;

        public void MarkCompleted() => Volatile.Write(ref _completed, 1);
    }

    private LocalizationManager? _localizer;
    private LocalizedText? _error;
    private LocalizedText? _progressText;
    private LocalizedText? _summary;
    private CancellationTokenSource? _cts;
    private SshGatewayDto? _selectedGateway;
    private ICredentialScanner? _scanner;
    private Func<CancellationToken, Task> _delayProvider =
        ct => Task.Delay(DefaultCredentialEngine.RateLimitDelayMs, ct);

    [ObservableProperty] private string _host = string.Empty;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _showError;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _showProgress;
    [ObservableProperty] private bool _progressIsIndeterminate;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private string _progressStatus = string.Empty;
    [ObservableProperty] private bool _showEmptyState = true;
    [ObservableProperty] private bool _showResults;
    [ObservableProperty] private bool _autoDetect = true;
    [ObservableProperty] private bool _showPasswords;
    [ObservableProperty] private string _summaryText = string.Empty;
    [ObservableProperty] private IReadOnlyList<CredTestResultDto> _scanResults = [];

    public void Initialize(LocalizationManager? localizer)
    {
        _localizer = localizer;
        AutoDetect = true;
        ShowPasswords = false;
        ResetState();
        ShowEmptyState = true;
    }

    internal void SetScanner(ICredentialScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);

        if (!ReferenceEquals(_scanner, scanner))
        {
            _scanner?.Cleanup();
        }

        _scanner = scanner;
    }

    internal void SetDelayProvider(Func<CancellationToken, Task> delayProvider)
    {
        _delayProvider = delayProvider ?? throw new ArgumentNullException(nameof(delayProvider));
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _selectedGateway = gateway;
    }

    /// <summary>
    /// Writes the shown error, progress status and summary again in the current language, each
    /// from the state it was first built from. It starts and stops nothing.
    /// </summary>
    public void RefreshLocalizedTexts()
    {
        if (ShowError && _error is not null)
        {
            ErrorMessage = _error.Value;
        }

        if (_progressText is not null)
        {
            ProgressStatus = _progressText.Value;
        }

        if (_summary is not null)
        {
            SummaryText = _summary.Value;
        }
    }

    /// <summary>
    /// Shows a sentence of the route selector. It says what happened once and keeps the language
    /// it was written in.
    /// </summary>
    public void ShowRouteStatus(string message)
    {
        ShowError = false;
        _error = LocalizedText.Fixed(message);
        ErrorMessage = message;
        ShowError = true;
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        var host = Host.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            SetError(() => Lk("ToolValidationHostRequired"));
            return;
        }

        if (!InputValidator.Validate(host, "Address"))
        {
            SetError(() => Lk("ErrorInvalidHost"));
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ResetState();
        IsScanning = true;
        ShowResults = true;

        var scanner = _scanner ?? new DefaultCredentialScanner(_selectedGateway, localize: CreateLocalize());
        var ownsScanner = _scanner is null;

        try
        {
            var detectedServices = await DetectServicesAsync(scanner, host, ct);
            if (detectedServices.Count == 0)
            {
                ScanResults = [];
                ShowSummary(scanFinished: true);
                return;
            }

            var run = new ScanRun();
            var finalResults = await ExecuteCredentialScanAsync(scanner, host, detectedServices, run, ct);

            // The progress callbacks only show the scan while it runs. The final state is written
            // here, from the list the scan returned, so it never depends on which callback ran last.
            // The callbacks still queued are ignored from now on: a late one cannot shrink the list.
            run.MarkCompleted();
            ScanResults = finalResults;
            ProgressValue = 100;
            ShowSummary(scanFinished: true);
        }
        catch (OperationCanceledException)
        {
            // A stopped scan has not tested every service: it never reads as secured.
            ShowSummary(scanFinished: false);
        }
        catch (Exception ex)
        {
            // Never the exception message: a library message can carry a command line, and with it a credential.
            Core.Logging.FileLogger.Warn(
                $"DefaultCredential scanner failed: {ex.GetType().Name} (HResult 0x{ex.HResult:X8})");
            SetError(ScanFailureRecipe(ex, _selectedGateway is not null, Lk));
        }
        finally
        {
            if (ownsScanner)
            {
                scanner.Cleanup();
            }

            IsScanning = false;
            ShowProgress = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
    }

    /// <summary>
    /// Returns CSV content for export.
    /// </summary>
    public string BuildCsvExport()
    {
        return DefaultCredentialEngine.BuildCsvExport(ScanResults, CreateLocalize());
    }

    /// <summary>
    /// Returns plain-text report content for clipboard copy.
    /// </summary>
    public string BuildReportText()
    {
        return DefaultCredentialEngine.BuildReportText(ScanResults, CreateLocalize());
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _scanner?.Cleanup();
    }

    private async Task<List<(int Port, string Service)>> DetectServicesAsync(
        ICredentialScanner scanner,
        string host,
        CancellationToken ct)
    {
        if (!AutoDetect)
        {
            return [.. DefaultCredentialPresets.ServicePorts.Select(kv => (kv.Key, kv.Value))];
        }

        ShowProgress = true;
        ProgressIsIndeterminate = true;
        ProgressValue = 0;
        ShowProgressStatus(new LocalizedText(() => Lk("ToolDefCredDetecting")));

        var detectedServices = new List<(int Port, string Service)>();
        var portsToScan = DefaultCredentialPresets.ServicePorts.Keys.ToList();
        using var semaphore = new SemaphoreSlim(_selectedGateway is not null ? 5 : 20);

        var probeTasks = portsToScan.Select(async port =>
        {
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                var isOpen = await scanner.ProbePortAsync(host, port, ct).ConfigureAwait(false);
                return isOpen ? (Port: port, Service: DefaultCredentialPresets.ServicePorts[port]) : ((int Port, string Service)?)null;
            }
            finally
            {
                semaphore.Release();
            }
        });

        var probeResults = await Task.WhenAll(probeTasks).ConfigureAwait(false);
        detectedServices.AddRange(probeResults.Where(result => result is not null).Select(result => result!.Value));
        return detectedServices;
    }

    private async Task<IReadOnlyList<CredTestResultDto>> ExecuteCredentialScanAsync(
        ICredentialScanner scanner,
        string host,
        List<(int Port, string Service)> detectedServices,
        ScanRun run,
        CancellationToken ct)
    {
        var serviceGroups = detectedServices
            .GroupBy(service => service.Service, StringComparer.Ordinal)
            .ToList();
        var totalTests = serviceGroups.Sum(group =>
            group.Sum(svc => DefaultCredentialPresets.CredentialsByService.GetValueOrDefault(svc.Service)?.Count ?? 0));
        var completedTests = 0;
        var collectedResults = new List<CredTestResultDto>();
        var sync = new object();

        // Set once every port has been worked through, never when the scan was stopped or failed. A
        // snapshot summary built before that is an interim one: no default found so far is not a
        // verdict, so it never reads as secured.
        var scanEnded = 0;

        IProgress<ScanProgressUpdate> progress = new Progress<ScanProgressUpdate>(update =>
        {
            if (run.IsCompleted)
            {
                return;
            }

            ShowProgress = true;
            ProgressIsIndeterminate = update.IsIndeterminate;
            ShowProgressStatus(update.Status);
            ProgressValue = update.Total > 0
                ? (int)(update.Completed * 100.0 / update.Total)
                : 0;

            if (update.ResultsSnapshot is not null)
            {
                ScanResults = update.ResultsSnapshot;
                ShowSummary(scanFinished: Volatile.Read(ref scanEnded) != 0);
            }
        });

        using var serviceSemaphore = new SemaphoreSlim(DefaultCredentialEngine.MaxConcurrentServices);
        var serviceTasks = serviceGroups.Select(async group =>
        {
            await serviceSemaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                foreach (var (port, service) in group)
                {
                    ct.ThrowIfCancellationRequested();
                    var credentials = DefaultCredentialPresets.CredentialsByService.GetValueOrDefault(service);
                    if (credentials is null)
                    {
                        continue;
                    }

                    for (var index = 0; index < credentials.Count; index++)
                    {
                        ct.ThrowIfCancellationRequested();

                        var (user, pass) = credentials[index];
                        var statusText = new LocalizedText(
                            () => string.Format(Lk("ToolDefCredTesting"), service, user, pass));
                        progress.Report(new ScanProgressUpdate
                        {
                            Status = statusText,
                            IsIndeterminate = false,
                            Completed = completedTests,
                            Total = totalTests,
                        });

                        var result = await scanner.TestCredentialAsync(host, port, service, user, pass, ct)
                            .ConfigureAwait(false);

                        // The snapshot, the counter and the report share one lock: two services
                        // finishing together would otherwise report their snapshots out of the
                        // order they were taken, and the older one would be shown last.
                        lock (sync)
                        {
                            collectedResults.Add(result);
                            IReadOnlyList<CredTestResultDto> snapshot = OrderResults(collectedResults);

                            var finished = Interlocked.Increment(ref completedTests);
                            if (result.HostKeyRefused || result.ConnectionFailed)
                            {
                                // The host key was not accepted, or the service could not be reached
                                // before any credential was sent: the remaining credentials of this
                                // port would fail the same way, so none is tried and the progress
                                // counts them as done.
                                finished = Interlocked.Add(ref completedTests, credentials.Count - index - 1);
                            }

                            progress.Report(new ScanProgressUpdate
                            {
                                Status = statusText,
                                IsIndeterminate = false,
                                Completed = finished,
                                Total = totalTests,
                                ResultsSnapshot = snapshot,
                            });
                        }

                        if (result.HostKeyRefused || result.ConnectionFailed)
                        {
                            break;
                        }

                        await _delayProvider(ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                serviceSemaphore.Release();
            }
        });

        await Task.WhenAll(serviceTasks).ConfigureAwait(false);
        Volatile.Write(ref scanEnded, 1);

        lock (sync)
        {
            return OrderResults(collectedResults);
        }
    }

    private static IReadOnlyList<CredTestResultDto> OrderResults(List<CredTestResultDto> results)
        => [.. results
            .OrderBy(item => item.Port)
            .ThenBy(item => item.Service, StringComparer.Ordinal)
            .ThenBy(item => item.Username, StringComparer.Ordinal)];

    private void ResetState()
    {
        ShowError = false;
        ErrorMessage = string.Empty;
        ShowProgress = false;
        ProgressIsIndeterminate = false;
        ProgressValue = 0;
        ProgressStatus = string.Empty;
        ShowResults = false;
        _error = null;
        _progressText = null;
        _summary = null;
        SummaryText = string.Empty;
        ScanResults = [];
        ShowEmptyState = false;
    }

    private void SetError(Func<string> message)
    {
        ResetState();
        _error = new LocalizedText(message);
        ErrorMessage = _error.Value;
        ShowError = true;
    }

    private void ShowProgressStatus(LocalizedText status)
    {
        _progressText = status;
        ProgressStatus = status.Value;
    }

    /// <summary>
    /// Shows the summary of the results as they are now. The recipe keeps them together with
    /// whether the scan had finished: a later wording of a stopped scan still says it stopped.
    /// </summary>
    private void ShowSummary(bool scanFinished)
    {
        IReadOnlyList<CredTestResultDto> results = ScanResults;
        _summary = new LocalizedText(() => DefaultCredentialEngine.BuildSummaryText(
            results,
            CreateLocalize(),
            _localizer,
            scanFinished));
        SummaryText = _summary.Value;
    }

    /// <summary>The locale key of the message for a scan that failed.</summary>
    internal const string ScanFailedKey = "ToolDefCredScanFailed";

    /// <summary>The locale key of the message for a scan that ran out of time.</summary>
    internal const string ScanTimedOutKey = "ToolDefCredScanTimedOut";

    /// <summary>The locale key of the message for a scan whose gateway failed.</summary>
    internal const string ScanGatewayFailedKey = "ToolTunnelFailed";

    /// <summary>
    /// The message of a scan that failed outside the checks: a fixed localized sentence chosen by
    /// the kind of exception, with its type name, never its message.
    /// </summary>
    internal static string ScanFailureMessage(Exception ex, bool throughGateway, Func<string, string> localize)
        => ScanFailureRecipe(ex, throughGateway, localize)();

    /// <summary>
    /// <see cref="ScanFailureMessage"/> as a recipe. It keeps the kind of the exception and not
    /// the exception.
    /// </summary>
    private static Func<string> ScanFailureRecipe(Exception ex, bool throughGateway, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(localize);

        string typeName = ex.GetType().Name;
        if (throughGateway)
        {
            // Through a gateway, any failure (a connect timeout included) is the gateway's.
            return () => string.Format(
                System.Globalization.CultureInfo.CurrentCulture, localize(ScanGatewayFailedKey), typeName);
        }

        bool timedOut = ex is Renci.SshNet.Common.SshOperationTimeoutException or TimeoutException;
        return () => timedOut
            ? localize(ScanTimedOutKey)
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, localize(ScanFailedKey), typeName);
    }

    private string Lk(string key) => _localizer?[key] ?? key;

    private Func<string, string> CreateLocalize()
        => key => _localizer?[key] ?? key;
}
