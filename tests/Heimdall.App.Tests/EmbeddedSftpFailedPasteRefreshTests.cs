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

/// <summary>
/// A paste or a duplication on one server that stops part way has changed the folder: the pane
/// lists it again, then says what happened.
/// </summary>
public sealed class EmbeddedSftpFailedPasteRefreshTests
{
    private const string Endpoint = "host=server;port=22;user=u";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoppedDuplicate_ListsTheFolderAgain(bool cancelled)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser browser = new() { CopyHandler = (_, _, _) => Task.FromException(Failure(cancelled)) };
        browser.AddDirectory("/dest", SftpTestKit.File("/dest/a.txt"));
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);
        await viewModel.LoadDirectoryAsync("/dest");
        browser.Listings.Clear();

        await viewModel.DuplicateEntriesAsync([SftpTestKit.File("/dest/a.txt")]);

        // One listing for the names already in use, one for the refresh.
        Assert.Equal(2, browser.Listings.Count);
        AssertOutcome(viewModel, localizer, cancelled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoppedSameServerPaste_ListsTheFolderAgain(bool cancelled)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser browser = new() { CopyHandler = (_, _, _) => Task.FromException(Failure(cancelled)) };
        browser.AddDirectory("/dest");
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);
        SetField(viewModel, "_endpointKey", Endpoint);
        await viewModel.LoadDirectoryAsync("/dest");
        GetClipboard(viewModel).Set(new SftpClipboardContent(
            [SftpTestKit.File("/srv/a.txt")],
            "/srv",
            SftpClipboardMode.Copy,
            Endpoint));
        browser.Listings.Clear();

        await viewModel.PasteClipboardAsync();

        Assert.Equal(2, browser.Listings.Count);
        AssertOutcome(viewModel, localizer, cancelled);
    }

    private static Exception Failure(bool cancelled)
        => cancelled ? new OperationCanceledException() : new InvalidOperationException("boom");

    private static void AssertOutcome(EmbeddedSftpViewModel viewModel, LocalizationManager localizer, bool cancelled)
    {
        if (cancelled)
        {
            Assert.Equal(localizer["SftpStatusTransferCancelled"], viewModel.StatusText);
        }
        else
        {
            Assert.True(viewModel.IsErrorStatus);
        }
    }

    private static IRemoteClipboardService GetClipboard(EmbeddedSftpViewModel viewModel)
        => (IRemoteClipboardService)Field("_remoteClipboard").GetValue(viewModel)!;

    private static void SetField(EmbeddedSftpViewModel viewModel, string name, object value)
        => Field(name).SetValue(viewModel, value);

    private static FieldInfo Field(string name)
        => typeof(EmbeddedSftpViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
}
