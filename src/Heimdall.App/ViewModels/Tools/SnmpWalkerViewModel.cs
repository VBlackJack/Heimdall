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

using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Network;
using Heimdall.Core.Security;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// ViewModel for the SNMP walker tool.
/// </summary>
public sealed partial class SnmpWalkerViewModel : ObservableObject, IDisposable
{
    /// <summary>The exit status a shell gives for a command it does not have.</summary>
    private const int ShellCommandNotFoundStatus = 127;

    private readonly ISnmpWalkerService _service;
    private readonly List<SnmpEntry> _entries = [];
    private readonly List<CommunityResult> _communityResults = [];
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private LocalizationManager? _localizer;
    private bool _hasGateway;
    private LocalizedText? _statusRecipe;
    private LocalizedText? _errorRecipe;
    private LocalizedText? _communityOutcomeRecipe;

    [ObservableProperty] private bool _isWalking;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _showError;
    [ObservableProperty] private string _errorText = string.Empty;
    [ObservableProperty] private bool _showResults;
    [ObservableProperty] private string _communityOutcomeText = string.Empty;

    public SnmpWalkerViewModel(ISnmpWalkerService? service = null)
    {
        _service = service ?? new SnmpWalkerService();
    }

    public void Initialize(LocalizationManager? localizer)
    {
        _localizer = localizer;
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _hasGateway = gateway is not null;
        _service.SetGateway(gateway);
    }

    public async Task WalkAsync(string host, string community, string startOid)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            lock (_lock)
            {
                _entries.Clear();
            }

            SetError(() => Lk("ToolValidationHostRequired"));
            return;
        }

        host = host.Trim();

        if (string.IsNullOrWhiteSpace(community))
        {
            community = NetworkToolPresets.SnmpDefaultCommunity;
        }

        startOid = string.IsNullOrWhiteSpace(startOid)
            ? NetworkToolPresets.SnmpDefaultOid
            : startOid.Trim();

        // A value starting with "-" would be read as an option by the remote snmpwalk command.
        // The direct walk only understands numeric OIDs, so a symbolic one needs a gateway.
        var invalidKey = !InputValidator.IsValidDiagnosticHost(host)
            ? "ErrorInvalidHost"
            : !InputValidator.Validate(startOid, InputValidator.SnmpOidPatternName)
                || (!_hasGateway && !InputValidator.Validate(startOid, InputValidator.SnmpNumericOidPatternName))
                ? "ErrorInvalidSnmpOid"
                : null;
        if (invalidKey is not null)
        {
            lock (_lock)
            {
                _entries.Clear();
            }

            SetError(() => Lk(invalidKey));
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        lock (_lock)
        {
            _entries.Clear();
        }

        SetCommunityOutcome(null);
        IsWalking = true;
        ShowResults = true;
        ShowError = false;
        ErrorText = string.Empty;
        StatusText = string.Empty;

        try
        {
            var progress = new Progress<SnmpWalkProgress>(update => SetProgressStatus(update.EntryCount));
            Action<SnmpWalkProgress> report = ((IProgress<SnmpWalkProgress>)progress).Report;

            var results = _hasGateway
                ? await _service.WalkViaTunnelAsync(host, community, startOid, report, _cts.Token)
                : await _service.WalkDirectAsync(host, community, startOid, SnmpCodec.DefaultTimeoutMs, report, _cts.Token);

            lock (_lock)
            {
                _entries.Clear();
                _entries.AddRange(results);
            }

            SetProgressStatus(_entries.Count);
        }
        catch (SnmpWalkTimeoutException timeout)
        {
            // Keep what the agent returned before it went quiet, and say that it did.
            lock (_lock)
            {
                _entries.Clear();
                _entries.AddRange(timeout.Entries);
            }

            int received = timeout.Entries.Count;
            if (received == 0)
            {
                SetError(() => DescribeTimeout(_localizer, received));
            }
            else
            {
                var timeoutText = new LocalizedText(() => DescribeTimeout(_localizer, received));
                ShowError = true;
                SetErrorText(timeoutText);
                SetStatus(timeoutText);
            }
        }
        catch (SnmpWalkFailedException failure)
        {
            lock (_lock)
            {
                _entries.Clear();
                _entries.AddRange(failure.Entries);
            }

            ShowWalkFailure(failure);
        }
        catch (OperationCanceledException)
        {
            SetProgressStatus(GetEntries().Count);
        }
        catch (Exception ex)
        {
            if (GetEntries().Count == 0)
            {
                string reason = ex.Message;
                SetError(() => string.Format(Lk("ToolSnmpErrorConnection"), reason));
            }
            else
            {
                SetProgressStatus(GetEntries().Count);
            }
        }
        finally
        {
            IsWalking = false;
        }
    }

    public async Task TestCommunitiesAsync(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            lock (_lock)
            {
                _communityResults.Clear();
            }

            SetError(() => Lk("ToolValidationHostRequired"));
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        lock (_lock)
        {
            _communityResults.Clear();
        }

        ShowError = false;
        ErrorText = string.Empty;
        SetCommunityOutcome(null);
        IsWalking = true;

        try
        {
            var results = await _service.TestCommunitiesAsync(host, CreateLocalize(), _cts.Token);
            lock (_lock)
            {
                _communityResults.Clear();
                // Only accepted communities are returned, and the run may have seen a language
                // change since the service worded the first of them.
                _communityResults.AddRange(results.Select(
                    result => result with { Status = Lk("ToolSnmpCommunityAccepted") }));
            }

            SetCommunityOutcome(results.Count == 0 ? "ToolSnmpCommunityNoAnswer" : "ToolSnmpCommunityFound");
        }
        catch (SnmpCommunityNotTestedException notTested)
        {
            if (notTested.InnerException is { } cause)
            {
                Core.Logging.FileLogger.Warn(
                    $"SNMP community test not run: {cause.GetType().Name} 0x{cause.HResult:X8}");
                string reason = cause.Message;
                ShowCommunityOutcome(() => string.Format(Lk("ToolSnmpCommunityNotTestedReason"), reason));
            }
            else
            {
                SetCommunityOutcome("ToolSnmpCommunityNotTested");
            }
        }
        catch (OperationCanceledException)
        {
            // User cancelled.
        }
        catch (HostResolutionException)
        {
            SetError(() => Lk("ErrorInvalidHost"));
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SNMP community test failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string reason = ex.Message;
            SetError(() => string.Format(Lk("ToolSnmpErrorConnection"), reason));
        }
        finally
        {
            IsWalking = false;
        }
    }

    public void CancelWalk()
    {
        _cts?.Cancel();
    }

    public IReadOnlyList<SnmpEntry> GetEntries()
    {
        lock (_lock)
        {
            return [.. _entries];
        }
    }

    public IReadOnlyList<CommunityResult> GetCommunityResults()
    {
        lock (_lock)
        {
            return [.. _communityResults];
        }
    }

    public string BuildCsvExport()
    {
        return SnmpCodec.BuildCsvExport(GetEntries(), CreateLocalize());
    }

    public string BuildClipboardText()
    {
        var entries = GetEntries();
        if (entries.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.AppendLine($"{Lk("ToolSnmpColOid"),-40}{Lk("ToolSnmpColName"),-24}{Lk("ToolSnmpColType"),-16}{Lk("ToolSnmpColValue")}");
        builder.AppendLine(new string('-', 90));
        foreach (var entry in entries)
        {
            builder.AppendLine($"{entry.Oid,-40}{entry.Name,-24}{entry.Type,-16}{entry.Value}");
        }

        return builder.ToString();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>
    /// Writes the status and the error again in the current language. The entries, the community
    /// results and the run itself are left as they are.
    /// </summary>
    public void RefreshLocalizedTexts()
    {
        if (_statusRecipe is { } status)
        {
            SetStatus(status);
        }

        if (_errorRecipe is { } error)
        {
            SetErrorText(error);
        }

        if (_communityOutcomeRecipe is { } outcome)
        {
            CommunityOutcomeText = outcome.Value;
        }
    }

    private void SetCommunityOutcome(string? key)
        => ShowCommunityOutcome(key is null ? null : () => Lk(key));

    private void ShowCommunityOutcome(Func<string>? render)
    {
        _communityOutcomeRecipe = render is null ? null : new LocalizedText(render);
        CommunityOutcomeText = _communityOutcomeRecipe?.Value ?? string.Empty;
    }

    // A text written from outside, a route notice for one, has no recipe: it must not be replaced
    // by an older one at the next language change.
    partial void OnStatusTextChanged(string value) => _statusRecipe = null;

    partial void OnErrorTextChanged(string value) => _errorRecipe = null;

    private void SetStatus(LocalizedText status)
    {
        StatusText = status.Value;
        _statusRecipe = status;
    }

    private void SetErrorText(LocalizedText error)
    {
        ErrorText = error.Value;
        _errorRecipe = error;
    }

    // A walk that failed with rows keeps them and says it is not complete.
    private void ShowWalkFailure(SnmpWalkFailedException failure)
    {
        string Reason() => failure.ExitStatus == ShellCommandNotFoundStatus
            ? Lk("ToolSnmpErrorNoSnmpwalk")
            : failure.Detail.Length > 0
                ? failure.Detail
                : string.Format(Lk("ToolSnmpErrorExitStatus"), failure.ExitStatus);

        if (failure.Entries.Count == 0)
        {
            SetError(() => string.Format(Lk("ToolSnmpErrorConnection"), Reason()));
            return;
        }

        var text = new LocalizedText(() => string.Format(Lk("ToolSnmpErrorIncomplete"), Reason()));
        ShowError = true;
        SetErrorText(text);
        SetStatus(text);
    }

    private void SetProgressStatus(int count)
        => SetStatus(new LocalizedText(() => DescribeProgress(_localizer, count)));

    private void SetError(Func<string> render)
    {
        var message = new LocalizedText(render);
        ShowResults = false;
        ShowError = true;
        SetErrorText(message);
        SetStatus(message);
    }

    private string Lk(string key) => _localizer?[key] ?? key;

    /// <summary>The walk status line, worded by the number of OIDs retrieved.</summary>
    internal static string DescribeProgress(LocalizationManager? localizer, int count)
        => localizer?.FormatCount(count, "ToolSnmpProgressOne", "ToolSnmpProgress", count) ?? "ToolSnmpProgress";

    /// <summary>The timeout message, worded by the number of OIDs retrieved before the silence.</summary>
    internal static string DescribeTimeout(LocalizationManager? localizer, int count)
        => localizer?.FormatCount(count, "ToolSnmpErrorTimeoutOne", "ToolSnmpErrorTimeout", count)
            ?? "ToolSnmpErrorTimeout";

    private Func<string, string> CreateLocalize() => key => _localizer?[key] ?? key;
}
