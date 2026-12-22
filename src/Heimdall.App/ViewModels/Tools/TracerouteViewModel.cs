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

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Network;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// ViewModel for the TCP traceroute tool.
/// </summary>
public sealed partial class TracerouteViewModel : ObservableObject, IDisposable
{
    private readonly ITracerouteService _service;
    private CancellationTokenSource? _cts;
    private LocalizationManager? _localizer;
    private bool _gatewayConfigured;
    private LocalizedText? _statusRecipe;
    private LocalizedText? _errorRecipe;

    [ObservableProperty] private bool _isTracing;
    [ObservableProperty] private string _errorText = string.Empty;
    [ObservableProperty] private bool _showError;
    [ObservableProperty] private int _currentHop;
    [ObservableProperty] private int _maxHops;
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private bool _sessionCompleted;
    [ObservableProperty] private string _statusText = string.Empty;

    public TracerouteViewModel(ITracerouteService? service = null)
    {
        _service = service ?? new TracerouteService();
    }

    public ObservableCollection<TraceHopResult> Hops { get; } = [];

    public void Initialize(LocalizationManager? localizer)
    {
        _localizer = localizer;
    }

    public void SetGateway(SshGatewayDto? gateway)
    {
        _gatewayConfigured = gateway is not null;
        _service.SetGateway(gateway);
    }

    public (TraceInputs? Inputs, string? ErrorKey) ValidateInputs(string? hostText, string? maxHopsText)
    {
        return TracerouteEngine.ValidateInputs(hostText, maxHopsText);
    }

    [RelayCommand]
    public async Task TraceAsync(TraceInputs inputs)
    {
        if (IsTracing)
        {
            return;
        }

        Hops.Clear();
        CurrentHop = 0;
        MaxHops = inputs.MaxHops;
        ShowError = false;
        ErrorText = string.Empty;
        SetStatus(() => Lk("ToolTraceResolving"));
        SessionCompleted = false;
        ProgressIndeterminate = false;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsTracing = true;

        var onHop = new Progress<TraceHopResult>(hop =>
        {
            Hops.Add(hop);
        });

        var onProgress = new Progress<(int Current, int Total)>(progress =>
        {
            CurrentHop = progress.Current;
            MaxHops = progress.Total;
            ProgressIndeterminate = progress.Current == 0;
            SetStatus(() => progress.Current > 0
                ? string.Format(Lk("ToolTraceHopProgress"), progress.Current, progress.Total)
                : Lk("ToolTraceResolving"));
        });

        var onHostname = new Progress<HopHostnameUpdate>(update =>
        {
            if (update.HopIndex >= 0 &&
                update.HopIndex < Hops.Count &&
                string.Equals(Hops[update.HopIndex].Address, update.Address, StringComparison.Ordinal))
            {
                Hops[update.HopIndex] = Hops[update.HopIndex] with { Hostname = update.Hostname };
            }
        });

        try
        {
            var completed = await _service.TraceAsync(inputs, onHop, onProgress, onHostname, ct);
            if (completed)
            {
                SessionCompleted = true;
                ProgressIndeterminate = false;
                int hops = Hops.Count;
                SetStatus(() => DescribeComplete(_localizer, hops));
            }
            else if (!ct.IsCancellationRequested)
            {
                SetError(() => Lk("ToolTraceGatewayNoRoute"));
            }
        }
        catch (OperationCanceledException)
        {
            // User-initiated stop.
        }
        catch (Exception ex)
        {
            string key = _gatewayConfigured ? "ToolTunnelFailed" : "ToolTraceErrorResolve";
            string reason = ex.Message;
            SetError(() => FormatMessage(key, reason));
        }
        finally
        {
            ProgressIndeterminate = false;
            IsTracing = false;
        }
    }

    [RelayCommand]
    public void Stop()
    {
        _cts?.Cancel();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>
    /// Writes the status and the error again in the current language. The hops and the trace
    /// itself are left as they are.
    /// </summary>
    public void RefreshLocalizedTexts()
    {
        if (_statusRecipe is { } status)
        {
            StatusText = status.Value;
            _statusRecipe = status;
        }

        if (_errorRecipe is { } error)
        {
            ErrorText = error.Value;
            _errorRecipe = error;
        }
    }

    // A text written from outside, a route notice for one, has no recipe: it must not be replaced
    // by an older one at the next language change.
    partial void OnStatusTextChanged(string value) => _statusRecipe = null;

    partial void OnErrorTextChanged(string value) => _errorRecipe = null;

    private void SetStatus(Func<string> render)
    {
        var status = new LocalizedText(render);
        StatusText = status.Value;
        _statusRecipe = status;
    }

    // Text first: the view copies it when ShowError changes and ignores later changes. A route
    // notice may already be shown, so ShowError is lowered first: the failure is then a new one,
    // shown and announced when it happens.
    private void SetError(Func<string> render)
    {
        var error = new LocalizedText(render);
        ShowError = false;
        ErrorText = error.Value;
        _errorRecipe = error;
        ShowError = true;
    }

    private string Lk(string key) => _localizer?[key] ?? key;

    /// <summary>The completion line of a trace, worded by its hop count.</summary>
    internal static string DescribeComplete(LocalizationManager? localizer, int hops)
        => localizer?.FormatCount(hops, "ToolTraceCompleteOne", "ToolTraceComplete", hops) ?? "ToolTraceComplete";

    private string FormatMessage(string key, params object[] args)
    {
        var template = Lk(key);
        return template.Contains("{0}", StringComparison.Ordinal)
            ? string.Format(template, args)
            : $"{template}: {string.Join(" ", args)}";
    }
}
