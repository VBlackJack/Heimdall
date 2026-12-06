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

using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.Behaviors;
using Heimdall.App.UiTests.Infrastructure;

namespace Heimdall.App.UiTests;

/// <summary>
/// A plain letter typed while a button has the keyboard focus must not press a button whose label
/// carries an access key, in a window that requires Alt. The control window without the behaviour
/// proves the harness delivers the character the way the access key manager reads it: a control
/// that records no click would make every "0 clicks" below meaningless.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class AccessKeyAltGateTests
{
    private const double HostWindowSize = 400;
    private const double HostWindowOffscreenPosition = -10_000;

    [Fact]
    public async Task ControlWindow_PlainLetterOnAFocusedButton_PressesTheAccessKey()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: false);

            harness.TypeFrom(harness.Other, "d", system: false);

            Assert.Equal(1, harness.DisconnectClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_PlainLetterOnAFocusedButton_DoesNotPressTheAccessKey()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);

            harness.TypeFrom(harness.Other, "d", system: false);

            Assert.Equal(0, harness.DisconnectClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_AltPlusLetter_StillPressesTheAccessKey()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);

            harness.TypeFrom(harness.Other, "d", system: true);

            Assert.Equal(1, harness.DisconnectClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_TextBoxStillReceivesThePlainLetter()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);
            string? received = null;
            harness.Box.PreviewTextInput += (_, e) => received = e.Text;

            harness.TypeFrom(harness.Box, "d", system: false);

            Assert.Equal("d", received);
            Assert.Equal(0, harness.DisconnectClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_EnterOnTheDefaultButtonAndEscapeOnTheCancelButton_StillWork()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);

            harness.TypeFrom(harness.Other, "\r", system: false);
            harness.TypeFrom(harness.Other, "\u001b", system: false);

            Assert.Equal(1, harness.DefaultClicks);
            Assert.Equal(1, harness.CancelClicks);
        }).Task;
    }

    [Fact]
    public async Task ControlWindow_EnterAndEscape_ReachTheirButtonsToo()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: false);

            harness.TypeFrom(harness.Other, "\r", system: false);
            harness.TypeFrom(harness.Other, "\u001b", system: false);

            Assert.Equal(1, harness.DefaultClicks);
            Assert.Equal(1, harness.CancelClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_FocusedHyperlink_PlainLetterDoesNotThrowAndPressesNothing()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);

            harness.TypeFrom(harness.Link, "d", system: false);

            Assert.Equal(0, harness.DisconnectClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_FocusedListBoxWithNoMatchingItem_StillDoesNotPressTheAccessKey_NonRegression()
    {
        // ItemsControl.OnTextInput already handles every character, so this cannot fail on its own.
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);

            harness.TypeFrom(harness.List, "d", system: false);

            Assert.Equal(0, harness.DisconnectClicks);
        }).Task;
    }

    [Fact]
    public async Task GatedWindow_PlainLetterInAPopup_StillPressesItsAccessKey()
    {
        // A popup input route stops at the popup, so the window gate never sees it: this pins that a
        // popup keeps its plain-letter access keys; the root check itself is pinned by the unit tests.
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: true);

            harness.TypeFrom(harness.PopupButton, "m", system: false);
            Assert.Equal(1, harness.PopupClicks);
        }).Task;
    }

    [Fact]
    public async Task ControlWindow_PlainLetterInAPopup_PressesItsAccessKey()
    {
        await WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            using Harness harness = new(requireAlt: false);

            harness.TypeFrom(harness.PopupButton, "m", system: false);

            Assert.Equal(1, harness.PopupClicks);
        }).Task;
    }

    private sealed class Harness : IDisposable
    {
        private static readonly MethodInfo MakeSystem = typeof(TextComposition).GetMethod(
            "MakeSystem", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TextComposition.MakeSystem was not found.");

        private readonly Window _window;
        private readonly Popup _popup;

        public Harness(bool requireAlt)
        {
            Button disconnect = new() { Content = "_Disconnect" };
            disconnect.Click += (_, _) => DisconnectClicks++;
            Other = new Button { Content = "Other" };
            Button accept = new() { Content = "Accept", IsDefault = true };
            accept.Click += (_, _) => DefaultClicks++;
            Button cancel = new() { Content = "Back", IsCancel = true };
            cancel.Click += (_, _) => CancelClicks++;
            Box = new TextBox();
            Hyperlink hyperlink = new(new Run("link"));
            Link = hyperlink;
            TextBlock linkHost = new(hyperlink);
            List = new ListBox();
            List.Items.Add("alpha");

            PopupButton = new Button { Content = "_Menu" };
            PopupButton.Click += (_, _) => PopupClicks++;
            _popup = new Popup { Child = PopupButton, PlacementTarget = Other, IsOpen = true };

            StackPanel panel = new();
            foreach (UIElement child in new UIElement[] { disconnect, Other, accept, cancel, Box, linkHost, List })
            {
                panel.Children.Add(child);
            }

            _window = new Window
            {
                Content = panel,
                Width = HostWindowSize,
                Height = HostWindowSize,
                Left = HostWindowOffscreenPosition,
                Top = HostWindowOffscreenPosition,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            if (requireAlt)
            {
                AccessKeyAltGateBehavior.SetRequireAlt(_window, true);
            }

            _window.Show();
            _window.UpdateLayout();

            // The popup content is loaded, and its access key registered, once the pending loads ran.
            DispatcherFrame frame = new();
            _ = _window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
        }

        public int DisconnectClicks { get; private set; }

        public int DefaultClicks { get; private set; }

        public int CancelClicks { get; private set; }

        public int PopupClicks { get; private set; }

        public Button PopupButton { get; }

        public Button Other { get; }

        public TextBox Box { get; }

        public Hyperlink Link { get; }

        public ListBox List { get; }

        /// <summary>Raises the character through the input manager, as the keyboard would.</summary>
        public void TypeFrom(IInputElement target, string text, bool system)
        {
            TextComposition composition = new(InputManager.Current, target, text);
            if (system)
            {
                MakeSystem.Invoke(composition, null);
            }

            TextCompositionManager.StartComposition(composition);
        }

        public void Dispose()
        {
            _popup.IsOpen = false;
            _window.Close();
        }
    }
}
