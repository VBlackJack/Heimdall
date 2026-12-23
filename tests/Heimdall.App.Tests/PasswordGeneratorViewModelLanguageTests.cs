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
using System.Text.Json;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A language change words the generator's texts again and touches nothing else. Passwords are
/// compared with <see cref="Assert.True(bool, string)"/> so that a failure never prints one.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class PasswordGeneratorViewModelLanguageTests : IDisposable
{
    private const string TypedSpecials = "!? !";

    private readonly CredentialProtectorStateScope _protectorState = new();

    private readonly string _presetsDirectoryPath = Path.Combine(
        Path.GetTempPath(), nameof(PasswordGeneratorViewModelLanguageTests), Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _protectorState.Dispose();

        if (Directory.Exists(_presetsDirectoryPath))
        {
            Directory.Delete(_presetsDirectoryPath, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ALanguageChange_GeneratesNothingAndKeepsEverySetting(int mode)
    {
        var (sut, localizer) = await CreateAsync();
        sut.SelectedModeIndex = mode;
        sut.CustomSpecials = TypedSpecials;
        sut.PassphraseLanguageIndex = 2;
        sut.BatchCount = 3;
        string password = sut.GeneratedPassword;
        string batch = string.Join('\n', sut.GeneratedBatch);
        string history = string.Join('\n', sut.PasswordHistory);
        string settings = JsonSerializer.Serialize(sut.SnapshotCurrentPreset("settings"));
        int generations = 0;
        int settingsChanges = 0;
        sut.GeneratedBatch.CollectionChanged += (_, _) => generations++;
        sut.SettingsChanged += (_, _) => settingsChanges++;

        foreach (string locale in new[] { "fr", "en" })
        {
            await localizer.SwitchLocaleAsync(locale);
            sut.RefreshLocalizedTexts();
        }

        Assert.Equal(0, generations);
        Assert.Equal(0, settingsChanges);
        Assert.True(string.Equals(password, sut.GeneratedPassword, StringComparison.Ordinal), "the password changed");
        Assert.True(string.Equals(batch, string.Join('\n', sut.GeneratedBatch), StringComparison.Ordinal), "the batch changed");
        Assert.True(string.Equals(history, string.Join('\n', sut.PasswordHistory), StringComparison.Ordinal), "the history changed");
        Assert.True(
            string.Equals(settings, JsonSerializer.Serialize(sut.SnapshotCurrentPreset("settings")), StringComparison.Ordinal),
            "a setting changed");
    }

    [Fact]
    public async Task ALanguageChange_WordsTheTextsAboutThePasswordAgain()
    {
        var (sut, localizer) = await CreateAsync();
        sut.CustomSpecials = TypedSpecials;
        sut.Length = 4;
        var raised = new List<string?>();
        sut.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        await AssertFollowsAsync(
            sut,
            localizer,
            () => sut.StrengthText,
            () => sut.CrackTimeText,
            () => sut.CrackTimeAssumptionText,
            () => sut.IssuesText,
            () => sut.WordListSummaryText,
            () => sut.CustomSpecialsNotice);

        Assert.Contains(nameof(PasswordGeneratorViewModel.CustomSpecialsNotice), raised);
        Assert.Contains(nameof(PasswordGeneratorViewModel.PresetsUnreadableNotice), raised);
    }

    [Fact]
    public async Task ALanguageChange_WordsBothMinimumStrengthNoticesAgain()
    {
        var (sut, localizer) = await CreateAsync();
        sut.Length = 4;
        sut.EntropyFloorIndex = PasswordGeneratorViewModel.EntropyFloorChoices.Length - 1;
        await AssertFollowsAsync(sut, localizer, () => sut.FloorSearchNoticeText);

        // A length moved by hand under the minimum is raised for the generation only.
        sut.Length = 4;
        Assert.Empty(sut.FloorSearchNoticeText);
        await AssertFollowsAsync(sut, localizer, () => sut.FloorNoticeText);
        Assert.Empty(sut.FloorSearchNoticeText);
    }

    [Fact]
    public async Task ALanguageChange_WordsEverySentenceOfAJoinedNoticeAgain()
    {
        var (sut, localizer) = await CreateAsync();
        sut.SelectedModeIndex = 1;
        // The minimum is chosen first, so that the settings moved by hand after it are under it:
        // the length is then raised for the generation, and the counts still do not fit in it.
        sut.EntropyFloorIndex = 1;
        sut.SyllableDigits = 8;
        sut.SyllableSpecials = 8;
        sut.SyllableLength = 8;
        Assert.True(sut.EffectiveSyllableLength > sut.SyllableLength, "the length was not raised");
        Assert.True(sut.EffectiveSyllableDigits < sut.SyllableDigits, "the counts were not cut");
        AssertBothSentences(sut, localizer);

        await localizer.SwitchLocaleAsync("fr");
        sut.RefreshLocalizedTexts();
        AssertBothSentences(sut, localizer);

        await localizer.SwitchLocaleAsync("en");
        sut.RefreshLocalizedTexts();
        AssertBothSentences(sut, localizer);
    }

    private static void AssertBothSentences(PasswordGeneratorViewModel sut, LocalizationManager localizer)
        => Assert.Equal(
            string.Format(
                localizer["ToolPwdGenFloorRaised"],
                sut.SyllableLength.ToString(),
                sut.EffectiveSyllableLength.ToString())
                + " "
                + PasswordGeneratorViewModel.DescribeCountsCut(
                    localizer, sut.EffectiveSyllableDigits, sut.EffectiveSyllableSpecials),
            sut.FloorNoticeText);

    /// <summary>
    /// English, French, English: every text differs in French from the English one and comes
    /// back to it, so nothing was lost or added on the way.
    /// </summary>
    private static async Task AssertFollowsAsync(
        PasswordGeneratorViewModel sut, LocalizationManager localizer, params Func<string>[] texts)
    {
        string[] english = [.. texts.Select(text => text())];
        Assert.All(english, Assert.NotEmpty);

        await localizer.SwitchLocaleAsync("fr");
        sut.RefreshLocalizedTexts();
        string[] french = [.. texts.Select(text => text())];

        await localizer.SwitchLocaleAsync("en");
        sut.RefreshLocalizedTexts();

        for (int index = 0; index < texts.Length; index++)
        {
            Assert.NotEqual(english[index], french[index]);
            Assert.Equal(english[index], texts[index]());
        }
    }

    private async Task<(PasswordGeneratorViewModel Sut, LocalizationManager Localizer)> CreateAsync()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var sut = new PasswordGeneratorViewModel(new PasswordPresetStorage(_presetsDirectoryPath));
        sut.Initialize(context: null, localizer: localizer);
        return (sut, localizer);
    }
}
