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
/// The view is read as source: it can only be built by the running application.
/// </summary>
public sealed class PasswordGeneratorLanguageSourceTests
{
    [Theory]
    [InlineData("CmbMode", "FillList(CmbMode, modes);")]
    [InlineData("CmbSylCase", "FillList(CmbSylCase, cases);")]
    [InlineData("CmbSylPlacement", "FillList(CmbSylPlacement, placements);")]
    [InlineData("CmbPpPlacement", "FillList(CmbPpPlacement, placements);")]
    [InlineData("CmbPpLanguage", "FillList(CmbPpLanguage, languages);")]
    [InlineData("CmbLeetCase", "FillList(CmbLeetCase, cases);")]
    [InlineData("CmbPpCase", "FillList(CmbPpCase, cases);")]
    [InlineData("CmbLeetPlacement", "FillList(CmbLeetPlacement, placements);")]
    [InlineData("CmbLeetLanguage", "FillList(CmbLeetLanguage, languages);")]
    [InlineData("CmbEntropyFloor", "FillList(CmbEntropyFloor, floors);")]
    [InlineData("CmbClipboardDelay", "FillList(CmbClipboardDelay, delays);")]
    public void EveryList_IsFilledWithEntriesThatCanBeRenamed(string list, string fill)
    {
        string populate = ViewMethod("private void PopulateComboBoxes()");

        SourceStatements.AssertStatementChain(populate, fill);
        Assert.DoesNotContain(list + ".Items.Add", populate, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingTheLists_LeavesTheirContentAndChoiceAlone()
    {
        SourceStatements.AssertStatementChain(
            ViewMethod("private void ApplyLocalization()"), "RenameListEntries();");
        SourceStatements.AssertStatementChain(
            ViewMethod("private void RenameListEntries()"), "foreach (", "NameEntry(item, label());");

        string rename = ViewMethod("private void RenameListEntries()");
        Assert.DoesNotContain("Items.", rename, StringComparison.Ordinal);
        Assert.DoesNotContain("Selected", rename, StringComparison.Ordinal);
    }

    [Fact]
    public void ALanguageChange_WordsTheViewModelTextsAgainWithoutAnnouncingThem()
    {
        string onLocaleChanged = ViewMethod("private void OnLocaleChanged(");

        SourceStatements.AssertStatementChain(onLocaleChanged, "_rewritingLanguage = true;");
        SourceStatements.AssertStatementChain(onLocaleChanged, "try", "_vm.RefreshLocalizedTexts();");
        SourceStatements.AssertStatementChain(onLocaleChanged, "finally", "_rewritingLanguage = false;");
        SourceStatements.AssertStatementChain(
            ViewMethod("private void AnnounceChange("), "if (_rewritingLanguage)", "return;");
        Assert.DoesNotContain("Generate", onLocaleChanged, StringComparison.Ordinal);
        Assert.DoesNotContain("_vm.Initialize", onLocaleChanged, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RenameCaseBlockButtons();")]
    [InlineData("RenamePlacementCursors();")]
    [InlineData("RenameCopyButtons(HistoryList);")]
    [InlineData("RenameCopyButtons(BatchList);")]
    public void ALanguageChange_RenamesTheControlsBuiltByCode(string statement)
        => SourceStatements.AssertStatementChain(ViewMethod("private void OnLocaleChanged("), statement);

    [Theory]
    [InlineData("WriteKeyboardHint();", "KeyboardHintText.Text")]
    [InlineData("WriteBatchLabel();", "BatchLabel.Text")]
    [InlineData("NameStrengthBar();", "StrengthBar,")]
    public void TheLabelsThatCarryAState_AreWrittenFromIt(string statement, string directWrite)
    {
        string applyLocalization = ViewMethod("private void ApplyLocalization()");

        SourceStatements.AssertStatementChain(applyLocalization, statement);
        Assert.DoesNotContain(directWrite, applyLocalization, StringComparison.Ordinal);
    }

    [Fact]
    public void ASuccessfulExport_ForgetsTheEarlierFailure()
        => SourceStatements.AssertStatementChain(
            ViewMethod("private void OnBatchExport("), "try", "ForgetBatchExportFailure();");

    [Fact]
    public void ANewBatch_ForgetsTheFailedExportOfTheOneBefore()
        => SourceStatements.AssertStatementChain(
            ViewMethod("private void OnVmPropertyChanged("),
            "else if (string.Equals(e.PropertyName, nameof(PasswordGeneratorViewModel.GeneratedPassword)",
            "ForgetBatchExportFailure();");

    [Fact]
    public void ForgettingAFailedExport_WritesTheBatchTitleBack()
    {
        string method = ViewMethod("private void ForgetBatchExportFailure()");

        SourceStatements.AssertStatementChain(method, "_batchExportFailure = null;");
        SourceStatements.AssertStatementChain(method, "WriteBatchLabel();");
    }

    private static string ViewMethod(string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", "PasswordGeneratorView.xaml.cs"),
        signature);
}
