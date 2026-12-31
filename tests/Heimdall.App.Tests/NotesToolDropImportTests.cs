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
/// Importing a note file by dropping it reloads the list; a search that hides the open note must
/// not close it and throw its unsaved edits away.
/// </summary>
public sealed class NotesToolDropImportTests
{
    private const string Untouched = "untouched";

    [Fact]
    public void DroppingAFileUnderASearch_KeepsTheOpenNoteAndItsEdits()
    {
        string root = Path.Combine(Path.GetTempPath(), $"heimdall-notes-drop-{Guid.NewGuid():N}");
        string source = Path.Combine(Path.GetTempPath(), $"heimdall-notes-dropped-{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(source, "# Dropped");
            NotesToolViewTestHost.RunOnStaDispatcher(async () =>
            {
                var localizer = new LocalizationManager();
                await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
                var vm = new NotesToolViewModel(new NotesStorageService(root), localizer, new FakeUiDispatcher());
                await vm.InitializeAsync();
                await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Blank));
                string open = vm.CurrentNotePath!;
                vm.SearchText = "matches nothing";
                await WaitUntilAsync(() => vm.Notes.Count == 0 && !vm.IsBusy);
                Assert.True(vm.TryApplyEditorMarkdown("unsaved"));
                NotesToolView view = NotesToolViewTestHost.BuildBareView(vm);
                NotesToolViewTestHost.SetField(view, "_localizer", localizer);
                vm.SetStatus(Untouched);

                Drop(view, source);
                await WaitUntilAsync(() => vm.StatusMessage != Untouched);

                Assert.Equal(open, vm.CurrentNotePath);
                Assert.Equal("unsaved", vm.CurrentMarkdown);
                Assert.True(vm.IsDirty);
            });
        }
        finally
        {
            File.Delete(source);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void Drop(NotesToolView view, string file)
    {
        var data = new DataObject(DataFormats.FileDrop, new[] { file });
        var args = (System.Windows.DragEventArgs)typeof(System.Windows.DragEventArgs)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single()
            .Invoke([data, DragDropKeyStates.None, DragDropEffects.Copy, new DependencyObject(), new Point()]);
        typeof(NotesToolView)
            .GetMethod(
                "OnDrop",
                BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(object), typeof(System.Windows.DragEventArgs)])!
            .Invoke(view, [view, args]);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + SessionCoordinatorPreMountTests.TestTimeout;
        while (DateTimeOffset.UtcNow < deadline && !predicate())
        {
            await Task.Delay(20);
        }

        Assert.True(predicate(), "Condition was not met before timeout.");
    }
}
