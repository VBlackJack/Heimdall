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

using System.Windows.Controls;

namespace Heimdall.App.Tests;

/// <summary>
/// The WPF behaviour that renaming a list entry in place relies on: the closed box follows the new
/// content of the selected item, without a selection change.
/// </summary>
public sealed class ComboBoxItemContentRefreshTests
{
    [Fact]
    public void RenamingTheSelectedItem_RefreshesTheClosedBoxWithoutASelectionChange()
    {
        StaDispatcherRunner.Run(() =>
        {
            ComboBoxItem chosen = new() { Content = "before" };
            ComboBox combo = new();
            combo.Items.Add(new ComboBoxItem { Content = "other" });
            combo.Items.Add(chosen);
            combo.SelectedIndex = 1;
            Assert.Equal("before", combo.SelectionBoxItem);
            int selectionChanges = 0;
            combo.SelectionChanged += (_, _) => selectionChanges++;

            chosen.Content = "after";

            // SelectionBoxItem is what the closed box draws.
            Assert.Equal("after", combo.SelectionBoxItem);
            Assert.Equal(1, combo.SelectedIndex);
            Assert.Equal(0, selectionChanges);
            return Task.CompletedTask;
        });
    }
}
