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
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

public sealed partial class SessionCoordinatorPreMountTests
{
    private static ContextMenu CreateFolderMenu(MainViewModel vm, FolderViewModel folder)
    {
        ContextMenuFactory factory = new(new ExternalToolProviderService());
        return factory.CreateTreeContextMenu(folder, vm, new RecordingContextMenuCallbacks());
    }

    [Fact]
    public void FolderContextMenu_NameOnTheTabs_FollowsTheColourMenu_OnlyWhileTheTabsAreArranged()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            FolderViewModel folder = new() { Name = "Ops", FullPath = "Ops" };

            string[] off = GetTopLevelMenuShape(CreateFolderMenu(harness.Main, folder));
            harness.Main.Connection.GroupTabsByFolder = true;
            string[] on = GetTopLevelMenuShape(CreateFolderMenu(harness.Main, folder));

            string colour = harness.Main.Localize("TreeCtxFolderColor");
            string name = harness.Main.Localize("TreeCtxFolderTabName");
            Assert.DoesNotContain(name, off);
            Assert.Equal(Array.IndexOf(on, colour) + 1, Array.IndexOf(on, name));
            Assert.Equal(off.Length + 1, on.Length);
        });
    }

    [Fact]
    public void FolderContextMenu_NameOnTheTabs_IsNotOfferedOnASharedFolder()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.Main.Connection.GroupTabsByFolder = true;
            FolderViewModel shared = new()
            {
                Name = "PROD",
                FullPath = ServerListViewModel.SharedFolderKey("source1", "PROD"),
                IsShared = true,
                SharedSourceId = "source1",
                SharedSourceName = "Team",
                SharedPath = "PROD",
            };

            Assert.Null(FindMenuItem(CreateFolderMenu(harness.Main, shared), harness.Main.Localize("TreeCtxFolderTabName")));
        });
    }

    [Fact]
    public void SetFolderTabNameFromMenu_AnAnswerIsSaved_AnEmptyAnswerClearsIt_ACancelChangesNothing()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();

            harness.DialogService.InputAnswer = () => "  Acme desktops ";
            ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, "Acme/VDM").GetAwaiter().GetResult();
            Assert.Equal("Acme desktops", StoredTabName(harness, "Acme/VDM"));

            harness.DialogService.InputAnswer = () => null;
            ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, "Acme/VDM").GetAwaiter().GetResult();
            Assert.Equal("Acme desktops", StoredTabName(harness, "Acme/VDM"));

            harness.DialogService.InputAnswer = () => "";
            ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, "Acme/VDM").GetAwaiter().GetResult();
            Assert.Null(StoredTabName(harness, "Acme/VDM"));
        });
    }

    [Fact]
    public void SetFolderTabNameFromMenu_ARefusedName_ShowsTheWarningOfEachRefusal_AndWritesNothing()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            string title = harness.Main.Localize("FolderTabNameDialogTitle");

            foreach (string invalid in new[] { "bad\u0001name", "zero\u200dwidth", "bidi\u202eover" })
            {
                harness.DialogService.InputAnswer = () => invalid;
                ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, "Acme/VDM").GetAwaiter().GetResult();
            }

            harness.DialogService.InputAnswer = () => new string('x', FolderTabGroupName.MaxLength + 1);
            ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, "Acme/VDM").GetAwaiter().GetResult();

            string invalidMessage = harness.Main.Localize("FolderTabNameInvalid");
            string tooLongMessage = harness.Main.GetLocalizer().Format("FolderTabNameTooLong", FolderTabGroupName.MaxLength);
            Assert.Contains(FolderTabGroupName.MaxLength.ToString(System.Globalization.CultureInfo.InvariantCulture), tooLongMessage);
            Assert.Equal(
                [(title, invalidMessage), (title, invalidMessage), (title, invalidMessage), (title, tooLongMessage)],
                harness.DialogService.Warnings);
            Assert.False(
                harness.Main.ConfigManager.LoadSettingsAsync().GetAwaiter().GetResult().GroupDefaults.ContainsKey("Acme/VDM"));
        });
    }

    [Fact]
    public void SetFolderTabNameFromMenu_OffersAValueThatSurvivesOkUnchanged()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.Main.ConfigManager.MergeSettingAsync(settings =>
            {
                settings.GroupDefaults["Valid"] = new GroupDefaultsDto { TabGroupName = "Desktops" };
                settings.GroupDefaults["Joiner"] = new GroupDefaultsDto { TabGroupName = "a\u200db" };
                settings.GroupDefaults["Bidi"] = new GroupDefaultsDto { TabGroupName = "a\u202eb" };
                settings.GroupDefaults["Long"] = new GroupDefaultsDto { TabGroupName = new string('x', 200) };
            }).GetAwaiter().GetResult();

            foreach ((string folder, string expected) in new[] { ("Valid", "Desktops"), ("Joiner", ""), ("Bidi", ""), ("Long", ""), ("Absent", "") })
            {
                harness.DialogService.InputAnswer = null;
                ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, folder).GetAwaiter().GetResult();

                // Pressing OK on the offered text is accepted, and stores what was offered.
                Assert.Equal(expected, harness.DialogService.LastInputDefault);
                Assert.Empty(harness.DialogService.Warnings);
                string? stored = harness.Main.ConfigManager.LoadSettingsAsync().GetAwaiter().GetResult()
                    .GroupDefaults.TryGetValue(folder, out GroupDefaultsDto? entry) ? entry.TabGroupName : null;
                Assert.Equal(expected.Length == 0 ? null : expected, stored);
            }
        });
    }

    [Fact]
    public void SetFolderTabNameFromMenu_WhenTheSettingsCannotBeWritten_SaysSoOnTheStatusLine()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            ConfigManager config = Assert.IsType<ConfigManager>(harness.Main.ConfigManager);
            harness.Main.ConfigManager.MergeSettingAsync(settings =>
                settings.GroupDefaults["Acme/VDM"] = new GroupDefaultsDto { TabGroupName = "Before" })
                .GetAwaiter().GetResult();
            harness.DialogService.InputAnswer = () => "After";

            using (new FileStream(config.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ContextMenuFactory.SetFolderTabNameFromMenuAsync(harness.Main, "Acme/VDM").GetAwaiter().GetResult();
            }

            Assert.Equal(harness.Main.Localize("StatusFolderTabNameSaveFailed"), harness.Main.StatusText);
            Assert.Empty(harness.DialogService.Warnings);
            Assert.Equal("Before", StoredTabName(harness, "Acme/VDM"));
        });
    }

    private static string? StoredTabName(TestHarness harness, string folder)
    {
        AppSettings settings = harness.Main.ConfigManager.LoadSettingsAsync().GetAwaiter().GetResult();
        return settings.GroupDefaults.TryGetValue(folder, out GroupDefaultsDto? entry) ? entry.TabGroupName : null;
    }
}
