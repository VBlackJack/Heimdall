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
    [InlineData("FirewallTesterView")]
    [InlineData("SmbEnumeratorView")]
    [InlineData("SnmpWalkerView")]
    [InlineData("TcpTracerouteView")]
    public void ALanguageChange_OnlyRewritesTexts(string view)
    {
        string method = Method(view, "private void OnLocaleChanged(");

        SourceStatements.AssertStatementChain(method, "ApplyLocalization();");
        SourceStatements.AssertStatementChain(method, "_routeSelector?.Relocalize();");
        Assert.Contains("_viewState.RewriteError(", method, StringComparison.Ordinal);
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

        string heatmap = Method("FirewallTesterView", "private void BuildHeatmap(");
        Assert.Contains("AddHeatmapText(() => System.Windows.Automation", heatmap, StringComparison.Ordinal);
        Assert.Contains("AddHeatmapText(() => ApplyCellTexts(", heatmap, StringComparison.Ordinal);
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
        string markup = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "TcpTracerouteView.xaml"));

        Assert.Contains("Path=\"[ToolTraceStatusReply]\"", markup, StringComparison.Ordinal);
        Assert.Contains("{StaticResource HopAccessibleRowNameConverter}", markup, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "{Binding Status, Converter={StaticResource HopStatusToTextConverter}}",
            markup,
            StringComparison.Ordinal);
    }

    private static string Method(string view, string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", view + ".xaml.cs"),
        signature);
}
