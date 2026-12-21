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
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The paste confirmation says why it is shown.
/// </summary>
public sealed class PasteConfirmDialogViewModelTests
{
    [Fact]
    public async Task ControlCharacters_HaveTheirOwnTitleAndSayHowMany()
    {
        LocalizationManager localizer = await LoadEnglishAsync();

        PasteConfirmDialogViewModel viewModel =
            new(PasteRisk.ControlCharacters, "a\\u{000f}", localizer, controlCharacterCount: 3);

        Assert.Equal(localizer["PasteControlCharactersTitle"], viewModel.Title);
        Assert.Equal(localizer.Format("PasteControlCharactersMessage", 3), viewModel.Message);
        Assert.False(viewModel.IsDangerous);
    }

    [Fact]
    public async Task DangerousCommandWithControlCharacters_WarnsAboutBoth()
    {
        LocalizationManager localizer = await LoadEnglishAsync();

        PasteConfirmDialogViewModel viewModel =
            new(PasteRisk.Dangerous, "reboot", localizer, controlCharacterCount: 1);

        Assert.Equal(localizer["PasteWarningTitle"], viewModel.Title);
        Assert.Contains(localizer.Format("PasteControlCharactersMessage", 1), viewModel.Message, StringComparison.Ordinal);
        Assert.Contains(localizer["PasteWarningMessage"], viewModel.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MultiLineTextWithControlCharacters_AlsoSaysThatLinesRun()
    {
        LocalizationManager localizer = await LoadEnglishAsync();

        PasteConfirmDialogViewModel viewModel =
            new(PasteRisk.ControlCharacters, "echo a\n\\u{000c}echo b", localizer, controlCharacterCount: 1);

        Assert.Contains(localizer.Format("PasteControlCharactersMessage", 1), viewModel.Message, StringComparison.Ordinal);
        Assert.Contains(localizer.Format("PasteMultiLineMessage", 2), viewModel.Message, StringComparison.Ordinal);
    }

    private static async Task<LocalizationManager> LoadEnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }
}
