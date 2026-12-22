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
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>The success message of an operation is still there once the folder is listed again.</summary>
public sealed class EmbeddedSftpSuccessStatusTests
{
    private const string Endpoint = "host=server;port=22;user=u";

    [Fact]
    public async Task ANewFolder_SaysSoAfterTheRefresh()
    {
        Pane pane = await Pane.OpenAsync("made");

        await pane.ViewModel.CreateFolderCommand.ExecuteAsync(null);

        pane.AssertStatus("SftpSuccessMkdir");
    }

    [Fact]
    public async Task ADelete_SaysSoAfterTheRefresh()
    {
        Pane pane = await Pane.OpenAsync(string.Empty);

        await pane.ViewModel.DeleteEntriesAsync([SftpTestKit.File("/dest/a.txt")]);

        pane.AssertStatus("SftpSuccessDelete");
    }

    [Fact]
    public async Task APermissionChange_SaysSoAfterTheRefresh()
    {
        Pane pane = await Pane.OpenAsync("600");

        await pane.ViewModel.ChmodEntriesAsync([SftpTestKit.File("/dest/a.txt")]);

        pane.AssertStatus("SftpChmodSuccess");
    }

    [Fact]
    public async Task ADuplicate_SaysSoAfterTheRefresh()
    {
        Pane pane = await Pane.OpenAsync(string.Empty);

        await pane.ViewModel.DuplicateEntriesAsync([SftpTestKit.File("/dest/a.txt")]);

        pane.AssertStatus("SftpStatusDuplicateComplete");
    }

    [Fact]
    public async Task ASameServerPaste_SaysSoAfterTheRefresh()
    {
        Pane pane = await Pane.OpenAsync(string.Empty);
        Field("_endpointKey").SetValue(pane.ViewModel, Endpoint);
        ((IRemoteClipboardService)Field("_remoteClipboard").GetValue(pane.ViewModel)!).Set(new SftpClipboardContent(
            [SftpTestKit.File("/srv/b.txt")],
            "/srv",
            SftpClipboardMode.Copy,
            Endpoint));

        await pane.ViewModel.PasteClipboardAsync();

        pane.AssertStatus("SftpStatusPasteComplete");
    }

    private static FieldInfo Field(string name)
        => typeof(EmbeddedSftpViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private sealed record Pane(EmbeddedSftpViewModel ViewModel, LocalizationManager Localizer)
    {
        public static async Task<Pane> OpenAsync(string typed)
        {
            LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
            ScriptedRemoteBrowser browser = new();
            browser.AddDirectory("/dest", SftpTestKit.File("/dest/a.txt"));
            (IDialogService dialogs, ScriptedDialogProxy script) = ScriptedDialogProxy.Create();
            script.Input = (_, _, _) => typed;
            EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer, dialogService: dialogs);
            await viewModel.LoadDirectoryAsync("/dest");
            return new Pane(viewModel, localizer);
        }

        public void AssertStatus(string key) => Assert.Equal(Localizer[key], ViewModel.StatusText);
    }
}
