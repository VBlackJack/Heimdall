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
using Heimdall.App.Services;
using Heimdall.App.Tests.Fakes;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A search text or a tag filter narrows the list; it does not close the note the user just
/// created, followed a link to, or was editing.
/// </summary>
public sealed class NotesToolFilteredCreationTests
{
    private const string Filter = "alpha";

    [Fact]
    public async Task CreatingANoteUnderASearch_OpensIt()
    {
        (_, NotesToolViewModel vm) = await OpenFilteredAsync();

        await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Blank));

        Assert.Equal("new-note.md", Path.GetFileName(vm.CurrentNotePath));
        Assert.True(vm.HasSelection);
    }

    [Fact]
    public async Task FollowingALinkOutsideTheSearch_OpensTheTarget()
    {
        (_, NotesToolViewModel vm) = await OpenFilteredAsync();

        await vm.OpenLinkedNoteAsync("beta");

        Assert.Equal("beta.md", Path.GetFileName(vm.CurrentNotePath));
    }

    [Fact]
    public async Task DuplicatingUnderASearchTheCopyDoesNotMatch_OpensTheCopy()
    {
        (_, NotesToolViewModel vm) = await OpenFilteredAsync();
        vm.SearchText = "alpha.md";
        string original = vm.CurrentNotePath!;

        await vm.DuplicateCurrentNoteCommand.ExecuteAsync(null);

        Assert.NotNull(vm.CurrentNotePath);
        Assert.NotEqual(original, vm.CurrentNotePath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReloadingAfterAFolderOrAnotherNoteMoved_KeepsTheFilteredOutOpenNoteAndItsEdits(bool move)
    {
        (FakeNotesStorage storage, NotesToolViewModel vm) = await OpenFilteredAsync();
        string open = vm.CurrentNotePath!;
        vm.SearchText = "matches nothing";
        Assert.True(vm.TryApplyEditorMarkdown("unsaved"));

        if (move)
        {
            string other = storage.Paths.Single(path => Path.GetFileName(path) == "beta.md");
            await vm.MoveNoteToFolderAsync(other, Path.Combine(storage.NotesRootPath, "archive"));
        }
        else
        {
            await vm.CreateFolderAsync("folder", storage.NotesRootPath);
        }

        Assert.Equal(open, vm.CurrentNotePath);
        Assert.Equal("unsaved", vm.CurrentMarkdown);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task RenamingAFilteredOutOpenNote_TellsTheViewAfterTheNewHeadingIsIn()
    {
        (_, NotesToolViewModel vm) = await OpenFilteredAsync();
        vm.SearchText = "matches nothing";
        List<string> shownToTheView = RecordSelectionNotices(vm);

        await vm.RenameCurrentNoteCommand.ExecuteAsync("Gamma");

        Assert.Equal("gamma.md", Path.GetFileName(vm.CurrentNotePath));
        Assert.StartsWith("# Gamma", vm.CurrentMarkdown, StringComparison.Ordinal);
        Assert.Contains(vm.CurrentMarkdown, shownToTheView);
    }

    [Fact]
    public async Task MovingAFilteredOutOpenNoteAfterADiscard_TellsTheViewAfterTheFileTextIsIn()
    {
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService();
        (FakeNotesStorage storage, NotesToolViewModel vm) = await OpenFilteredAsync(dialog);
        vm.SearchText = "matches nothing";
        Assert.True(vm.TryApplyEditorMarkdown("discarded"));
        storage.SaveFailure = new IOException("disk full");
        List<string> shownToTheView = RecordSelectionNotices(vm);

        await vm.MoveNoteToFolderAsync(vm.CurrentNotePath!, Path.Combine(storage.NotesRootPath, "archive"));

        Assert.Equal("# Alpha\nalpha", vm.CurrentMarkdown);
        Assert.Contains(vm.CurrentMarkdown, shownToTheView);
    }

    /// <summary>The text the view reads each time it is told to show the open note again.</summary>
    private static List<string> RecordSelectionNotices(NotesToolViewModel vm)
    {
        var shown = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NotesToolViewModel.SelectedNote))
            {
                shown.Add(vm.CurrentMarkdown);
            }
        };
        return shown;
    }

    private static async Task<(FakeNotesStorage Storage, NotesToolViewModel Vm)> OpenFilteredAsync(
        IDialogService? dialog = null)
    {
        var storage = new FakeNotesStorage(
            Path.Combine(Path.GetTempPath(), $"heimdall-notes-fake-{Guid.NewGuid():N}"),
            new FakeNoteSeed("alpha.md", "# Alpha\nalpha"),
            new FakeNoteSeed("beta.md", "# Beta\nbeta"));
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var vm = new NotesToolViewModel(storage, localizer, new FakeUiDispatcher(), dialog);
        await vm.InitializeAsync();
        await vm.ReloadAsync(storage.Paths.Single(path => Path.GetFileName(path) == "alpha.md"));
        vm.SearchText = Filter;
        return (storage, vm);
    }
}
