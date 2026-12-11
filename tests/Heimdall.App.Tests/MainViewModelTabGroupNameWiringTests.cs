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
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// The shell's own wiring of the tab group names: the real <see cref="MainViewModel"/> and its real
/// server list feed the tab strip, with no stand-in resolver in between.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private static ServerProfileDto CreateFolderServer(TestHarness harness, string id, string folder)
    {
        ServerProfileDto server = harness.CreateServer("SSH");
        server.Id = id;
        server.DisplayName = id;
        server.Group = folder;
        return server;
    }

    private static SessionTabViewModel OpenTab(TestHarness harness, string serverId)
    {
        SessionTabViewModel tab = new()
        {
            Title = serverId,
            ServerId = serverId,
            OriginalServerId = serverId,
            ConnectionType = "SSH",
        };
        harness.Main.Connection.ActiveSessions.Add(tab);

        // What the shell does for a tab that joins the strip: read its folder from the tree.
        harness.Main.Connection.RefreshTabGroups();
        return tab;
    }

    private static FolderViewModel FindFolder(MainViewModel vm, string path)
    {
        FolderViewModel? Walk(IEnumerable<FolderViewModel> folders)
        {
            foreach (FolderViewModel folder in folders)
            {
                if (string.Equals(folder.FullPath, path, StringComparison.Ordinal))
                {
                    return folder;
                }

                if (Walk(folder.SubFolders) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        return Walk(vm.ServerList.GroupedServers) ?? throw new InvalidOperationException($"No folder {path}.");
    }

    [Fact]
    public void TabGroupName_ThroughTheRealShell_ShowsOnTheOpenTab_FollowsARename_AndGoesBackWhenCleared()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.PersistServerAsync(CreateFolderServer(harness, "web", "Acme/VDM")).GetAwaiter().GetResult();
            harness.Main.Connection.GroupTabsByFolder = true;
            SessionTabViewModel tab = OpenTab(harness, "web");
            Assert.Equal("VDM", tab.TabGroupLabel);

            Assert.Equal(
                FolderTabGroupNameStatus.Saved,
                harness.Main.ServerList.SetFolderTabGroupNameAsync("Acme/VDM", "Desktops").GetAwaiter().GetResult());
            Assert.Equal("Desktops", tab.TabGroupLabel);
            Assert.Equal(string.Empty, tab.TabGroupPrefix);

            FolderRenameResult renamed = new FolderRenameService(harness.Main.ConfigManager)
                .RenameAsync("Acme/VDM", "Desks").GetAwaiter().GetResult();
            Assert.Equal(FolderRenameStatus.Renamed, renamed.Status);
            harness.Main.ServerList.ApplyInlineFolderRename(FindFolder(harness.Main, "Acme/VDM"), "Acme/VDM", renamed);
            Assert.Equal("Acme/Desks", tab.TabGroupKey);
            Assert.Equal("Desktops", tab.TabGroupLabel);

            Assert.Equal(
                FolderTabGroupNameStatus.Saved,
                harness.Main.ServerList.SetFolderTabGroupNameAsync("Acme/Desks", null).GetAwaiter().GetResult());
            Assert.Equal("Desks", tab.TabGroupLabel);
        });
    }

    [Fact]
    public void TabGroupName_TwoFoldersOfTheSameName_ThroughTheRealTree_TakeTheirParentsOnlyWhenAsked()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.PersistServerAsync(CreateFolderServer(harness, "acme-web", "Acme/VDM")).GetAwaiter().GetResult();
            harness.PersistServerAsync(CreateFolderServer(harness, "globo-web", "Globo/VDM")).GetAwaiter().GetResult();
            harness.PersistServerAsync(CreateFolderServer(harness, "lab-web", "Lab")).GetAwaiter().GetResult();
            harness.Main.Connection.GroupTabsByFolder = true;
            SessionTabViewModel acme = OpenTab(harness, "acme-web");
            SessionTabViewModel globo = OpenTab(harness, "globo-web");
            SessionTabViewModel lab = OpenTab(harness, "lab-web");

            Assert.Equal(["VDM", "VDM", "Lab"], [acme.TabGroupLabel, globo.TabGroupLabel, lab.TabGroupLabel]);
            Assert.All([acme, globo, lab], tab => Assert.Equal(string.Empty, tab.TabGroupPrefix));

            harness.Main.Connection.SessionTabGroupNaming = SessionTabGroupNaming.ParentsWhenAmbiguous;

            Assert.Equal(["Acme", "Globo", string.Empty], [acme.TabGroupPrefix, globo.TabGroupPrefix, lab.TabGroupPrefix]);
            Assert.Equal(["VDM", "VDM", "Lab"], [acme.TabGroupLabel, globo.TabGroupLabel, lab.TabGroupLabel]);
            Assert.NotEqual(acme.TabGroupKey, globo.TabGroupKey);
        });
    }
}
