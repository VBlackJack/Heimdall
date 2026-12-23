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

using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Microsoft.Extensions.DependencyInjection;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using TextBox = System.Windows.Controls.TextBox;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// SecNumCloud v3.2 compliance audit tool. Scans infrastructure targets against
/// ANSSI SecNumCloud requirements across four chapters: Network, Cryptography,
/// Access Control, and Operations. Supports CIDR and host-list scopes with
/// subnet suggestions from an SSH gateway (the checks themselves always run from this
/// computer) and multi-format report export.
/// </summary>
public partial class SecNumCloudAuditView : UserControl, IToolView
{
    /// <summary>The Standard depth, selected until the user picks another one.</summary>
    private const int DefaultDepthIndex = 1;

    private LocalizationManager? _localizer;
    private SecNumCloudAuditEngine? _engine;
    private AuditReport? _lastReport;
    private CancellationTokenSource? _cts;
    private bool _isAuditing;
    /// <summary>Words the "Detected" line, so that a language change can word it again.</summary>
    private Func<string>? _describeDetected;

    /// <summary>Words the error on screen again; null when there is none, or when it must stay as written.</summary>
    private Func<string>? _describeError;

    /// <summary>One action per translated text of the shown results, to word them again in place.</summary>
    private readonly List<Action> _rewriteResultTexts = [];
    private bool _disposed;
    private GatewayRouteSelector? _routeSelector;
    private Heimdall.Core.Configuration.SshGatewayDto? _selectedGateway;
    private Action<bool>? _setBusy;
    private CancellationTokenSource? _subnetDetectCts;

    // ── Display model for individual checks ──────────────────────────

    private sealed class CheckDisplayItem
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Clause { get; init; } = "";
        public string StatusText { get; init; } = "";
        public Brush StatusBrush { get; init; } = Brushes.Transparent;
        public string Summary { get; init; } = "";
        public List<AuditEvidence> Evidence { get; init; } = [];
        public Visibility EvidenceVisibility => Evidence.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public SecNumCloudAuditView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _localizer = localizer;
        if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;
        _setBusy = context?.SetBusyAction;
        ApplyLocalization();

        if (!string.IsNullOrWhiteSpace(context?.TargetHost))
        {
            TxtScope.Text = context.TargetHost;
        }
        else
        {
            // Auto-detect local subnet when no target is provided
            var localCidr = SubnetDetector.DetectLocalSubnet();
            if (localCidr is not null)
            {
                TxtScope.Text = localCidr;
            }
        }

        _routeSelector?.Dispose();
        _routeSelector = new GatewayRouteSelector(CmbRouteVia, context, L, OnGatewaySelected, ReportRouteStatus);

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            TxtScope.Focus();
        });
    }

    // ── Localization ─────────────────────────────────────────────────

    private void ApplyLocalization()
    {
        HeaderTitle.Text = L("ToolAuditTitle");
        LblScope.Text = L("ToolAuditScope");
        TxtScope.Tag = L("ToolAuditScopeWatermark");
        LblDepth.Text = L("ToolAuditDepth");
        LblRouteVia.Text = L(SubnetsFromKey);
        LblCompliance.Text = L("ToolAuditCompliance");

        ChkNetwork.Content = L("ToolAuditChkNetwork");
        ChkCrypto.Content = L("ToolAuditChkCrypto");
        ChkAccess.Content = L("ToolAuditChkAccess");
        ChkOperations.Content = L("ToolAuditChkOperations");

        UpdateStartStopLabel();
        BtnExportHtml.Content = L("ToolAuditBtnExportHtml");
        BtnExportCsv.Content = L("ToolAuditBtnExportCsv");
        BtnExportDrawio.Content = L("ToolAuditBtnExportDrawio");

        TxtEmptyState.Text = L("ToolAuditEmptyState");

        WordDepthList();

        // Accessibility names
        System.Windows.Automation.AutomationProperties.SetName(TxtScope, L("ToolAuditScope"));
        System.Windows.Automation.AutomationProperties.SetName(CmbDepth, L("ToolAuditDepth"));
        System.Windows.Automation.AutomationProperties.SetName(ChkNetwork, L("ToolAuditChkNetwork"));
        System.Windows.Automation.AutomationProperties.SetName(ChkCrypto, L("ToolAuditChkCrypto"));
        System.Windows.Automation.AutomationProperties.SetName(ChkAccess, L("ToolAuditChkAccess"));
        System.Windows.Automation.AutomationProperties.SetName(ChkOperations, L("ToolAuditChkOperations"));
        System.Windows.Automation.AutomationProperties.SetName(CmbRouteVia, L(SubnetsFromKey));
        System.Windows.Automation.AutomationProperties.SetName(BtnExportHtml, L("ToolAuditBtnExportHtml"));
        System.Windows.Automation.AutomationProperties.SetName(BtnExportCsv, L("ToolAuditBtnExportCsv"));
        System.Windows.Automation.AutomationProperties.SetName(BtnExportDrawio, L("ToolAuditBtnExportDrawio"));
        System.Windows.Automation.AutomationProperties.SetName(AuditProgress, L("ToolAuditA11yProgress"));

        BtnHelp.ToolTip = L("ToolHelpTooltip");
        System.Windows.Automation.AutomationProperties.SetName(BtnHelp, L("ToolHelpTooltip"));
        System.Windows.Automation.AutomationProperties.SetName(BtnCloseHelp, L("BtnClose"));

        if (_describeDetected is not null)
        {
            TxtDetected.Text = _describeDetected();
        }

        if (TxtGatewayChecksLocal.Visibility == Visibility.Visible)
        {
            TxtGatewayChecksLocal.Text = L(GatewayChecksLocalKey);
        }

        RewriteShownTexts();
    }

    /// <summary>
    /// Fills the depth list once, then only renames its entries: this also runs on a language
    /// change, which must not undo the chosen depth.
    /// </summary>
    private void WordDepthList()
    {
        if (CmbDepth.Items.Count == 0)
        {
            CmbDepth.Items.Add(new ComboBoxItem { Tag = AuditDepth.Quick });
            CmbDepth.Items.Add(new ComboBoxItem { Tag = AuditDepth.Standard });
            CmbDepth.Items.Add(new ComboBoxItem { Tag = AuditDepth.Deep });
        }

        foreach (ComboBoxItem entry in CmbDepth.Items)
        {
            entry.Content = entry.Tag switch
            {
                AuditDepth.Quick => L("ToolAuditDepthQuick"),
                AuditDepth.Deep => L("ToolAuditDepthDeep"),
                _ => L("ToolAuditDepthStandard"),
            };
        }

        if (CmbDepth.SelectedIndex < 0)
        {
            CmbDepth.SelectedIndex = DefaultDepthIndex;
        }
    }

    /// <summary>
    /// Words again what is already on screen: the results, the error and, when no audit is
    /// running, the footer and the completion line. Only texts change, and nothing is announced.
    /// </summary>
    private void RewriteShownTexts()
    {
        foreach (Action rewrite in _rewriteResultTexts)
        {
            rewrite();
        }

        if (_describeError is not null)
        {
            TxtError.Text = _describeError();
        }

        if (_isAuditing || _lastReport is null)
        {
            return;
        }

        TxtFooterStats.Text = DescribeFooterStats(_lastReport);

        // Outside an audit, this line is empty or holds the completion sentence.
        if (TxtPhase.Text.Length > 0)
        {
            TxtPhase.Text = DescribeCompletion(_lastReport);
        }
    }

    /// <summary>Writes a text of the results now, and again at each language change.</summary>
    private void Word(Action write)
    {
        write();
        _rewriteResultTexts.Add(write);
    }

    private string DescribeFooterStats(AuditReport report) => string.Join(
        " | ",
        string.Format(L("ToolAuditDuration"), FormatDuration(report.EndTime - report.StartTime)),
        DescribeCheckCount(_localizer, report.Chapters.Sum(c => c.Checks.Count)));

    private string DescribeCompletion(AuditReport report) =>
        AuditScore.Compute(report.Chapters.SelectMany(c => c.Checks)) is { } score
            ? string.Format(L("ToolAuditComplete"), score)
            : L("ToolAuditCompleteNoScore");

    private void ShowDetected(Func<string> describe)
    {
        _describeDetected = describe;
        TxtDetected.Text = describe();
    }

    private void UpdateStartStopLabel()
    {
        string label = _isAuditing ? L("ToolAuditBtnStop") : L("ToolAuditBtnStart");
        BtnStartStop.Content = label;
        System.Windows.Automation.AutomationProperties.SetName(BtnStartStop, label);
    }

    // ── Gateway selector ─────────────────────────────────────────────

    private void OnGatewaySelected(Heimdall.Core.Configuration.SshGatewayDto? gateway)
    {
        _selectedGateway = gateway;

        // The engine opens every connection from this computer; the gateway only feeds subnet
        // detection. Said on screen so a remote subnet is not read as audited through it.
        TxtGatewayChecksLocal.Text = gateway is null ? string.Empty : L(GatewayChecksLocalKey);
        TxtGatewayChecksLocal.Visibility = gateway is null ? Visibility.Collapsed : Visibility.Visible;

        if (gateway is null)
        {
            // Revert to local subnet when switching back to Direct
            var localCidr = SubnetDetector.DetectLocalSubnet();
            if (localCidr is not null)
            {
                TxtScope.Text = localCidr;
            }
            return;
        }

        _ = DetectRemoteSubnetsAsync(gateway);
    }

    private async Task DetectRemoteSubnetsAsync(Heimdall.Core.Configuration.SshGatewayDto gateway)
    {
        _subnetDetectCts?.Cancel();
        _subnetDetectCts = new CancellationTokenSource();
        var ct = _subnetDetectCts.Token;

        ShowDetected(() => string.Format(L("ToolSubnetDetecting"), gateway.Name));

        try
        {
            var subnets = await SubnetDetector.DetectRemoteSubnetsAsync(gateway, ct);

            if (subnets.Count > 0)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    TxtScope.Text = subnets[0];
                    ShowDetected(() => DescribeDetectedSubnets(_localizer, subnets.Count, gateway.Name));
                    if (subnets.Count > 1)
                    {
                        TxtScope.ToolTip = string.Join("\n", subnets);
                    }
                });
            }
            else
            {
                await Dispatcher.InvokeAsync(() =>
                    ShowDetected(() => L("ToolSubnetDetectFailed")));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SecNumCloud subnet detection failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            await Dispatcher.InvokeAsync(() =>
                ShowDetected(() => L("ToolSubnetDetectFailed")));
        }
    }

    // ── Scope auto-detect ────────────────────────────────────────────

    private void OnScopeTextChanged(object sender, TextChangedEventArgs e)
    {
        var text = TxtScope.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowDetected(() => string.Empty);
            return;
        }

        var parsed = ParseScope(text);
        if (parsed.ErrorKey is not null)
        {
            ShowDetected(() => string.Empty);
        }
        else if (parsed.Subnet is { } subnet)
        {
            ShowDetected(() => string.Format(L("ToolAuditDetectedCidr"), subnet));
        }
        else
        {
            ShowDetected(() => DescribeDetectedHosts(_localizer, parsed.Targets.Count));
        }
    }

    // ── Help ─────────────────────────────────────────────────────────

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }
        TxtHelpContent.Text = L("ToolHelpSECNUMCLOUD").Replace("\\n", "\n");
        HelpPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseHelpClick(object sender, RoutedEventArgs e)
    {
        HelpPanel.Visibility = Visibility.Collapsed;
    }

    // ── Start / Stop ─────────────────────────────────────────────────

    private void OnStartStopClick(object sender, RoutedEventArgs e)
    {
        if (_isAuditing)
        {
            StopAudit();
        }
        else
        {
            _ = StartAuditAsync();
        }
    }

    /// <summary>The audit scope read from the text box: host targets, or one subnet, or the key of the error.</summary>
    internal sealed record ScopeParseResult(IReadOnlyList<string> Targets, string? Subnet, string? ErrorKey);

    /// <summary>
    /// Reads the scope text, one entry per line. An entry holding a square bracket is refused as a target
    /// (a bracketed address, with or without a port), and so is an entry holding a percent sign (an IPv6
    /// zone id). An entry without "://" whose text before the first
    /// slash is an IPv4 address, or whose text after the last slash is made of digits, is a subnet
    /// candidate. Any other entry holding a slash, a backslash, or a colon (unless it is a bare IP
    /// address) is not a host name and is refused. The rest are host targets.
    /// A scope is either host lines or exactly one readable subnet; anything else is refused instead of
    /// dropping lines. Error precedence: target, then subnet, then mixed scope.
    /// </summary>
    internal static ScopeParseResult ParseScope(string scopeText)
    {
        ArgumentNullException.ThrowIfNull(scopeText);

        var subnets = new List<string>();
        var targets = new List<string>();
        var hasBadTarget = false;

        foreach (var line in scopeText.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = line.Trim();
            if (entry.Length == 0) continue;

            if (entry.Contains('[') || entry.Contains(']') || entry.Contains('%'))
            {
                hasBadTarget = true;
            }
            else if (IsSubnetCandidate(entry))
            {
                subnets.Add(entry);
            }
            else if (entry.Contains('/') || entry.Contains('\\')
                || (entry.Contains(':') && !System.Net.IPAddress.TryParse(entry, out _)))
            {
                hasBadTarget = true;
            }
            else
            {
                targets.Add(entry);
            }
        }

        if (hasBadTarget)
        {
            return new ScopeParseResult([], null, "ToolAuditErrorTarget");
        }

        if (subnets.Any(s => !CartographyEngine.IsScannableCidr(s)))
        {
            return new ScopeParseResult([], null, "ToolAuditErrorSubnet");
        }

        if (subnets.Count > 1 || (subnets.Count == 1 && targets.Count > 0))
        {
            return new ScopeParseResult([], null, "ToolAuditErrorMixedScope");
        }

        return new ScopeParseResult(targets, subnets.Count == 1 ? subnets[0] : null, null);
    }

    /// <summary>
    /// An entry is a subnet candidate when it has no "://" and either its text before the first slash is an
    /// IPv4 address (so a mistyped subnet such as "10.0.0.0/24/" or "10.0.0.0/" gets the subnet error), or
    /// the text after the last slash is a non-empty run of ASCII digits. A bare "/" is not a candidate.
    /// </summary>
    private static bool IsSubnetCandidate(string entry)
    {
        if (entry.Contains("://", StringComparison.Ordinal)) return false;
        var firstSlash = entry.IndexOf('/');
        if (firstSlash < 0) return false;

        if (System.Net.IPAddress.TryParse(entry[..firstSlash], out var address)
            && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return true;
        }

        var suffix = entry[(entry.LastIndexOf('/') + 1)..];
        return suffix.Length > 0 && suffix.All(char.IsAsciiDigit);
    }

    private async Task StartAuditAsync()
    {
        var scopeText = TxtScope.Text.Trim();
        HideInlineError();

        if (string.IsNullOrWhiteSpace(scopeText))
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            TxtPhase.Text = string.Empty;
            TxtCurrentCheck.Text = string.Empty;
            ShowInlineError(() => L("ToolAuditErrorScope"));
            RestoreContentState();
            return;
        }

        // Parse scope: CIDR or host list, refused when it cannot be read as one or the other
        var parsed = ParseScope(scopeText);
        if (parsed.ErrorKey is { } errorKey)
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            TxtPhase.Text = string.Empty;
            TxtCurrentCheck.Text = string.Empty;
            ShowInlineError(() => L(errorKey));
            RestoreContentState();
            return;
        }

        var scope = new AuditScope(parsed.Targets, parsed.Subnet, _selectedGateway?.Id);

        var depth = CmbDepth.SelectedItem is ComboBoxItem item && item.Tag is AuditDepth d
            ? d : AuditDepth.Standard;

        var options = new AuditOptions(
            Depth: depth,
            CheckNetwork: ChkNetwork.IsChecked == true,
            CheckCrypto: ChkCrypto.IsChecked == true,
            CheckAccess: ChkAccess.IsChecked == true,
            CheckOperations: ChkOperations.IsChecked == true);

        // Transition to auditing state
        _cts = new CancellationTokenSource();
        _isAuditing = true;
        _setBusy?.Invoke(true);
        SetUiAuditing(true);

        _engine = new SecNumCloudAuditEngine(
            key => L(key),
            _localizer,
            (Application.Current as App)?.Services?.GetRequiredService<Heimdall.Core.Ssh.IHostKeyTrustService>());

        _engine.PhaseProgress += (phaseName, completed, total) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                AuditProgress.IsIndeterminate = false;
                AuditProgress.Maximum = total;
                AuditProgress.Value = completed;
                TxtPhase.Text = string.Format(L("ToolAuditProgress"), phaseName, completed, total);
            });
        };

        _engine.StatusChanged += status =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                TxtCurrentCheck.Text = status;
            });
        };

        _engine.CheckCompleted += check =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                TxtCurrentCheck.Text = $"{check.Id}: {GetStatusLabel(check.Status)}";
            });
        };

        try
        {
            var report = await _engine.RunAuditAsync(scope, options, _cts.Token).ConfigureAwait(false);
            _lastReport = report;

            await Dispatcher.InvokeAsync(() =>
            {
                HideInlineError();
                DisplayResults(report);

                TxtFooterStats.Text = DescribeFooterStats(report);
                TxtPhase.Text = DescribeCompletion(report);
                TxtCurrentCheck.Text = "";
            });
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
                TxtPhase.Text = string.Empty;
                TxtCurrentCheck.Text = string.Empty;
                HideInlineError();
                RestoreContentState();
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
                TxtPhase.Text = string.Empty;
                TxtCurrentCheck.Text = string.Empty;
                string message = ex.Message;
                ShowInlineError(() => $"{L("ToolAuditError")}: {message}");
                RestoreContentState();
            });
        }
        finally
        {
            _isAuditing = false;
            _cts?.Dispose();
            _cts = null;
            _engine = null;
            _setBusy?.Invoke(false);
            await Dispatcher.InvokeAsync(() => SetUiAuditing(false));
        }
    }

    private void StopAudit()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private void SetUiAuditing(bool auditing)
    {
        if (auditing)
        {
            UpdateStartStopLabel();
            BtnStartStop.Style = (Style)FindResource("SecondaryButtonStyle");
            BtnStartStop.Foreground = (Brush)FindResource("ErrorTextBrush");

            TxtScope.IsReadOnly = true;
            CmbDepth.IsEnabled = false;
            ChkNetwork.IsEnabled = false;
            ChkCrypto.IsEnabled = false;
            ChkAccess.IsEnabled = false;
            ChkOperations.IsEnabled = false;
            CmbRouteVia.IsEnabled = false;
            ProgressPanel.Visibility = Visibility.Visible;
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            AuditProgress.Value = 0;
            AuditProgress.IsIndeterminate = true;
            TxtPhase.Text = "";
            TxtCurrentCheck.Text = "";
            HideInlineError();
        }
        else
        {
            UpdateStartStopLabel();
            BtnStartStop.Style = (Style)FindResource("PrimaryButtonStyle");
            BtnStartStop.ClearValue(ForegroundProperty);

            TxtScope.IsReadOnly = false;
            CmbDepth.IsEnabled = true;
            ChkNetwork.IsEnabled = true;
            ChkCrypto.IsEnabled = true;
            ChkAccess.IsEnabled = true;
            ChkOperations.IsEnabled = true;
            CmbRouteVia.IsEnabled = true;

            var hasResults = _lastReport is not null;
            BtnExportHtml.IsEnabled = hasResults;
            BtnExportCsv.IsEnabled = hasResults;
            BtnExportDrawio.IsEnabled = hasResults && _lastReport!.NetworkSnapshot is not null;

            // A language change leaves the footer alone during an audit; an audit that was
            // stopped or failed writes none, so the one of the shown results is written again.
            if (_lastReport is not null)
            {
                TxtFooterStats.Text = DescribeFooterStats(_lastReport);
            }
        }
    }

    // ── Results display ──────────────────────────────────────────────

    private void DisplayResults(AuditReport report)
    {
        ResultsPanel.Children.Clear();
        _rewriteResultTexts.Clear();
        ComplianceBadgePanel.Visibility = Visibility.Visible;
        ResultsScroller.Visibility = Visibility.Visible;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
        HideInlineError();

        // Overall compliance
        // The headline counts the scored checks only, so it agrees with the percentage beside it.
        var allChecks = report.Chapters.SelectMany(c => c.Checks).ToList();
        var tally = AuditScore.Tally(allChecks);
        var compliance = AuditScore.Compute(allChecks);

        // No scored check (nothing answered, or only informational checks): no score, not 0 %.
        TxtCompliancePercent.Text = compliance is { } score ? $"{score}%" : NoScoreText;
        TxtCompliancePercent.Foreground = compliance is { } percent
            ? GetComplianceBrush(percent)
            : (Brush)FindResource("TextDisabledBrush");

        TxtPassCount.SetResourceReference(TextBlock.ForegroundProperty, "SuccessTextBrush");
        TxtWarnCount.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
        TxtFailCount.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
        TxtErrorCount.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");

        // The percentage is the live region, and it speaks for the whole badge: four regions
        // updated together would queue four announcements for one audit.
        Word(() =>
        {
            TxtPassCount.Text = $"{L("ToolAuditPass")}: {tally.Pass}";
            TxtWarnCount.Text = $"{L("ToolAuditWarn")}: {tally.Warning}";
            TxtFailCount.Text = $"{L("ToolAuditFail")}: {tally.Fail}";
            TxtErrorCount.Text = $"{L("ToolAuditError")}: {tally.Error}";
            AutomationProperties.SetName(
                TxtCompliancePercent,
                $"{L("ToolAuditCompliance")}: {TxtCompliancePercent.Text} ({TxtPassCount.Text}, {TxtWarnCount.Text}, {TxtFailCount.Text}, {TxtErrorCount.Text})");
        });
        Behaviors.LiveRegionBehavior.Announce(TxtCompliancePercent);

        // Chapters as Expanders
        foreach (var chapter in report.Chapters)
        {
            var expander = BuildChapterExpander(chapter);
            ResultsPanel.Children.Add(expander);
        }
    }

    private Expander BuildChapterExpander(AuditChapter chapter)
    {
        // Header: Chapter name + SecNumCloud ref + pass/warn/fail counts
        var headerPanel = new DockPanel();

        var countsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        countsPanel.SetValue(DockPanel.DockProperty, Dock.Right);

        var passLabel = new TextBlock
        {
            Text = CountLabel(PassSymbol, chapter.PassCount),
            FontWeight = FontWeights.SemiBold,
            FontSize = (double)FindResource("FontSizeBody"),
            Margin = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        passLabel.SetResourceReference(TextBlock.ForegroundProperty, "SuccessTextBrush");
        Word(() => AutomationProperties.SetName(passLabel, $"{L("ToolAuditPass")}: {chapter.PassCount}"));
        countsPanel.Children.Add(passLabel);

        var warnLabel = new TextBlock
        {
            Text = CountLabel(WarnSymbol, chapter.WarnCount),
            FontWeight = FontWeights.SemiBold,
            FontSize = (double)FindResource("FontSizeBody"),
            Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        warnLabel.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
        Word(() => AutomationProperties.SetName(warnLabel, $"{L("ToolAuditWarn")}: {chapter.WarnCount}"));
        countsPanel.Children.Add(warnLabel);

        var failLabel = new TextBlock
        {
            Text = CountLabel(FailSymbol, chapter.FailCount),
            FontWeight = FontWeights.SemiBold,
            FontSize = (double)FindResource("FontSizeBody"),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        failLabel.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
        Word(() => AutomationProperties.SetName(failLabel, $"{L("ToolAuditFail")}: {chapter.FailCount}"));
        countsPanel.Children.Add(failLabel);

        headerPanel.Children.Add(countsPanel);

        var titleText = new TextBlock
        {
            FontSize = (double)FindResource("FontSizeBodyLarge"),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Word(() => titleText.Text = $"{chapter.Name} ({chapter.SecNumCloudRef})");
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        headerPanel.Children.Add(titleText);

        // Content: stacked check cards
        var checksPanel = new StackPanel { Margin = new Thickness(8, 4, 8, 8) };

        foreach (var check in chapter.Checks)
        {
            var checkCard = BuildCheckCard(check);
            checksPanel.Children.Add(checkCard);
        }

        var expander = new Expander
        {
            Header = headerPanel,
            Content = checksPanel,
            IsExpanded = chapter.FailCount > 0 || chapter.WarnCount > 0,
            Margin = new Thickness(0, 0, 0, 4),
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        };
        Word(() => AutomationProperties.SetName(expander, $"{chapter.Name} {chapter.SecNumCloudRef}"));

        return expander;
    }

    private Border BuildCheckCard(AuditCheck check)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Status badge
        var statusBorder = new Border
        {
            Background = GetStatusBrush(check.Status),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        };
        var statusText = new TextBlock
        {
            Foreground = (Brush)FindResource("TextOnAccentBrush"),
            FontSize = (double)FindResource("FontSizeSmallCaption"),
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        };
        Word(() => statusText.Text = GetStatusLabel(check.Status));
        statusBorder.Child = statusText;
        Grid.SetColumn(statusBorder, 0);
        grid.Children.Add(statusBorder);

        // Check details
        var detailsPanel = new StackPanel();

        var headerLine = new TextBlock
        {
            FontSize = (double)FindResource("FontSizeBody"),
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
        };
        headerLine.Inlines.Add(new System.Windows.Documents.Run(check.Id) { FontWeight = FontWeights.SemiBold });
        var nameRun = new System.Windows.Documents.Run();
        Word(() => nameRun.Text = $" - {check.Name}");
        headerLine.Inlines.Add(nameRun);
        detailsPanel.Children.Add(headerLine);

        var clauseText = new TextBlock
        {
            FontSize = (double)FindResource("FontSizeCaption"),
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 2, 0, 2),
        };
        Word(() => clauseText.Text = check.IsInformational
            ? $"{check.SecNumCloudClause} - {L("AuditCheckInformational")}"
            : check.SecNumCloudClause);
        detailsPanel.Children.Add(clauseText);

        if (!string.IsNullOrWhiteSpace(check.Summary))
        {
            var summaryText = new TextBlock
            {
                FontSize = (double)FindResource("FontSizeBody"),
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
            };
            Word(() => summaryText.Text = check.Summary);
            detailsPanel.Children.Add(summaryText);
        }

        // Evidence (expandable if present)
        if (check.Evidence.Count > 0)
        {
            var evidenceExpander = new Expander
            {
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                FontSize = (double)FindResource("FontSizeCaption"),
                IsExpanded = false,
                Margin = new Thickness(0, 2, 0, 0),
            };
            Word(() => AutomationProperties.SetName(evidenceExpander, string.Format(L("ToolAuditEvidenceFor"), check.Id)));

            var evidenceHeader = new TextBlock
            {
                FontSize = (double)FindResource("FontSizeCaption"),
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
            };
            Word(() => evidenceHeader.Text = DescribeEvidenceCount(_localizer, check.Evidence.Count));
            evidenceExpander.Header = evidenceHeader;

            var evidencePanel = new StackPanel();
            foreach (var ev in check.Evidence)
            {
                var evBorder = new Border
                {
                    Background = (Brush)FindResource("SurfaceBrush"),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 2, 0, 2),
                };

                var evStack = new StackPanel();
                var evHost = new TextBlock
                {
                    Text = ev.Host,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = (double)FindResource("FontSizeCaption"),
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                };
                evStack.Children.Add(evHost);

                var evDetail = new TextBlock
                {
                    FontSize = (double)FindResource("FontSizeCaption"),
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                };
                Word(() => evDetail.Text = ev.Detail);
                evStack.Children.Add(evDetail);

                if (!string.IsNullOrWhiteSpace(ev.RawData))
                {
                    var evRaw = new TextBox
                    {
                        IsReadOnly = true,
                        FontSize = (double)FindResource("FontSizeSmallCaption"),
                        FontFamily = (System.Windows.Media.FontFamily)FindResource("FontFamilyMonospace"),
                        Foreground = (Brush)FindResource("TextSecondaryBrush"),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        TextWrapping = TextWrapping.Wrap,
                        MaxHeight = 100,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Margin = new Thickness(0, 2, 0, 0),
                    };
                    Word(() =>
                    {
                        // Writing a text box again drops its selection and scroll: only when it changed.
                        string raw = ev.RawData;
                        if (evRaw.Text != raw)
                        {
                            evRaw.Text = raw;
                        }

                        AutomationProperties.SetName(evRaw, string.Format(L("ToolAuditRawDataFor"), ev.Host));
                    });
                    evStack.Children.Add(evRaw);
                }

                evBorder.Child = evStack;
                evidencePanel.Children.Add(evBorder);
            }

            evidenceExpander.Content = evidencePanel;
            detailsPanel.Children.Add(evidenceExpander);
        }

        Grid.SetColumn(detailsPanel, 1);
        grid.Children.Add(detailsPanel);

        var cardBorder = new Border
        {
            Child = grid,
            Background = (Brush)FindResource("CardBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)FindResource("CornerRadiusSm"),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 2, 0, 2),
        };
        Word(() => AutomationProperties.SetName(cardBorder, $"{check.Id} {GetStatusLabel(check.Status)}"));

        return cardBorder;
    }

    // ── Export handlers ──────────────────────────────────────────────

    private void OnExportHtmlClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null) return;

        var dialog = new SaveFileDialog
        {
            Filter = L("FileDialogHtmlFilter"),
            FileName = $"SecNumCloud_Audit_{DateTime.Now:yyyyMMdd_HHmmss}.html",
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var html = BuildHtmlReport(_lastReport, _localizer);
            File.WriteAllText(dialog.FileName, html, Encoding.UTF8);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SecNumCloud HTML export failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string message = ex.Message;
            ShowInlineError(() => string.Format(L("StatusExportFailed"), message));
        }
    }

    private void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null) return;

        var dialog = new SaveFileDialog
        {
            Filter = L("FileDialogCsvFilter"),
            FileName = $"SecNumCloud_Evidence_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var csv = CsvEvidenceExporter.Generate(_lastReport);
            File.WriteAllText(dialog.FileName, csv, Encoding.UTF8);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SecNumCloud CSV export failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string message = ex.Message;
            ShowInlineError(() => string.Format(L("StatusExportFailed"), message));
        }
    }

    private void OnExportDrawioClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport?.NetworkSnapshot is not NetworkScanSnapshot snapshot) return;

        var dialog = new SaveFileDialog
        {
            Filter = L("FileDialogDrawioSaveFilter"),
            FileName = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"SecNumCloud_Network_{DateTime.Now:yyyyMMdd_HHmmss}.drawio"),
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var xml = DrawIoExporter.Generate(snapshot, L);
            File.WriteAllText(dialog.FileName, xml, Encoding.UTF8);
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"SecNumCloud Draw.io export failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            string message = ex.Message;
            ShowInlineError(() => string.Format(L("StatusExportFailed"), message));
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private string GetStatusLabel(AuditStatus status) => status switch
    {
        AuditStatus.Pass => L("ToolAuditPass"),
        AuditStatus.Warning => L("ToolAuditWarn"),
        AuditStatus.Fail => L("ToolAuditFail"),
        AuditStatus.Error => L("ToolAuditError"),
        AuditStatus.Skipped => L("ToolAuditSkipped"),
        _ => status.ToString(),
    };

    private Brush GetStatusBrush(AuditStatus status) => status switch
    {
        AuditStatus.Pass => (Brush)FindResource("SuccessBrush"),
        AuditStatus.Warning => (Brush)FindResource("WarningBrush"),
        AuditStatus.Fail => (Brush)FindResource("ErrorBrush"),
        AuditStatus.Error => (Brush)FindResource("ErrorBrush"),
        AuditStatus.Skipped => (Brush)FindResource("TextDisabledBrush"),
        _ => (Brush)FindResource("TextDisabledBrush"),
    };

    /// <summary>Shown in place of the percentage when no check could be scored.</summary>
    private const string NoScoreText = "-";

    private Brush GetComplianceBrush(int percent) => percent switch
    {
        >= 80 => (Brush)FindResource("SuccessTextBrush"),
        >= 50 => (Brush)FindResource("WarningTextBrush"),
        _ => (Brush)FindResource("ErrorTextBrush"),
    };

    private string FormatDuration(TimeSpan ts)
        => DurationFormatter.FormatWithTenths(ts, L, CultureInfo.CurrentCulture);

    private void ShowInlineError(Func<string> describe)
    {
        _describeError = describe;
        TxtError.Text = describe();
        TxtError.Visibility = Visibility.Visible;
    }

    private void HideInlineError()
    {
        _describeError = null;
        TxtError.Text = string.Empty;
        TxtError.Visibility = Visibility.Collapsed;
    }

    private void RestoreContentState()
    {
        var hasResults = _lastReport is not null;
        ComplianceBadgePanel.Visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
        ResultsScroller.Visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = hasResults ? Visibility.Collapsed : Visibility.Visible;
    }

    private string L(string key) => _localizer?[key] ?? key;

    /// <summary>The footer line naming how many checks the audit performed.</summary>
    internal static string DescribeCheckCount(LocalizationManager? localizer, int count) =>
        localizer?.FormatCount(count, "ToolAuditCheckCountOne", "ToolAuditCheckCount", count) ?? "ToolAuditCheckCount";

    /// <summary>The standalone HTML report, written in the interface language and declaring it.</summary>
    internal static string BuildHtmlReport(AuditReport report, LocalizationManager? localizer) =>
        HtmlReportGenerator.Generate(report, key => localizer?[key] ?? key, localizer?.CurrentLocale);

    /// <summary>The line under the scope box once subnets were detected through a gateway.</summary>
    internal static string DescribeDetectedSubnets(LocalizationManager? localizer, int count, string gatewayName) =>
        localizer?.FormatCount(count, "ToolSubnetDetectedOne", "ToolSubnetDetected", count, gatewayName)
            ?? "ToolSubnetDetected";

    /// <summary>The line under the scope box when it holds a list of hosts.</summary>
    internal static string DescribeDetectedHosts(LocalizationManager? localizer, int count) =>
        localizer?.FormatCount(count, "ToolAuditDetectedHostsOne", "ToolAuditDetectedHosts", count)
            ?? "ToolAuditDetectedHosts";

    /// <summary>The header of a check's evidence expander.</summary>
    internal static string DescribeEvidenceCount(LocalizationManager? localizer, int count) =>
        localizer?.FormatCount(count, "ToolAuditEvidenceCountOne", "ToolAuditEvidenceCount", count)
            ?? "ToolAuditEvidenceCount";

    public bool CanClose() => !_isAuditing;

    private void ReportRouteStatus(string message)
    {
        // Written once: a language change must not put an older error back over it.
        _describeError = null;
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    /// <summary>The line under the scope while a gateway is selected.</summary>
    internal const string GatewayChecksLocalKey = "ToolAuditGatewayChecksLocal";

    /// <summary>
    /// The label of the gateway picker. Not the shared "Route via" label of the network tools:
    /// this tool routes nothing through the gateway, it only asks it for subnets.
    /// </summary>
    internal const string SubnetsFromKey = "ToolAuditSubnetsFrom";

    // A chapter's three counts differ by mark as well as by colour, so a reader who cannot
    // tell the success green from the failure red still tells the counts apart.
    internal const string PassSymbol = "✓";
    internal const string WarnSymbol = "⚠";
    internal const string FailSymbol = "✗";

    /// <summary>The text of one count in a chapter header: its mark, then the count.</summary>
    internal static string CountLabel(string symbol, int count) =>
        string.Create(CultureInfo.CurrentCulture, $"{symbol} {count}");

    private void OnLocaleChanged(string _)
    {
        if (_disposed) return;
        ApplyLocalization();
        _routeSelector?.Relocalize();
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            TxtHelpContent.Text = L("ToolHelpSECNUMCLOUD").Replace("\\n", "\n");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _routeSelector?.Dispose();
        StopAudit();
        GC.SuppressFinalize(this);
    }
}
