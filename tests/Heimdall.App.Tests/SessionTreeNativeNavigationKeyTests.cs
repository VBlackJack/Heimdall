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

using System.Windows.Input;
using Heimdall.App.Controls;

namespace Heimdall.App.Tests;

public sealed class SessionTreeNativeNavigationKeyTests
{
    [Theory]
    [InlineData(Key.Up, ModifierKeys.None)]
    [InlineData(Key.Down, ModifierKeys.None)]
    [InlineData(Key.PageUp, ModifierKeys.None)]
    [InlineData(Key.PageDown, ModifierKeys.None)]
    [InlineData(Key.Up, ModifierKeys.Shift)]
    [InlineData(Key.Down, ModifierKeys.Shift)]
    [InlineData(Key.PageUp, ModifierKeys.Shift)]
    [InlineData(Key.PageDown, ModifierKeys.Shift)]
    public void NavigationKey_WithoutOrWithShift_StartsFromTheFocusedRow(Key key, ModifierKeys modifiers)
    {
        Assert.True(SessionTreeViewItem.StartsNativeNavigation(key, modifiers));
    }

    [Theory]
    [InlineData(Key.Up, ModifierKeys.Control)]
    [InlineData(Key.Down, ModifierKeys.Control)]
    [InlineData(Key.PageDown, ModifierKeys.Control)]
    [InlineData(Key.Up, ModifierKeys.Alt)]
    [InlineData(Key.Down, ModifierKeys.Alt)]
    [InlineData(Key.Down, ModifierKeys.Control | ModifierKeys.Shift)]
    [InlineData(Key.Down, ModifierKeys.Alt | ModifierKeys.Shift)]
    [InlineData(Key.Down, ModifierKeys.Windows)]
    [InlineData(Key.Left, ModifierKeys.None)]
    [InlineData(Key.Right, ModifierKeys.None)]
    [InlineData(Key.Home, ModifierKeys.None)]
    [InlineData(Key.End, ModifierKeys.None)]
    [InlineData(Key.Enter, ModifierKeys.None)]
    public void OtherKeyOrModifier_LeavesTheNativeFlagAlone(Key key, ModifierKeys modifiers)
    {
        Assert.False(SessionTreeViewItem.StartsNativeNavigation(key, modifiers));
    }
}
