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

using System.ComponentModel;
using FluentFTP;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// The browse pane says how many entries it does not list because their names are refused, instead
/// of dropping them without a word.
/// </summary>
public sealed class RefusedNamesBrowseTests
{
    private const string Folder = "/srv";
    private const string OtherFolder = "/srv/other";

    private static (EmbeddedSftpViewModel ViewModel, RefusingRemoteBrowser Browser) Create(
        LocalizationManager localizer,
        params SftpFileInfo[] entries)
    {
        ScriptedRemoteBrowser inner = new();
        inner.AddDirectory(Folder, entries);
        RefusingRemoteBrowser browser = new(inner);
        return (SftpTestKit.CreateViewModel(browser, localizer: localizer), browser);
    }

    [Fact]
    public async Task ASftpListingThatRefusedNames_ShowsHowManyAreNotShown()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.SetRefused(Folder, 3);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Equal(3, viewModel.RefusedEntryCount);
        Assert.True(viewModel.HasRefusedEntries);
        Assert.Equal("3 entries not shown", viewModel.RefusedEntriesText);
        Assert.Equal(localizer.Format("SftpRefusedEntriesReason", "3"), viewModel.RefusedEntriesReason);
        Assert.Single(viewModel.Files);
    }

    [Fact]
    public async Task OneRefusedName_UsesTheSingularSentenceThatNamesTheCount()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.SetRefused(Folder, 1);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Equal("1 entry not shown", viewModel.RefusedEntriesText);
        Assert.Equal(localizer.Format("SftpRefusedEntriesReasonOne", "1"), viewModel.RefusedEntriesReason);
        Assert.NotEqual(localizer.Format("SftpRefusedEntriesReason", "1"), viewModel.RefusedEntriesReason);
    }

    [Theory]
    [InlineData("en", 1)]
    [InlineData("en", 2)]
    [InlineData("en", 7)]
    [InlineData("fr", 1)]
    [InlineData("fr", 2)]
    [InlineData("fr", 7)]
    [InlineData("es", 1)]
    [InlineData("es", 2)]
    [InlineData("es", 7)]
    public async Task TheTextAndTheReason_AreTheLocalizedSentenceForTheCount(string locale, int count)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync(locale);
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.SetRefused(Folder, count);

        await viewModel.LoadDirectoryAsync(Folder);

        string textKey = count == 1 ? "SftpRefusedEntriesNotShownOne" : "SftpRefusedEntriesNotShown";
        string reasonKey = count == 1 ? "SftpRefusedEntriesReasonOne" : "SftpRefusedEntriesReason";
        Assert.Equal(localizer.Format(textKey, count.ToString()), viewModel.RefusedEntriesText);
        Assert.Equal(localizer.Format(reasonKey, count.ToString()), viewModel.RefusedEntriesReason);
        Assert.Contains(count.ToString(), viewModel.RefusedEntriesText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoRefusedName_ShowsNothing()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.SetRefused(Folder, 0);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Equal(0, viewModel.RefusedEntryCount);
        Assert.False(viewModel.HasRefusedEntries);
        Assert.Equal(string.Empty, viewModel.RefusedEntriesText);
        Assert.Equal(string.Empty, viewModel.RefusedEntriesReason);
    }

    [Fact]
    public async Task ABrowserThatCannotCountRefusals_ShowsNothing()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser browser = new();
        browser.AddDirectory(Folder, SftpTestKit.File("/srv/a.txt"));
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(browser, localizer: localizer);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Equal(0, viewModel.RefusedEntryCount);
        Assert.False(viewModel.HasRefusedEntries);
        Assert.Equal(string.Empty, viewModel.RefusedEntriesText);
    }

    [Fact]
    public async Task NavigatingToAFolderWithoutRefusals_ClearsTheCountOfThePreviousFolder()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.Inner.AddDirectory(OtherFolder, SftpTestKit.File("/srv/other/b.txt"));
        browser.SetRefused(Folder, 4);
        await viewModel.LoadDirectoryAsync(Folder);
        Assert.True(viewModel.HasRefusedEntries);

        await viewModel.LoadDirectoryAsync(OtherFolder);

        Assert.Equal(OtherFolder, viewModel.CurrentPath);
        Assert.Equal(0, viewModel.RefusedEntryCount);
        Assert.False(viewModel.HasRefusedEntries);
        Assert.Equal(string.Empty, viewModel.RefusedEntriesText);
        Assert.Equal(string.Empty, viewModel.RefusedEntriesReason);
    }

    [Fact]
    public async Task RefreshingAFolder_FollowsTheNewCountOfThatFolder()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.SetRefused(Folder, 2);
        await viewModel.LoadDirectoryAsync(Folder);
        browser.SetRefused(Folder, 0);

        await viewModel.Refresh();

        Assert.Equal(0, viewModel.RefusedEntryCount);
        Assert.Equal(string.Empty, viewModel.RefusedEntriesText);
    }

    [Fact]
    public async Task AFolderThatOnlyHoldsRefusedNames_SaysSoInsteadOfBeingEmpty()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) = Create(localizer);
        browser.SetRefused(Folder, 2);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Empty(viewModel.Files);
        Assert.Equal(EmbeddedSftpViewModel.SftpEmptyState.RefusedEntriesOnly, viewModel.EmptyState);
        Assert.True(viewModel.ShowEmptyDirectory);
        Assert.Equal(localizer["SftpEmptyRefusedOnly"], viewModel.EmptyStateText);
        Assert.False(viewModel.HasEmptyStateAction);
        Assert.Equal("2 entries not shown", viewModel.RefusedEntriesText);
    }

    [Fact]
    public async Task AFolderThatIsReallyEmpty_StaysEmpty()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) = Create(localizer);
        browser.SetRefused(Folder, 0);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Equal(EmbeddedSftpViewModel.SftpEmptyState.EmptyDirectory, viewModel.EmptyState);
        Assert.Equal(localizer["SftpEmptyDirectory"], viewModel.EmptyStateText);
    }

    [Fact]
    public async Task FilteringAndSorting_DoNotChangeTheCount()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) = Create(
            localizer,
            SftpTestKit.File("/srv/a.txt", size: 5),
            SftpTestKit.File("/srv/.hidden"),
            SftpTestKit.File("/srv/b.txt", size: 9));
        browser.SetRefused(Folder, 3);
        await viewModel.LoadDirectoryAsync(Folder);
        string text = viewModel.RefusedEntriesText;

        viewModel.FilterText = "a.txt";
        Assert.Equal(3, viewModel.RefusedEntryCount);
        Assert.Equal(text, viewModel.RefusedEntriesText);

        viewModel.FilterText = "no-such-entry";
        Assert.Empty(viewModel.Files);
        Assert.Equal(EmbeddedSftpViewModel.SftpEmptyState.NoFilterMatch, viewModel.EmptyState);
        Assert.Equal(3, viewModel.RefusedEntryCount);

        viewModel.FilterText = string.Empty;
        viewModel.ShowHidden = true;
        viewModel.ToggleSortColumn("Size");
        viewModel.ToggleSortColumn("Size");
        Assert.Equal(3, viewModel.RefusedEntryCount);
        Assert.Equal(text, viewModel.RefusedEntriesText);
        Assert.True(viewModel.HasRefusedEntries);
    }

    [Fact]
    public async Task TheCountChange_IsAnnouncedToTheView()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) =
            Create(localizer, SftpTestKit.File("/srv/a.txt"));
        browser.SetRefused(Folder, 2);
        List<string?> raised = [];
        ((INotifyPropertyChanged)viewModel).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Contains(nameof(EmbeddedSftpViewModel.HasRefusedEntries), raised);
        Assert.Contains(nameof(EmbeddedSftpViewModel.RefusedEntriesText), raised);
        Assert.Contains(nameof(EmbeddedSftpViewModel.RefusedEntriesReason), raised);
    }

    [Fact]
    public async Task AnFtpListingWithUnsafeNames_IsCountedByThePane()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        DateTime modified = new(2026, 1, 15, 12, 34, 0, DateTimeKind.Local);
        FtpListItem[] items =
        [
            new() { Name = "good.txt", Type = FtpObjectType.File, Size = 1, Modified = modified },
            new() { Name = "a/b", Type = FtpObjectType.File, Size = 1, Modified = modified },
            new() { Name = "x\ny", Type = FtpObjectType.File, Size = 1, Modified = modified },
        ];

        // The FTP mapper decides what is refused; the pane must report exactly that.
        (List<SftpFileInfo> kept, _, int refused) = FtpBrowser.MapListing(items, Folder);
        Assert.Equal(2, refused);
        (EmbeddedSftpViewModel viewModel, RefusingRemoteBrowser browser) = Create(localizer, [.. kept]);
        browser.SetRefused(Folder, refused);

        await viewModel.LoadDirectoryAsync(Folder);

        Assert.Equal(2, viewModel.RefusedEntryCount);
        Assert.Equal("2 entries not shown", viewModel.RefusedEntriesText);
        Assert.Equal("good.txt", Assert.Single(viewModel.Files).Name);
    }
}
