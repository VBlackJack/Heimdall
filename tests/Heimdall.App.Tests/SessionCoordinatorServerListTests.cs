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

using System.Net;
using System.Net.Sockets;
using Heimdall.App.Services;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.Views;
using Heimdall.Core.Codecs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// The server list as the shell wires it: reconnects from a tab, reloads of the tree while
/// sessions are open, and the tree's own edits.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reconnect_TwoTabsOfOneProfileAtOnce_ConnectsBoth(bool automatic)
    {
        // The connect guard belongs to the UI thread. Without a single-threaded context the two
        // reconnects resume on two pool threads and can use its set at the same instant.
        StaDispatcherRunner.Run(async () =>
        {
            using TestHarness harness = TestHarness.Create();
            ServerProfileDto server = harness.CreateServer("SFTP");
            await harness.PersistServerAsync(server);
            SessionTabViewModel first = AddTabOf(harness, server, "source-1");
            SessionTabViewModel second = AddTabOf(harness, server, "source-2");
            ControlledProtocolHandler handler = harness.GetHandler("SFTP");

            RaiseReconnect(harness, first, automatic);
            RaiseReconnect(harness, second, automatic);

            await WaitUntilAsync(() => handler.ConnectCount == 2);
            handler.Result.SetResult(new ConnectionResult(false, "recorded", null));
        });
    }

    [Fact]
    public async Task Reconnect_BesideAConnectionStillDialing_LeavesItsDoubleClickGuardInPlace()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SFTP");
        await harness.PersistServerAsync(server);
        ServerItemViewModel row = Row(harness, server.Id);
        ControlledProtocolHandler handler = harness.GetHandler("SFTP");
        Task<bool> dialing = harness.Main.ServerList.ConnectAlongsideAsync(row);
        await handler.Started.Task.WaitAsync(TestTimeout);
        TaskCompletionSource<ConnectionResult> dialingResult = handler.Result;
        handler.Reset();
        handler.Result.SetResult(new ConnectionResult(false, "reconnect", null));

        await harness.Main.ServerList.RestoreServerAsync(
            server.Id, CancellationToken.None, replacesClosedTab: true);

        Assert.Equal(2, handler.ConnectCount);
        Assert.False(await harness.Main.ServerList.ConnectAlongsideAsync(row));
        Assert.Equal(2, handler.ConnectCount);
        dialingResult.SetResult(new ConnectionResult(false, "first", null));
        await dialing.WaitAsync(TestTimeout);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Reconnect_OnlyTheOneTheUserClicked_MayAskForACredential(bool automatic, bool mayAsk)
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SFTP");
        await harness.PersistServerAsync(server);
        SessionTabViewModel source = AddTabOf(harness, server, "source-1");
        ControlledProtocolHandler handler = harness.GetHandler("SFTP");

        RaiseReconnect(harness, source, automatic);

        await handler.Started.Task.WaitAsync(TestTimeout);
        Assert.Equal(mayAsk, handler.LastServer!.AllowCredentialPrompt);
        handler.Result.SetResult(new ConnectionResult(false, "recorded", null));
    }

    [Fact]
    public async Task TreeReload_WithAnOpenSession_KeepsItsRowConnected()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        Connect(harness, SessionIdCodec.Create(server.Id));
        Assert.Equal(nameof(ConnectionState.Connected), Row(harness, server.Id).ConnectionState);

        await harness.PersistServerAsync(server);

        Assert.Equal(nameof(ConnectionState.Connected), Row(harness, server.Id).ConnectionState);
        harness.Main.ServerList.ConnectedFilterEnabled = true;
        Assert.Equal(1, harness.Main.ServerList.FilteredCount);
    }

    [Fact]
    public async Task TreeReload_WithAnOpenSharedSession_KeepsItsRowConnected()
    {
        SharedSessionTestData shared = SharedSessionTestData.Create();
        StubSharedSessionProvider provider = new(
            [shared.DirectProfile],
            [],
            [StubSharedSessionProvider.Loaded(SharedSessionTestData.SourceId, "Team", 1)]);
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: configManager => new ProfileLookup(configManager, provider));
        await harness.PersistServerAsync(harness.CreateServer("SSH"));
        Connect(harness, SessionIdCodec.Create(shared.DirectProfile.Id));
        Assert.Equal(nameof(ConnectionState.Connected), Row(harness, shared.DirectProfile.Id).ConnectionState);

        await harness.PersistServerAsync(harness.CreateServer("SSH"));

        Assert.Equal(nameof(ConnectionState.Connected), Row(harness, shared.DirectProfile.Id).ConnectionState);
    }

    [Fact]
    public async Task EditTool_CancellingTheHostQuestion_ChangesNothing()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto tool = harness.CreateServer("TOOL:PING");
        await harness.PersistServerAsync(tool);
        Queue<string?> answers = new(["Renamed", null]);
        harness.DialogService.InputAnswer = answers.Dequeue;

        await harness.Main.ServerList.EditServerByIdAsync(tool.Id, CancellationToken.None);

        Assert.Empty(answers);
        ServerProfileDto persisted = Assert.Single(await harness.Main.ConfigManager.LoadServersAsync());
        Assert.Equal(tool.RemoteServer, persisted.RemoteServer);
        Assert.Equal(tool.DisplayName, persisted.DisplayName);
        Assert.Equal(tool.RemoteServer, Row(harness, tool.Id).RemoteServer);
    }

    [Fact]
    public async Task EditTool_AnEmptyHostConfirmed_ClearsIt()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto tool = harness.CreateServer("TOOL:PING");
        await harness.PersistServerAsync(tool);
        Queue<string?> answers = new(["Renamed", string.Empty]);
        harness.DialogService.InputAnswer = answers.Dequeue;

        await harness.Main.ServerList.EditServerByIdAsync(tool.Id, CancellationToken.None);

        ServerProfileDto persisted = Assert.Single(await harness.Main.ConfigManager.LoadServersAsync());
        Assert.Equal(string.Empty, persisted.RemoteServer);
        Assert.Equal("Renamed", persisted.DisplayName);
    }

    [Fact]
    public async Task InlineFolderRename_UnderAFilter_RewritesTheHiddenSubFoldersToo()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto shown = CreateFolderServer(harness, "shown", "Old/A");
        shown.IsFavorite = true;
        await harness.PersistServerAsync(shown);
        await harness.PersistServerAsync(CreateFolderServer(harness, "hidden", "Old/B"));
        harness.Main.ServerList.FavoriteFilterEnabled = true;
        FolderViewModel folder = FindFolder(harness.Main, "Old");
        Assert.Single(folder.SubFolders);
        FolderRenameResult renamed = await new FolderRenameService(harness.Main.ConfigManager)
            .RenameAsync("Old", "New");

        harness.Main.ServerList.ApplyInlineFolderRename(folder, "Old", renamed);
        harness.Main.ServerList.FavoriteFilterEnabled = false;

        Assert.Equal(
            ["New/A", "New/B"],
            folder.SubFolders.Select(child => child.FullPath).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task InlineFolderRename_AfterTheTreeWasReloaded_ShowsTheFolderAtItsNewPath()
    {
        using TestHarness harness = TestHarness.Create();
        await harness.PersistServerAsync(CreateFolderServer(harness, "shown", "Old/A"));
        List<ServerProfileDto> oldServers = await harness.Main.ConfigManager.LoadServersAsync();
        AppSettings oldSettings = await harness.Main.ConfigManager.LoadSettingsAsync();
        FolderViewModel folder = FindFolder(harness.Main, "Old");
        FolderRenameResult renamed = await new FolderRenameService(harness.Main.ConfigManager)
            .RenameAsync("Old", "New");
        harness.Main.ServerList.LoadServers(oldServers, oldSettings);

        harness.Main.ServerList.ApplyInlineFolderRename(folder, "Old", renamed);

        FolderViewModel reloaded = FindFolder(harness.Main, "New");
        Assert.Equal("New/A", Assert.Single(reloaded.SubFolders).FullPath);
        Assert.DoesNotContain(harness.Main.ServerList.GroupedServers, root => root.FullPath == "Old");
    }

    [Fact]
    public async Task RecipeContext_ForAnSshSession_TakesTheSshPort()
    {
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        server.SshPort = 2222;
        await harness.PersistServerAsync(server);
        harness.Main.ServerList.SelectedServer = Row(harness, server.Id);
        ToolDescriptor recipe = new(
            "RCP:demo", ToolCategory.Network, "ToolCategoryNetwork", "Demo", null, ["demo"], false,
            RecipeAuthor: "author");

        ToolContext? context = ToolsTabPopulationService.CreateInheritedToolContext(recipe, harness.Main);

        Assert.Equal(2222, context?.TargetPort);
    }

    [Fact]
    public async Task TestReachability_ForAnSshSession_ProbesTheSshPort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using TestHarness harness = TestHarness.Create();
        ServerProfileDto server = harness.CreateServer("SSH");
        server.RemoteServer = IPAddress.Loopback.ToString();
        server.SshPort = port;
        await harness.PersistServerAsync(server);
        List<string> statuses = [];
        harness.Main.ServerList.StatusMessageRequested += statuses.Add;

        await harness.Main.ServerList.TestReachabilityCommand.ExecuteAsync(Row(harness, server.Id));

        Assert.Equal(
            harness.Main.GetLocalizer().Format(
                "StatusReachabilityTesting", server.RemoteServer, port),
            statuses[0]);
    }

    private static SessionTabViewModel AddTabOf(TestHarness harness, ServerProfileDto server, string sessionId)
    {
        SessionTabViewModel tab = harness.Main.Connection.AddSession(sessionId, server.DisplayName, "SFTP");
        tab.OriginalServerId = server.Id;
        return tab;
    }

    private static void RaiseReconnect(TestHarness harness, SessionTabViewModel tab, bool automatic)
    {
        Action<SessionTabViewModel, string, string> callback = Assert.IsType<Action<SessionTabViewModel, string, string>>(
            harness.EmbeddedSessionManager.ReconnectRequestedCallback);
        EmbeddedSessionManager.ForwardReconnectRequest(
            tab,
            automatic ? ReconnectRequestContext.Automatic(1, 1) : ReconnectRequestContext.Manual,
            callback);
    }

    private static void Connect(TestHarness harness, string sessionId)
    {
        Assert.True(harness.StateMachine.TryTransition(sessionId, ConnectionState.Initializing));
        Assert.True(harness.StateMachine.TryTransition(sessionId, ConnectionState.ValidatingConfig));
        Assert.True(harness.StateMachine.TryTransition(sessionId, ConnectionState.LaunchingSsh));
        Assert.True(harness.StateMachine.TryTransition(sessionId, ConnectionState.Connected));
    }

    private static ServerItemViewModel Row(TestHarness harness, string id) =>
        Assert.Single(harness.Main.ServerList.Servers, row => string.Equals(row.Id, id, StringComparison.Ordinal));
}
