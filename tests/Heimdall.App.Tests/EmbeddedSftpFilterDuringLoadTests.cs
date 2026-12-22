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

using Heimdall.App.ViewModels;

namespace Heimdall.App.Tests;

/// <summary>
/// A filter typed, or hidden files shown, while a listing that then fails was running applies to
/// the list that stays on screen.
/// </summary>
public sealed class EmbeddedSftpFilterDuringLoadTests
{
    [Fact]
    public async Task AFilterTypedDuringAFailedListing_AppliesToTheListKept()
    {
        EmbeddedSftpViewModel viewModel = await ChangeDuringFailedListingAsync(pane => pane.FilterText = "alpha");

        Assert.Equal(["alpha.txt"], viewModel.Files.Select(file => file.Name));
    }

    [Fact]
    public async Task HiddenFilesShownDuringAFailedListing_AppearInTheListKept()
    {
        EmbeddedSftpViewModel viewModel = await ChangeDuringFailedListingAsync(pane => pane.ShowHidden = !pane.ShowHidden);

        Assert.Equal(viewModel.ShowHidden, viewModel.Files.Any(file => file.Name == ".hidden"));
    }

    private static async Task<EmbeddedSftpViewModel> ChangeDuringFailedListingAsync(
        Action<EmbeddedSftpViewModel> change)
    {
        ScriptedRemoteBrowser browser = new();
        browser.AddDirectory(
            "/home",
            SftpTestKit.File("/home/.hidden"),
            SftpTestKit.File("/home/alpha.txt"),
            SftpTestKit.File("/home/beta.txt"));
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser);
        await viewModel.LoadDirectoryAsync("/home");

        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.ListingGate = (_, _) => gate.Task;
        browser.ListingFailure = _ => new InvalidOperationException("boom");
        Task load = viewModel.LoadDirectoryAsync("/other");
        change(viewModel);
        gate.SetResult();
        await load.WaitAsync(TimeSpan.FromSeconds(10));

        return viewModel;
    }
}
