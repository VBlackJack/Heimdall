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

using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// The select-all box of the known_hosts import never reads "all selected" when no row can be
/// ticked: an empty selectable set is not a full one.
/// </summary>
public sealed class ImportKnownHostsSelectAllTests
{
    private const string FingerprintA = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string FingerprintB = "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    [Fact]
    public async Task WhenEveryRowIsAConflict_SelectAllIsOffAndNothingCanBeTicked()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [
                Row("conflict-one", FingerprintA, KnownHostsCandidateStatus.Conflict),
                Row("conflict-two", FingerprintB, KnownHostsCandidateStatus.Conflict)
            ],
            []));

        Assert.False(viewModel.HasSelectableItems);
        Assert.False(viewModel.AllSelected);
    }

    [Fact]
    public async Task WhenEveryRowAlreadyExists_SelectAllIsOffAndNothingCanBeTicked()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [Row("known", FingerprintA, KnownHostsCandidateStatus.Existing)],
            []));

        Assert.False(viewModel.HasSelectableItems);
        Assert.False(viewModel.AllSelected);
    }

    [Fact]
    public async Task WhenARowCanBeTicked_SelectAllReadsOnItAndFollowsTheTicks()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [
                Row("fresh", FingerprintA, KnownHostsCandidateStatus.New),
                Row("conflict", FingerprintB, KnownHostsCandidateStatus.Conflict)
            ],
            []));

        Assert.True(viewModel.HasSelectableItems);
        Assert.True(viewModel.AllSelected);

        viewModel.Items[0].IsSelected = false;

        Assert.False(viewModel.AllSelected);
    }

    private static KnownHostsPreviewRow Row(string host, string fingerprint, KnownHostsCandidateStatus status) =>
        new(
            new KnownHostsImportCandidate
            {
                Host = host,
                Port = 22,
                Fingerprint = fingerprint,
                SourceLineNumber = 1
            },
            status,
            null);

    private static async Task<ImportKnownHostsDialogViewModel> CreateViewModelAsync()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var importer = new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore());
        return new ImportKnownHostsDialogViewModel(importer, localizer);
    }
}
