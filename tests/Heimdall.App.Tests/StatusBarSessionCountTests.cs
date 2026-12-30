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
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security;
using TestHarness = Heimdall.App.Tests.SessionCoordinatorPreMountTests.TestHarness;

namespace Heimdall.App.Tests;

/// <summary>
/// The status bar states how many sessions there are. It was written on load and reload only, so it
/// stayed wrong after an add, a delete or a duplicate until the next start.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class StatusBarSessionCountTests : IDisposable
{
    private readonly CredentialProtectorStateScope _scope = new();

    public void Dispose() => _scope.Dispose();

    [Fact]
    public async Task DeletingASession_UpdatesTheCount()
    {
        using TestHarness harness = TestHarness.Create();
        List<string> raised = await LoadTwoAsync(harness);

        await harness.Main.ServerList.DeleteServerCommand.ExecuteAsync(Row(harness, "server-ssh"));

        Assert.Equal(1, harness.Main.ServerCount);
        Assert.Contains(nameof(MainViewModel.ServerCountText), raised);
    }

    [Fact]
    public async Task DuplicatingASession_UpdatesTheCount()
    {
        using TestHarness harness = TestHarness.Create();
        List<string> raised = await LoadTwoAsync(harness);

        await harness.Main.ServerList.DuplicateServerCommand.ExecuteAsync(Row(harness, "server-ssh"));

        Assert.Equal(3, harness.Main.ServerCount);
        Assert.Contains(nameof(MainViewModel.ServerCountText), raised);
    }

    [Fact]
    public async Task AddingASession_UpdatesTheCount()
    {
        using TestHarness harness = TestHarness.Create();
        List<string> raised = await LoadTwoAsync(harness);
        ServerProfileDto added = harness.CreateServer("SFTP");
        harness.DialogService.ServerDialogAnswer = new ServerDialogResult(added, true);

        await harness.Main.ServerList.AddServerCommand.ExecuteAsync(null);

        Assert.Equal(3, harness.Main.ServerCount);
        Assert.Contains(nameof(MainViewModel.ServerCountText), raised);
    }

    /// <summary>A tool is one of the user's entries; a shared session is counted apart.</summary>
    [Fact]
    public void LoadingTheList_CountsToolsAndLeavesSharedSessionsOut()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto tool = harness.CreateServer("SSH");
        tool.Id = "tool";
        tool.ConnectionType = "TOOL:base64";
        ServerProfileDto shared = harness.CreateServer("RDP");
        shared.Id = SharedSessionIds.Prefix + "team-1";

        harness.Main.ServerList.LoadServers([harness.CreateServer("SSH"), tool, shared], new AppSettings());

        Assert.Equal(2, harness.Main.ServerCount);
    }

    /// <summary>
    /// The shared sessions can reach the tree before the local ones do, once a save has been
    /// published: the list then holds no local row, and must not overwrite the number the shell
    /// read from disk with its own zero.
    /// </summary>
    [Fact]
    public async Task SharedSessionsListedBeforeTheLocalOnesAtStartup_NeverShowAnotherCount()
    {
        SharedSessionTestData shared = CreateShared();
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: manager => new ProfileLookup(manager, shared.Provider));
        await harness.Main.ConfigManager.SaveServersAsync(
            [harness.CreateServer("SSH"), harness.CreateServer("RDP")]);

        // The published save is what lets the list take shared rows before its first load.
        await harness.Main.ConfigManager.MergeSettingAsync(settings => settings.SharedSessionSources.Add(
            new SharedSessionSourceDto
            {
                Id = SharedSessionTestData.SourceId,
                Name = "Team",
                Path = @"C:\shares\team.mxtsessions",
                Enabled = true,
            }));

        List<int> counts = [];
        List<string> texts = [];
        int sharedRowsBeforeTheLoad = 0;
        int localRowsBeforeTheLoad = -1;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ServerCount))
            {
                counts.Add(harness.Main.ServerCount);
                if (counts.Count == 1)
                {
                    // Between the shell's own write and the load of the list.
                    shared.Provider.RaiseSourceReloaded(LoadedSource());
                    sharedRowsBeforeTheLoad = harness.Main.ServerList.SharedServerCount;
                    localRowsBeforeTheLoad = harness.Main.ServerList.Servers.Count - sharedRowsBeforeTheLoad;
                }
            }
            else if (args.PropertyName == nameof(MainViewModel.ServerCountText) && counts.Count > 0)
            {
                texts.Add(harness.Main.ServerCountText);
            }
        };

        await harness.Main.LoadCommand.ExecuteAsync(null);

        Assert.Equal(2, sharedRowsBeforeTheLoad);
        Assert.Equal(0, localRowsBeforeTheLoad);
        Assert.Equal(4, harness.Main.ServerList.Servers.Count);
        Assert.True(counts.TrueForAll(count => count == 2), "Counts: " + string.Join(", ", counts));
        Assert.True(
            texts.Count > 0 && texts.TrueForAll(text => text.StartsWith("2 ", StringComparison.Ordinal)),
            "Texts: " + string.Join(" | ", texts));
    }

    [Fact]
    public void ARefreshOfTheSharedRowsAlone_DoesNotRaiseTheLocalCount()
    {
        SharedSessionTestData shared = CreateShared();
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: manager => new ProfileLookup(manager, shared.Provider));
        harness.Main.ServerList.LoadServers([harness.CreateServer("SSH")], new AppSettings());
        List<string> raised = [];
        harness.Main.ServerList.PropertyChanged += (_, args) => raised.Add(args.PropertyName ?? string.Empty);

        harness.Main.ServerList.RefreshSharedSessions();

        Assert.Contains(nameof(ServerListViewModel.SharedServerCount), raised);
        Assert.DoesNotContain(nameof(ServerListViewModel.LocalServerCount), raised);
    }

    private static SharedSessionTestData CreateShared()
    {
        SharedSessionTestData shared = SharedSessionTestData.Create();
        shared.Provider.SetContents([shared.Profile, shared.DirectProfile], [shared.Gateway], [LoadedSource()]);
        return shared;
    }

    private static SharedSessionSourceState LoadedSource() =>
        StubSharedSessionProvider.Loaded(SharedSessionTestData.SourceId, "Team", 2);

    /// <summary>
    /// Loads two sessions and leaves the count as the shell's own load does, so each test observes
    /// only what its action changes.
    /// </summary>
    /// <returns>The names of the properties the shell raises from here on.</returns>
    private static async Task<List<string>> LoadTwoAsync(TestHarness harness)
    {
        await harness.PersistServerAsync(harness.CreateServer("SSH"));
        await harness.PersistServerAsync(harness.CreateServer("RDP"));
        harness.Main.ServerCount = 2;

        List<string> raised = [];
        harness.Main.PropertyChanged += (_, args) => raised.Add(args.PropertyName ?? string.Empty);
        return raised;
    }

    private static ServerItemViewModel Row(TestHarness harness, string id) =>
        harness.Main.ServerList.Servers.Single(server => server.Id == id);
}
