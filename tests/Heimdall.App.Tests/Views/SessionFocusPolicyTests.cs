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

using System;
using System.Windows.Controls;
using System.Windows.Threading;
using Heimdall.App.Views;

namespace Heimdall.App.Tests.Views;

public sealed class SessionFocusPolicyTests
{
    private static readonly IntPtr MainWindow = new(1);
    private static readonly IntPtr Surface = new(2);
    private static readonly IntPtr SurfaceChild = new(3);
    private static readonly IntPtr OtherNative = new(4);

    [Theory]
    // Focus handle, window active, WPF focus elsewhere, remembered focus elsewhere, expected.
    [InlineData(2, true, true, true, false)] // the view's own surface
    [InlineData(3, true, true, true, false)] // inside the view's own surface
    [InlineData(4, true, false, false, true)] // another pane's surface or another window
    [InlineData(1, true, true, false, true)] // main window, typing elsewhere
    [InlineData(1, true, false, true, false)] // main window, session tree or this view
    [InlineData(0, true, true, true, false)] // no focus
    [InlineData(0, false, false, true, true)] // inactive, remembered focus elsewhere
    [InlineData(0, false, true, false, false)] // inactive, remembered focus here
    public void IsKeyboardElsewhere_FollowsTheWin32FocusFirst(
        int focus,
        bool windowIsActive,
        bool keyboardElsewhere,
        bool rememberedElsewhere,
        bool expected)
        => Assert.Equal(expected, SessionFocusPolicy.IsKeyboardElsewhere(
            new IntPtr(focus),
            MainWindow,
            Surface,
            windowIsActive,
            (parent, child) => parent == Surface && child == SurfaceChild,
            () => keyboardElsewhere,
            () => rememberedElsewhere));

    [Fact]
    public void IsKeyboardElsewhere_TreatsAnotherSurfaceAsElsewhere_WhenTheViewHasNone()
        => Assert.True(SessionFocusPolicy.IsKeyboardElsewhere(
            OtherNative, MainWindow, IntPtr.Zero, true, (_, _) => false, () => false, () => false));

    [Fact]
    public void IsFocusTargetElsewhere_IsATextInputOrAnotherPane_NeverThisViewOrTheTree()
    {
        RunOnStaThread(() =>
        {
            TextBox ownTextBox = new();
            StackPanel view = new();
            view.Children.Add(ownTextBox);

            Assert.False(SessionFocusPolicy.IsFocusTargetElsewhere(null, view));
            Assert.False(SessionFocusPolicy.IsFocusTargetElsewhere(view, view));
            Assert.False(SessionFocusPolicy.IsFocusTargetElsewhere(ownTextBox, view));
            Assert.False(SessionFocusPolicy.IsFocusTargetElsewhere(new TreeViewItem(), view));
            Assert.False(SessionFocusPolicy.IsFocusTargetElsewhere(new Button(), view));
            Assert.True(SessionFocusPolicy.IsFocusTargetElsewhere(new TextBox(), view));
            Assert.True(SessionFocusPolicy.IsFocusTargetElsewhere(new PasswordBox(), view));
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.True(failure is null, failure?.ToString());
    }
}
