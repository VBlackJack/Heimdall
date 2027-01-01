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
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// Network cartography tool that performs subnet-wide discovery with port scanning,
/// service identification, banner grabbing, and heuristic role classification.
/// </summary>
public partial class NetworkCartographyView : UserControl, IToolView
{
    private const int LargeSubnetThreshold = 512;

    /// <summary>The Quick depth, selected until the user picks another one.</summary>
    private const int DefaultDepthIndex = 0;

    private const string KbClearFailedKey = "ToolNetMapErrorKbClearFailed";
    private const string LocaleKeyNoComparison = "ToolNetMapNoComparison";

    private LocalizationManager? _localizer;
    private bool _disposed;
    private List<(string FileName, DateTime Timestamp, string Subnet)> _historyList = [];
    private GatewayRouteSelector? _routeSelector;
    private Action<string, string, ToolContext?>? _openToolAction;
    private Func<string, bool>? _isToolAvailable;
    private Action<SessionLaunchRequest>? _openSessionAction;
    private Action<SessionLaunchRequest, string?>? _addServerAction;
    private Action<bool>? _setBusy;
    private int _renderedHostCount;

    private readonly NetworkCartographyViewModel _vm;
    private readonly ObservableCollection<CartographyRowViewModel> _results = [];

    public NetworkCartographyView()
    {
        _vm = new NetworkCartographyViewModel(
            new FileNetworkKnowledgeBaseStore(KnowledgeBaseManager.ResolveDefaultPath()),
            ScanHistoryManager.ResolveDefaultDirectory());
        InitializeComponent();
        _vm.PropertyChanged += OnVmPropertyChanged;
        DataContext = _vm;

        ResultsGrid.ItemsSource = _results;
        TxtSubnet.KeyDown += OnSubnetKeyDown;
        ResultsGrid.PreviewMouseRightButtonDown += ToolContextMenuHelper.SelectRowOnRightClick;
        ResultsGrid.ContextMenuOpening += OnResultsContextMenuOpening;
        ResultsGrid.LoadingRow += OnResultsLoadingRow;
        SizeChanged += OnViewSizeChanged;
        RefreshUiFromVm();
    }

    /// <summary>
    /// Adapts column visibility based on available width for split pane support.
    /// </summary>
    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateResponsiveLayout(e.NewSize.Width);

    private void UpdateResponsiveLayout(double width)
    {
        var showDetails = width >= 1180;
        ColManufacturer.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        ColTls.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        ColDetails.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        ColVlan.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;

        var showServices = width >= 960;
        ColPorts.Visibility = showServices ? Visibility.Visible : Visibility.Collapsed;
        ColServices.Visibility = showServices ? Visibility.Visible : Visibility.Collapsed;

        var showSecondary = width >= 760;
        ColConfidence.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
        ColOs.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _localizer = localizer;
        if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;
        _openToolAction = ToolContextMenuHelper.GetOpenToolAction(context);
        _isToolAvailable = context?.IsToolAvailable;

        // The diagram editor is a tool of its own: with it unavailable the button is not offered,
        // while the draw.io file export beside it stays.
        BtnEditDiagram.Visibility = ToolContextMenuHelper.IsToolOffered(_isToolAvailable, "DIAGRAM")
            ? Visibility.Visible
            : Visibility.Collapsed;
        _openSessionAction = ToolContextMenuHelper.GetOpenSessionAction(context);
        _addServerAction = ToolContextMenuHelper.GetAddServerAction(context);
        _setBusy = context?.SetBusyAction;
        ApplyLocalization();

        _vm.Initialize(localizer);

        if (!string.IsNullOrWhiteSpace(context?.TargetHost))
        {
            _vm.Subnet = context.TargetHost;
        }
        else
        {
            var localSubnet = DetectLocalSubnet();
            if (localSubnet is not null)
            {
                _vm.Subnet = localSubnet;
            }
        }

        _routeSelector?.Dispose();
        _routeSelector = new GatewayRouteSelector(CmbRouteVia, context, L, OnGatewaySelected, ReportRouteStatus);
        PopulateHistory();
        UpdateResponsiveLayout(ActualWidth);
        RefreshUiFromVm();

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            TxtSubnet.Focus();
            TxtSubnet.SelectAll();
        });
    }

    private void ApplyLocalization()
    {
        HeaderTitle.Text = L("ToolNetMapTitle");
        LblSubnet.Text = L("ToolNetMapSubnet");
        LblDepth.Text = L("ToolNetMapDepth");
        BtnStart.Content = L("ToolNetMapBtnStart");
        BtnStop.Content = L("ToolNetMapBtnStop");
        BtnExportCsv.Content = L("ToolNetMapBtnExport");

        ChkSkipPing.Content = L("ToolNetMapSkipPing");
        ChkReverseDns.Content = L("ToolNetMapReverseDns");
        LblRouteVia.Text = L("ToolTunnelRouteVia");

        BtnExportDrawio.Content = L("ToolNetMapBtnExportDrawio");
        BtnEditDiagram.Content = L("ToolDiagramBtnEdit");
        ChkUseKnowledgeBase.Content = L("ToolNetMapUseKb");
        BtnClearKb.Content = L("ToolNetMapBtnClearKb");

        ColIp.Header = L("ToolNetMapColIp");
        ColMac.Header = L("ToolNetMapColMac");
        ColHostname.Header = L("ToolNetMapColHostname");
        ColPorts.Header = L("ToolNetMapColPorts");
        ColServices.Header = L("ToolNetMapColServices");
        ColTls.Header = L("ToolNetMapColTls");
        ColRole.Header = L("ToolNetMapColRole");
        ColConfidence.Header = L("ToolNetMapColConfidence");
        ColOs.Header = L("ToolNetMapColOs");
        ColLatency.Header = L("ToolNetMapColLatency");
        ColVlan.Header = L("ToolNetMapColVlan");
        ColDetails.Header = L("ToolNetMapColDetails");
        ColManufacturer.Header = L("ToolNetMapColManufacturer");

        // This also runs on a language change, which must not undo the chosen depth.
        int selectedDepth = CmbDepth.SelectedIndex >= 0 ? CmbDepth.SelectedIndex : DefaultDepthIndex;
        CmbDepth.Items.Clear();
        CmbDepth.Items.Add(new ComboBoxItem { Content = L("ToolNetMapDepthQuick"), Tag = ScanDepth.Quick });
        CmbDepth.Items.Add(new ComboBoxItem { Content = L("ToolNetMapDepthStandard"), Tag = ScanDepth.Standard });
        CmbDepth.Items.Add(new ComboBoxItem { Content = L("ToolNetMapDepthDeep"), Tag = ScanDepth.Deep });
        CmbDepth.SelectedIndex = selectedDepth;

        // Renamed in place: refilling the history list would drop the chosen comparison. The
        // list is still empty on the first call.
        if (CmbHistory.Items.Count > 0 && CmbHistory.Items[0] is ComboBoxItem noComparison)
        {
            noComparison.Content = L(LocaleKeyNoComparison);
        }

        System.Windows.Automation.AutomationProperties.SetName(TxtSubnet, L("ToolNetMapSubnet"));
        System.Windows.Automation.AutomationProperties.SetName(CmbDepth, L("ToolNetMapDepth"));
        System.Windows.Automation.AutomationProperties.SetName(BtnStart, L("ToolNetMapBtnStart"));
        System.Windows.Automation.AutomationProperties.SetName(BtnStop, L("ToolNetMapBtnStop"));
        System.Windows.Automation.AutomationProperties.SetName(BtnExportCsv, L("ToolNetMapBtnExport"));
        System.Windows.Automation.AutomationProperties.SetName(BtnExportDrawio, L("ToolNetMapBtnExportDrawio"));
        System.Windows.Automation.AutomationProperties.SetName(BtnEditDiagram, L("ToolDiagramBtnEdit"));
        System.Windows.Automation.AutomationProperties.SetName(CmbHistory, L("ToolNetMapCompareWith"));
        System.Windows.Automation.AutomationProperties.SetName(ChkSkipPing, L("ToolNetMapSkipPing"));
        System.Windows.Automation.AutomationProperties.SetName(ChkReverseDns, L("ToolNetMapReverseDns"));
        System.Windows.Automation.AutomationProperties.SetName(CmbRouteVia, L("ToolTunnelRouteVia"));
        ChkUseKnowledgeBase.ToolTip = L("ToolNetMapKbTooltip");
        System.Windows.Automation.AutomationProperties.SetName(ChkUseKnowledgeBase, L("ToolNetMapUseKb"));
        System.Windows.Automation.AutomationProperties.SetName(BtnClearKb, L("ToolNetMapBtnClearKb"));

        TxtSubnet.Tag = L("ToolWatermarkSubnetCidr");

        BtnHelp.ToolTip = L("ToolHelpTooltip");
        System.Windows.Automation.AutomationProperties.SetName(BtnHelp, L("ToolHelpTooltip"));
        System.Windows.Automation.AutomationProperties.SetName(BtnCloseHelp, L("BtnClose"));

        TxtEmptyState.Text = L("ToolEmptyStateNetMap");

        System.Windows.Automation.AutomationProperties.SetName(ScanProgress, L("ToolNetMapA11yProgress"));
        System.Windows.Automation.AutomationProperties.SetName(ResultsGrid, L("ToolNetMapTitle"));
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshUiFromVm(e.PropertyName);
    }

    private void RefreshUiFromVm(string? propertyName = null)
    {
        _setBusy?.Invoke(_vm.IsScanning);
        SetScanUiState(_vm.IsScanning);

        TxtStatus.Text = _vm.StatusText;
        TxtStats.Text = _vm.StatsText;
        TxtKbStats.Text = _vm.KbStatsText;
        TxtStatsSeparator.Visibility = !string.IsNullOrWhiteSpace(_vm.StatsText)
            && !string.IsNullOrWhiteSpace(_vm.KbStatsText)
                ? Visibility.Visible
                : Visibility.Collapsed;

        ProgressPanel.Visibility = _vm.ShowProgress || !string.IsNullOrEmpty(_vm.StatusText)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ScanProgress.IsIndeterminate = _vm.ProgressIsIndeterminate;
        ScanProgress.Maximum = Math.Max(1, _vm.ProgressMaximum);
        ScanProgress.Value = Math.Min(_vm.ProgressValue, ScanProgress.Maximum);
        TxtScanProgress.Text = _vm.ProgressText;
        TxtScanProgress.Visibility = string.IsNullOrEmpty(_vm.ProgressText)
            ? Visibility.Collapsed
            : Visibility.Visible;

        BtnExportCsv.IsEnabled = !_vm.IsScanning && _results.Count > 0;
        BtnExportDrawio.IsEnabled = !_vm.IsScanning && _vm.LastSnapshot is not null;
        BtnEditDiagram.IsEnabled = !_vm.IsScanning
            && _vm.LastSnapshot is not null
            && _openToolAction is not null;
        BtnClearKb.IsEnabled = !_vm.IsScanning && _vm.CanClearKb;

        DiffPanel.Visibility = _vm.ShowDiff ? Visibility.Visible : Visibility.Collapsed;
        TxtDiff.Text = _vm.DiffText;

        if (propertyName is null || propertyName == nameof(NetworkCartographyViewModel.HostResults))
        {
            SyncProjectedResults();
        }

        if (propertyName == nameof(NetworkCartographyViewModel.LastSnapshot))
        {
            RebuildProjectedResults();
            PopulateHistory();
        }

        UpdateResultsSurface();
    }

    private void SyncProjectedResults()
    {
        if (_vm.HostResults.Count < _renderedHostCount)
        {
            RebuildProjectedResults();
            return;
        }

        for (var index = _renderedHostCount; index < _vm.HostResults.Count; index++)
        {
            _results.Add(ToRow(_vm.HostResults[index]));
        }

        _renderedHostCount = _vm.HostResults.Count;
    }

    private void RebuildProjectedResults()
    {
        _results.Clear();
        foreach (var host in _vm.HostResults)
        {
            _results.Add(ToRow(host));
        }

        _renderedHostCount = _vm.HostResults.Count;
        ResultsGrid.Items.Refresh();
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }

        TxtHelpContent.Text = L("ToolHelpNETMAP").Replace("\\n", "\n");
        HelpPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseHelpClick(object sender, RoutedEventArgs e)
    {
        HelpPanel.Visibility = Visibility.Collapsed;
    }

    private async void OnSubnetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_vm.IsScanning)
        {
            await TriggerScanAsync();
            e.Handled = true;
        }
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        await TriggerScanAsync();
    }

    private async Task TriggerScanAsync()
    {
        if (_disposed || _vm.IsScanning)
        {
            return;
        }

        _vm.SelectedDepth = CmbDepth.SelectedItem is ComboBoxItem item && item.Tag is ScanDepth depth
            ? depth
            : ScanDepth.Quick;
        _vm.SkipPing = ChkSkipPing.IsChecked == true;
        _vm.ReverseDns = ChkReverseDns.IsChecked == true;
        _vm.UseKnowledgeBase = ChkUseKnowledgeBase.IsChecked == true;

        if (_vm.LargeSubnetHostCount > LargeSubnetThreshold)
        {
            var warning = string.Format(L("ToolNetMapWarningLargeSubnet"), _vm.LargeSubnetHostCount);
            var dialogService = (Application.Current as App)?.Services
                ?.GetService(typeof(IDialogService)) as IDialogService;
            if (dialogService is null
                || !await dialogService.ShowConfirmAsync(L("ToolNetMapTitle"), warning, "warning"))
            {
                return;
            }
        }

        await _vm.ScanCommand.ExecuteAsync(null);
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        _vm.CancelCommand.Execute(null);
    }

    private void SetScanUiState(bool isScanning)
    {
        BtnStart.IsEnabled = !isScanning;
        BtnStop.IsEnabled = isScanning;
        TxtSubnet.IsReadOnly = isScanning;
        CmbDepth.IsEnabled = !isScanning;
        ChkSkipPing.IsEnabled = !isScanning;
        ChkReverseDns.IsEnabled = !isScanning;
        ChkUseKnowledgeBase.IsEnabled = !isScanning;
        CmbRouteVia.IsEnabled = !isScanning;
        CmbHistory.IsEnabled = !isScanning;
    }

    private void UpdateResultsSurface()
    {
        var hasResults = _results.Count > 0;
        ResultsPanel.Visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = hasResults || _vm.IsScanning
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    /// <summary>
    /// Words the translated cells and tooltips of the rows again. The rows stay, and with them
    /// the selection, the sort and the scroll position.
    /// </summary>
    private void RewriteRowTexts()
    {
        // Each row is projected again from its own host. The rows are not in the order of the
        // view model's list: they are appended as hosts answer, and the finished list is sorted.
        for (var index = 0; index < _results.Count; index++)
        {
            var row = _results[index];
            if (row.Host is null)
            {
                continue;
            }

            var fresh = ToRow(row.Host, row.ProjectedAtUtc);
            row.TakeTranslatedTexts(fresh);
            if (ResultsGrid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow container
                && !string.IsNullOrEmpty(row.DetailTooltip))
            {
                container.ToolTip = row.DetailTooltip;
            }
        }
    }

    private CartographyRowViewModel ToRow(HostScanResult host) => ToRow(host, DateTime.UtcNow);

    /// <param name="host">The host to show.</param>
    /// <param name="projectedAtUtc">The moment the row's uptime is counted to.</param>
    private CartographyRowViewModel ToRow(HostScanResult host, DateTime projectedAtUtc)
    {
        var openPortsList = host.Services.Where(s => s.IsOpen).Select(s => s.Port).OrderBy(p => p).ToList();
        var openPorts = openPortsList.AsEnumerable();
        var services = host.Services
            .Where(s => s.IsOpen && s.ServiceName is not null)
            .Select(s => s.ServiceName!)
            .Distinct()
            .OrderBy(s => s);

        var tlsCert = host.Services.FirstOrDefault(s => s.Certificate is not null)?.Certificate;
        var tlsStatus = "";
        if (tlsCert is not null)
        {
            tlsStatus = DescribeTlsStatus(_localizer, tlsCert);
        }

        var osGuess = host.OsFingerprint?.OsGuess ?? "-";

        var detailParts = new List<string>();
        if (!string.IsNullOrEmpty(host.NetBiosName))
            detailParts.Add($"NB:{host.NetBiosName}");
        if (host.SnmpInfo?.SysName is not null)
            detailParts.Add($"SNMP:{host.SnmpInfo.SysName}");
        if (host.MdnsServices is { Count: > 0 })
            detailParts.Add($"mDNS:{host.MdnsServices.Count}");
        if (host.SsdpInfo?.DeviceType is not null)
            detailParts.Add($"UPnP:{host.SsdpInfo.DeviceType}");
        if (host.NtlmInfo?.DnsComputerName is not null)
            detailParts.Add($"NTLM:{host.NtlmInfo.DnsComputerName}");
        if (host.SshHashFingerprint is not null)
            detailParts.Add($"HASSH:{host.SshHashFingerprint[..8]}");
        if (host.FaviconHash is not null && FaviconHasher.KnownHashes.TryGetValue(host.FaviconHash.Value, out var favName))
            detailParts.Add($"Fav:{favName}");
        if (host.HttpFingerprint?.ProductName is not null)
            detailParts.Add($"HTTP:{host.HttpFingerprint.ProductName}");
        if (host.SmbInfo is not null)
            detailParts.Add($"SMB:{host.SmbInfo.DialectRevision:X4}");
        var detailsSummary = detailParts.Count > 0 ? string.Join(" | ", detailParts) : "-";

        var tooltipParts = new List<string>
        {
            $"{L("ToolNetMapTipIp")}: {host.IpAddress}"
        };
        if (host.Hostname is not null) tooltipParts.Add($"{L("ToolNetMapTipHostname")}: {host.Hostname}");
        if (host.OsFingerprint is not null)
            tooltipParts.Add($"{L("ToolNetMapTipOs")}: {host.OsFingerprint.OsGuess} ({host.OsFingerprint.Source}, {host.OsFingerprint.Confidence}%)");
        if (host.PingLatencyMs > 0) tooltipParts.Add($"{L("ToolNetMapTipLatency")}: {host.PingLatencyMs}ms");
        if (host.MacAddress is not null) tooltipParts.Add($"{L("ToolNetMapTipMac")}: {host.MacAddress}");
        if (host.Manufacturer is not null) tooltipParts.Add($"{L("ToolNetMapTipManufacturer")}: {host.Manufacturer}");
        if (host.NetBiosName is not null) tooltipParts.Add($"{L("ToolNetMapTipNetBios")}: {host.NetBiosName}");
        if (host.NetBiosDomain is not null) tooltipParts.Add($"{L("ToolNetMapTipDomain")}: {host.NetBiosDomain}");
        if (host.SnmpInfo is not null)
        {
            if (host.SnmpInfo.SysDescr is not null) tooltipParts.Add($"{L("ToolNetMapTipSnmpDescr")}: {host.SnmpInfo.SysDescr}");
            if (host.SnmpInfo.SysName is not null) tooltipParts.Add($"{L("ToolNetMapTipSnmpName")}: {host.SnmpInfo.SysName}");
            if (host.SnmpInfo.SysLocation is not null) tooltipParts.Add($"{L("ToolNetMapTipSnmpLocation")}: {host.SnmpInfo.SysLocation}");
        }
        if (host.MdnsServices is { Count: > 0 })
            tooltipParts.Add($"{L("ToolNetMapTipMdns")}: {string.Join(", ", host.MdnsServices)}");
        if (host.SsdpInfo is not null)
        {
            if (host.SsdpInfo.FriendlyName is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpName")}: {host.SsdpInfo.FriendlyName}");
            if (host.SsdpInfo.Manufacturer is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpMfr")}: {host.SsdpInfo.Manufacturer}");
            if (host.SsdpInfo.ModelName is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpModel")}: {host.SsdpInfo.ModelName}");
            if (host.SsdpInfo.ModelNumber is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpModelNum")}: {host.SsdpInfo.ModelNumber}");
            if (host.SsdpInfo.SerialNumber is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpSerial")}: {host.SsdpInfo.SerialNumber}");
            if (host.SsdpInfo.DeviceType is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpDevice")}: {host.SsdpInfo.DeviceType}");
            if (host.SsdpInfo.Server is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSsdpServer")}: {host.SsdpInfo.Server}");
        }
        if (host.NtlmInfo is not null)
        {
            if (host.NtlmInfo.DnsComputerName is not null)
                tooltipParts.Add($"{L("ToolNetMapTipNtlmDns")}: {host.NtlmInfo.DnsComputerName}");
            if (host.NtlmInfo.DnsDomainName is not null)
                tooltipParts.Add($"{L("ToolNetMapTipNtlmDomain")}: {host.NtlmInfo.DnsDomainName}");
            if (host.NtlmInfo.DnsForestName is not null)
                tooltipParts.Add($"{L("ToolNetMapTipNtlmForest")}: {host.NtlmInfo.DnsForestName}");
            if (host.NtlmInfo.OsBuild is not null)
                tooltipParts.Add($"{L("ToolNetMapTipNtlmBuild")}: {host.NtlmInfo.OsBuild}");
        }
        if (host.SshHashFingerprint is not null)
            tooltipParts.Add($"{L("ToolNetMapTipHashsh")}: {host.SshHashFingerprint}");
        if (host.SmbInfo is not null)
        {
            var dialectStr = host.SmbInfo.DialectRevision switch
            {
                0x0202 => "SMB 2.0.2",
                0x0210 => "SMB 2.1",
                0x0300 => "SMB 3.0",
                0x0302 => "SMB 3.0.2",
                0x0311 => "SMB 3.1.1",
                _ => $"SMB 0x{host.SmbInfo.DialectRevision:X4}"
            };
            tooltipParts.Add($"{L("ToolNetMapTipSmb")}: {dialectStr}{(host.SmbInfo.SigningRequired ? $" ({L("ToolNetMapTipSmbSigning")})" : "")}");
            if (host.SmbInfo.ServerGuid is not null)
                tooltipParts.Add($"{L("ToolNetMapTipSmbGuid")}: {host.SmbInfo.ServerGuid}");
            if (host.SmbInfo.ServerStartTime is not null)
            {
                var uptime = projectedAtUtc - host.SmbInfo.ServerStartTime.Value;
                tooltipParts.Add($"{L("ToolNetMapTipUptime")}: {DescribeUptime(_localizer, uptime)}");
            }
        }
        if (host.HttpFingerprint is not null)
        {
            if (host.HttpFingerprint.Framework is not null)
                tooltipParts.Add($"{L("ToolNetMapTipHttpFramework")}: {host.HttpFingerprint.Framework}");
            if (host.HttpFingerprint.ProductName is not null)
                tooltipParts.Add($"{L("ToolNetMapTipHttpProduct")}: {host.HttpFingerprint.ProductName}");
        }
        if (host.FaviconHash is not null)
        {
            var deviceName = FaviconHasher.KnownHashes.TryGetValue(host.FaviconHash.Value, out var name)
                ? name : null;
            tooltipParts.Add(deviceName is not null
                ? $"{L("ToolNetMapTipFavicon")}: {host.FaviconHash.Value} ({deviceName})"
                : $"{L("ToolNetMapTipFavicon")}: {host.FaviconHash.Value}");
        }
        if (host.HttpHeaders is { Count: > 0 })
        {
            foreach (var (key, value) in host.HttpHeaders)
                tooltipParts.Add($"{key}: {value}");
        }
        var detailTooltip = string.Join("\n", tooltipParts);

        var mdnsServicesList = host.MdnsServices is { Count: > 0 }
            ? string.Join("; ", host.MdnsServices) : null;

        return new CartographyRowViewModel
        {
            Host = host,
            ProjectedAtUtc = projectedAtUtc,
            IpAddress = host.IpAddress,
            Hostname = host.Hostname ?? "-",
            OsGuess = osGuess,
            PortSummary = string.Join(", ", openPorts),
            ServiceSummary = string.Join(", ", services),
            TlsStatus = tlsStatus,
            CertSubject = tlsCert?.Subject,
            CertExpires = tlsCert?.NotAfter.ToString("yyyy-MM-dd"),
            CertAlgorithm = tlsCert?.KeyAlgorithm,
            CertStatus = tlsCert is null ? null
                : tlsCert.IsExpired ? L("ToolNetMapCertExpired")
                : tlsCert.ExpiresSoon ? L("ToolNetMapCertExpiring")
                : L("ToolNetMapCertValid"),
            PrimaryRoleName = host.PrimaryRole?.Role
                ?? (host.Manufacturer is not null ? host.Manufacturer : "-"),
            Confidence = host.PrimaryRole is not null ? $"{host.PrimaryRole.Confidence}%"
                : (host.Manufacturer is not null ? "MAC" : "-"),
            DetailsSummary = detailsSummary,
            DetailTooltip = detailTooltip,
            VlanSegment = _vm.LastSnapshot?.DetectedVlans?
                .FirstOrDefault(v => v.MemberIps.Contains(host.IpAddress))
                is { } vlan ? $"VLAN {vlan.VlanId} ({vlan.Subnet})" : "-",
            Manufacturer = host.Manufacturer ?? "-",
            MacAddress = host.MacAddress ?? "-",
            Latency = !host.IsAlive ? L("ToolNetMapNotAnswering")
                : host.PingLatencyMs > 0 ? $"{host.PingLatencyMs}ms" : "-",
            NetBiosName = host.NetBiosName,
            NetBiosDomain = host.NetBiosDomain,
            SnmpSysName = host.SnmpInfo?.SysName,
            SnmpSysDescr = host.SnmpInfo?.SysDescr,
            SnmpSysLocation = host.SnmpInfo?.SysLocation,
            MdnsServicesList = mdnsServicesList,
            SsdpDeviceType = host.SsdpInfo is not null
                ? CartographyEngine.FormatSsdpSummary(host.SsdpInfo) : null,
            SnmpObjectId = host.SnmpInfo?.SysObjectId,
            NtlmDns = host.NtlmInfo?.DnsComputerName,
            NtlmDomain = host.NtlmInfo?.DnsDomainName,
            NtlmBuild = host.NtlmInfo?.OsBuild,
            SshHashFingerprint = host.SshHashFingerprint,
            FaviconHashValue = host.FaviconHash?.ToString(),
            OpenPorts = openPortsList
        };
    }

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (_results.Count == 0 || _vm.LastSnapshot is null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = L("FileDialogCsvFilter"),
            FileName = $"cartography_{_vm.Subnet.Trim().Replace('/', '_')}_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, _vm.BuildCsvExport(), Encoding.UTF8);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"NetworkCartography CSV export failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            var reason = ex.Message;
            _vm.ShowStatus(() => string.Format(L("StatusExportFailed"), reason));
        }
    }

    private void OnExportDrawioClick(object sender, RoutedEventArgs e)
    {
        if (_vm.LastSnapshot is null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = L("FileDialogDrawioSaveFilter"),
            FileName = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"network-map_{_vm.LastSnapshot.Profile.Subnet.Replace('/', '-')}_{_vm.LastSnapshot.Timestamp:yyyyMMdd_HHmmss}.drawio")
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var xml = _vm.GetDrawIoXml();
            if (xml is null)
            {
                return;
            }

            File.WriteAllText(dialog.FileName, xml, Encoding.UTF8);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"NetworkCartography Draw.io export failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            var reason = ex.Message;
            _vm.ShowStatus(() => string.Format(L("StatusExportFailed"), reason));
        }
    }

    private void OnEditDiagramClick(object sender, RoutedEventArgs e)
    {
        if (_vm.LastSnapshot is null || _openToolAction is null)
        {
            return;
        }

        try
        {
            var xml = _vm.GetDrawIoXml();
            if (xml is null)
            {
                return;
            }

            // The diagram is handed over as unsaved content: it belongs nowhere on
            // disk yet, so the editor asks for a location on the first save instead
            // of silently writing back into the temporary folder.
            _openToolAction(
                "DIAGRAM",
                L("PaletteToolDiagram"),
                new ToolContext(DocumentContent: xml));
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"NetworkCartography edit diagram failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            var reason = ex.Message;
            _vm.ShowStatus(() => string.Format(L("ToolNetMapErrorEditDiagramFailed"), reason));
        }
    }

    private void PopulateHistory()
    {
        _historyList = _vm.GetHistoryList();
        CmbHistory.Items.Clear();
        CmbHistory.Items.Add(new ComboBoxItem { Content = L(LocaleKeyNoComparison) });
        foreach (var (_, timestamp, subnet) in _historyList)
        {
            CmbHistory.Items.Add(new ComboBoxItem
            {
                Content = $"{timestamp:yyyy-MM-dd HH:mm} - {subnet}"
            });
        }

        CmbHistory.SelectedIndex = 0;
    }

    private void OnHistorySelected(object sender, SelectionChangedEventArgs e)
    {
        if (CmbHistory.SelectedIndex <= 0 || _vm.LastSnapshot is null)
        {
            _vm.ClearComparison();
            DiffPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var index = CmbHistory.SelectedIndex - 1;
        if (index >= _historyList.Count)
        {
            return;
        }

        _vm.CompareWithHistory(_historyList[index].FileName);
    }

    private async void OnGatewaySelected(Heimdall.Core.Configuration.SshGatewayDto? gateway)
    {
        _vm.SetGateway(gateway);
        if (gateway is null)
        {
            TxtSubnet.ToolTip = null;
            return;
        }

        var gatewayName = gateway.Name;
        _vm.ShowStatus(() => string.Format(L("ToolNetMapDetectingSubnet"), gatewayName));

        try
        {
            var subnets = await _vm.DetectRemoteSubnetsAsync();
            if (subnets.Count > 0)
            {
                _vm.Subnet = subnets[0];
                var subnetCount = subnets.Count;
                _vm.ShowStatus(() => DescribeDetectedSubnets(_localizer, subnetCount, gatewayName));
                TxtSubnet.ToolTip = subnets.Count > 1 ? string.Join("\n", subnets) : null;
            }
            else
            {
                _vm.ShowStatus(() => L("ToolNetMapSubnetDetectFailed"));
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"NetworkCartography subnet detection failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            _vm.ShowStatus(() => L("ToolNetMapSubnetDetectFailed"));
        }
    }

    private static string? DetectLocalSubnet() => SubnetDetector.DetectLocalSubnet();

    private void OnResultsContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not CartographyRowViewModel row)
        {
            e.Handled = true;
            return;
        }

        var menu = new ContextMenu();

        if (_openToolAction is not null)
        {
            var hostItems = ToolContextMenuHelper.BuildHostActions(
                row.IpAddress, row.Hostname, row.OpenPorts, _localizer, _openToolAction,
                _openSessionAction, _addServerAction, _isToolAvailable);
            foreach (var item in hostItems)
            {
                menu.Items.Add(item);
            }
        }
        else
        {
            var copyIp = new MenuItem { Header = L("ToolCtxCopyIp") };
            copyIp.Click += (_, _) =>
            {
                try { Clipboard.SetText(row.IpAddress); }
                catch (System.Runtime.InteropServices.ExternalException) { }
            };
            menu.Items.Add(copyIp);

            if (!string.IsNullOrWhiteSpace(row.Hostname) && row.Hostname != "-")
            {
                var copyHost = new MenuItem { Header = L("ToolCtxCopyHostname") };
                copyHost.Click += (_, _) =>
                {
                    try { Clipboard.SetText(row.Hostname); }
                    catch (System.Runtime.InteropServices.ExternalException) { }
                };
                menu.Items.Add(copyHost);
            }
        }

        var csvText = $"{row.IpAddress},{row.Hostname},{row.OsGuess},{row.PortSummary},{row.ServiceSummary},{row.PrimaryRoleName},{row.Manufacturer}";
        menu.Items.Add(ToolContextMenuHelper.BuildCopyRowAction(csvText, _localizer));
        menu.Items.Add(ToolContextMenuHelper.BuildCopyAllAction(ResultsGrid, _localizer));
        menu.Items.Add(new Separator());
        menu.Items.Add(ToolContextMenuHelper.BuildExportCsvAction(ResultsGrid, _localizer));

        ResultsGrid.ContextMenu = menu;
    }

    private void OnResultsLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is CartographyRowViewModel row &&
            !string.IsNullOrEmpty(row.DetailTooltip))
        {
            e.Row.ToolTip = row.DetailTooltip;
        }
    }

    private async void OnClearKbClick(object sender, RoutedEventArgs e)
    {
        var dialogService = (Application.Current as App)?.Services
            ?.GetService(typeof(IDialogService)) as IDialogService;
        if (dialogService is null)
        {
            return;
        }

        var confirmed = await dialogService.ShowConfirmAsync(
            L("ToolNetMapTitle"),
            L("ToolNetMapKbClearConfirm"),
            "warning",
            L("ToolNetMapBtnClearKb"),
            L("BtnCancel"));
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _vm.ClearKbCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"KB clear failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            // The exception itself is kept: how it is worded depends on its type.
            var failure = ex;
            _vm.ShowStatus(() => _localizer is null ? L(KbClearFailedKey) : DescribeKbClearFailure(failure, _localizer));
        }
    }

    private string L(string key) => _localizer?[key] ?? key;

    /// <summary>The status line when clearing the knowledge base fails.</summary>
    internal static string DescribeKbClearFailure(Exception ex, LocalizationManager loc)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(loc);

        return loc.Format(KbClearFailedKey, FileFailureText.Describe(ex, loc));
    }

    /// <summary>The status line once subnets were detected through a gateway.</summary>
    internal static string DescribeDetectedSubnets(LocalizationManager? localizer, int count, string gatewayName) =>
        localizer?.FormatCount(count, "ToolNetMapSubnetDetectedOne", "ToolNetMapSubnetDetected", count, gatewayName)
            ?? "ToolNetMapSubnetDetected";

    /// <summary>The TLS column of a host row: the certificate's state and its expiry date.</summary>
    internal static string DescribeTlsStatus(LocalizationManager? localizer, CertificateInfo certificate)
    {
        var key = certificate.IsExpired
            ? "ToolNetMapTlsExpired"
            : certificate.ExpiresSoon ? "ToolNetMapTlsExpiring" : "ToolNetMapTlsValid";
        return localizer?.Format(key, certificate.TlsVersion, certificate.NotAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            ?? key;
    }

    /// <summary>The uptime shown in a host tooltip.</summary>
    internal static string DescribeUptime(LocalizationManager? localizer, TimeSpan uptime) =>
        localizer?.Format("ToolNetMapUptimeFormat", uptime.Days, uptime.Hours) ?? "ToolNetMapUptimeFormat";

    public bool CanClose() => !_vm.IsScanning;

    private void ReportRouteStatus(string message)
    {
        _vm.StatusText = message;
    }

    private void OnLocaleChanged(string _)
    {
        if (_disposed) return;
        ApplyLocalization();
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            TxtHelpContent.Text = L("ToolHelpNETMAP").Replace("\\n", "\n");
        }
        _routeSelector?.Relocalize();
        RewriteRowTexts();
        _vm.RefreshLocalizedTexts();
        RefreshUiFromVm();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _routeSelector?.Dispose();
        TxtSubnet.KeyDown -= OnSubnetKeyDown;
        ResultsGrid.PreviewMouseRightButtonDown -= ToolContextMenuHelper.SelectRowOnRightClick;
        ResultsGrid.ContextMenuOpening -= OnResultsContextMenuOpening;
        ResultsGrid.LoadingRow -= OnResultsLoadingRow;
        SizeChanged -= OnViewSizeChanged;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Row view model for DataGrid binding.
    /// </summary>
    internal sealed class CartographyRowViewModel : INotifyPropertyChanged
    {
        /// <inheritdoc />
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>The host the row shows.</summary>
        public HostScanResult? Host { get; init; }

        /// <summary>When the row was projected from its host.</summary>
        public DateTime ProjectedAtUtc { get; init; }

        /// <summary>Takes the translated texts of a newer projection of the same host.</summary>
        internal void TakeTranslatedTexts(CartographyRowViewModel fresh)
        {
            TlsStatus = fresh.TlsStatus;
            CertStatus = fresh.CertStatus;
            DetailTooltip = fresh.DetailTooltip;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TlsStatus)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CertStatus)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailTooltip)));
        }

        public string IpAddress { get; init; } = "";
        public string? Hostname { get; init; }
        public string OsGuess { get; init; } = "";
        public string PortSummary { get; init; } = "";
        public string ServiceSummary { get; init; } = "";
        public string TlsStatus { get; set; } = "";
        public string? CertSubject { get; init; }
        public string? CertExpires { get; init; }
        public string? CertAlgorithm { get; init; }
        public string? CertStatus { get; set; }
        public string PrimaryRoleName { get; init; } = "";
        public string Confidence { get; init; } = "";
        public string DetailsSummary { get; init; } = "";
        public string DetailTooltip { get; set; } = "";
        public string VlanSegment { get; set; } = "";
        public string Manufacturer { get; init; } = "";
        public string MacAddress { get; init; } = "";
        public string Latency { get; init; } = "";
        public string? NetBiosName { get; init; }
        public string? NetBiosDomain { get; init; }
        public string? SnmpSysName { get; init; }
        public string? SnmpSysDescr { get; init; }
        public string? SnmpSysLocation { get; init; }
        public string? MdnsServicesList { get; init; }
        public string? SsdpDeviceType { get; init; }
        public string? SnmpObjectId { get; init; }
        public string? NtlmDns { get; init; }
        public string? NtlmDomain { get; init; }
        public string? NtlmBuild { get; init; }
        public string? SshHashFingerprint { get; init; }
        public string? FaviconHashValue { get; init; }
        public IReadOnlyList<int> OpenPorts { get; init; } = [];
    }
}
