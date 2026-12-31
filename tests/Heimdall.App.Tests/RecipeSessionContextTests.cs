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
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// A recipe runs against the session selected in the tree, on that session's own port, whichever
/// route opened it.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private const string RecipeId = "acme.ping";
    private const string OtherRecipeHost = "other.example.com";
    private const int OwnPort = 2222;

    [Theory]
    [InlineData("SSH")]
    [InlineData("SFTP")]
    [InlineData("WINRM")]
    [InlineData("VNC")]
    [InlineData("FTP")]
    public void RecipeContext_CarriesThePortOfTheSelectedSessionsProtocol(string protocol)
    {
        using TestHarness harness = TestHarness.Create();
        ToolDescriptor recipe = RegisterRecipe(harness);
        ServerProfileDto dto = harness.CreateServer(protocol);
        dto.SshPort = OwnPort;
        dto.WinRmPort = OwnPort;
        dto.VncPort = OwnPort;
        dto.FtpPort = OwnPort;
        dto.RemotePort = DefaultPorts.Rdp;
        harness.Main.ServerList.SelectedServer = ServerItemViewModel.FromDto(dto);

        ToolContext? context = ToolsTabPopulationService.CreateInheritedToolContext(recipe, harness.Main);

        Assert.Equal(OwnPort, context?.TargetPort);
    }

    [Fact]
    public async Task Palette_Recipe_TargetsTheSelectedSessionAndNotAnOlderTab()
    {
        using TestHarness harness = TestHarness.Create();
        ToolDescriptor recipe = RegisterRecipe(harness);
        List<ToolContext?> contexts = CaptureToolContexts(harness);
        await harness.Main.OpenToolTabAsync(recipe.Id, recipe.Id, new ToolContext(TargetHost: OtherRecipeHost));
        SelectSshSession(harness);

        await harness.Main.CommandPalette.ConnectFromPaletteCommand.ExecuteAsync(RecipeRow(recipe));

        Assert.Equal(2, contexts.Count);
        Assert.Equal("demo.example.com", contexts[1]?.TargetHost);
        Assert.Equal(OwnPort, contexts[1]?.TargetPort);
    }

    [Fact]
    public async Task Palette_RecipeDockedInASplit_TargetsTheSessionSelectedInTheTree()
    {
        using TestHarness harness = TestHarness.Create();
        ToolDescriptor recipe = RegisterRecipe(harness);
        List<ToolContext?> contexts = CaptureToolContexts(harness);
        SelectSshSession(harness);
        harness.Main.Connection.ActiveSession = AddExistingSession(harness);

        await harness.Main.CommandPalette.ConnectSplitFromPaletteCommand.ExecuteAsync(RecipeRow(recipe));

        ToolContext? context = Assert.Single(contexts);
        Assert.Equal("demo.example.com", context?.TargetHost);
        Assert.Equal(OwnPort, context?.TargetPort);
    }

    [Fact]
    public void RecipeContext_OfASavedToolEntry_CarriesNoPort()
    {
        using TestHarness harness = TestHarness.Create();
        ToolDescriptor recipe = RegisterRecipe(harness);
        ServerProfileDto dto = harness.CreateServer("TOOL:TLSAUDIT");
        harness.Main.ServerList.SelectedServer = ServerItemViewModel.FromDto(dto);

        ToolContext? context = ToolsTabPopulationService.CreateInheritedToolContext(recipe, harness.Main);

        Assert.Equal("demo.example.com", context?.TargetHost);
        Assert.Null(context?.TargetPort);
    }

    [Fact]
    public async Task Palette_RecipeWithNoSessionSelected_DoesNotReturnToATabBoundToAHost()
    {
        using TestHarness harness = TestHarness.Create();
        ToolDescriptor recipe = RegisterRecipe(harness);
        List<ToolContext?> contexts = CaptureToolContexts(harness);
        await harness.Main.OpenToolTabAsync(recipe.Id, recipe.Id, new ToolContext(TargetHost: OtherRecipeHost));

        await harness.Main.CommandPalette.ConnectFromPaletteCommand.ExecuteAsync(RecipeRow(recipe));
        // The tab opened without a session is the one a second request comes back to.
        ToolOpenOutcome again = await harness.Main.OpenToolTabAsync(recipe.Id, recipe.Id, null);

        Assert.Equal(2, contexts.Count);
        Assert.Null(contexts[1]);
        Assert.Equal(ToolOpenOutcome.FocusedExisting, again);
    }

    [Fact]
    public async Task OpenWithNoSession_DoesNotReturnToADockedRecipeThatBecameItsOwnTab()
    {
        using TestHarness harness = TestHarness.Create();
        ToolDescriptor recipe = RegisterRecipe(harness);
        CaptureToolContexts(harness);
        SelectSshSession(harness);
        SessionTabViewModel session = AddExistingSession(harness);
        harness.Main.Connection.ActiveSession = session;
        await harness.Main.CommandPalette.ConnectSplitFromPaletteCommand.ExecuteAsync(RecipeRow(recipe));
        // The session pane is closed, so the docked recipe is all the tab holds.
        session.SetRootContent(Assert.Single(
            SplitTreeHelper.EnumerateLeaves(session.RootContent),
            pane => pane.ConnectionType.StartsWith("TOOL:", StringComparison.Ordinal)));
        harness.Main.ServerList.SelectedServer = null;

        ToolOpenOutcome outcome = await harness.Main.OpenToolTabAsync(recipe.Id, recipe.Id, null);

        Assert.Equal(ToolOpenOutcome.Opened, outcome);
    }

    private static ToolDescriptor RegisterRecipe(TestHarness harness)
    {
        harness.Main.ToolRegistry.RegisterRecipeTools(
            [RecipeTestFiles.Recipe(RecipeId, "Ping")],
            _ => throw new InvalidOperationException("never built"));
        return Assert.Single(harness.Main.ToolRegistry.All, tool => tool.IsRecipe);
    }

    private static List<ToolContext?> CaptureToolContexts(TestHarness harness)
    {
        List<ToolContext?> contexts = [];
        harness.EmbeddedSessionManager.CreateToolControlBehavior = (_, _, context, _) =>
        {
            contexts.Add(context);
            return new object();
        };
        return contexts;
    }

    private static void SelectSshSession(TestHarness harness)
    {
        ServerProfileDto dto = harness.CreateServer("SSH");
        dto.SshPort = OwnPort;
        harness.Main.ServerList.SelectedServer = ServerItemViewModel.FromDto(dto);
    }

    private static ServerItemViewModel RecipeRow(ToolDescriptor recipe) => new()
    {
        Id = "tool-" + recipe.Id,
        DisplayName = "Ping",
        ConnectionType = "TOOL"
    };
}
