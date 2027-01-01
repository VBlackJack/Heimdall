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
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>An index that cannot be read is not the same thing as no imported recipe.</summary>
public sealed class RecipeSettingsUnreadableIndexTests
{
    [Fact]
    public async Task AnUnreadableIndex_IsNotShownAsAnEmptyList_AndTheImportDoesNotOnlyBlameTheDisk()
    {
        using RecipeImportHarness harness = await RecipeImportHarness.CreateAsync();
        string folder = Path.Combine(harness.Root, "data", "recipes");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, RecipeStore.IndexFileName), "not json");

        harness.ViewModel.Refresh();

        Assert.False(harness.ViewModel.IsEmpty);

        harness.Offer(RecipeImportFiles.Bytes());
        harness.Dialogs.ConfirmResult = true;
        await harness.ViewModel.ImportCommand.ExecuteAsync(null);

        (string _, string message) = Assert.Single(harness.Dialogs.Errors);
        Assert.Contains("could not be read", message, StringComparison.Ordinal);
    }
}
