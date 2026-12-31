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

using System.Diagnostics;
using System.IO;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The local pane of an SFTP tab: what it asks before it destroys, and what it says about a paste or
/// a typed path that did not do what was asked.
/// </summary>
public sealed class LocalFileBrowserPaneActionTests
{
    private const string PasteMember = "public async Task PasteFilesAsync(";

    [Fact]
    public async Task DeletingSeveralEntries_AsksOnceWithNamedButtons_AndDecliningKeepsThemAll()
    {
        using Pane pane = await Pane.OpenAsync("a.txt", "b.txt", "c.txt");

        await pane.ViewModel.DeleteEntriesAsync([.. pane.ViewModel.Files]);

        Assert.Equal(0, pane.Dialogs.PlainCallCount);
        LabeledConfirmCall call = Assert.Single(pane.Dialogs.LabeledCalls);
        Assert.Equal(pane.Localizer["BtnDelete"], call.ConfirmLabel);
        Assert.Equal(pane.Localizer["BtnCancel"], call.DeclineLabel);
        Assert.Contains("3 items", call.Message, StringComparison.Ordinal);
        Assert.Equal(3, Directory.GetFiles(pane.Folder).Length);
    }

    [Fact]
    public async Task DeletingOneEntry_NamesIt_AndAcceptingDeletesIt()
    {
        using Pane pane = await Pane.OpenAsync("a.txt");
        pane.Dialogs.Answer = true;
        pane.Dialogs.PlainAnswer = false;

        await pane.ViewModel.DeleteEntriesAsync([.. pane.ViewModel.Files]);

        LabeledConfirmCall call = Assert.Single(pane.Dialogs.LabeledCalls);
        Assert.Contains("a.txt", call.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(pane.Folder));
    }

    [Fact]
    public async Task RenamingOntoAFile_AsksToReplace_AndDecliningKeepsBoth()
    {
        using Pane pane = await Pane.OpenAsync("a.txt", "b.txt");
        pane.Dialogs.PlainAnswer = false;
        pane.Dialogs.Input = "b.txt";

        await pane.ViewModel.RenameEntryAsync(pane.ViewModel.Files.Single(entry => entry.Name == "a.txt"));

        LabeledConfirmCall call = Assert.Single(pane.Dialogs.LabeledCalls);
        Assert.Equal(pane.Localizer["DialogFileConflictActionReplace"], call.ConfirmLabel);
        Assert.Equal(pane.Localizer["BtnCancel"], call.DeclineLabel);
        Assert.Equal(2, Directory.GetFiles(pane.Folder).Length);
    }

    private sealed class Dialogs : LabeledConfirmDialogServiceBase, IDialogService
    {
        public string? Input { get; set; }

        public List<string> Errors { get; } = [];

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string severity,
            string confirmLabel,
            string declineLabel)
            => Record(new LabeledConfirmCall(title, message, severity, confirmLabel, declineLabel, Topmost: false));

        public new Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null)
            => Task.FromResult(Input);

        public new void ShowError(string title, string message) => Errors.Add(message);
    }

    private sealed class Pane : IDisposable
    {
        private readonly SftpTestKit.ScratchFolder _scratch;

        private Pane(SftpTestKit.ScratchFolder scratch, LocalizationManager localizer)
        {
            _scratch = scratch;
            Localizer = localizer;
            ViewModel = new LocalFileBrowserViewModel(scratch.Path, localizer);
            ViewModel.SetDialogService(Dialogs);
        }

        public string Folder => _scratch.Path;

        public LocalizationManager Localizer { get; }

        public LocalFileBrowserViewModel ViewModel { get; }

        public Dialogs Dialogs { get; } = new();

        public static async Task<Pane> OpenAsync(params string[] files)
        {
            SftpTestKit.ScratchFolder scratch = new();
            foreach (string file in files)
            {
                File.WriteAllText(Path.Combine(scratch.Path, file), "x");
            }

            Pane pane = new(scratch, await SftpTestKit.LoadLocalizerAsync());
            await pane.ViewModel.LoadDirectory(scratch.Path);
            return pane;
        }

        public void Dispose() => _scratch.Dispose();
    }
}
