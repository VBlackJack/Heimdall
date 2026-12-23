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

using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Network;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// TCP traceroute tool view. Keeps only WPF wiring and visual state.
/// </summary>
public partial class TcpTracerouteView : UserControl, IToolView
{
    private LocalizationManager? _localizer;
    private bool _disposed;
    private GatewayRouteSelector? _routeSelector;
    private SshGatewayDto? _selectedGateway;
    private Action<bool>? _setBusy;
    private readonly ToolAsyncStateController _viewState;
    private readonly TracerouteViewModel _vm;
    private LocalizedText? _shownStatus;
    private LocalizedText? _shownError;
    private bool _relocalizing;

    public TcpTracerouteView()
    {
        _vm = new TracerouteViewModel();
        InitializeComponent();

        _viewState = new ToolAsyncStateController(
            null,
            null,
            TxtError,
            EmptyStatePanel,
            ResultsPanel,
            null);

        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.Hops.CollectionChanged += OnHopsCollectionChanged;
        ResultsGrid.ItemsSource = _vm.Hops;
        TxtHost.KeyDown += OnHostKeyDown;
    }

    /// <summary>
    /// Initializes the tool with optional context and localizer.
    /// </summary>
    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _localizer = localizer;
        if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;
        _setBusy = context?.SetBusyAction;
        _vm.Initialize(localizer);
        ApplyLocalization();

        TxtHost.Clear();
        TxtMaxHops.Text = TracerouteEngine.DefaultMaxHops.ToString(CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(context?.TargetHost))
        {
            TxtHost.Text = context.TargetHost.Trim();
        }

        _routeSelector?.Dispose();
        _routeSelector = new GatewayRouteSelector(CmbRouteVia, context, L, OnGatewaySelected, ReportRouteStatus);
        _vm.SetGateway(_selectedGateway);

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            TxtHost.Focus();
            TxtHost.SelectAll();
        });
    }

    private void ApplyLocalization()
    {
        HeaderTitle.Text = L("ToolTraceTitle");
        ApplyTraceButtonText();
        BtnCopy.Content = L("ToolTraceBtnCopy");
        LblMaxHops.Text = L("ToolTraceMaxHops");

        ColHop.Header = L("ToolTraceColHop");
        ColAddress.Header = L("ToolTraceColAddress");
        ColHostname.Header = L("ToolTraceColHostname");
        ColLatency.Header = L("ToolTraceColLatency");
        ColStatus.Header = L("ToolTraceColStatus");

        System.Windows.Automation.AutomationProperties.SetName(BtnCopy, L("ToolTraceBtnCopy"));
        System.Windows.Automation.AutomationProperties.SetName(TxtHost, L("ToolTraceHostLabel"));
        System.Windows.Automation.AutomationProperties.SetName(TxtMaxHops, L("ToolTraceMaxHops"));

        BtnCopy.ToolTip = L("ToolBtnCopyToClipboard");

        LblHost.Text = L("ToolTraceHostLabel");
        LblRouteVia.Text = L("ToolTunnelRouteVia");
        System.Windows.Automation.AutomationProperties.SetName(CmbRouteVia, L("ToolTunnelRouteVia"));

        BtnHelp.ToolTip = L("ToolHelpTooltip");
        System.Windows.Automation.AutomationProperties.SetName(BtnHelp, L("ToolHelpTooltip"));
        System.Windows.Automation.AutomationProperties.SetName(BtnCloseHelp, L("BtnClose"));
        System.Windows.Automation.AutomationProperties.SetName(TraceProgress, L("ToolTraceA11yProgress"));
        System.Windows.Automation.AutomationProperties.SetName(ResultsGrid, L("ToolTraceTitle"));

        TxtEmptyState.Text = L("ToolTraceEmptyState");
        TxtHost.Tag = L("ToolWatermarkHostnameOrIp");
    }

    private void ApplyTraceButtonText()
    {
        string label = L(_vm.IsTracing ? "ToolTraceBtnStop" : "ToolTraceBtnTrace");
        BtnTrace.Content = label;
        System.Windows.Automation.AutomationProperties.SetName(BtnTrace, label);
    }

    private void OnLocaleChanged(string _)
    {
        if (_disposed) return;

        ApplyLocalization();

        // The view model raises property changes, which this view would answer by showing, and
        // announcing, the error again.
        _relocalizing = true;
        try
        {
            _vm.RefreshLocalizedTexts();
        }
        finally
        {
            _relocalizing = false;
        }

        if (_vm.IsTracing)
        {
            TxtProgressStatus.Text = _vm.StatusText;
        }

        if (_shownStatus is not null)
        {
            TxtStatus.Text = _shownStatus.Value;
        }

        if (_shownError is not null)
        {
            _viewState.RewriteError(_shownError.Value);
        }

        _routeSelector?.Relocalize();

        if (HelpPanel.Visibility == Visibility.Visible)
        {
            TxtHelpContent.Text = L("ToolHelpTCPTRACE").Replace("\\n", "\n", StringComparison.Ordinal);
        }
    }

    private void OnGatewaySelected(SshGatewayDto? gateway)
    {
        _selectedGateway = gateway;
        _vm.SetGateway(gateway);
    }

    private void OnHostKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ToggleTrace();
            e.Handled = true;
        }
    }

    private void OnTraceClick(object sender, RoutedEventArgs e)
    {
        ToggleTrace();
    }

    private void ToggleTrace()
    {
        if (_vm.IsTracing)
        {
            StopTrace();
        }
        else
        {
            _ = StartTraceAsync();
        }
    }

    private async Task StartTraceAsync()
    {
        var (inputs, errorKey) = _vm.ValidateInputs(TxtHost.Text, TxtMaxHops.Text);
        _viewState.Reset();
        SetStatus(null);

        if (errorKey is not null)
        {
            ShowTraceError(() => L(errorKey));
            return;
        }

        TxtMaxHops.Text = inputs!.MaxHops.ToString(CultureInfo.InvariantCulture);
        _setBusy?.Invoke(true);
        // Written before the view model reports the run, so not through ApplyTraceButtonText.
        string stopLabel = L("ToolTraceBtnStop");
        BtnTrace.Content = stopLabel;
        BtnTrace.Foreground = (Brush)FindResource("ErrorTextBrush");
        BtnTrace.Style = (Style)FindResource("SecondaryButtonStyle");
        System.Windows.Automation.AutomationProperties.SetName(BtnTrace, stopLabel);
        TxtHost.IsReadOnly = true;
        TxtMaxHops.IsReadOnly = true;
        CmbRouteVia.IsEnabled = false;
        _viewState.ShowResults();
        TraceProgress.Maximum = inputs.MaxHops;
        TraceProgress.Value = 0;
        TraceProgress.IsIndeterminate = false;
        TxtProgressStatus.Text = L("ToolTraceResolving");
        ProgressPanel.Visibility = Visibility.Visible;

        try
        {
            await _vm.TraceAsync(inputs);
        }
        finally
        {
            ReleaseTraceUi();
        }
    }

    private void ReleaseTraceUi()
    {
        _setBusy?.Invoke(false);
        ApplyTraceButtonText();
        BtnTrace.ClearValue(Button.ForegroundProperty);
        BtnTrace.Style = (Style)FindResource("PrimaryButtonStyle");
        TxtHost.IsReadOnly = false;
        TxtMaxHops.IsReadOnly = false;
        CmbRouteVia.IsEnabled = true;
        ProgressPanel.Visibility = Visibility.Collapsed;

        if (_vm.Hops.Count == 0 && TxtError.Visibility != Visibility.Visible)
        {
            _viewState.Reset();
        }
    }

    private void StopTrace()
    {
        _vm.Stop();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_relocalizing)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(TracerouteViewModel.CurrentHop):
            case nameof(TracerouteViewModel.MaxHops):
                TraceProgress.Value = _vm.CurrentHop;
                TraceProgress.Maximum = _vm.MaxHops;
                break;

            case nameof(TracerouteViewModel.ProgressIndeterminate):
                TraceProgress.IsIndeterminate = _vm.ProgressIndeterminate;
                break;

            case nameof(TracerouteViewModel.StatusText):
                TxtProgressStatus.Text = _vm.StatusText;
                TxtStatus.Text = _vm.StatusText;
                _shownStatus = new LocalizedText(() => _vm.StatusText);
                break;

            case nameof(TracerouteViewModel.SessionCompleted) when _vm.SessionCompleted:
                int hops = _vm.Hops.Count;
                SetStatus(() => TracerouteViewModel.DescribeComplete(_localizer, hops));
                break;

            case nameof(TracerouteViewModel.ShowError) when _vm.ShowError:
                ShowTraceError(() => _vm.ErrorText, keepResultsVisible: _vm.Hops.Count > 0);
                break;
        }
    }

    private void OnHopsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_vm.Hops.Count > 0)
        {
            _viewState.ShowResults();
        }
    }

    // Keeps how the status was worded, so that a language change can word it again.
    private void SetStatus(Func<string>? render, string brushResourceKey = "TextSecondaryBrush")
    {
        _shownStatus = render is null ? null : new LocalizedText(render);
        TxtStatus.Text = _shownStatus?.Value ?? string.Empty;
        TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, brushResourceKey);
    }

    private void ShowTraceError(Func<string> render, bool keepResultsVisible = false)
    {
        _shownError = new LocalizedText(render);
        _viewState.ShowError(
            _shownError.Value,
            showEmptyState: !keepResultsVisible,
            keepResultsVisible: keepResultsVisible);
        SetStatus(render, "ErrorTextBrush");
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Hops.Count == 0)
        {
            return;
        }

        try
        {
            var text = TracerouteEngine.BuildClipboardText([.. _vm.Hops], CreateLocalize());
            Clipboard.SetText(text);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Traceroute clipboard copy failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string reason = ex.Message;
            _shownError = new LocalizedText(() => string.Format(L("StatusClipboardCopyFailed"), reason));
            _viewState.ShowError(
                _shownError.Value,
                showEmptyState: false,
                keepResultsVisible: true);
        }
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }

        TxtHelpContent.Text = L("ToolHelpTCPTRACE").Replace("\\n", "\n", StringComparison.Ordinal);
        HelpPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseHelpClick(object sender, RoutedEventArgs e)
    {
        HelpPanel.Visibility = Visibility.Collapsed;
    }

    private Func<string, string> CreateLocalize() => key => _localizer?[key] ?? key;

    private string L(string key) => _localizer?[key] ?? key;

    public bool CanClose() => !_vm.IsTracing;

    private void ReportRouteStatus(string message)
    {
        // Through the ViewModel, which is what the view's own refresh reads back.
        _vm.ShowError = false;
        _vm.ErrorText = message;
        _vm.ShowError = true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _routeSelector?.Dispose();
        TxtHost.KeyDown -= OnHostKeyDown;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Hops.CollectionChanged -= OnHopsCollectionChanged;
        _vm.Dispose();
        GC.SuppressFinalize(this);
    }
}
