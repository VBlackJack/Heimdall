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
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The views are read as source: they cannot be built without the application resources.
/// </summary>
public sealed class NetworkToolLanguageSourceTests
{
    private const string Unsubscribe = "if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;";
    private const string Subscribe = "if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;";

    [Theory]
    [InlineData("FirewallTesterView")]
    [InlineData("SmbEnumeratorView")]
    [InlineData("SnmpWalkerView")]
    [InlineData("TcpTracerouteView")]
    public void TheView_FollowsTheLanguageFromInitializeToDispose(string view)
    {
        SourceStatements.AssertStatementChain(Method(view, "public void Initialize("), Unsubscribe);
        SourceStatements.AssertStatementChain(Method(view, "public void Initialize("), Subscribe);
        SourceStatements.AssertStatementChain(Method(view, "public void Dispose()"), Unsubscribe);
    }

    [Theory]
    [InlineData("FirewallTesterView", "_viewState.RewriteError(_viewError?.Value ?? _routeNotice ?? _vm.ErrorText);")]
    [InlineData("SmbEnumeratorView", "_viewState.RewriteError(_viewError?.Value ?? _vm.ErrorMessage);")]
    [InlineData("SnmpWalkerView", "_viewState.RewriteError(_viewError?.Value ?? _vm.ErrorText);")]
    [InlineData("TcpTracerouteView", "if (_shownError is not null)", "_viewState.RewriteError(_shownError.Value);")]
    public void ALanguageChange_OnlyRewritesTexts(string view, params string[] errorRewrite)
    {
        string method = Method(view, "private void OnLocaleChanged(");

        SourceStatements.AssertStatementChain(method, "ApplyLocalization();");
        SourceStatements.AssertStatementChain(method, "_routeSelector?.Relocalize();");
        SourceStatements.AssertStatementChain(method, errorRewrite);
        Assert.DoesNotContain("ShowError(", method, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshUiFromVm", method, StringComparison.Ordinal);
        Assert.DoesNotContain("BuildHeatmap", method, StringComparison.Ordinal);
        Assert.DoesNotContain("_vm.Initialize", method, StringComparison.Ordinal);
        Assert.DoesNotContain("Focus()", method, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FirewallTesterView", "_relocalizing")]
    [InlineData("SmbEnumeratorView", "_vm.IsRelocalizing")]
    [InlineData("SnmpWalkerView", "_relocalizing")]
    [InlineData("TcpTracerouteView", "_relocalizing")]
    public void ARewordedViewModelText_IsNotShownAsANewEvent(string view, string mark)
    {
        SourceStatements.AssertStatementChain(
            Method(view, "private void OnVmPropertyChanged("),
            $"if ({mark})",
            "return;");
    }

    [Theory]
    [InlineData("FirewallTesterView", "ApplyTestButtonText();", "BtnTest.Content", "LblSummary")]
    [InlineData("SmbEnumeratorView", "ApplyBusyButtonState();", "BtnEnumerate.Content", "TxtStatus")]
    [InlineData("SnmpWalkerView", "ApplyWalkButtonText();", "BtnWalk.Content", "TxtStatus")]
    [InlineData("TcpTracerouteView", "ApplyTraceButtonText();", "BtnTrace.Content", "TxtStatus")]
    public void TheLabels_KeepTheRunningButtonAndTheResultLine(
        string view, string buttonText, string idleWrite, string resultLine)
    {
        string method = Method(view, "private void ApplyLocalization()");

        SourceStatements.AssertStatementChain(method, buttonText);
        Assert.DoesNotContain(idleWrite, method, StringComparison.Ordinal);
        Assert.DoesNotContain(resultLine, method, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHeatmap_KeepsHowToWriteItsTexts()
    {
        SourceStatements.AssertStatementChain(
            Method("FirewallTesterView", "private void OnLocaleChanged("),
            "foreach (Action rewrite in _heatmapTexts)",
            "rewrite();");

        const string columns = "for (var column = 0; column < ports.Count; column++)";
        string heatmap = Method("FirewallTesterView", "private void BuildHeatmap(");
        SourceStatements.AssertStatementChain(
            heatmap,
            columns,
            "AddHeatmapText(() => System.Windows.Automation.AutomationProperties.SetName(");
        SourceStatements.AssertStatementChain(
            heatmap,
            "for (var row = 0; row < hosts.Count; row++)",
            columns,
            "AddHeatmapText(() => ApplyCellTexts(cell, host, port, result));");
    }

    [Fact]
    public void TheCommunityResults_AreWordedAgain()
    {
        SourceStatements.AssertStatementChain(
            Method("SnmpWalkerView", "private void OnLocaleChanged("),
            "RelabelCommunityResults();");
    }

    [Fact]
    public void TheHopStatusTexts_AreBoundToTheLanguage()
    {
        XDocument markup = XDocument.Load(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "TcpTracerouteView.xaml"));
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        XElement status = Assert.Single(
            markup.Descendants(ui + "MultiBinding"),
            binding => (string?)binding.Attribute("Converter") == "{StaticResource HopStatusToTextConverter}");
        Assert.Equal(ui + "TextBlock.Text", status.Parent!.Name);
        Assert.Equal(
            ["Status", "[ToolTraceStatusReply]"],
            status.Elements(ui + "Binding").Select(binding => (string?)binding.Attribute("Path")));
        Assert.Equal(
            "{x:Static loc:LocalizationSource.Instance}",
            (string?)status.Elements(ui + "Binding").Last().Attribute("Source"));

        XElement rowName = Assert.Single(
            markup.Descendants(ui + "Setter"),
            setter => (string?)setter.Attribute("Property") == "AutomationProperties.Name"
                && setter.Descendants(ui + "MultiBinding").Any());
        Assert.Equal(
            "{StaticResource HopAccessibleRowNameConverter}",
            (string?)rowName.Descendants(ui + "MultiBinding").Single().Attribute("Converter"));

        Assert.DoesNotContain(
            markup.Descendants().Attributes(),
            attribute => attribute.Value == "{Binding Status, Converter={StaticResource HopStatusToTextConverter}}");
    }

    private static string Method(string view, string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", view + ".xaml.cs"),
        signature);
}
