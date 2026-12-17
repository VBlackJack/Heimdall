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

using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// The "copy on select" terminal setting in the Settings panel: its load and save round trip.
/// </summary>
public sealed partial class SettingsViewModelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheTerminalCopyOnSelectSettingRoundTripsThroughThePanel(bool initial)
    {
        FakeConfigManager config = new() { Settings = new AppSettings { TerminalCopyOnSelect = initial } };
        SettingsViewModel viewModel = CreateViewModel(config);

        viewModel.LoadFromSettings(config.Settings);
        Assert.Equal(initial, viewModel.TerminalCopyOnSelect);

        viewModel.TerminalCopyOnSelect = !initial;
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(!initial, Assert.IsType<AppSettings>(config.SavedSettings).TerminalCopyOnSelect);
    }

    [Fact]
    public void TheTerminalCopyOnSelectSettingIsOffByDefaultInThePanel()
    {
        FakeConfigManager config = new();
        SettingsViewModel viewModel = CreateViewModel(config);

        viewModel.LoadFromSettings(config.Settings);

        Assert.False(viewModel.TerminalCopyOnSelect);
        Assert.False(viewModel.IsModifiedFromDefault(nameof(SettingsViewModel.TerminalCopyOnSelect)));
    }
}
