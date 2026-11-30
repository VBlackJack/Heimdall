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

using Heimdall.App.ViewModels;
using Heimdall.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Enums;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Core.Services;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that a broadcast of a command that is not a Windows one leaves PowerShell and WinRM
/// terminals out, says how many it left out, and checks again when it sends.
/// </summary>
/// <remarks>
/// A Linux command pasted into a PowerShell terminal is read as PowerShell, which turns a
/// harmless line into a different one. The rule is about the active template: with the Windows
/// template selected the same terminals are the right place to send to.
/// </remarks>
public sealed class CommandLibraryBroadcastPowerShellTests
{
    private const string LinuxPattern = "uptime";
    private const string WindowsPattern = "Get-Date";

    [Fact]
    public async Task ALinuxTemplate_LeavesPowerShellAndWinRmTerminalsOut()
    {
        var broadcaster = Targets(sshIsOrigin: true);
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: false);

        Assert.Equal(["ssh"], viewModel.BroadcastTargets.Select(t => t.Id));
        Assert.Equal(2, viewModel.BroadcastSkippedCount);
        Assert.True(viewModel.HasBroadcastSkipped);
        Assert.Contains("2", viewModel.BroadcastSkippedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALinuxTemplate_NeverSendsToThePowerShellTerminals()
    {
        var broadcaster = Targets(sshIsOrigin: true);
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: false);
        viewModel.IsBroadcastPanelOpen = true;

        viewModel.SelectAllBroadcastTargetsCommand.Execute(null);
        await viewModel.BroadcastAsync();

        Assert.Equal([("ssh", LinuxPattern)], broadcaster.Sent);
    }

    [Fact]
    public async Task AWindowsTemplate_OffersAndSendsToThePowerShellTerminals()
    {
        var broadcaster = Targets(sshIsOrigin: true);
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: true);
        viewModel.IsBroadcastPanelOpen = true;

        Assert.Equal(["ssh", "winrm", "local"], viewModel.BroadcastTargets.Select(t => t.Id));
        Assert.Equal(0, viewModel.BroadcastSkippedCount);
        Assert.False(viewModel.HasBroadcastSkipped);
        Assert.Equal(string.Empty, viewModel.BroadcastSkippedText);

        viewModel.SelectAllBroadcastTargetsCommand.Execute(null);
        await viewModel.BroadcastAsync();

        Assert.Equal(
            [("ssh", WindowsPattern), ("winrm", WindowsPattern), ("local", WindowsPattern)],
            broadcaster.Sent);
    }

    /// <summary>
    /// The list can be older than the template: a PowerShell terminal ticked under the Windows
    /// template must not receive the text of the Linux one switched to afterwards, even when
    /// nothing has re-read the list yet.
    /// </summary>
    [Fact]
    public async Task SwitchingToALinuxTemplate_BeforeSending_DropsTheTickedPowerShellTerminals()
    {
        var broadcaster = Targets(sshIsOrigin: true);
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: true);

        Assert.False(viewModel.IsBroadcastPanelOpen);
        viewModel.SelectAllBroadcastTargetsCommand.Execute(null);
        Assert.Equal(3, viewModel.SelectedBroadcastCount);

        viewModel.SelectTemplatePlatform(useWindows: false);
        Assert.Equal(3, viewModel.BroadcastTargets.Count);

        await viewModel.BroadcastAsync();

        Assert.Equal([("ssh", LinuxPattern)], broadcaster.Sent);
    }

    /// <summary>
    /// With the panel open the list follows the template, so what is shown is what will be sent.
    /// </summary>
    [Fact]
    public async Task SwitchingTemplate_WithThePanelOpen_RereadsTheTerminals()
    {
        var broadcaster = Targets(sshIsOrigin: true);
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: true);
        viewModel.IsBroadcastPanelOpen = true;
        Assert.Equal(3, viewModel.BroadcastTargets.Count);

        viewModel.SelectTemplatePlatform(useWindows: false);

        Assert.Equal(["ssh"], viewModel.BroadcastTargets.Select(t => t.Id));
        Assert.Equal(2, viewModel.BroadcastSkippedCount);

        viewModel.SelectTemplatePlatform(useWindows: true);

        Assert.Equal(3, viewModel.BroadcastTargets.Count);
        Assert.Equal(0, viewModel.BroadcastSkippedCount);
    }

    /// <summary>
    /// When every ticked row turns out to be withheld nothing is sent, and the status line says
    /// why instead of leaving the operator with a button that did nothing.
    /// </summary>
    [Fact]
    public async Task WhenEveryTickedRowIsWithheld_TheStatusSaysSo()
    {
        var broadcaster = new CommandLibraryBroadcastHarness.FakeBroadcaster();
        broadcaster.Targets.Add(new CommandBroadcastTarget("winrm", "win-01", "WINRM", true) { IsPowerShell = true });
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: true);
        Assert.Equal(1, viewModel.SelectedBroadcastCount);

        viewModel.SelectTemplatePlatform(useWindows: false);
        await viewModel.BroadcastAsync();

        Assert.Empty(broadcaster.Sent);
        Assert.True(viewModel.HasBroadcastStatus);
        Assert.Equal(viewModel.BroadcastSkippedText, viewModel.BroadcastStatus);
        Assert.Equal(1, viewModel.BroadcastSkippedCount);
    }

    [Fact]
    public async Task WithoutABroadcaster_TheSkippedCountIsReset()
    {
        var broadcaster = Targets(sshIsOrigin: true);
        using var viewModel = await CreateAsync(broadcaster, windowsTemplate: false);
        Assert.Equal(2, viewModel.BroadcastSkippedCount);

        viewModel.CommandBroadcaster = null;
        viewModel.RefreshBroadcastTargets();

        Assert.Equal(0, viewModel.BroadcastSkippedCount);
        Assert.False(viewModel.HasBroadcastSkipped);
    }

    private static CommandLibraryBroadcastHarness.FakeBroadcaster Targets(bool sshIsOrigin)
    {
        var fake = new CommandLibraryBroadcastHarness.FakeBroadcaster();
        fake.Targets.Add(new CommandBroadcastTarget("ssh", "web-01", "SSH", sshIsOrigin));
        fake.Targets.Add(new CommandBroadcastTarget("winrm", "win-01", "WINRM", false) { IsPowerShell = true });
        fake.Targets.Add(new CommandBroadcastTarget("local", "shell", "LOCAL", false) { IsPowerShell = true });
        return fake;
    }

    private static async Task<CommandLibraryViewModel> CreateAsync(
        CommandLibraryBroadcastHarness.FakeBroadcaster broadcaster, bool windowsTemplate)
    {
        var action = new ActionModel
        {
            Id = "a",
            Title = "Alpha",
            Category = "Linux",
            Platform = Platform.Both,
            WindowsCommandTemplate = new CommandTemplate
            {
                Id = "a-windows",
                Name = "Alpha",
                Platform = Platform.Windows,
                CommandPattern = WindowsPattern
            },
            LinuxCommandTemplate = new CommandTemplate
            {
                Id = "a-linux",
                Name = "Alpha",
                Platform = Platform.Linux,
                CommandPattern = LinuxPattern
            }
        };

        var services = new ServiceCollection();
        services.AddSingleton<ILocalizationService, FakeTwinShellLocalizationService>();
        services.AddScoped<IActionService>(_ => new FakeActionService([action]));
        services.AddScoped<IFavoritesService, FakeFavoritesService>();
        services.AddScoped<ISearchService, SearchService>();
        services.AddScoped<ICommandGeneratorService, CommandGeneratorService>();

        var viewModel = new CommandLibraryViewModel(
            services.BuildServiceProvider(),
            configManager: null!,
            await CommandLibraryTestHelpers.CreateAppLocalizerAsync(),
            new SilentDialogService { ConfirmResult = true },
            gitSyncService: null!,
            transferService: null!)
        {
            CommandBroadcaster = broadcaster
        };

        await viewModel.InitializeAsync(targetHost: null);
        viewModel.SelectAction(viewModel.AllEntries[0]);
        viewModel.SelectTemplatePlatform(windowsTemplate);
        viewModel.RefreshBroadcastTargets();
        return viewModel;
    }
}
