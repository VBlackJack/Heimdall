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
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// An operation warning (names refused and skipped, for example) is shown as a warning, not as a
/// plain status. It stays until a user operation sets a new status; a refresh, a listing load or
/// another background update never wipes it.
/// </summary>
public sealed class SftpStatusWarningTests
{
    private const string Folder = "/srv";
    private const string WarningText = "some names were refused";
    private const string OperationText = "operation done";
    private const string BackgroundText = "background";
    private const string WarningKey = "A11ySftpStatusWarning";

    private static (EmbeddedSftpViewModel ViewModel, ScriptedRemoteBrowser Browser) Create(LocalizationManager localizer)
    {
        ScriptedRemoteBrowser browser = new();
        browser.AddDirectory(Folder, SftpTestKit.File("/srv/a.txt"));
        return (SftpTestKit.CreateViewModel(browser, localizer: localizer), browser);
    }

    [Fact]
    public async Task ShowOperationWarning_SetsTheWarning_AndTheText()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());

        viewModel.ShowOperationWarning(WarningText);

        Assert.True(viewModel.IsWarningStatus);
        Assert.False(viewModel.IsErrorStatus);
        Assert.Equal(WarningText, viewModel.StatusText);
    }

    [Fact]
    public async Task ShowOperationWarning_RaisesPropertyChanged_ForTheWarningFlag()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());
        List<string?> raised = [];
        viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        viewModel.ShowOperationWarning(WarningText);

        Assert.Contains(nameof(EmbeddedSftpViewModel.IsWarningStatus), raised);
    }

    [Fact]
    public async Task UpdateStatus_FromANewOperation_ClearsTheWarning()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());
        viewModel.ShowOperationWarning(WarningText);

        viewModel.UpdateStatus(OperationText);

        Assert.False(viewModel.IsWarningStatus);
        Assert.Equal(OperationText, viewModel.StatusText);
    }

    [Fact]
    public async Task SetErrorStatus_ClearsTheWarning()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());
        viewModel.ShowOperationWarning(WarningText);

        viewModel.SetErrorStatus(OperationText);

        Assert.False(viewModel.IsWarningStatus);
        Assert.True(viewModel.IsErrorStatus);
    }

    [Fact]
    public async Task UpdateBackgroundStatus_AfterAWarning_LeavesTheWarningAndItsText()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());
        viewModel.ShowOperationWarning(WarningText);

        viewModel.UpdateBackgroundStatus(BackgroundText);

        Assert.True(viewModel.IsWarningStatus);
        Assert.Equal(WarningText, viewModel.StatusText);
    }

    [Fact]
    public async Task UpdateBackgroundStatus_WithoutAWarning_ActsAsAPlainStatus()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());

        viewModel.UpdateBackgroundStatus(BackgroundText);

        Assert.False(viewModel.IsWarningStatus);
        Assert.Equal(BackgroundText, viewModel.StatusText);
    }

    [Fact]
    public async Task AListingLoad_AfterAWarning_DoesNotClearIt()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());
        viewModel.ShowOperationWarning(WarningText);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.True(viewModel.IsWarningStatus);
        Assert.Equal(WarningText, viewModel.StatusText);
        Assert.Single(viewModel.Files);
    }

    [Fact]
    public async Task ARefresh_AfterAWarning_DoesNotClearIt()
    {
        (EmbeddedSftpViewModel viewModel, _) = Create(await SftpTestKit.LoadLocalizerAsync());
        await viewModel.LoadDirectoryAsync(Folder);
        viewModel.ShowOperationWarning(WarningText);

        await viewModel.Refresh();

        Assert.True(viewModel.IsWarningStatus);
        Assert.Equal(WarningText, viewModel.StatusText);
    }

    [Fact]
    public async Task ACancelledListing_AfterAWarning_DoesNotClearIt()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, ScriptedRemoteBrowser browser) = Create(localizer);
        await viewModel.LoadDirectoryAsync(Folder);
        viewModel.ShowOperationWarning(WarningText);
        browser.ListingFailure = _ => new OperationCanceledException();

        await viewModel.Refresh();

        Assert.True(viewModel.IsWarningStatus);
        Assert.Equal(WarningText, viewModel.StatusText);
    }

    [Fact]
    public async Task ALoadThatFails_AfterAWarning_ReplacesItWithTheError()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, ScriptedRemoteBrowser browser) = Create(localizer);
        await viewModel.LoadDirectoryAsync(Folder);
        viewModel.ShowOperationWarning(WarningText);
        browser.ListingFailure = _ => new IOException();

        await viewModel.Refresh();

        Assert.False(viewModel.IsWarningStatus);
        Assert.True(viewModel.IsErrorStatus);
    }

    [Fact]
    public async Task APasteWithRefusedNames_ShowsAWarning()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory("/src/proj", SftpTestKit.File("/src/proj/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/proj", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            target,
            source,
            SftpClipboardMode.Copy,
            localizer,
            RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.True(viewModel.IsWarningStatus);
        Assert.False(viewModel.IsErrorStatus);
        Assert.Equal(localizer.Format("WarnRemoteNamesRefused", 2), viewModel.StatusText);
    }

    [Fact]
    public async Task ACancelledPasteWithRefusedNames_ShowsAWarning()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            ListingFailure = path => path == "/src/b" ? new OperationCanceledException() : null,
        };
        scripted.AddDirectory("/src/a", SftpTestKit.File("/src/a/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/a", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            target,
            source,
            SftpClipboardMode.Cut,
            localizer,
            RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory("/src/a"),
            SftpTestKit.Directory("/src/b"));

        await viewModel.PasteClipboardAsync();

        Assert.True(viewModel.IsWarningStatus);
        Assert.False(viewModel.IsErrorStatus);
        Assert.StartsWith(localizer["SftpStatusTransferCancelled"], viewModel.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledPasteWithoutRefusedNames_IsAPlainStatus()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            ListingFailure = path => path == "/src/b" ? new OperationCanceledException() : null,
        };
        scripted.AddDirectory("/src/a", SftpTestKit.File("/src/a/ok.txt", 1));
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            target,
            scripted,
            SftpClipboardMode.Cut,
            localizer,
            RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory("/src/a"),
            SftpTestKit.Directory("/src/b"));

        await viewModel.PasteClipboardAsync();

        Assert.False(viewModel.IsWarningStatus);
        Assert.Equal(localizer["SftpStatusTransferCancelled"], viewModel.StatusText);
    }

    [Theory]
    [InlineData("en", "Warning")]
    [InlineData("fr", "Avertissement")]
    [InlineData("es", "Advertencia")]
    public async Task TheWarningGlyphName_ResolvesInEveryLocale(string locale, string expected)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync(locale);

        Assert.Equal(expected, localizer[WarningKey]);
    }
}
