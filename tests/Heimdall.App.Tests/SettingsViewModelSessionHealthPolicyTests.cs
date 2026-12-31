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
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The background probes box in the Settings panel under the organisation veto, and without it.
/// </summary>
public sealed partial class SettingsViewModelTests
{
    private const string PolicyLineEnglish =
        "Set by your organisation: background probes are turned off and cannot be turned on here.";

    private static SessionHealthMonitorPolicy ProbesForbidden() => new(() => SessionHealthMonitorPolicy.ForbiddenValue);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnderAProbeVetoTheBoxReadsOffAndSaveKeepsTheUsersChoice(bool usersChoice)
    {
        FakeConfigManager config = new() { Settings = new AppSettings { SessionHealthProbesEnabled = usersChoice } };
        SettingsViewModel viewModel = CreateViewModel(config, sessionHealthMonitorPolicy: ProbesForbidden());
        viewModel.LoadFromSettings(config.Settings);

        Assert.True(viewModel.IsSessionHealthMonitorForbidden);
        Assert.False(viewModel.IsSessionHealthMonitorEditable);
        Assert.False(viewModel.SessionHealthMonitorSwitch);

        viewModel.SessionHealthMonitorSwitch = !usersChoice;

        Assert.Equal(usersChoice, viewModel.SessionHealthProbesEnabled);
        Assert.False(viewModel.SessionHealthMonitorSwitch);

        // Something else to save, so Save has a change to write.
        viewModel.IsDirty = true;
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(usersChoice, Assert.IsType<AppSettings>(config.SavedSettings).SessionHealthProbesEnabled);
    }

    [Fact]
    public async Task OpeningThePanelUnderAProbeVetoDoesNotMakeItDirty()
    {
        FakeConfigManager config = new() { Settings = new AppSettings { SessionHealthProbesEnabled = true } };
        SettingsViewModel viewModel = CreateViewModel(config, sessionHealthMonitorPolicy: ProbesForbidden());

        viewModel.LoadFromSettings(config.Settings);
        await viewModel.WhenSavedSettingsLoadedAsync();
        _ = viewModel.SessionHealthMonitorSwitch;
        _ = viewModel.SessionHealthMonitorPolicyText;

        Assert.False(viewModel.IsDirty);
    }

    [Fact]
    public void WithoutAProbePolicyTheBoxGoesBothWaysAndSaysSo()
    {
        FakeConfigManager config = new() { Settings = new AppSettings { SessionHealthProbesEnabled = true } };
        SettingsViewModel viewModel = CreateViewModel(config);
        viewModel.LoadFromSettings(config.Settings);
        List<string?> raised = [];
        viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.True(viewModel.IsSessionHealthMonitorEditable);
        Assert.Equal(string.Empty, viewModel.SessionHealthMonitorPolicyText);

        viewModel.SessionHealthMonitorSwitch = false;

        Assert.False(viewModel.SessionHealthProbesEnabled);
        Assert.False(viewModel.SessionHealthMonitorSwitch);
        Assert.Contains(nameof(SettingsViewModel.SessionHealthMonitorSwitch), raised);
        Assert.True(viewModel.IsDirty);

        raised.Clear();
        viewModel.SessionHealthMonitorSwitch = true;

        Assert.True(viewModel.SessionHealthProbesEnabled);
        Assert.True(viewModel.SessionHealthMonitorSwitch);
        Assert.Contains(nameof(SettingsViewModel.SessionHealthMonitorSwitch), raised);
    }

    [Fact]
    public async Task TheProbePolicyLineIsWordedInEveryLanguageAndFollowsALanguageChange()
    {
        string locales = Path.Combine(AppContext.BaseDirectory, "locales");
        LocalizationManager localizer = new();
        await localizer.LoadAsync(locales, "en");
        SettingsViewModel viewModel = CreateViewModel(
            new FakeConfigManager(),
            localizer: localizer,
            sessionHealthMonitorPolicy: ProbesForbidden());
        Assert.Equal(PolicyLineEnglish, viewModel.SessionHealthMonitorPolicyText);
        List<string?> raised = [];
        viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        foreach (string locale in new[] { "fr", "es" })
        {
            raised.Clear();
            await localizer.SwitchLocaleAsync(locale);

            Assert.Contains(nameof(SettingsViewModel.SessionHealthMonitorPolicyText), raised);
            Assert.True(localizer.HasKey("SettingsSessionHealthMonitorSetByPolicy"), locale);
            Assert.NotEqual(PolicyLineEnglish, viewModel.SessionHealthMonitorPolicyText);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.SessionHealthMonitorPolicyText), locale);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheProbeMarkerAndItsResetLeaveAVetoedChoiceAlone(bool forbidden)
    {
        FakeConfigManager config = new() { Settings = new AppSettings { SessionHealthProbesEnabled = true } };
        SettingsViewModel viewModel = CreateViewModel(
            config,
            sessionHealthMonitorPolicy: forbidden ? ProbesForbidden() : null);
        viewModel.LoadFromSettings(config.Settings);

        Assert.Equal(!forbidden, viewModel.Defaults[nameof(SettingsViewModel.SessionHealthProbesEnabled)].IsModified);

        viewModel.ResetSettingToDefault(nameof(SettingsViewModel.SessionHealthProbesEnabled));

        Assert.Equal(forbidden, viewModel.SessionHealthProbesEnabled);
        Assert.Equal(!forbidden, viewModel.IsDirty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFullResetKeepsAVetoedProbeChoice(bool forbidden)
    {
        FakeConfigManager config = new() { Settings = new AppSettings { SessionHealthProbesEnabled = true } };
        SettingsViewModel viewModel = CreateViewModel(
            config,
            new FakeDialogService { ConfirmResult = true },
            sessionHealthMonitorPolicy: forbidden ? ProbesForbidden() : null);
        viewModel.LoadFromSettings(config.Settings);

        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null);
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(forbidden, Assert.IsType<AppSettings>(config.SavedSettings).SessionHealthProbesEnabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnImportKeepsAVetoedProbeChoiceAndDoesNotAnnounceIt(bool forbidden)
    {
        FakeConfigManager config = new()
        {
            Settings = new AppSettings { SessionHealthProbesEnabled = false, TerminalFontSize = 14 },
        };
        FakeDialogService dialog = new() { ConfirmResult = true };
        LocalizationManager localizer = await CreateLocalizerAsync();

        await ImportProbeSettingsAsync(
            config,
            dialog,
            localizer,
            forbidden,
            new()
            {
                [nameof(AppSettings.SessionHealthProbesEnabled)] = true,
                [nameof(AppSettings.TerminalFontSize)] = 18,
            });

        string message = Assert.Single(dialog.ConfirmCalls).Message;
        Assert.Equal(
            !forbidden,
            message.Contains(localizer["SettingsLabelSessionHealthMonitorEnabled"], StringComparison.Ordinal));
        AppSettings saved = Assert.IsType<AppSettings>(config.SavedSettings);
        Assert.Equal(!forbidden, saved.SessionHealthProbesEnabled);
        Assert.Equal(18, saved.TerminalFontSize);
    }

    [Fact]
    public async Task AnImportHoldingOnlyAVetoedProbeChoiceHasNothingToChange()
    {
        FakeConfigManager config = new() { Settings = new AppSettings { SessionHealthProbesEnabled = false } };
        FakeDialogService dialog = new() { ConfirmResult = true };

        await ImportProbeSettingsAsync(
            config,
            dialog,
            await CreateLocalizerAsync(),
            forbidden: true,
            new() { [nameof(AppSettings.SessionHealthProbesEnabled)] = true });

        Assert.Empty(dialog.ConfirmCalls);
        Assert.Single(dialog.InfoCalls);
    }

    /// <summary>Imports a settings file holding these values, then saves what is pending.</summary>
    private static async Task ImportProbeSettingsAsync(
        FakeConfigManager config,
        FakeDialogService dialog,
        LocalizationManager localizer,
        bool forbidden,
        System.Text.Json.Nodes.JsonObject settings)
    {
        string file = Path.Combine(Path.GetTempPath(), "heimdall-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            System.Text.Json.Nodes.JsonObject document = new()
            {
                [SettingsTransfer.FormatProperty] = SettingsTransfer.FormatName,
                [SettingsTransfer.VersionProperty] = SettingsTransfer.FormatVersion,
                [SettingsTransfer.SettingsProperty] = settings,
            };
            File.WriteAllText(file, document.ToJsonString());

            SettingsViewModel importer = CreateViewModel(
                config,
                dialog,
                localizer: localizer,
                sessionHealthMonitorPolicy: forbidden ? ProbesForbidden() : null);
            importer.LoadFromSettings(config.Settings);
            importer.SettingsImportPathProvider = () => file;

            await importer.ImportSettingsCommand.ExecuteAsync(null);
            await importer.SaveCommand.ExecuteAsync(null);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TheProbeBoxAndItsLineAreBoundToTheVeto()
    {
        XElement root = XDocument.Load(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml")).Root!;
        XElement box = NamedElement(root, "Mw_SettingsHealthMonitorEnabledCheckBox");
        XElement line = NamedElement(root, "Mw_SettingsHealthMonitorPolicy");

        Assert.Equal("{Binding Settings.SessionHealthMonitorSwitch, Mode=TwoWay}", box.Attribute("IsChecked")?.Value);
        Assert.Equal("{Binding Settings.IsSessionHealthMonitorEditable}", box.Attribute("IsEnabled")?.Value);
        Assert.Equal(
            "{Binding Settings.SessionHealthMonitorPolicyText}",
            box.Attribute("AutomationProperties.HelpText")?.Value);
        Assert.Equal("{Binding Settings.SessionHealthMonitorPolicyText}", line.Attribute("Text")?.Value);
        Assert.Equal(
            "{Binding Settings.IsSessionHealthMonitorForbidden, Converter={StaticResource BoolToVisibilityConverter}}",
            line.Attribute("Visibility")?.Value);
    }
}
