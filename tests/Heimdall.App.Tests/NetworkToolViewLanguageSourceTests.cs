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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The wiring of four network tool views to a language change, read as source: what each one
/// writes again, and what it must not run, since that would reset rows, panels or focus.
/// </summary>
public sealed class NetworkToolViewLanguageSourceTests
{
    private const string Initialize = "public void Initialize(ToolContext? context, LocalizationManager? localizer)";
    private const string Dispose = "public void Dispose()";
    private const string OnLocaleChanged = "private void OnLocaleChanged(string _)";
    private const string ApplyLocalization = "private void ApplyLocalization()";

    [Theory]
    [InlineData("ArpMonitorView.xaml.cs")]
    [InlineData("BannerGrabberView.xaml.cs")]
    [InlineData("CertInspectorView.xaml.cs")]
    [InlineData("DefaultCredentialView.xaml.cs")]
    public void TheViewListensWhileItIsOpen(string file)
    {
        SourceStatements.AssertStatementChain(
            Method(file, Initialize), "if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;");
        SourceStatements.AssertStatementChain(
            Method(file, Dispose), "if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;");
    }

    [Theory]
    [InlineData("ArpMonitorView.xaml.cs", "_vm.RefreshLocalizedTexts();")]
    [InlineData("ArpMonitorView.xaml.cs", "TxtAlertMessage.SetCurrentValue(TextBlock.TextProperty, _vm.AlertMessage);")]
    [InlineData("BannerGrabberView.xaml.cs", "try", "_vm.RefreshLocalizedTexts();")]
    [InlineData("BannerGrabberView.xaml.cs", "TxtProgressCount.Text = _vm.ProgressCountText;")]
    [InlineData("BannerGrabberView.xaml.cs", "_routeSelector?.Relocalize();")]
    [InlineData("CertInspectorView.xaml.cs", "try", "_vm.RefreshLocalizedTexts();")]
    [InlineData("CertInspectorView.xaml.cs", "TxtError.Text = _vm.ErrorMessage;")]
    [InlineData("CertInspectorView.xaml.cs", "TxtProgressCount.Text = _vm.ProgressCount;")]
    [InlineData("CertInspectorView.xaml.cs", "TxtScanSummary.Text = _vm.ShowScanResults")]
    [InlineData("CertInspectorView.xaml.cs", "if (_vm.ShowSingleResult && _vm.SingleResult is not null)", "WriteSingleResultTexts(_vm.SingleResult);")]
    [InlineData("CertInspectorView.xaml.cs", "foreach (var card in ScanResultsList.Items.OfType<CertScanResultItem>())", "card.Localize(_localizer);")]
    [InlineData("CertInspectorView.xaml.cs", "_routeSelector?.Relocalize();")]
    [InlineData("DefaultCredentialView.xaml.cs", "try", "_vm.RefreshLocalizedTexts();")]
    [InlineData("DefaultCredentialView.xaml.cs", "TxtProgressStatus.Text = _vm.ProgressStatus;")]
    [InlineData("DefaultCredentialView.xaml.cs", "TxtSummary.Text = _vm.SummaryText;")]
    [InlineData("DefaultCredentialView.xaml.cs", "TxtError.Text = _viewError?.Value ?? _vm.ErrorMessage;")]
    [InlineData("DefaultCredentialView.xaml.cs", "foreach (var row in ResultsGrid.Items.OfType<DefaultCredentialResultRow>())", "row.Localize(L);")]
    [InlineData("DefaultCredentialView.xaml.cs", "_routeSelector?.Relocalize();")]
    public void ALanguageChangeWritesTheText(string file, params string[] statementChain)
    {
        SourceStatements.AssertStatementChain(Method(file, OnLocaleChanged), statementChain);
    }

    [Theory]
    [InlineData("ArpMonitorView.xaml.cs")]
    [InlineData("BannerGrabberView.xaml.cs")]
    [InlineData("CertInspectorView.xaml.cs")]
    [InlineData("DefaultCredentialView.xaml.cs")]
    public void ALanguageChangeRebuildsAndStartsNothing(string file)
    {
        string method = Method(file, OnLocaleChanged);

        SourceStatements.AssertStatementChain(method, "ApplyLocalization();");
        foreach (string forbidden in new[]
        {
            "RefreshUiFromVm", "SyncViewShell", "ProjectResults", "ProjectScanResults", "ItemsSource",
            "Focus", ".Initialize(", "Async", "ShowError(", "Announce",
        })
        {
            Assert.DoesNotContain(forbidden, method, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("BannerGrabberView.xaml.cs", "if (_relocalizing)")]
    [InlineData("CertInspectorView.xaml.cs", "if (_disposed || _relocalizing)")]
    [InlineData("DefaultCredentialView.xaml.cs", "if (_disposed || _relocalizing)")]
    public void TheViewModelsNewWordingDoesNotRebuildTheView(string file, string guard)
    {
        SourceStatements.AssertStatementChain(Method(file, OnLocaleChanged), "_relocalizing = true;");
        SourceStatements.AssertStatementChain(
            Method(file, "private void OnVmPropertyChanged("), guard, "return;");
    }

    [Theory]
    [InlineData("BannerGrabberView.xaml.cs", "UpdateGrabButtonLabel();", "BtnGrab.Content")]
    [InlineData("CertInspectorView.xaml.cs", "UpdateCheckButtonLabel();", "BtnCheck.Content")]
    [InlineData("DefaultCredentialView.xaml.cs", "UpdateScanButtonLabel();", "BtnScan.Content")]
    public void TheWorkButtonIsWordedByItsState(string file, string statement, string directWrite)
    {
        string method = Method(file, ApplyLocalization);

        SourceStatements.AssertStatementChain(method, statement);
        Assert.DoesNotContain(directWrite, method, StringComparison.Ordinal);
    }

    [Fact]
    public void TheArpViewForgetsItsOwnErrorOnlyWhereItLeavesTheScreen()
    {
        const string Forget = "_viewError = null;";
        string method = Method("ArpMonitorView.xaml.cs", "private void SyncViewShell()");

        SourceStatements.AssertStatementChain(method, "if (_vm.IsRefreshing)", Forget);
        SourceStatements.AssertStatementChain(method, "if (_vm.HasError)", Forget);
        SourceStatements.AssertStatementChain(method, "else", Forget);

        // Showing the results leaves the error on screen: nothing forgets it on the way there.
        Assert.False(ViewSource.IsStatementOfTheMethodBody(method, Forget));
        string shown = SourceStatements.AssertStatementChain(method, "if (_vm.HasResults)");
        string otherwise = SourceStatements.AssertStatementChain(method, "else");
        Assert.DoesNotContain("_viewError", shown[..^otherwise.Length], StringComparison.Ordinal);
    }

    [Fact]
    public void TheCsvFileIsNamedAfterTheScannedHost()
    {
        SourceStatements.AssertStatementChain(
            Method("CertInspectorView.xaml.cs", "private void OnExportCsvClick("),
            "string scannedHost = CertInspectorEngine.SanitizeFileName(_vm.ScannedHost);");
    }

    [Fact]
    public void AnEmptyScanIsWordedWithTheOtherLabels()
    {
        SourceStatements.AssertStatementChain(
            Method("CertInspectorView.xaml.cs", ApplyLocalization), "TxtScanNoResults.Text = L(");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheEmptyScanSentenceExistsInEveryLanguage(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

        Assert.NotEqual("ToolCertScanNoResults", localizer["ToolCertScanNoResults"]);
    }

    private static string Method(string file, string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", file), signature);
}
