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
using Heimdall.App.Services;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Services;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins what each surface of the command library does when its database could not be opened.
/// </summary>
public sealed class CommandLibraryUnavailableTests
{
    [Fact]
    public async Task TheLibraryPage_ShowsTheReason_AndRefusesEveryWriteAndTheSync()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var dialog = new SilentDialogService { ConfirmResult = true };
        using var viewModel = new CommandLibraryViewModel(
            UnavailableProvider(),
            configManager: null!,
            localizer,
            dialog,
            gitSyncService: null!,
            transferService: null!);
        bool editorShown = false;
        viewModel.ShowActionDialogAsync = _ => { editorShown = true; return Task.FromResult(false); };
        viewModel.ShowOpenFileDialog = _ => { editorShown = true; return null; };

        await viewModel.InitializeAsync(targetHost: null);

        string reason = localizer["ToolCmdLibUnavailable"];
        Assert.NotEqual("ToolCmdLibUnavailable", reason);
        Assert.Empty(viewModel.AllEntries);
        Assert.Equal(reason, viewModel.EmptyStateMessage);
        viewModel.RefreshLocalizedText();
        Assert.Equal(reason, viewModel.EmptyStateMessage);

        await viewModel.SyncAsync();
        await viewModel.ImportAsync();
        await viewModel.AddActionAsync();
        await viewModel.EditActionAsync(null);
        await viewModel.DeleteActionAsync(null);
        await viewModel.DuplicateSelectedAsync();
        await viewModel.NewRunbookAsync();

        Assert.False(editorShown);
        Assert.Equal(7, dialog.Shown.Count(shown => shown.StartsWith("warning:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task APostConnectLibraryStep_FailsWithTheReason()
    {
        var resolver = new CommandLibraryStepResolver(
            UnavailableProvider().GetRequiredService<IServiceScopeFactory>());

        PostConnectResolveResult result = await resolver.ResolveAsync(
            new PostConnectStep { CommandLibraryId = "anything" }, CancellationToken.None);

        Assert.Equal(PostConnectResolveStatus.BrokenLibraryUnavailable, result.Status);
        Assert.Equal("ToolCmdLibUnavailable", result.ReasonKey);
    }

    // The runner hands the reason on, so the session can say it rather than "broken".
    [Fact]
    public async Task APostConnectRun_ReportsTheReason()
    {
        var resolver = new CommandLibraryStepResolver(
            UnavailableProvider().GetRequiredService<IServiceScopeFactory>());
        var reported = new List<PostConnectRunProgress>();
        var written = new List<string>();

        await new PostConnectSequenceRunner().RunAsync(
            [new PostConnectStep { CommandLibraryId = "anything", Enabled = true }],
            written.Add,
            new InlineProgress(reported.Add),
            CancellationToken.None,
            resolver);

        Assert.Empty(written);
        Assert.Equal("ToolCmdLibUnavailable", reported[^1].ReasonKey);
    }

    private sealed class InlineProgress(Action<PostConnectRunProgress> report)
        : IProgress<PostConnectRunProgress>
    {
        public void Report(PostConnectRunProgress value) => report(value);
    }

    // An unread library says nothing about a linked entry: the step is not marked broken.
    [Fact]
    public async Task TheSessionDialog_LeavesLinkedStepsAlone()
    {
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(new ServerProfileDto
        {
            PostConnectSteps = [new PostConnectStep { CommandLibraryId = "anything", Enabled = true }]
        });
        vm.ServiceScopeFactory = UnavailableProvider().GetRequiredService<IServiceScopeFactory>();

        await vm.InitializePostConnectLinksAsync();

        Assert.False(vm.PostConnectSteps.Single().IsBroken);
    }

    [Fact]
    public async Task ThePicker_ShowsTheReason()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var picker = new CommandLibraryPickerDialogViewModel(
            localizer, UnavailableProvider().GetRequiredService<IServiceScopeFactory>());

        await picker.LoadCommand.ExecuteAsync(null);

        Assert.Equal(localizer["ToolCmdLibUnavailable"], picker.ErrorMessage);
        Assert.Empty(picker.Actions);
    }

    internal static ServiceProvider UnavailableProvider()
    {
        var state = new CommandLibraryState();
        state.MarkUnavailable();
        var services = new ServiceCollection();
        services.AddSingleton(state);
        services.AddSingleton<ILocalizationService, FakeTwinShellLocalizationService>();
        services.AddScoped<IActionService>(_ => new FakeActionService(
            [CommandLibraryTestHelpers.CreateLinuxAction("stored", "Stored", "ls")]));
        services.AddScoped<IFavoritesService, FakeFavoritesService>();
        services.AddScoped<ISearchService, SearchService>();
        services.AddScoped<ICommandGeneratorService, CommandGeneratorService>();
        return services.BuildServiceProvider();
    }
}

public sealed partial class SessionCoordinatorPreMountTests
{
    [Fact]
    public async Task PaletteSnippets_SayWhyThereAreNone_WhenTheLibraryIsUnavailable()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        typeof(CommandPaletteViewModel)
            .GetField("_scopeFactory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(palette, CommandLibraryUnavailableTests.UnavailableProvider()
                .GetRequiredService<IServiceScopeFactory>());

        await (Task)typeof(CommandPaletteViewModel)
            .GetMethod("RefreshSnippetCacheAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(palette, null)!;

        Assert.Empty(palette.Snippets);
        Assert.NotEqual(string.Empty, harness.Main.StatusText);
        Assert.Equal(harness.Main.GetLocalizer()["ToolCmdLibUnavailable"], harness.Main.StatusText);
    }
}
