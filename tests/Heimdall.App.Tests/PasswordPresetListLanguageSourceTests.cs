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
public sealed class PasswordPresetListLanguageSourceTests
{
    private const string RenameStatement = "RenamePresetList();";

    [Fact]
    public void ALanguageChange_GoesThroughApplyLocalizationWithoutRebuildingThePresets()
    {
        string onLocaleChanged = ViewMethod("private void OnLocaleChanged(");
        string applyLocalization = ViewMethod("private void ApplyLocalization()");

        SourceStatements.AssertStatementChain(onLocaleChanged, "ApplyLocalization();");
        SourceStatements.AssertStatementChain(applyLocalization, RenameStatement);

        Assert.DoesNotContain("RebuildPresetList", onLocaleChanged, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildPresetList", applyLocalization, StringComparison.Ordinal);
        Assert.DoesNotContain("PopulateComboBoxes", onLocaleChanged, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingThePresets_LeavesTheListAndItsSelectionAlone()
    {
        string rename = ViewMethod("private void RenamePresetList()");

        SourceStatements.AssertStatementChain(rename, "foreach (", "item.Content = label;");
        SourceStatements.AssertStatementChain(
            rename, "foreach (", "System.Windows.Automation.AutomationProperties.SetName(item, label);");
        SourceStatements.AssertStatementChain(rename, "ShowPresetsSavedElsewhere();");

        Assert.DoesNotContain("Items.Clear", rename, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedIndex", rename, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryTranslatedEntry_IsRecordedForTheNextLanguageChange()
    {
        SourceStatements.AssertStatementChain(
            ViewMethod("private void AddLocalizedPresetHeader("),
            "_translatedPresetItems.Add((header, labelKey));");
        SourceStatements.AssertStatementChain(
            ViewMethod("private void AddLocalizedPresetItem("),
            "_translatedPresetItems.Add((AddPresetItem(L(labelKey), entry), labelKey));");
    }

    private static string ViewMethod(string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", "PasswordGeneratorView.xaml.cs"),
        signature);
}
