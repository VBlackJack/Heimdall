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

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// SMB Enumerator WPF surface. Business logic lives in the engine, service, and VM.
/// </summary>
public partial class SmbEnumeratorView : UserControl, IToolView
{
    private readonly SmbEnumeratorViewModel _vm;
    private LocalizationManager? _localizer;
    private Action<bool>? _setBusy;
    private GatewayRouteSelector? _routeSelector;
    private readonly ToolAsyncStateController _viewState;
    private bool _disposed;
    private LocalizedText? _viewError;

    public SmbEnumeratorView()
    {
        _vm = new SmbEnumeratorViewModel(new SmbEnumerationService());
        InitializeComponent();
        DataContext = _vm;

        _viewState = new ToolAsyncStateController(
            isBusy => _setBusy?.Invoke(isBusy),
            LoadingBar,
            TxtError,
            EmptyStatePanel,
            ResultsPanel,
            TxtStatus,
            TxtHost,
            CmbRouteVia);

        TxtHost.KeyDown += OnHostKeyDown;
        _vm.PropertyChanged += OnVmPropertyChanged;
        RefreshUiFromVm();
    }

    /// <summary>
    /// Initializes the tool with optional context and localizer.
    /// </summary>
    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _localizer = localizer;
        _setBusy = context?.SetBusyAction;

        // The view model subscribes first, so its texts are already rewritten when the view reads them.
        _vm.UpdateLocalizer(localizer);
        if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;
        ApplyLocalization();

        _vm.HostInput = string.Empty;
        if (!string.IsNullOrWhiteSpace(context?.TargetHost))
        {
            _vm.HostInput = context.TargetHost!;
        }

        _routeSelector?.Dispose();
        _routeSelector = new GatewayRouteSelector(CmbRouteVia, context, L, OnGatewaySelected, ReportRouteStatus);
        RefreshUiFromVm();

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            TxtHost.Focus();
            TxtHost.SelectAll();
        });
    }

    private void ApplyLocalization()
    {
        HeaderTitle.Text = L("ToolSmbTitle");
        LblHost.Text = L("ToolSmbHostLabel");
        BtnCopy.Content = L("ToolSmbBtnCopy");
        BtnCopy.ToolTip = L("ToolBtnCopyToClipboard");
        TxtCardIdentity.Text = L("ToolSmbCardIdentity");
        TxtCardProtocol.Text = L("ToolSmbCardProtocol");
        TxtCardFindings.Text = L("ToolSmbFindings");
        LblComputerName.Text = L("ToolSmbComputerName");
        LblDomain.Text = L("ToolSmbDomain");
        LblDnsName.Text = L("ToolSmbDnsName");
        LblDnsDomain.Text = L("ToolSmbDnsDomain");
        LblForest.Text = L("ToolSmbForest");
        LblOsBuild.Text = L("ToolSmbOsBuild");
        LblMac.Text = L("ToolSmbMac");
        LblDialect.Text = L("ToolSmbDialect");
        LblSigning.Text = L("ToolSmbSigning");
        LblServerGuid.Text = L("ToolSmbServerGuid");
        LblSystemTime.Text = L("ToolSmbSystemTime");
        LblBootTime.Text = L("ToolSmbBootTime");
        LblRouteVia.Text = L("ToolTunnelRouteVia");
        TxtHost.Tag = L("ToolWatermarkHostnameOrIp");
        TxtEmptyState.Text = L("ToolSmbEmptyState");

        AutomationProperties.SetName(TxtHost, L("ToolSmbHostLabel"));
        AutomationProperties.SetName(BtnCopy, L("ToolSmbBtnCopy"));
        AutomationProperties.SetName(CmbRouteVia, L("ToolTunnelRouteVia"));
        AutomationProperties.SetName(BtnHelp, L("ToolHelpTooltip"));
        AutomationProperties.SetName(BtnCloseHelp, L("BtnClose"));
        AutomationProperties.SetName(LoadingBar, L("ToolSmbA11yLoading"));
        AutomationProperties.SetName(ValComputerName, L("ToolSmbComputerName"));
        AutomationProperties.SetName(ValDomain, L("ToolSmbDomain"));
        AutomationProperties.SetName(ValDnsName, L("ToolSmbDnsName"));
        AutomationProperties.SetName(ValDnsDomain, L("ToolSmbDnsDomain"));
        AutomationProperties.SetName(ValForest, L("ToolSmbForest"));
        AutomationProperties.SetName(ValOsBuild, L("ToolSmbOsBuild"));
        AutomationProperties.SetName(ValMac, L("ToolSmbMac"));
        AutomationProperties.SetName(ValDialect, L("ToolSmbDialect"));
        AutomationProperties.SetName(ValSigning, L("ToolSmbSigning"));
        AutomationProperties.SetName(ValServerGuid, L("ToolSmbServerGuid"));
        AutomationProperties.SetName(ValSystemTime, L("ToolSmbSystemTime"));
        AutomationProperties.SetName(ValBootTime, L("ToolSmbBootTime"));
        BtnHelp.ToolTip = L("ToolHelpTooltip");

        ApplyBusyButtonState();
    }

    private void OnLocaleChanged(string _)
    {
        if (_disposed) return;

        ApplyLocalization();
        _viewState.RewriteError(_viewError?.Value ?? _vm.ErrorMessage);
        _routeSelector?.Relocalize();

        if (HelpPanel.Visibility == Visibility.Visible)
        {
            TxtHelpContent.Text = L("ToolHelpSMBENUM").Replace("\\n", "\n", StringComparison.Ordinal);
        }
    }

    private void OnGatewaySelected(SshGatewayDto? gateway)
    {
        _vm.SetGateway(gateway);
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }

        TxtHelpContent.Text = L("ToolHelpSMBENUM").Replace("\\n", "\n", StringComparison.Ordinal);
        HelpPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseHelpClick(object sender, RoutedEventArgs e)
    {
        HelpPanel.Visibility = Visibility.Collapsed;
    }

    private void OnHostKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ToggleEnumeration();
            e.Handled = true;
        }
    }

    private void OnEnumerateClick(object sender, RoutedEventArgs e)
    {
        ToggleEnumeration();
    }

    private void ToggleEnumeration()
    {
        if (_vm.IsBusy)
        {
            if (_vm.CancelCommand.CanExecute(null))
            {
                _vm.CancelCommand.Execute(null);
            }

            return;
        }

        if (_vm.EnumerateCommand.CanExecute(null))
        {
            _vm.EnumerateCommand.Execute(null);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm.IsRelocalizing)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(SmbEnumeratorViewModel.IsBusy):
            case nameof(SmbEnumeratorViewModel.HasError):
            case nameof(SmbEnumeratorViewModel.ErrorMessage):
            case nameof(SmbEnumeratorViewModel.HasResults):
            case nameof(SmbEnumeratorViewModel.StatusMessage):
                RefreshUiFromVm();
                break;
        }
    }

    private void RefreshUiFromVm()
    {
        ApplyBusyButtonState();

        if (_vm.IsBusy)
        {
            _viewState.Begin(_vm.StatusMessage);
            return;
        }

        _viewState.End();

        if (_vm.HasError)
        {
            _viewError = null;
            _viewState.ShowError(
                _vm.ErrorMessage,
                _vm.StatusMessage,
                showEmptyState: !_vm.HasResults,
                keepResultsVisible: _vm.HasResults);
            return;
        }

        if (_vm.HasResults)
        {
            _viewState.ShowResults(_vm.StatusMessage);
            return;
        }

        _viewState.Reset();
    }

    private void ApplyBusyButtonState()
    {
        if (_vm.IsBusy)
        {
            BtnEnumerate.Content = L("BtnCancel");
            BtnEnumerate.Foreground = (Brush)FindResource("ErrorTextBrush");
            BtnEnumerate.Style = (Style)FindResource("SecondaryButtonStyle");
            AutomationProperties.SetName(BtnEnumerate, L("BtnCancel"));
            return;
        }

        BtnEnumerate.Content = L("ToolSmbBtnEnum");
        BtnEnumerate.ClearValue(Button.ForegroundProperty);
        BtnEnumerate.Style = (Style)FindResource("PrimaryButtonStyle");
        AutomationProperties.SetName(BtnEnumerate, L("ToolSmbBtnEnum"));
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.LastReport))
        {
            return;
        }

        try
        {
            Clipboard.SetText(_vm.LastReport);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SmbEnumerator clipboard copy failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string reason = ex.Message;
            _viewError = new LocalizedText(() => string.Format(L("StatusClipboardCopyFailed"), reason));
            _viewState.ShowError(
                _viewError.Value,
                showEmptyState: false,
                keepResultsVisible: true);
        }
    }

    private string L(string key) => _localizer?[key] ?? key;

    public bool CanClose() => !_vm.IsBusy;

    private void ReportRouteStatus(string message)
    {
        _vm.HasError = false;
        _vm.ErrorMessage = message;
        _vm.HasError = true;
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
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Dispose();
        _setBusy?.Invoke(false);
        GC.SuppressFinalize(this);
    }
}
