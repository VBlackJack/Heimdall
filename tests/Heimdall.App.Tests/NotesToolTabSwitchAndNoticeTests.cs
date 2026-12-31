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
using System.Reflection;
using System.Windows;
using Heimdall.App.Services;
using Heimdall.App.Tests.Fakes;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A tab leaving or coming back on screen, and what the notes under the editor say.
/// </summary>
public sealed class NotesToolTabSwitchAndNoticeTests : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(20);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"heimdall-notes-tabs-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ATabOnScreen_FollowsASaveThatLandsAfterItsReload()
    {
        var storage = new NotesStorageService(_root);
        NotesToolViewModel first = await OpenDailyAsync(storage);
        NotesToolViewModel second = await OpenDailyAsync(storage);
        second.IsOnScreen = true;
        await second.ReloadIfChangedOnDiskAsync();

        await EditAndSaveAsync(first, "written by the tab just left");
        await WaitUntilAsync(() => second.CurrentMarkdown == "written by the tab just left");

        Assert.Equal("written by the tab just left", second.CurrentMarkdown);
        await EditAndSaveAsync(second, "typed after the switch");
        Assert.Single(Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories));
    }

    [Fact]
    public void ATabLeavingTheScreen_SavesAtOnce()
    {
        NotesToolViewTestHost.RunOnStaDispatcher(async () =>
        {
            NotesToolViewModel vm = await OpenDailyAsync(new NotesStorageService(_root));
            string daily = vm.CurrentNotePath!;
            NotesToolView view = NotesToolViewTestHost.BuildBareView(vm);
            NotesToolViewTestHost.SetField(view, "_initializeStarted", true);
            Editor(view).Text = "typed just before the switch";
            Assert.True(vm.TryApplyEditorMarkdown("typed just before the switch"));

            Invoke(view, "OnViewIsVisibleChanged", view,
                new DependencyPropertyChangedEventArgs(UIElement.IsVisibleProperty, true, false));
            await WaitUntilAsync(() => !vm.IsDirty);

            Assert.False(vm.IsDirty);
            Assert.Equal("typed just before the switch", await File.ReadAllTextAsync(daily));
        });
    }

    [Fact]
    public void ATabComingOnScreen_IsToldByItsViewToFollowOtherSaves()
    {
        NotesToolViewTestHost.RunOnStaDispatcher(async () =>
        {
            var storage = new NotesStorageService(_root);
            NotesToolViewModel shown = await OpenDailyAsync(storage);
            NotesToolViewModel other = await OpenDailyAsync(storage);
            NotesToolView view = NotesToolViewTestHost.BuildBareView(shown);

            Invoke(view, "OnViewIsVisibleChanged", view,
                new DependencyPropertyChangedEventArgs(UIElement.IsVisibleProperty, false, true));
            await EditAndSaveAsync(other, "written in the other tab");
            await WaitUntilAsync(() => shown.CurrentMarkdown == "written in the other tab");

            Assert.Equal("written in the other tab", shown.CurrentMarkdown);
        });
    }

    [Fact]
    public async Task AConflictFoundWhileOpeningAnotherNote_NamesTheNoteInConflict()
    {
        var storage = new NotesStorageService(_root);
        NotesToolViewModel first = await OpenDailyAsync(storage);
        NotesToolViewModel second = await OpenDailyAsync(storage);
        string original = first.GetRelativePath(first.CurrentNotePath!);
        await first.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Blank));
        string other = first.CurrentNotePath!;
        await first.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Daily));
        await EditAndSaveAsync(second, "written in the second tab");

        Assert.True(first.TryApplyEditorMarkdown("written in the first tab"));
        await first.OpenNoteCommand.ExecuteAsync(other);

        Assert.Equal(other, first.CurrentNotePath);
        Assert.Contains(original, first.ConflictNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedImage_StaysSaidThroughTheNextEditAndSave()
    {
        var localizer = await LoadLocalizerAsync();
        NotesToolViewModel vm = await OpenDailyAsync(new NotesStorageService(_root));
        string refusal = string.Format(localizer["ToolNotesStatusImageTooLarge"], 2);

        NotesToolViewTestHost.RunOnStaDispatcher(async () =>
        {
            NotesToolView view = NotesToolViewTestHost.BuildBareView(vm);
            NotesToolViewTestHost.SetField(view, "_localizer", localizer);

            Invoke(view, "OnMilkdownImageRejected", "size", 2L * 1024 * 1024);
            Invoke(view, "OnMilkdownContentChanged", "an accepted image", true);
            await vm.SaveCommand.ExecuteAsync(null);
        });

        Assert.Equal(refusal, vm.ImageNotice);

        vm.DismissImageNoticeCommand.Execute(null);
        Assert.Equal(string.Empty, vm.ImageNotice);
    }

    [Fact]
    public async Task ARefusedImage_IsNotSaidUnderTheNextNote()
    {
        NotesToolViewModel vm = await OpenDailyAsync(new NotesStorageService(_root));
        vm.ImageNotice = "refused";

        await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Blank));

        Assert.Equal(string.Empty, vm.ImageNotice);
    }

    [Fact]
    public void ClosingWhileTheConflictingSaveStillCompletes_KeepsOneSecondNote()
    {
        NotesToolViewTestHost.RunOnStaDispatcher(async () =>
        {
            NotesToolViewModel vm = await OpenDailyAsync(new NotesStorageService(_root));
            string daily = vm.CurrentNotePath!;
            await File.WriteAllTextAsync(daily, "written elsewhere");
            Assert.True(vm.TryApplyEditorMarkdown("written here"));

            Task saving = vm.SaveCommand.ExecuteAsync(null);

            // Block this thread until the second note is written: the save cannot resume on it,
            // so the view model still believes the note unsaved, as on a tab closed just then.
            var limit = DateTime.UtcNow + WaitLimit;
            while (Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories).Length < 2
                   && DateTime.UtcNow < limit)
            {
                Thread.Sleep(PollDelay);
            }

            Assert.True(vm.IsDirty);
            Assert.True(vm.TrySaveSynchronously());
            await saving;

            Assert.Equal(2, Directory.GetFiles(_root, "*.md", SearchOption.AllDirectories).Length);
        });
    }

    private static ICSharpCode.AvalonEdit.TextEditor Editor(NotesToolView view) =>
        (ICSharpCode.AvalonEdit.TextEditor)typeof(NotesToolView)
            .GetField("Editor", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(view)!;

    private static void Invoke(NotesToolView view, string name, params object[] arguments) =>
        typeof(NotesToolView)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, arguments);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var limit = DateTime.UtcNow + WaitLimit;
        while (!condition() && DateTime.UtcNow < limit)
        {
            await Task.Delay(PollDelay);
        }
    }

    private static async Task<LocalizationManager> LoadLocalizerAsync()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    private static async Task<NotesToolViewModel> OpenDailyAsync(NotesStorageService storage)
    {
        var vm = new NotesToolViewModel(storage, await LoadLocalizerAsync(), new FakeUiDispatcher());
        await vm.InitializeAsync();
        await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Daily));
        return vm;
    }

    private static async Task EditAndSaveAsync(NotesToolViewModel vm, string text)
    {
        Assert.True(vm.TryApplyEditorMarkdown(text));
        await vm.SaveCommand.ExecuteAsync(null);
    }
}
