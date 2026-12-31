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
using Heimdall.App.Services;
using Heimdall.App.Tests.Fakes;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The daily note lives where its date puts it: asking for it with a note of another folder
/// selected opens it there. The view is built without its markup, which needs the application.
/// </summary>
public sealed class NotesToolDailyNotePlacementTests
{
    [Fact]
    public void NewDailyFromAnotherFolder_DoesNotMoveTheDailyNote()
    {
        string root = Path.Combine(Path.GetTempPath(), $"heimdall-notes-daily-{Guid.NewGuid():N}");
        try
        {
            NotesToolViewTestHost.RunOnStaDispatcher(async () =>
            {
                var localizer = new LocalizationManager();
                await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
                var vm = new NotesToolViewModel(new NotesStorageService(root), localizer, new FakeUiDispatcher());
                await vm.InitializeAsync();
                await vm.NewNoteFromTemplateCommand.ExecuteAsync(nameof(NoteTemplateKind.Daily));
                string daily = vm.CurrentNotePath!;
                NotesToolView view = NotesToolViewTestHost.BuildBareView(vm);
                var elsewhere = new NoteTreeNode { Name = "projects", FolderPath = Path.Combine(root, "projects") };

                await CreateNoteAsync(view, NoteTemplateKind.Daily, elsewhere);
                await CreateNoteAsync(view, NoteTemplateKind.Daily, elsewhere);

                Assert.Equal(daily, vm.CurrentNotePath);
                Assert.Equal([daily], Directory.GetFiles(root, "*.md", SearchOption.AllDirectories));
            });
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static Task CreateNoteAsync(NotesToolView view, NoteTemplateKind kind, NoteTreeNode context) =>
        (Task)typeof(NotesToolView)
            .GetMethod("CreateNoteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, [kind, context])!;
}
