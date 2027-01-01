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

using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Recipes;
using static Heimdall.App.Tests.RecipeBuilders;

namespace Heimdall.App.Tests;

/// <summary>
/// A recipe saved in the session tree is the selection itself when it is opened, so "select a
/// session" cannot help it: it says what is missing from the entry instead.
/// </summary>
public sealed class RecipeSavedEntryRefusalTests
{
    [Theory]
    [InlineData("{Host}", "", "RecipeSessionEntryNoHost")]
    [InlineData("{Port}", "srv01", "RecipeSessionEntryNeedsPort")]
    public async Task ASavedEntryThatCannotRun_SaysWhatToDo(string argument, string storedHost, string key)
    {
        using RecipeViewModelHarness harness = await RecipeViewModelHarness.CreateAsync();
        ServerItemViewModel entry = ServerItemViewModel.FromDto(new ServerProfileDto
        {
            Id = "saved-recipe",
            ConnectionType = "TOOL:RECIPE",
            RemoteServer = storedHost
        });

        RecipeToolViewModel viewModel = harness.Create(
            Recipe(arguments: [RecipeArgument.Bare(argument)]),
            ToolEntryContextFactory.ForTreeEntry(entry));

        Assert.NotEqual(key, harness.Localizer[key]);
        Assert.Equal(harness.Localizer[key], viewModel.SessionTargetText);

        await viewModel.RunCommand.ExecuteAsync(null);

        Assert.Equal(harness.Localizer[key], viewModel.GeneralError);
        Assert.Empty(harness.Runner.Calls);
    }
}
