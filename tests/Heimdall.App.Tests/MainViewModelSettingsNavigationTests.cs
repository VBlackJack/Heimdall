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

using System.ComponentModel;
using System.IO;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.Services.SessionSnapshot;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.ViewModels.Settings;
using Heimdall.App.ViewModels.Shell;
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.App.Views;
using Heimdall.Core.Certificates;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Core.Updates;
using Heimdall.Sftp;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// Verifies that MainViewModel keeps Settings selected until its save outcome is known.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class MainViewModelSettingsNavigationTests : IDisposable
{

    /// <summary>
    /// This class reaches CredentialProtector through the code under test without naming it.
    /// The runtime guard found it on 2026-09-20; the source census never nominated it.
    /// </summary>
    private readonly CredentialProtectorStateScope _protectorState = new();

    /// <inheritdoc />
    public void Dispose() => _protectorState.Dispose();
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Ensures the target tab is applied only after a delayed settings save succeeds.
    /// </summary>
    [Fact]
    public async Task SelectedTab_SavePending_KeepsSettingsUntilSaveSucceedsThenNavigatesOnce()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.DelayedSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.IsDirty = true;
        int aboutNavigationCount = 0;
        TaskCompletionSource<bool> aboutNavigated = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(
                    args.PropertyName,
                    nameof(MainViewModel.IsAboutTabSelected),
                    StringComparison.Ordinal)
                && string.Equals(harness.Main.SelectedTab, "About", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref aboutNavigationCount);
                aboutNavigated.TrySetResult(true);
            }
        };

        harness.Main.SelectedTab = "About";

        await harness.Config.MergeStarted.Task.WaitAsync(TestTimeout);
        Assert.Equal("Settings", harness.Main.SelectedTab);
        Assert.Equal(0, Volatile.Read(ref aboutNavigationCount));

        harness.Config.ReleaseMerge();
        await aboutNavigated.Task.WaitAsync(TestTimeout);

        Assert.Equal("About", harness.Main.SelectedTab);
        Assert.Equal(1, Volatile.Read(ref aboutNavigationCount));
        Assert.Equal(1, harness.Dialog.SavePromptCount);
    }

    /// <summary>
    /// Ensures settings validation failure prevents the requested tab change.
    /// </summary>
    [Fact]
    public async Task SelectedTab_SaveReturnsFalse_LeavesSettingsSelected()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.MaxEmbeddedSessions = 0;
        int aboutNavigationCount = 0;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(
                    args.PropertyName,
                    nameof(MainViewModel.IsAboutTabSelected),
                    StringComparison.Ordinal)
                && string.Equals(harness.Main.SelectedTab, "About", StringComparison.Ordinal))
            {
                aboutNavigationCount++;
            }
        };

        harness.Main.SelectedTab = "About";

        Assert.Equal("Settings", harness.Main.SelectedTab);
        Assert.Equal(0, aboutNavigationCount);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
        Assert.Equal(1, harness.Dialog.SavePromptCount);
    }

    /// <summary>
    /// The guard holds the user on Settings when the save fails. Holding them there
    /// without a word means every further attempt to leave repeats the same silent
    /// refusal, with nothing on screen to act on.
    /// </summary>
    [Fact]
    public async Task SelectedTab_SaveReturnsFalse_SaysWhyItIsHoldingYou()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.MaxEmbeddedSessions = 0;

        harness.Main.SelectedTab = "About";

        Assert.Equal("Settings", harness.Main.SelectedTab);
        var warning = Assert.Single(harness.Dialog.WarningCalls);

        // This harness loads the real locale files, so the expectation is derived from the
        // same source as the production call rather than restating the English wording.
        Assert.Equal(harness.Main.Localize("SettingsCloseSaveFailedTitle"), warning.Title);
        Assert.Equal(harness.Main.Localize("SettingsCloseSaveFailedMessage"), warning.Message);
    }

    /// <summary>
    /// Ensures the existing settings save exception path prevents the requested tab change.
    /// </summary>
    [Fact]
    public async Task SelectedTab_SaveThrows_LeavesSettingsSelected()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.Throw);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.IsDirty = true;
        int aboutNavigationCount = 0;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(
                    args.PropertyName,
                    nameof(MainViewModel.IsAboutTabSelected),
                    StringComparison.Ordinal)
                && string.Equals(harness.Main.SelectedTab, "About", StringComparison.Ordinal))
            {
                aboutNavigationCount++;
            }
        };

        harness.Main.SelectedTab = "About";

        Assert.True(harness.Config.MergeStarted.Task.IsCompletedSuccessfully);
        Assert.Equal("Settings", harness.Main.SelectedTab);
        Assert.Equal(0, aboutNavigationCount);
        Assert.Equal(1, harness.Dialog.SavePromptCount);
    }

    /// <summary>
    /// Ensures saving a new locale reprojects a status owned by the application state machine.
    /// </summary>
    [Fact]
    public async Task SelectedTab_LocaleSave_ReprojectsLocalizedApplicationStatusExactlyOnce()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        string englishStatus = harness.Main.StatusText;
        int statusNotificationCount = 0;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(args.PropertyName, nameof(MainViewModel.StatusText), StringComparison.Ordinal))
            {
                statusNotificationCount++;
            }
        };

        await SaveFrenchLocaleAndNavigateAsync(harness);

        Assert.NotEqual(englishStatus, harness.Main.StatusText);
        Assert.Equal(harness.Localizer["StatusReady"], harness.Main.StatusText);
        Assert.Equal(1, statusNotificationCount);
    }

    /// <summary>
    /// Ensures the computed split drop label is invalidated exactly once after a locale save.
    /// </summary>
    [Fact]
    public async Task SelectedTab_LocaleSave_NotifiesDropToMergeTextExactlyOnce()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        int dropTextNotificationCount = 0;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(args.PropertyName, nameof(MainViewModel.DropToMergeText), StringComparison.Ordinal))
            {
                dropTextNotificationCount++;
            }
        };

        await SaveFrenchLocaleAndNavigateAsync(harness);

        Assert.Equal(harness.Localizer["SplitDropToMerge"], harness.Main.DropToMergeText);
        Assert.Equal(1, dropTextNotificationCount);
    }

    /// <summary>
    /// Ensures a transient or raw status is not replaced by an application-state label.
    /// </summary>
    [Fact]
    public async Task SelectedTab_LocaleSave_PreservesTransientStatus()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.StatusText = "gateway refused";
        int statusNotificationCount = 0;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(args.PropertyName, nameof(MainViewModel.StatusText), StringComparison.Ordinal))
            {
                statusNotificationCount++;
            }
        };

        await SaveFrenchLocaleAndNavigateAsync(harness);

        Assert.Equal("gateway refused", harness.Main.StatusText);
        Assert.Equal(0, statusNotificationCount);
    }

    /// <summary>
    /// Ensures locale changes stop affecting the shell after the root view model is disposed.
    /// </summary>
    [Fact]
    public async Task LocaleChanged_AfterDispose_DoesNotRefreshShellState()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        string statusBeforeDispose = harness.Main.StatusText;
        int dropTextNotificationCount = 0;
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(args.PropertyName, nameof(MainViewModel.DropToMergeText), StringComparison.Ordinal))
            {
                dropTextNotificationCount++;
            }
        };
        harness.Main.Dispose();

        await harness.Localizer.SwitchLocaleAsync("fr");

        Assert.Equal(statusBeforeDispose, harness.Main.StatusText);
        Assert.Equal(0, dropTextNotificationCount);
    }

    /// <summary>
    /// Ensures an off-thread locale change queues shell reprojection through the UI dispatcher.
    /// </summary>
    [Fact]
    public async Task SelectedTab_LocaleSave_OffUiThreadQueuesShellRefresh()
    {
        using TestHarness harness = await TestHarness.CreateAsync(
            MergeBehavior.ImmediateSuccess,
            checkAccess: false);
        List<Action> queuedActions = [];
        harness.Dispatcher.InvokeAsyncActionHandler = queuedActions.Add;
        string englishStatus = harness.Main.StatusText;

        await SaveFrenchLocaleAndNavigateAsync(harness);

        Assert.Equal(englishStatus, harness.Main.StatusText);
        Assert.NotEmpty(queuedActions);

        foreach (Action queuedAction in queuedActions.ToList())
        {
            queuedAction();
        }

        Assert.Equal(harness.Localizer["StatusReady"], harness.Main.StatusText);
    }

    private static async Task SaveFrenchLocaleAndNavigateAsync(TestHarness harness)
    {
        TaskCompletionSource<bool> aboutNavigated = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Main.PropertyChanged += (_, args) =>
        {
            if (string.Equals(
                    args.PropertyName,
                    nameof(MainViewModel.IsAboutTabSelected),
                    StringComparison.Ordinal)
                && string.Equals(harness.Main.SelectedTab, "About", StringComparison.Ordinal))
            {
                aboutNavigated.TrySetResult(true);
            }
        };
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.DefaultLocale = "fr";
        harness.Main.Settings.IsDirty = true;

        harness.Main.SelectedTab = "About";

        await aboutNavigated.Task.WaitAsync(TestTimeout);
        Assert.Equal("fr", harness.Localizer.CurrentLocale);
        Assert.Equal("About", harness.Main.SelectedTab);
    }

    [Fact]
    public async Task GroupTabsByFolder_ChosenFromTheTabStrip_IsSaved()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);

        harness.Main.Connection.GroupTabsByFolder = true;

        await harness.Config.MergeStarted.Task.WaitAsync(TestTimeout);
        Assert.True((await harness.Config.LoadSettingsAsync()).GroupSessionTabsByFolder);
    }

    [Fact]
    public async Task GroupTabsByFolder_TakenFromTheSettings_IsAppliedAndNotWrittenBack()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);

        await harness.Config.SaveSettingsAsync(new AppSettings { GroupSessionTabsByFolder = true });

        Assert.True(harness.Main.Connection.GroupTabsByFolder);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task TabGroupsOnOwnRow_ChosenFromTheTabStrip_IsSaved()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);

        harness.Main.Connection.TabGroupsOnOwnRow = true;

        await harness.Config.MergeStarted.Task.WaitAsync(TestTimeout);
        Assert.True((await harness.Config.LoadSettingsAsync()).SessionTabGroupsOnOwnRow);
    }

    [Fact]
    public async Task TabGroupsOnOwnRow_TakenFromTheSettings_IsAppliedAndNotWrittenBack()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);

        await harness.Config.SaveSettingsAsync(
            new AppSettings { GroupSessionTabsByFolder = true, SessionTabGroupsOnOwnRow = true });

        Assert.True(harness.Main.Connection.TabGroupsOnOwnRow);
        Assert.True(harness.Main.Connection.IsTabGroupRowActive);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task SessionTabGroupNaming_ChosenFromTheTabStrip_IsSaved()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);

        harness.Main.Connection.SessionTabGroupNaming = SessionTabGroupNaming.ParentsWhenAmbiguous;

        await harness.Config.MergeStarted.Task.WaitAsync(TestTimeout);
        Assert.Equal(
            SessionTabGroupNaming.ParentsWhenAmbiguous,
            (await harness.Config.LoadSettingsAsync()).SessionTabGroupNaming);
    }

    [Fact]
    public async Task SessionTabGroupNaming_TakenFromTheSettings_IsAppliedBeforeTheGroupingAndNotWrittenBack()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        List<string> order = [];
        harness.Main.Connection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ConnectionViewModel.SessionTabGroupNaming)
                or nameof(ConnectionViewModel.GroupTabsByFolder))
            {
                order.Add(args.PropertyName);
            }
        };

        await harness.Config.SaveSettingsAsync(
            new AppSettings { GroupSessionTabsByFolder = true, SessionTabGroupNaming = SessionTabGroupNaming.FullPath });

        Assert.Equal(SessionTabGroupNaming.FullPath, harness.Main.Connection.SessionTabGroupNaming);
        Assert.Equal(
            [nameof(ConnectionViewModel.SessionTabGroupNaming), nameof(ConnectionViewModel.GroupTabsByFolder)],
            order);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    /// <summary>
    /// The echo of an earlier save lands after a newer one has been published: what is applied is
    /// the published snapshot, not the stale argument, so the tabs never regroup in between.
    /// </summary>
    [Fact]
    public async Task GroupTabsByFolder_StaleEchoWhileTheCurrentSnapshotIsNewer_KeepsTheCurrentValue()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Config.Current = new AppSettings { GroupSessionTabsByFolder = false };

        harness.Config.RaiseEcho(new AppSettings { GroupSessionTabsByFolder = true });

        Assert.False(harness.Main.Connection.GroupTabsByFolder);
        Assert.False(harness.Main.CurrentSettings?.GroupSessionTabsByFolder);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    /// <summary>
    /// The echo's post is queued and runs later: by then a newer snapshot is published, and the
    /// post reads it when it runs, not when it was queued.
    /// </summary>
    [Fact]
    public async Task GroupTabsByFolder_QueuedEchoRunsAfterANewerSnapshot_AppliesTheSnapshotAtRunTime()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        List<Action> queuedActions = [];
        harness.Dispatcher.InvokeAsyncActionHandler = queuedActions.Add;
        harness.Config.Current = null;

        harness.Config.RaiseEcho(new AppSettings { GroupSessionTabsByFolder = true });
        harness.Config.Current = new AppSettings { GroupSessionTabsByFolder = false };
        Assert.NotEmpty(queuedActions);
        foreach (Action queuedAction in queuedActions.ToList())
        {
            queuedAction();
        }

        Assert.False(harness.Main.Connection.GroupTabsByFolder);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    /// <summary>
    /// The startup load takes the newest published snapshot over the document it read.
    /// </summary>
    [Fact]
    public async Task Load_CurrentSnapshotDiffersFromTheStoredSettings_FollowsTheCurrentSnapshot()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        Assert.False((await harness.Config.LoadSettingsAsync()).GroupSessionTabsByFolder);
        AppSettings current = new() { GroupSessionTabsByFolder = true, SessionTabGroupsOnOwnRow = true };
        harness.Config.Current = current;

        await harness.Main.LoadCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        Assert.Same(current, harness.Main.CurrentSettings);
        Assert.True(harness.Main.Connection.GroupTabsByFolder);
        Assert.True(harness.Main.Connection.TabGroupsOnOwnRow);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    /// <summary>
    /// A save published while the startup load reads the servers is not overwritten by the
    /// document the load read before it.
    /// </summary>
    [Fact]
    public async Task Load_SavePublishedWhileTheServersLoad_KeepsTheNewerSnapshot()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        Assert.True((await harness.Config.LoadSettingsAsync()).PreventSleepDuringSession);
        harness.Config.ServersGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task load = harness.Main.LoadCommand.ExecuteAsync(null);
        await harness.Config.ServersReadStarted.Task.WaitAsync(TestTimeout);
        AppSettings newer = new() { PreventSleepDuringSession = false };
        harness.Config.Current = newer;
        harness.Config.RaiseEcho(newer);
        harness.Config.ServersGate.SetResult(true);
        await load.WaitAsync(TestTimeout);

        Assert.Same(newer, harness.Main.CurrentSettings);
        Assert.False(harness.Main.Settings.PreventSleepDuringSession);
    }

    /// <summary>
    /// A save published while the reload after a settings save reads the servers is the one the
    /// settings panel is reseeded from.
    /// </summary>
    [Fact]
    public async Task ReloadFromStore_SavePublishedWhileTheServersLoad_ReseedsThePanelFromTheNewerSnapshot()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        Assert.True((await harness.Config.LoadSettingsAsync()).PreventSleepDuringSession);
        harness.Config.ServersGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task reload = harness.Main.ReloadConfigurationFromStoreAsync();
        await harness.Config.ServersReadStarted.Task.WaitAsync(TestTimeout);
        AppSettings newer = new() { PreventSleepDuringSession = false };
        harness.Config.Current = newer;
        harness.Config.RaiseEcho(newer);
        harness.Config.ServersGate.SetResult(true);
        await reload.WaitAsync(TestTimeout);

        Assert.Same(newer, harness.Main.CurrentSettings);
        Assert.False(harness.Main.Settings.PreventSleepDuringSession);
    }

    /// <summary>
    /// A reload after a settings save reads the store, and that read can predate an echo already
    /// published: the published snapshot wins over the older load.
    /// </summary>
    [Fact]
    public async Task ReloadFromStore_LoadOlderThanTheCurrentSnapshot_AppliesTheCurrentSnapshot()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        Assert.False((await harness.Config.LoadSettingsAsync()).GroupSessionTabsByFolder);
        harness.Config.Current = new AppSettings
        {
            GroupSessionTabsByFolder = true,
            SessionTabGroupsOnOwnRow = true
        };

        await harness.Main.ReloadConfigurationFromStoreAsync();

        Assert.True(harness.Main.Connection.GroupTabsByFolder);
        Assert.True(harness.Main.Connection.TabGroupsOnOwnRow);
        Assert.True(harness.Main.CurrentSettings?.GroupSessionTabsByFolder);
        Assert.False(harness.Config.MergeStarted.Task.IsCompleted);
    }

    /// <summary>
    /// A manager that tracks no snapshot keeps the former behavior: the load is what is applied.
    /// </summary>
    [Fact]
    public async Task ReloadFromStore_NoCurrentSnapshot_AppliesTheLoad()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        AppSettings stored = await harness.Config.LoadSettingsAsync();
        stored.GroupSessionTabsByFolder = true;

        await harness.Main.ReloadConfigurationFromStoreAsync();

        Assert.True(harness.Main.Connection.GroupTabsByFolder);
        Assert.Same(stored, harness.Main.CurrentSettings);
    }

    private enum MergeBehavior
    {
        ImmediateSuccess,
        DelayedSuccess,
        Throw
    }

    /// <summary>
    /// The decision both ways of leaving the Settings tab now share.
    /// </summary>
    /// <remarks>
    /// The shell's tab buttons used to run a second copy of this rule in the code-behind: a
    /// yes/no confirm titled "Apply them before leaving?" whose yes called DiscardChangesAsync.
    /// No answer applied the changes, and the one that read like apply destroyed them. These
    /// tests pin the shared method so a copy cannot come back and disagree quietly.
    /// </remarks>
    [Fact]
    public async Task ResolveUnsavedSettings_Save_SavesAndLetsTheCallerLeave()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.IsDirty = true;
        harness.Dialog.SaveDiscardAnswer = true;

        bool mayLeave = await harness.Main.ResolveUnsavedSettingsAsync();

        Assert.True(mayLeave);
        Assert.False(harness.Main.Settings.IsDirty);
        Assert.Equal(1, harness.Dialog.SavePromptCount);
    }

    [Fact]
    public async Task ResolveUnsavedSettings_Discard_LetsTheCallerLeave()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.IsDirty = true;
        harness.Dialog.SaveDiscardAnswer = false;

        bool mayLeave = await harness.Main.ResolveUnsavedSettingsAsync();

        Assert.True(mayLeave);
        Assert.Equal(1, harness.Dialog.SavePromptCount);
    }

    // The tab guard's Discard runs through the settings panel's own DiscardChangesAsync, and the
    // language is now applied the moment it is picked. Leaving the tab therefore has to hand the
    // product back the language it was speaking, or declining an edit leaves the whole shell -
    // not just the panel - in a language the user did not keep.
    [Fact]
    public async Task ResolveUnsavedSettings_Discard_PutsTheLanguageBack()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.Settings.LoadFromSettings(await harness.Config.LoadSettingsAsync());
        harness.Main.SelectedTab = "Settings";

        harness.Main.Settings.DefaultLocale = "fr";
        await harness.Main.Settings.WhenLocaleAppliedAsync();
        Assert.Equal("fr", harness.Localizer.CurrentLocale);

        harness.Dialog.SaveDiscardAnswer = false;

        bool mayLeave = await harness.Main.ResolveUnsavedSettingsAsync();

        Assert.True(mayLeave);
        Assert.Equal("en", harness.Localizer.CurrentLocale);
        Assert.Equal("en", harness.Main.Settings.DefaultLocale);
    }

    [Fact]
    public async Task ResolveUnsavedSettings_Cancel_HoldsTheCaller()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.IsDirty = true;
        harness.Dialog.SaveDiscardAnswer = null;

        bool mayLeave = await harness.Main.ResolveUnsavedSettingsAsync();

        Assert.False(mayLeave);
        // Cancel means stay AND keep the edits: a cancel that discarded would be the same
        // defect this replaced, wearing the opposite label.
        Assert.True(harness.Main.Settings.IsDirty);
    }

    /// <summary>
    /// The regression oracle. The defect was not a wrong branch, it was the wrong QUESTION:
    /// a two-answer confirm standing in for a three-answer decision. Asserting on the outcome
    /// alone would pass again the day somebody reintroduces a yes/no prompt that happens to
    /// save on yes.
    /// </summary>
    [Fact]
    public async Task ResolveUnsavedSettings_NeverAsksATwoAnswerQuestion()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        harness.Main.SelectedTab = "Settings";
        harness.Main.Settings.IsDirty = true;

        foreach (bool? answer in new bool?[] { true, false, null })
        {
            harness.Main.Settings.IsDirty = true;
            harness.Dialog.SaveDiscardAnswer = answer;
            await harness.Main.ResolveUnsavedSettingsAsync();
        }

        Assert.Equal(0, harness.Dialog.ConfirmPromptCount);
        Assert.Equal(3, harness.Dialog.SavePromptCount);
    }

    /// <summary>
    /// "Apply to all saved sessions" keeps every other pending edit and saves the mode it applies.
    /// </summary>
    /// <remarks>
    /// The command used to raise the full configuration reload, which reseeds the panel from disk:
    /// an unrelated field typed a moment before came back to its saved value, the dirty flag
    /// dropped, and the default mode itself, never written, reverted on the spot.
    /// </remarks>
    [Fact]
    public async Task ApplyRdpModeToAll_KeepsOtherPendingEditsAndSavesTheDefaultMode()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        await harness.Config.SaveServersAsync(
            [new ServerProfileDto { Id = "rdp-1", ConnectionType = "RDP", RdpMode = "Embedded" }]);
        harness.Main.Settings.LoadFromSettings(await harness.Config.LoadSettingsAsync());
        int savedMaxSessions = harness.Main.Settings.MaxEmbeddedSessions;
        harness.Main.Settings.MaxEmbeddedSessionsText = (savedMaxSessions + 1).ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        harness.Main.Settings.RdpDefaultMode = "External";

        await harness.Main.Settings.ApplyRdpModeToAllCommand.ExecuteAsync(null);

        Assert.Equal(savedMaxSessions + 1, harness.Main.Settings.MaxEmbeddedSessions);
        Assert.True(harness.Main.Settings.IsDirty);
        Assert.Equal("External", harness.Main.Settings.RdpDefaultMode);
        AppSettings persisted = await harness.Config.LoadSettingsAsync();
        Assert.Equal("External", persisted.RdpDefaultMode);
        Assert.Equal(savedMaxSessions, persisted.MaxEmbeddedSessions);
        Assert.Equal("External", Assert.Single(await harness.Config.LoadServersAsync()).RdpMode);
        Assert.Equal(1, harness.Main.ServerCount);
    }

    /// <summary>
    /// A profile import keeps every pending edit and still shows the gateway it brought in.
    /// </summary>
    /// <remarks>
    /// The import raised the full configuration reload, which reseeds the panel from disk: a field
    /// typed a moment before came back to its saved value and the dirty flag dropped, without a
    /// word. The import writes the gateways it creates into the settings itself; the panel takes
    /// them in through the settings-changed path, which adds what it has never seen and leaves
    /// the pending edits alone.
    /// </remarks>
    [Fact]
    public async Task ImportJsonProfiles_KeepsOtherPendingEditsAndShowsTheImportedGateway()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        int savedMaxSessions = await StartAPendingEditAsync(harness);
        ProfileConfigDocument document = new()
        {
            Servers =
            [
                new ServerProfileDto
                {
                    Id = "json-import",
                    DisplayName = "Json SSH",
                    ConnectionType = "SSH",
                    RemoteServer = "ssh.example.test",
                    SshPort = 22,
                    SshGatewayId = "gateway-import"
                }
            ],
            Gateways =
            [
                new SshGatewayDto
                {
                    Id = "gateway-import",
                    Name = "Bastion",
                    Host = "bastion.example.test",
                    Port = 22,
                    User = "ops"
                }
            ]
        };
        string importPath = Path.Combine(harness.RootPath, "servers.json");
        await File.WriteAllTextAsync(
            importPath,
            System.Text.Json.JsonSerializer.Serialize(
                document,
                new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
                }));
        harness.Dialog.SelectEveryImportCandidate = true;
        harness.Main.Settings.ImportFilePathProvider = () => importPath;

        await harness.Main.Settings.ImportConfigCommand.ExecuteAsync(null);

        await AssertThePendingEditSurvivedAsync(harness, savedMaxSessions);
        Assert.Equal("json-import", Assert.Single(await harness.Config.LoadServersAsync()).Id);
        Assert.Equal(1, harness.Main.ServerCount);
        Assert.Contains(
            harness.Main.Settings.Gateways,
            gateway => string.Equals(gateway.Id, "gateway-import", StringComparison.Ordinal));
    }

    /// <summary>
    /// A MobaXterm, RDCMan or mRemoteNG import keeps every pending edit.
    /// </summary>
    [Fact]
    public async Task ImportLegacySessions_KeepsOtherPendingEdits()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        int savedMaxSessions = await StartAPendingEditAsync(harness);
        string importPath = Path.Combine(harness.RootPath, "servers.rdg");
        const string content = """
            <?xml version="1.0" encoding="utf-8"?>
            <RDCMan programVersion="2.7" schemaVersion="3">
              <file>
                <name>Root</name>
                <server>
                  <name>rdp.example.test</name>
                  <displayName>Imported RDP</displayName>
                </server>
              </file>
            </RDCMan>
            """;
        await File.WriteAllTextAsync(importPath, content);
        harness.Main.Settings.ImportFilePathProvider = () => importPath;

        await harness.Main.Settings.ImportConfigCommand.ExecuteAsync(null);

        await AssertThePendingEditSurvivedAsync(harness, savedMaxSessions);
        Assert.Equal("Imported RDP", Assert.Single(await harness.Config.LoadServersAsync()).DisplayName);
        Assert.Equal(1, harness.Main.ServerCount);
    }

    /// <summary>
    /// A Citrix cache import keeps every pending edit.
    /// </summary>
    [Fact]
    public async Task ImportCitrixApps_KeepsOtherPendingEdits()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        int savedMaxSessions = await StartAPendingEditAsync(harness);
        CitrixScanResult scan = new();
        scan.Resources.Add(new CitrixResource
        {
            FriendlyName = "Calculator",
            LaunchCommandLine = "-qlaunch app=Calculator",
            StoreFrontUrl = "https://citrix.example.test"
        });
        harness.Main.Settings.CitrixScanProvider = () => scan;

        await harness.Main.Settings.ImportCitrixAppsCommand.ExecuteAsync(null);

        await AssertThePendingEditSurvivedAsync(harness, savedMaxSessions);
        Assert.Single(await harness.Config.LoadServersAsync());
        Assert.Equal(1, harness.Main.ServerCount);
    }

    /// <summary>
    /// The detail pane tooltip, the hint line under its buttons and the F1 help name the delete
    /// gesture with the same localized label as the context menus.
    /// </summary>
    /// <remarks>
    /// The menus were corrected to plain Delete (Suppr, Supr) while these three surfaces went on
    /// teaching Ctrl+Del, so one product named two gestures for one action.
    /// </remarks>
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task DeleteGestureTexts_NameTheSameLabelAsTheMenus(string locale)
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        await harness.Localizer.SwitchLocaleAsync(locale);
        string delete = harness.Localizer["TreeCtxGestureDelete"];
        string edit = harness.Localizer["TreeCtxGestureEdit"];
        string addServer = harness.Localizer["TreeCtxGestureAddServer"];

        Assert.EndsWith("(" + delete + ")", harness.Main.DeleteSessionTooltip, StringComparison.Ordinal);
        Assert.StartsWith(edit + " ", harness.Main.DetailActionHintsText, StringComparison.Ordinal);
        Assert.Contains(" " + delete + " ", harness.Main.DetailActionHintsText, StringComparison.Ordinal);
        Assert.Contains("  " + delete + "\t", harness.Main.HelpShortcutsText, StringComparison.Ordinal);
        Assert.Contains("  " + edit + "\t", harness.Main.HelpShortcutsText, StringComparison.Ordinal);
        Assert.Contains("  " + addServer + "\t", harness.Main.HelpShortcutsText, StringComparison.Ordinal);
        foreach (string text in new[]
        {
            harness.Main.DeleteSessionTooltip,
            harness.Main.DetailActionHintsText,
            harness.Main.HelpShortcutsText,
        })
        {
            Assert.DoesNotContain("Ctrl+" + delete, text, StringComparison.Ordinal);
            Assert.DoesNotContain("{", text, StringComparison.Ordinal);
        }
    }

    /// <summary>The composed shortcut texts follow a language change made while the window is up.</summary>
    [Fact]
    public async Task DeleteGestureTexts_AreRaisedAgainWhenTheLanguageChanges()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        HashSet<string> raised = [];
        harness.Main.PropertyChanged += (_, args) => raised.Add(args.PropertyName ?? string.Empty);

        await harness.Localizer.SwitchLocaleAsync("fr");

        Assert.Contains(nameof(MainViewModel.DeleteSessionTooltip), raised);
        Assert.Contains(nameof(MainViewModel.DetailActionHintsText), raised);
        Assert.Contains("(" + harness.Localizer["TreeCtxGestureDelete"] + ")", harness.Main.DeleteSessionTooltip, StringComparison.Ordinal);
    }

    /// <summary>
    /// The status bar words its two counts by their number, in the language's own rule.
    /// </summary>
    /// <remarks>
    /// It used to print a number next to a fixed plural noun, "1 sessions | 1 tunnels". French
    /// takes the singular for 0 as well, so the French zero is "0 session".
    /// </remarks>
    [Theory]
    [InlineData("en", 0, "0 sessions", "0 tunnels")]
    [InlineData("en", 1, "1 session", "1 tunnel")]
    [InlineData("en", 2, "2 sessions", "2 tunnels")]
    [InlineData("fr", 0, "0 session", "0 tunnel")]
    [InlineData("fr", 1, "1 session", "1 tunnel")]
    [InlineData("fr", 2, "2 sessions", "2 tunnels")]
    [InlineData("es", 0, "0 sesiones", "0 t\u00faneles")]
    [InlineData("es", 1, "1 sesi\u00f3n", "1 t\u00fanel")]
    [InlineData("es", 2, "2 sesiones", "2 t\u00faneles")]
    public async Task StatusBarCounts_AreWordedByTheirNumber(
        string locale,
        int count,
        string expectedSessions,
        string expectedTunnels)
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        await harness.Localizer.SwitchLocaleAsync(locale);

        harness.Main.ServerCount = count;
        harness.Main.Tunnels.Count = count;

        Assert.Equal(expectedSessions, harness.Main.ServerCountText);
        Assert.Equal(expectedTunnels, harness.Main.Tunnels.CountText);
    }

    /// <summary>Both counts are raised again when the number or the language changes.</summary>
    [Fact]
    public async Task StatusBarCounts_FollowTheNumberAndTheLanguage()
    {
        using TestHarness harness = await TestHarness.CreateAsync(MergeBehavior.ImmediateSuccess);
        HashSet<string> mainRaised = [];
        HashSet<string> tunnelsRaised = [];
        harness.Main.PropertyChanged += (_, args) => mainRaised.Add(args.PropertyName ?? string.Empty);
        harness.Main.Tunnels.PropertyChanged += (_, args) => tunnelsRaised.Add(args.PropertyName ?? string.Empty);

        harness.Main.ServerCount = 3;
        harness.Main.Tunnels.Count = 3;

        Assert.Contains(nameof(MainViewModel.ServerCountText), mainRaised);
        Assert.Contains(nameof(TunnelsViewModel.CountText), tunnelsRaised);

        mainRaised.Clear();
        tunnelsRaised.Clear();
        await harness.Localizer.SwitchLocaleAsync("fr");

        Assert.Contains(nameof(MainViewModel.ServerCountText), mainRaised);
        Assert.Contains(nameof(TunnelsViewModel.CountText), tunnelsRaised);
    }

    /// <summary>Loads the panel from disk and types one unsaved edit into it.</summary>
    /// <returns>The saved value the edit replaced.</returns>
    private static async Task<int> StartAPendingEditAsync(TestHarness harness)
    {
        harness.Main.Settings.LoadFromSettings(await harness.Config.LoadSettingsAsync());
        int savedMaxSessions = harness.Main.Settings.MaxEmbeddedSessions;
        harness.Main.Settings.MaxEmbeddedSessionsText = (savedMaxSessions + 1).ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(harness.Main.Settings.IsDirty);
        return savedMaxSessions;
    }

    private static async Task AssertThePendingEditSurvivedAsync(TestHarness harness, int savedMaxSessions)
    {
        Assert.Equal(savedMaxSessions + 1, harness.Main.Settings.MaxEmbeddedSessions);
        Assert.True(harness.Main.Settings.IsDirty);
        Assert.Equal(
            savedMaxSessions,
            harness.Config.LoadSettingsAsync().GetAwaiter().GetResult().MaxEmbeddedSessions);
    }

    private sealed class TestHarness : IDisposable
    {
        private readonly string _rootPath;
        private readonly ServiceProvider _serviceProvider;

        private TestHarness(
            string rootPath,
            MainViewModel main,
            ControlledConfigManager config,
            RecordingDialogService dialog,
            LocalizationManager localizer,
            FakeUiDispatcher dispatcher,
            ServiceProvider serviceProvider)
        {
            _rootPath = rootPath;
            Main = main;
            Config = config;
            Dialog = dialog;
            Localizer = localizer;
            Dispatcher = dispatcher;
            _serviceProvider = serviceProvider;
        }

        public MainViewModel Main { get; }

        /// <summary>A scratch directory removed with the harness, for files a test imports.</summary>
        public string RootPath => _rootPath;

        public ControlledConfigManager Config { get; }

        public RecordingDialogService Dialog { get; }

        public LocalizationManager Localizer { get; }

        public FakeUiDispatcher Dispatcher { get; }

        public static async Task<TestHarness> CreateAsync(
            MergeBehavior mergeBehavior,
            bool checkAccess = true)
        {
            string rootPath = Path.Combine(
                Path.GetTempPath(),
                nameof(MainViewModelSettingsNavigationTests),
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rootPath);
            ControlledConfigManager config = new(rootPath, mergeBehavior);
            LocalizationManager localizer = new();
            await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
            RecordingDialogService dialog = new();
            FakeUiDispatcher dispatcher = new(checkAccess);
            HostKeyStore hostKeyStore = new();
            HostKeyTrustService hostKeyTrustService = new(hostKeyStore);
            Heimdall.App.Services.Import.KnownHostsImporter appKnownHostsImporter =
                new(config, hostKeyTrustService);
            Heimdall.Ssh.KnownHostsImporter settingsKnownHostsImporter =
                new(hostKeyTrustService);
            KnownHostsExporter knownHostsExporter = new(
                hostKeyTrustService,
                static (_, _) => { });
            TrustedHostKeysSettingsViewModel trustedHostKeys = new(
                hostKeyTrustService,
                settingsKnownHostsImporter,
                knownHostsExporter,
                localizer,
                dialog,
                new NullClipboardService(),
                dispatcher);
            TrustedRdpCertificatesSettingsViewModel trustedRdpCertificates = new(
                new RdpCertificateTrustStore(),
                () => Task.FromResult<IReadOnlyList<ServerProfileDto>>([]),
                localizer,
                dialog,
                dispatcher);
            StubUpdateService updateService = new();
            StubAppVersionProvider appVersionProvider = new();
            StubUpdateInstallFlow updateInstallFlow = new();
            StubBrowserLauncher browserLauncher = new();
            VaultLifecycleService vaultLifecycle = new(config);
            SettingsViewModel settings = new(
                config,
                localizer,
                dialog,
                trustedHostKeys,
                trustedRdpCertificates,
                new PinManager(),
                vaultLifecycle,
                updateService,
                appVersionProvider,
                updateInstallFlow,
                browserLauncher);
            ConnectionStateMachine connectionStateMachine = new();
            ApplicationStatusMachine appStatus = new();
            TunnelManager tunnelManager = new();
            StubEmbeddedSessionManager embeddedSessionManager = new();
            ToolRegistry toolRegistry = new();
            IProtocolHandler[] handlers = [];
            ConnectionService connectionService = new(
                config,
                localizer,
                new StubTunnelService(),
                handlers);
            SplitService splitService = new(
                config,
                localizer,
                connectionStateMachine,
                tunnelManager,
                embeddedSessionManager,
                connectionService,
                toolRegistry,
                dialog, new PaneCloseArbiter(),
                AlwaysAvailableToolAvailability.Instance);
            ConnectionViewModel connection = new(
                localizer,
                dialog,
                splitService,
                new PaneCloseArbiter(),
                new SessionWindowService(static (_, _) => { }));
            ServerListViewModel serverList = new(
                config,
                localizer,
                dispatcher,
                connectionStateMachine,
                connectionService,
                dialog,
                new StubRdpImportService(),
                new PuttySessionImporter(
                    new FakePuttySessionRegistrySource([]),
                    config),
                appKnownHostsImporter);
            ServiceProvider serviceProvider = new ServiceCollection().BuildServiceProvider();
            UpdateBannerViewModel update = new(
                updateService,
                config,
                appVersionProvider,
                browserLauncher,
                updateInstallFlow,
                dialog,
                localizer,
                new FakeUpdateOutcomeStore());
            MainViewModel main = new(
                config,
                localizer,
                appStatus,
                hostKeyStore,
                dialog,
                embeddedSessionManager,
                new HeimdallThemeService(config),
                new StubSessionRestoreCoordinator(),
                new StubPostConnectSequenceRunner(),
                new StubPostConnectStepResolver(),
                toolRegistry,
                splitService,
                new ToolsTabPopulationService(toolRegistry),
                new StubToolContextProvider(),
                dispatcher,
                new WorkspaceLockService(vaultLifecycle),
                serverList,
                connection,
                settings,
                update,
                new PaneCloseArbiter(),
                new CommandPaletteViewModelFactory(
                    localizer,
                    dialog,
                    toolRegistry,
                    config,
                    embeddedSessionManager,
                    new ExternalToolLaunchService(dialog),
                    new RecentConnectionTracker(),
                    serviceProvider.GetRequiredService<IServiceScopeFactory>()),
                new TunnelsViewModelFactory(
                    localizer,
                    tunnelManager,
                    connectionStateMachine,
                    hostKeyStore,
                    RejectingHostKeyVerifier.Instance,
                    config),
                new MaskedCopyTestSupport.RecordingClipboard(),
                AlwaysAvailableToolAvailability.Instance);

            return new TestHarness(
                rootPath,
                main,
                config,
                dialog,
                localizer,
                dispatcher,
                serviceProvider);
        }

        public void Dispose()
        {
            Main.Dispose();
            _serviceProvider.Dispose();
            if (Directory.Exists(_rootPath))
            {
                Directory.Delete(_rootPath, recursive: true);
            }
        }
    }

    private sealed class ControlledConfigManager : IConfigManager
    {
        private readonly MergeBehavior _mergeBehavior;
        private readonly AppSettings _settings = new();
        private readonly List<ServerProfileDto> _servers = [];
        private readonly TaskCompletionSource<bool> _mergeGate = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public ControlledConfigManager(string rootPath, MergeBehavior mergeBehavior)
        {
            _mergeBehavior = mergeBehavior;
            ConfigPath = Path.Combine(rootPath, "config");
            SettingsPath = Path.Combine(ConfigPath, "settings.json");
            ServersPath = Path.Combine(ConfigPath, "servers.json");
            Directory.CreateDirectory(ConfigPath);
        }

        public string ConfigPath { get; }

        public string SettingsPath { get; }

        public string ServersPath { get; }

        public event Action<AppSettings>? SettingsChanged;

        public TaskCompletionSource<bool> MergeStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task InitializeAsync() => Task.CompletedTask;

        /// <summary>
        /// The snapshot <see cref="IConfigManager.CurrentSettings"/> reports; <c>null</c> keeps
        /// the interface default, a manager that tracks none.
        /// </summary>
        public AppSettings? Current { get; set; }

        AppSettings? IConfigManager.CurrentSettings => Current;

        public Task<AppSettings> LoadSettingsAsync() => Task.FromResult(_settings);

        /// <summary>Raises the echo of a save that completed earlier, carrying its snapshot.</summary>
        public void RaiseEcho(AppSettings snapshot) => SettingsChanged?.Invoke(snapshot);

        public Task SaveSettingsAsync(AppSettings settings)
        {
            SettingsChanged?.Invoke(settings);
            return Task.CompletedTask;
        }

        public Task<bool> MergeHostKeyAsync(string hostPortKey, string fingerprint) =>
            Task.FromResult(false);

        public Task<int> MergeTrustedHostKeysAsync(
            IEnumerable<KeyValuePair<string, string>> entries) =>
            Task.FromResult(0);

        public async Task MergeSettingAsync(Action<AppSettings> mutate)
        {
            MergeStarted.TrySetResult(true);
            if (_mergeBehavior == MergeBehavior.DelayedSuccess)
            {
                await _mergeGate.Task;
            }

            if (_mergeBehavior == MergeBehavior.Throw)
            {
                throw new InvalidOperationException("Controlled settings save failure.");
            }

            mutate(_settings);
            SettingsChanged?.Invoke(_settings);
        }

        /// <summary>
        /// When set, every servers read signals <see cref="ServersReadStarted"/> and waits for it,
        /// so a test can publish a save while a load is between its settings and servers reads.
        /// </summary>
        public TaskCompletionSource<bool>? ServersGate { get; set; }

        public TaskCompletionSource<bool> ServersReadStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<List<ServerProfileDto>> LoadServersAsync()
        {
            if (ServersGate is { } gate)
            {
                ServersReadStarted.TrySetResult(true);
                await gate.Task.ConfigureAwait(false);
            }

            return _servers.ToList();
        }

        public Task<TResult> MutateServersAsync<TResult>(
            Func<List<ServerProfileDto>, TResult> mutate)
        {
            TResult result = mutate(_servers);
            return Task.FromResult(result);
        }

        public Task SaveServersAsync(List<ServerProfileDto> servers)
        {
            _servers.Clear();
            _servers.AddRange(servers);
            return Task.CompletedTask;
        }

        public void ReleaseMerge() => _mergeGate.TrySetResult(true);
    }

    private sealed class RecordingDialogService : IDialogService
    {
        public int SavePromptCount { get; private set; }

        /// <summary>Counts the yes/no dialog the unsaved-settings guard must never ask.</summary>
        public int ConfirmPromptCount { get; private set; }

        /// <summary>What the user answers to save / discard / cancel.</summary>
        public bool? SaveDiscardAnswer { get; set; } = true;

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string severity = "info")
        {
            ConfirmPromptCount++;
            return Task.FromResult(true);
        }

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message)
        {
            SavePromptCount++;
            return Task.FromResult(SaveDiscardAnswer);
        }

        public Task<string?> ShowInputAsync(
            string title,
            string prompt,
            string? defaultValue = null) =>
            Task.FromResult(defaultValue);

        public Task<string?> ShowPasswordInputAsync(
            string title,
            string prompt,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<ServerDialogResult?> ShowServerDialogAsync(
            ServerDialogViewModel? editVm = null) =>
            Task.FromResult<ServerDialogResult?>(null);

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(
            GatewayDialogViewModel? editVm = null) =>
            Task.FromResult<GatewayDialogResult?>(null);

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(
            ScheduledTaskDialogViewModel? editVm = null) =>
            Task.FromResult<ScheduledTaskDialogResult?>(null);

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel) => Task.CompletedTask;

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel) =>
            Task.FromResult<PinSetupResult?>(null);

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(
            SnapshotRestoreDialogViewModel viewModel) =>
            Task.FromResult<SnapshotRestoreDialogResult?>(null);

        /// <summary>Whether the import preview answers with every candidate selected, or cancels.</summary>
        public bool SelectEveryImportCandidate { get; set; }

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(
            RdpImportDialogViewModel viewModel)
        {
            if (!SelectEveryImportCandidate)
            {
                return Task.FromResult<RdpImportSelection?>(null);
            }

            RdpImportSelection selection = new()
            {
                Entries = viewModel.Preview.Entries
                    .Select(entry => new RdpImportSelectionEntry
                    {
                        SourceFilePath = entry.SourceFilePath,
                        IsSelected = true,
                        ConflictResolution = RdpConflictResolution.AutoRename
                    })
                    .ToList()
            };
            return Task.FromResult<RdpImportSelection?>(selection);
        }

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(
            OpenSshParseResult parseResult) =>
            Task.FromResult<ImportOutcome?>(null);

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(
            PuttySessionParseResult parseResult) =>
            Task.FromResult<ImportOutcome?>(null);

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(
            KnownHostsImportPreview preview) =>
            Task.FromResult<KnownHostsImportOutcome?>(null);

        public Task ShowTrustedHostKeyDetailsAsync(
            TrustedHostKeyDetailsDialogViewModel viewModel) =>
            Task.CompletedTask;

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel) =>
            Task.FromResult<ImportKnownHostsConflictResolution?>(null);

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null) =>
            Task.FromResult<CommandLibraryPickerResult?>(null);

        public Task<int?> ShowBulkEditPortAsync(
            int count,
            int? initialPort,
            CancellationToken cancellationToken) =>
            Task.FromResult(initialPort);

        public Task<string?> ShowBulkEditUsernameAsync(
            int count,
            string? initialUsername,
            CancellationToken cancellationToken) =>
            Task.FromResult(initialUsername);

        public Task<string?> ShowBulkEditPasswordAsync(
            int count,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public void ShowError(string title, string message)
        {
        }

        public void ShowInfo(string title, string message)
        {
        }

        public List<(string Title, string Message)> WarningCalls { get; } = [];

        public void ShowWarning(string title, string message)
        {
            WarningCalls.Add((title, message));
        }
    }

    private sealed class StubEmbeddedSessionManager : IEmbeddedSessionManager
    {
        /// <summary>Unused here: nothing in these tests broadcasts to other sessions.</summary>
        public Func<IReadOnlyList<SessionTabViewModel>>? ActiveSessionsProvider { get; set; }

        public Action<byte[], object?>? BroadcastCallback { get; set; }
        public Action<SessionTabViewModel>? SplitRequestedCallback { get; set; }
        public Func<bool>? IsBroadcastActive { get; set; }
        public Action<SessionTabViewModel, string, string>? ReconnectRequestedCallback { get; set; }
        public Action<SessionTabViewModel, SessionPaneModel>? ReconnectPaneRequestedCallback { get; set; }
        public Action<SessionTabViewModel, SessionPaneModel, DisconnectReason>? DisconnectRequestedCallback { get; set; }
        public Action<SessionTabViewModel>? CloseRequestedCallback { get; set; }
        public Action<string>? EditServerRequestedCallback { get; set; }
        public Func<string, string, ToolContext?, Task>? OpenToolCallback { get; set; }
        public Func<SessionLaunchRequest, Task>? OpenSessionCallback { get; set; }

        public Func<SessionLaunchRequest, string?, Task>? AddServerCallback { get; set; }

        public object CreateHostControl(
            SessionTabViewModel sessionTab,
            string displayName,
            string connectionType,
            ISessionResult session,
            AppSettings? settings = null,
            string? initialRemotePath = null) =>
            throw new NotSupportedException();

        public void DisconnectSession(SessionPaneModel pane, DisconnectReason reason)
        {
        }

        public EmbeddedSshView CreateConnectingSshHostControl(
            SessionTabViewModel sessionTab,
            string displayName,
            ServerProfileDto server,
            AppSettings? settings = null) =>
            throw new NotSupportedException();

        public void AttachSshSession(
            SessionTabViewModel sessionTab,
            ISessionResult sessionResult,
            AppSettings? settings = null)
        {
        }

        public object CreateToolControl(
            SessionTabViewModel sessionTab,
            string toolId,
            ToolContext? context,
            AppSettings? settings = null) =>
            throw new NotSupportedException();

        public bool TrySendCommandToSession(SessionTabViewModel session, string command) => false;
    }

    private sealed class StubTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome>
            SetupTunnelIfNeededAsync(
                ServerProfileDto server,
                int remotePort,
                AppSettings settings,
                CancellationToken ct,
                bool preferDistinctLoopback = false) =>
            Task.FromResult(new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, (string?)null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private sealed class StubRdpImportService : IRdpImportService
    {
        public Task<RdpImportPreview> PreviewAsync(string[] filePaths, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<RdpImportResult> ApplyAsync(
            RdpImportPreview preview,
            RdpImportSelection selection,
            CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class StubPostConnectSequenceRunner : IPostConnectSequenceRunner
    {
        public Task<PostConnectRunResult> RunAsync(
            IReadOnlyList<PostConnectStep> steps,
            Action<string> writeCallback,
            IProgress<PostConnectRunProgress>? progress,
            CancellationToken ct,
            IPostConnectStepResolver? resolver = null) =>
            throw new NotSupportedException();
    }

    private sealed class StubPostConnectStepResolver : IPostConnectStepResolver
    {
        public Task<PostConnectResolveResult> ResolveAsync(
            PostConnectStep step,
            CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class StubSessionRestoreCoordinator : ISessionRestoreCoordinator
    {
        public Task RestoreAsync(
            ISessionRestoreHost host,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubToolContextProvider : IToolContextProvider
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public string? TargetHost => null;

        public bool HasTarget => false;

        public string ContextLabel => string.Empty;

        public string ContextTooltip => string.Empty;

        public string ContextBrushKey => string.Empty;

        public void SetSelectedServer(ServerItemViewModel? server)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TargetHost)));
        }

        public void Dispose()
        {
        }
    }

    private sealed class NullClipboardService : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }

    private sealed class StubUpdateService : IUpdateService
    {
        public Task<UpdateCheckResult> CheckForUpdatesAsync(
            HeimdallVersion current,
            string owner,
            string repo,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IVerifiedUpdatePackage> DownloadVerifiedAsync(
            UpdateInfo update,
            IProgress<double>? progress,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class StubAppVersionProvider : IAppVersionProvider
    {
        public string InformationalVersion => string.Empty;

        public HeimdallVersion? Current => null;

        public DateOnly? BuildDate => null;
    }

    private sealed class StubUpdateInstallFlow : IUpdateInstallFlow
    {
        public Task<UpdateInstallOutcome> RunAsync(
            UpdateInfo update,
            IProgress<double>? progress,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class StubBrowserLauncher : IBrowserLauncher
    {
        public void Open(string url)
        {
        }
    }
}
