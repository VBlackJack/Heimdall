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

using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The view is read as source: initializing it opens the user's scan history and knowledge base.
/// </summary>
public sealed class NetworkCartographyLanguageSourceTests
{
    private const string RefreshTextsStatement = "_vm.RefreshLocalizedTexts();";
    private const string RefreshViewStatement = "RefreshUiFromVm();";

    [Fact]
    public void ALanguageChange_RewritesTheViewModelTextsBeforeShowingThem()
    {
        string method = ViewMethod("private void OnLocaleChanged(");

        string fromTexts = SourceStatements.AssertStatementChain(method, RefreshTextsStatement);

        SourceStatements.AssertStatementChain("{" + fromTexts, RefreshViewStatement);
        // Refilling the history list would drop the chosen comparison.
        Assert.DoesNotContain("PopulateHistory", method, StringComparison.Ordinal);
    }

    [Fact]
    public void ALanguageChange_RenamesTheNoComparisonEntryInPlace()
    {
        string method = ViewMethod("private void ApplyLocalization()");

        SourceStatements.AssertStatementChain(
            method,
            "if (CmbHistory.Items.Count > 0",
            "noComparison.Content = L(LocaleKeyNoComparison);");

        Assert.DoesNotContain("CmbHistory.Items.Clear", method, StringComparison.Ordinal);
        Assert.DoesNotContain("CmbHistory.SelectedIndex", method, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("_routeSelector?.Relocalize();")]
    [InlineData("RewriteRowTexts();")]
    public void ALanguageChange_RewritesTheRouteListAndTheRows(string statement)
        => SourceStatements.AssertStatementChain(ViewMethod("private void OnLocaleChanged("), statement);

    [Fact]
    public void RewritingTheRows_KeepsTheRowsThemselves()
    {
        string method = ViewMethod("private void RewriteRowTexts()");

        SourceStatements.AssertStatementChain(method, "for (", "row.TakeTranslatedTexts(fresh);");
        Assert.DoesNotContain("_results.Clear", method, StringComparison.Ordinal);
        Assert.DoesNotContain("_results.Add", method, StringComparison.Ordinal);
    }

    [Fact]
    public void TheViewWritesTheStatusLine_OnlyInAWayThatCanFollowTheLanguage()
    {
        string logic = SourceStatements.Logic(
            "src", "Heimdall.App", "Views", "Tools", "NetworkCartographyView.xaml.cs");

        // The one plain write is the route selector's sentence, which arrives already worded.
        SourceStatements.AssertStatementChain(
            ViewMethod("private void ReportRouteStatus("), "_vm.StatusText = message;");
        Assert.Equal(1, logic.Split("_vm.StatusText =").Length - 1);
        Assert.Equal(8, logic.Split("_vm.ShowStatus(").Length - 1);
    }

    [Fact]
    public void ChoosingNoComparison_ClearsTheComparisonInTheViewModel()
    {
        string method = ViewMethod("private void OnHistorySelected(");

        SourceStatements.AssertStatementChain(
            method,
            "if (CmbHistory.SelectedIndex <= 0 || _vm.LastSnapshot is null)",
            "_vm.ClearComparison();");
    }

    private static string ViewMethod(string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", "NetworkCartographyView.xaml.cs"),
        signature);
}
