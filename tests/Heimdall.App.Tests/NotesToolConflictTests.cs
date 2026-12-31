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
/// A note held by two tabs, or changed on disk under one of them, is never overwritten by the
/// older copy: the tab saves its own text as a second note.
/// </summary>
public sealed class NotesToolConflictTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"heimdall-notes-conflict-{Guid.NewGuid():N}");

    private readonly SessionCoordinatorPreMountTests.FakeDialogService _dialog = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task TwoTabsOnTheDailyNote_SavingTheOlderOne_KeepsBothTexts()
    {
        (NotesToolViewModel first, NotesToolViewModel second) = await OpenDailyInTwoTabsAsync();
        string daily = first.CurrentNotePath!;

        await EditAndSaveAsync(second, "written in the second tab");
        await EditAndSaveAsync(first, "written in the first tab");

        Assert.Equal("written in the second tab", await File.ReadAllTextAsync(daily));
        Assert.NotEqual(daily, first.CurrentNotePath);
        Assert.Equal("written in the first tab", await File.ReadAllTextAsync(first.CurrentNotePath!));
        Assert.False(first.IsDirty);
        Assert.Contains(
            Path.GetFileName(first.CurrentNotePath!), first.ConflictNotice, StringComparison.Ordinal);
        Assert.Equal(2, first.AllNotes.Count);

        // The second note is the tab's own from now on: no third one.
        await EditAndSaveAsync(first, "written in the first tab, again");
        Assert.Equal(2, Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories).Length);

        first.DismissConflictNoticeCommand.Execute(null);
        Assert.Equal(string.Empty, first.ConflictNotice);
    }

    [Fact]
    public async Task ACleanTabComingBack_ShowsWhatTheOtherTabWrote()
    {
        (NotesToolViewModel first, NotesToolViewModel second) = await OpenDailyInTwoTabsAsync();
        await EditAndSaveAsync(second, "written in the second tab");

        await first.ReloadIfChangedOnDiskAsync();

        Assert.Equal("written in the second tab", first.CurrentMarkdown);
        Assert.False(first.IsDirty);
        await EditAndSaveAsync(first, "then edited in the first tab");
        Assert.Single(Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task TheSynchronousSaveOfTheOlderTab_KeepsBothTextsToo()
    {
        (NotesToolViewModel first, NotesToolViewModel second) = await OpenDailyInTwoTabsAsync();
        string daily = first.CurrentNotePath!;

        await EditAndSaveAsync(second, "written in the second tab");
        Assert.True(first.TryApplyEditorMarkdown("written in the first tab"));
        Assert.True(first.TrySaveSynchronously());

        Assert.Equal("written in the second tab", await File.ReadAllTextAsync(daily));
        Assert.Equal("written in the first tab", await File.ReadAllTextAsync(first.CurrentNotePath!));

        // This save also runs on the silent teardown paths (a workspace lock among them), where a
        // modal dialog would hold the lock open and name the note on a secured screen.
        Assert.Empty(_dialog.Warnings);
        Assert.NotEqual(string.Empty, first.ConflictNotice);
    }

    [Fact]
    public async Task ClosingTheOlderTab_KeepsBothTextsAndSaysSo()
    {
        (NotesToolViewModel first, NotesToolViewModel second) = await OpenDailyInTwoTabsAsync();
        string daily = first.CurrentNotePath!;
        await EditAndSaveAsync(second, "written in the second tab");
        Assert.True(first.TryApplyEditorMarkdown("written in the first tab"));

        NotesToolViewTestHost.RunOnStaDispatcher(() =>
        {
            Assert.True(NotesToolViewTestHost.BuildBareView(first).CanClose());
            return Task.CompletedTask;
        });

        Assert.Equal("written in the second tab", await File.ReadAllTextAsync(daily));
        Assert.Equal("written in the first tab", await File.ReadAllTextAsync(first.CurrentNotePath!));

        // The tab is closing: the status line goes with it, so the dialog says it.
        Assert.Single(_dialog.Warnings);
    }

    [Fact]
    public async Task ANoteRemovedElsewhere_IsNotBroughtBack_AndTheTextIsKeptAsASecondNote()
    {
        (NotesToolViewModel first, _) = await OpenDailyInTwoTabsAsync();
        string daily = first.CurrentNotePath!;
        File.Delete(daily);

        await EditAndSaveAsync(first, "typed after the removal");

        Assert.False(File.Exists(daily));
        Assert.Equal("typed after the removal", await File.ReadAllTextAsync(first.CurrentNotePath!));
    }

    [Fact]
    public async Task SavingAfterTheTabsOwnSaveAndRename_WritesTheSameNote()
    {
        (NotesToolViewModel first, _) = await OpenDailyInTwoTabsAsync();

        await EditAndSaveAsync(first, "# One\n");
        await EditAndSaveAsync(first, "# One\nmore\n");
        await first.RenameCurrentNoteCommand.ExecuteAsync("Renamed");
        string renamed = first.CurrentNotePath!;
        await EditAndSaveAsync(first, "# Renamed\nagain\n");

        Assert.Equal(renamed, first.CurrentNotePath);
        Assert.Single(Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(0xFEFF)]
    [InlineData(0xD800)]
    public async Task ATextTheFileDoesNotGiveBackUnchanged_IsNotTakenForSomeoneElses(int firstCharacter)
    {
        (NotesToolViewModel first, _) = await OpenDailyInTwoTabsAsync();
        string daily = first.CurrentNotePath!;
        string pasted = (char)firstCharacter + "pasted";

        await EditAndSaveAsync(first, pasted);
        await EditAndSaveAsync(first, pasted + " then typed");
        Assert.True(first.TryApplyEditorMarkdown(pasted + " then typed again"));
        Assert.True(first.TrySaveSynchronously());

        Assert.Equal(daily, first.CurrentNotePath);
        Assert.Single(Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories));
        Assert.Equal(string.Empty, first.ConflictNotice);
    }

    [Fact]
    public async Task RenamingTheSecondNote_RenamesItInTheNotice()
    {
        NotesToolViewModel vm = await OpenWithAConflictCopyAsync();

        await vm.RenameCurrentNoteCommand.ExecuteAsync("Kept");

        Assert.Contains("Kept.md", vm.ConflictNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovingTheSecondNoteWhileAnotherNoteIsOpen_UpdatesTheNotice()
    {
        NotesToolViewModel vm = await OpenWithAConflictCopyAsync();
        string copy = vm.CurrentNotePath!;
        await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Blank));

        string? moved = await vm.MoveNoteToFolderAsync(copy, Path.Combine(_root, "archive"));

        Assert.Contains("archive/" + Path.GetFileName(moved!), vm.ConflictNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingTheSecondNote_ClearsTheNotice()
    {
        NotesToolViewModel vm = await OpenWithAConflictCopyAsync();

        await vm.DeleteCurrentNoteCommand.ExecuteAsync(null);

        Assert.Equal(string.Empty, vm.ConflictNotice);
    }

    private async Task<NotesToolViewModel> OpenWithAConflictCopyAsync()
    {
        (NotesToolViewModel first, NotesToolViewModel second) = await OpenDailyInTwoTabsAsync();
        await EditAndSaveAsync(second, "written in the second tab");
        await EditAndSaveAsync(first, "written in the first tab");
        Assert.NotEqual(string.Empty, first.ConflictNotice);
        return first;
    }

    private async Task<(NotesToolViewModel First, NotesToolViewModel Second)> OpenDailyInTwoTabsAsync()
    {
        var storage = new NotesStorageService(_root);
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var first = new NotesToolViewModel(storage, localizer, new FakeUiDispatcher(), _dialog);
        var second = new NotesToolViewModel(storage, localizer, new FakeUiDispatcher(), _dialog);
        foreach (NotesToolViewModel vm in new[] { first, second })
        {
            await vm.InitializeAsync();
            await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Daily));
        }

        Assert.Equal(first.CurrentNotePath, second.CurrentNotePath);
        return (first, second);
    }

    private static async Task EditAndSaveAsync(NotesToolViewModel vm, string text)
    {
        Assert.True(vm.TryApplyEditorMarkdown(text));
        await vm.SaveCommand.ExecuteAsync(null);
    }
}
