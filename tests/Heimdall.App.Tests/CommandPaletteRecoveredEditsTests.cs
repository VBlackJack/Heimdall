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
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Models;
using Heimdall.Core.Utilities;
using static Heimdall.App.Tests.RecoveredEditsTestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// The "Recovered edits" entry of the sidebar menu and of the Ctrl+K palette: when it is available,
/// what opens it, and what makes its availability be read again.
/// </summary>
/// <remarks>
/// Producers: <c>CommandPaletteViewModel.OnSearchTextChanged</c> (the listing, gated by
/// <c>RecoveredEditsService.CanOpen</c> and the split-mode check) and
/// <c>CommandPaletteViewModel.RunPaletteCommand</c>; the menu binds
/// <c>MainViewModel.OpenRecoveredEditsCommand</c>, whose availability is read again by
/// <c>RefreshRecoveredEditsAvailability</c> (an edit kept, the end of the startup purge, the menu
/// opening) and after the dialog returns.
/// </remarks>
public sealed partial class SessionCoordinatorPreMountTests
{
    private const string RecoveredEditsQuery = "recovered";

    private sealed class RecoveredEditsRig : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "heimdall-recovered-palette-" + Guid.NewGuid().ToString("N"));

        public RecoveredEditsRig(TestHarness harness)
        {
            Directory.CreateDirectory(_root);
            Store = new RecoveredEditStore(_root);
            Service = new RecoveredEditsService(
                Store,
                Files,
                Dialogs,
                LoadEnglish(),
                harness.Dispatcher,
                () => Locked);
            harness.Main.RecoveredEdits = Service;
        }

        public string RootPath => _root;

        public RecoveredEditStore Store { get; }

        public RecoveredEditsService Service { get; }

        public RecordingDialogs Dialogs { get; } = new();

        public FakeFileDialogs Files { get; } = new();

        public bool Locked { get; set; }

        public string Keep(string text = "kept text")
        {
            Assert.True(Store.TryWrite(Request(text), out string id));
            return id;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a temporary folder the next run cleans up.
            }
        }
    }

    private static bool PaletteListsRecoveredEdits(CommandPaletteViewModel palette)
    {
        palette.SearchText = string.Empty;
        palette.SearchText = RecoveredEditsQuery;
        return palette.Results.Any(row => row.Id == CommandPaletteViewModel.RecoveredEditsCommandId);
    }

    [Fact]
    public void RecoveredEdits_PaletteId_IsACommandId()
    {
        Assert.Equal("command-recovered-edits", CommandPaletteViewModel.RecoveredEditsCommandId);
        Assert.StartsWith(CommandPaletteViewModel.CommandIdPrefix, CommandPaletteViewModel.RecoveredEditsCommandId, StringComparison.Ordinal);
    }

    [Fact]
    public void RecoveredEdits_Palette_ListsTheEntryOnlyWhenSomethingIsKept()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        Assert.False(PaletteListsRecoveredEdits(palette));

        rig.Keep();

        Assert.True(PaletteListsRecoveredEdits(palette));
    }

    [Fact]
    public void RecoveredEdits_Palette_DoesNotListTheEntry_WhileLocked()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);
        rig.Keep();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        Assert.True(PaletteListsRecoveredEdits(palette));

        rig.Locked = true;

        Assert.False(PaletteListsRecoveredEdits(palette));
    }

    [Fact]
    public void RecoveredEdits_Palette_DoesNotListTheEntry_WithoutAService()
    {
        using TestHarness harness = TestHarness.Create();

        Assert.Null(harness.Main.RecoveredEdits);
        Assert.False(PaletteListsRecoveredEdits(harness.Main.CommandPalette));
    }

    [Fact]
    public void RecoveredEdits_Palette_DoesNotListTheEntry_InSplitMode()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);
        rig.Keep();
        SessionTabViewModel tab = harness.Main.Connection.AddSession("recovered-edits-tab", "Recovered edits tab", "SSH");
        harness.Main.Connection.ActiveSession = tab;
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        Assert.True(PaletteListsRecoveredEdits(palette));

        palette.OpenSplit(tab, SplitOrientation.Vertical);

        Assert.False(PaletteListsRecoveredEdits(palette));
    }

    [Fact]
    public async Task RecoveredEdits_Palette_Enter_OpensTheDialog()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);
        string id = rig.Keep();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        Assert.True(PaletteListsRecoveredEdits(palette));
        ServerItemViewModel row = palette.Results.Single(item => item.Id == CommandPaletteViewModel.RecoveredEditsCommandId);
        palette.IsOpen = true;

        await palette.ConnectFromPaletteCommand.ExecuteAsync(row);
        await WaitUntilAsync(() => rig.Dialogs.OpenedRecoveredEdits.Count > 0);

        RecoveredEditsDialogViewModel opened = Assert.Single(rig.Dialogs.OpenedRecoveredEdits);
        Assert.Equal(id, Assert.Single(opened.Items).Id);
        Assert.False(palette.IsOpen);
    }

    [Fact]
    public void RecoveredEdits_Command_IsAvailableOnlyWithAServiceAnUnlockedWorkspaceAndAnEntry()
    {
        using TestHarness harness = TestHarness.Create();
        MainViewModel main = harness.Main;
        Assert.False(main.OpenRecoveredEditsCommand.CanExecute(null));

        using RecoveredEditsRig rig = new(harness);
        Assert.False(main.OpenRecoveredEditsCommand.CanExecute(null));

        rig.Keep();
        Assert.True(main.OpenRecoveredEditsCommand.CanExecute(null));

        rig.Locked = true;
        Assert.False(main.OpenRecoveredEditsCommand.CanExecute(null));
    }

    [Fact]
    public void RecoveredEdits_Command_NeverReadsTheDiskToDecide()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);

        // Another instance keeps an entry on the same folder: this service has not counted it.
        RecoveredEditStore other = new(rig.RootPath);
        Assert.True(other.TryWrite(Request("kept by another instance"), out _));

        Assert.False(harness.Main.OpenRecoveredEditsCommand.CanExecute(null));
    }

    [Fact]
    public void RecoveredEdits_AnEditKept_RaisesCanExecuteChanged_FromZeroToOne()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);
        MainViewModel main = harness.Main;
        InlineEditRecovery recovery = new(
            rig.Store,
            harness.Dispatcher,
            LoadEnglish(),
            () => false,
            () => false)
        {
            KeptCountChanged = main.RefreshRecoveredEditsAvailability
        };
        int changes = 0;
        main.OpenRecoveredEditsCommand.CanExecuteChanged += (_, _) => changes++;
        Assert.False(main.OpenRecoveredEditsCommand.CanExecute(null));

        InlineEditKeepResult result = recovery.Keep(KeepRequest());

        Assert.Equal(InlineEditKeepOutcome.Kept, result.Outcome);
        Assert.True(changes >= 1, "the command was not told that an edit was kept");
        Assert.True(main.OpenRecoveredEditsCommand.CanExecute(null));
    }

    [Fact]
    public async Task RecoveredEdits_Command_ReadsItsAvailabilityAgain_WhenTheDialogReturns()
    {
        using TestHarness harness = TestHarness.Create();
        using RecoveredEditsRig rig = new(harness);
        string id = rig.Keep();
        MainViewModel main = harness.Main;
        rig.Dialogs.RecoveredEditsBehavior = _ =>
        {
            // The user saved the last one from inside the dialog.
            Assert.True(rig.Store.Delete(id));
            return Task.CompletedTask;
        };
        Assert.True(main.OpenRecoveredEditsCommand.CanExecute(null));
        int changes = 0;
        main.OpenRecoveredEditsCommand.CanExecuteChanged += (_, _) => changes++;

        await main.OpenRecoveredEditsCommand.ExecuteAsync(null);

        Assert.True(changes >= 1, "the command was not re-evaluated after the dialog returned");
        Assert.False(main.OpenRecoveredEditsCommand.CanExecute(null));
    }

    private static InlineEditKeepRequest KeepRequest()
        => new(
            "typed text",
            "profile-1",
            "Pane title",
            "host.example",
            "/remote/app.conf",
            "app.conf",
            new RemoteTextDocument("typed text", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ReadOnlyMemory<byte>.Empty),
            NotedReason: null,
            EditorFolder: null,
            ReplaceEntryId: null);
}
