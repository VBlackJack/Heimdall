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

using System.Threading;
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

public sealed partial class SessionCoordinatorPreMountTests
{
    private static readonly string[] TabGroupNamingHeaderKeys =
    [
        "SessionTabGroupNamingFolderName",
        "SessionTabGroupNamingParentsWhenAmbiguous",
        "SessionTabGroupNamingFullPath",
    ];

    // A choice made from the strip is saved and the save publishes the settings back: the view model
    // then re-applies what it read from a pooled thread, and an echo of an earlier write overwrites a
    // choice made since. The test waits until the stored choice and the view model agree, and stay
    // agreed, before it reads or changes anything more.
    private static void AwaitTabGroupNaming(TestHarness harness, SessionTabGroupNaming naming)
    {
        const int settleAttempts = 400;
        const int settlePollMilliseconds = 25;
        const int stablePollsRequired = 6;

        int stablePolls = 0;
        for (int attempt = 0; attempt < settleAttempts && stablePolls < stablePollsRequired; attempt++)
        {
            AppSettings stored = harness.Main.ConfigManager.LoadSettingsAsync().GetAwaiter().GetResult();
            bool settled = stored.SessionTabGroupNaming == naming
                && harness.Main.Connection.SessionTabGroupNaming == naming
                && stored.GroupSessionTabsByFolder == harness.Main.Connection.GroupTabsByFolder;
            stablePolls = settled ? stablePolls + 1 : 0;
            Thread.Sleep(settlePollMilliseconds);
        }

        Assert.Equal(naming, harness.Main.Connection.SessionTabGroupNaming);
    }

    [Fact]
    public void SessionTabContextMenu_NamingSubmenu_IsDisabledWhileGroupingIsOff_AndHoldsThreeChoices()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            string header = harness.Main.Localize("SessionTabGroupNamingMenu");

            MenuItem submenu = AssertMenuItem(CreateSessionTabMenu(harness.Main, session), header);

            Assert.False(submenu.IsEnabled);
            Assert.Equal(
                TabGroupNamingHeaderKeys.Select(harness.Main.Localize),
                submenu.Items.OfType<MenuItem>().Select(item => (string)item.Header));
            Assert.All(submenu.Items.OfType<MenuItem>(), item => Assert.True(item.IsCheckable));

            harness.Main.Connection.GroupTabsByFolder = true;
            submenu = AssertMenuItem(CreateSessionTabMenu(harness.Main, session), header);
            Assert.True(submenu.IsEnabled);
        });
    }

    [Fact]
    public void SessionTabContextMenu_NamingSubmenu_TicksTheCurrentChoiceOnly()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            harness.Main.Connection.SessionTabGroupNaming = SessionTabGroupNaming.FullPath;
            AwaitTabGroupNaming(harness, SessionTabGroupNaming.FullPath);

            MenuItem submenu = AssertMenuItem(
                CreateSessionTabMenu(harness.Main, session),
                harness.Main.Localize("SessionTabGroupNamingMenu"));

            Assert.Equal(
                [false, false, true],
                submenu.Items.OfType<MenuItem>().Select(item => item.IsChecked));
        });
    }

    [Fact]
    public void SessionTabContextMenu_NamingSubmenu_ChoosingOne_SetsTheModeAndUnticksTheOthers()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.Main.Connection.GroupTabsByFolder = true;
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            AwaitTabGroupNaming(harness, SessionTabGroupNaming.FolderName);
            MenuItem submenu = AssertMenuItem(
                CreateSessionTabMenu(harness.Main, session),
                harness.Main.Localize("SessionTabGroupNamingMenu"));
            MenuItem[] items = submenu.Items.OfType<MenuItem>().ToArray();

            // What the UIA Toggle pattern does: flip the state, raise no Click.
            items[1].IsChecked = true;

            Assert.Equal(SessionTabGroupNaming.ParentsWhenAmbiguous, harness.Main.Connection.SessionTabGroupNaming);
            Assert.Equal([false, true, false], items.Select(item => item.IsChecked));
            AwaitTabGroupNaming(harness, SessionTabGroupNaming.ParentsWhenAmbiguous);

            items[2].IsChecked = true;

            Assert.Equal(SessionTabGroupNaming.FullPath, harness.Main.Connection.SessionTabGroupNaming);
            Assert.Equal([false, false, true], items.Select(item => item.IsChecked));
        });
    }

    [Fact]
    public void SessionTabContextMenu_NamingSubmenu_UntickingTheCurrentChoice_TicksItBackAndWritesNothing()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.Main.Connection.GroupTabsByFolder = true;
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            harness.Main.Connection.SessionTabGroupNaming = SessionTabGroupNaming.ParentsWhenAmbiguous;
            AwaitTabGroupNaming(harness, SessionTabGroupNaming.ParentsWhenAmbiguous);
            MenuItem submenu = AssertMenuItem(
                CreateSessionTabMenu(harness.Main, session),
                harness.Main.Localize("SessionTabGroupNamingMenu"));
            MenuItem[] items = submenu.Items.OfType<MenuItem>().ToArray();
            int changes = 0;
            harness.Main.Connection.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ConnectionViewModel.SessionTabGroupNaming))
                {
                    changes++;
                }
            };

            items[1].IsChecked = false;

            Assert.True(items[1].IsChecked);
            Assert.Equal([false, true, false], items.Select(item => item.IsChecked));
            Assert.Equal(SessionTabGroupNaming.ParentsWhenAmbiguous, harness.Main.Connection.SessionTabGroupNaming);
            Assert.Equal(0, changes);
        });
    }

    [Fact]
    public void TabListMenu_ShowsTheFolderWithItsParents()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel withParents = CreateSession("with-parents", "SSH");
            SessionTabViewModel alone = CreateSession("alone", "SSH");
            SessionTabViewModel loose = CreateSession("loose", "SSH");
            harness.Main.Connection.ActiveSessions.Add(withParents);
            harness.Main.Connection.ActiveSessions.Add(alone);
            harness.Main.Connection.ActiveSessions.Add(loose);

            // Set after the adds: adding a tab recomputes every tab's folder flags.
            withParents.TabGroupKey = "Acme/VDM";
            withParents.TabGroupPrefix = "Acme";
            withParents.TabGroupLabel = "VDM";
            alone.TabGroupKey = "Lab";
            alone.TabGroupLabel = "Lab";

            ContextMenu menu = TabListMenuFactory.Create(harness.Main.Connection);

            Assert.Equal(
                ["Acme / VDM", "Lab", string.Empty],
                menu.Items.OfType<MenuItem>().Select(item => item.InputGestureText));
        });
    }
}
