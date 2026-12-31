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
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;
using Xunit.Sdk;

namespace Heimdall.App.UiTests;

/// <summary>
/// Guards the harness against a window of another process taking the keyboard, which happens when
/// the test projects run side by side on one desktop. SetFocus on no window stands in for it.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class SessionTreeHarnessFocusTests
{
    [Fact]
    public Task Focus_WhenTheKeyboardIsLostWhileItSettles_EndsOnTheRow() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            TreeViewItem row = harness.RowOf(harness.Middle);
            Dispatcher.CurrentDispatcher.BeginInvoke(() => { WindowNative.SetFocus(IntPtr.Zero); });

            harness.Focus(harness.Middle);

            Assert.True(row.IsKeyboardFocused);
        });

    [Fact]
    public Task Press_WhenTheKeyboardWasLostBetweenTwoKeys_MovesFromTheFocusedRow() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            harness.Focus(harness.Middle);
            WindowNative.SetFocus(IntPtr.Zero);

            harness.Press(Key.Down);

            harness.AssertFocused(harness.Middle.Servers[0]);
        });

    [Fact]
    public Task Press_WhenTheKeyboardIsLostWhileTheKeySettles_LeavesTheFocusOnTheReachedRow() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            harness.Focus(harness.Middle);
            Dispatcher.CurrentDispatcher.BeginInvoke(() => { WindowNative.SetFocus(IntPtr.Zero); });

            harness.Press(Key.Down);

            harness.AssertFocused(harness.Middle.Servers[0]);
        });

    [Fact]
    public Task Focus_WhenTheFocusMovesToAnotherRow_StillFails() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            TreeViewItem other = harness.RowOf(harness.First);
            Dispatcher.CurrentDispatcher.BeginInvoke(() => { Keyboard.Focus(other); });

            XunitException failure = Assert.ThrowsAny<XunitException>(() => harness.Focus(harness.Middle));

            Assert.Contains("the row must take the keyboard focus", failure.Message);
        });

    [Fact]
    public Task Focus_WhenTheFocusWasElsewhereWhenTheKeyboardWasLost_StillFails() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            TreeViewItem other = harness.RowOf(harness.First);
            Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                Keyboard.Focus(other);
                WindowNative.SetFocus(IntPtr.Zero);
            });

            XunitException failure = Assert.ThrowsAny<XunitException>(() => harness.Focus(harness.Middle));

            Assert.Contains("the row must take the keyboard focus", failure.Message);
            Assert.Contains("taken back 1 time(s)", failure.Message);
        });

    [Fact]
    public Task Focus_WhenTheTreeDropsTheFocusAndKeepsTheKeyboard_StillFails() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                harness.Tree.IsEnabled = false;
                SessionTreeHarness.PumpDispatcher();
                harness.Tree.IsEnabled = true;
            });

            XunitException failure = Assert.ThrowsAny<XunitException>(() => harness.Focus(harness.Middle));

            Assert.Contains("the row must take the keyboard focus", failure.Message);
        });

    [Fact]
    public Task AssertStartingRow_WhenTheKeyboardWasLostAfterTheFocus_PassesOnTheRow() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            TreeViewItem row = harness.Focus(harness.Middle);
            WindowNative.SetFocus(IntPtr.Zero);

            harness.AssertStartingRow(row);
        });
}
