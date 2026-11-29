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
/// The port column of the import dialog: a hashed entry has no port of its own (the parser's 22 is a
/// placeholder), and a conflict with a key stored under another spelling names that spelling.
/// </summary>
public sealed class ImportKnownHostsPortDisplayTests
{
    private const string Fingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string HashedToken = "|1|AQIDBAUGBwgJCgsMDQ4PEBESExQ=|AQIDBAUGBwgJCgsMDQ4PEBESExQ=";

    [Fact]
    public async Task AHashedEntryShowsTheLocalizedHashedPortText_AndAPlainEntryItsPort()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
        [
            new KnownHostsPreviewRow(Candidate(HashedToken, 22), KnownHostsCandidateStatus.New, null),
            new KnownHostsPreviewRow(Candidate("plain.example", 2222), KnownHostsCandidateStatus.New, null)
        ],
        []));

        var hashed = viewModel.Items[0];
        var plain = viewModel.Items[1];
        var hashedText = localizer["LabelKnownHostPortHashed"];
        Assert.False(string.IsNullOrWhiteSpace(hashedText));
        Assert.NotEqual("LabelKnownHostPortHashed", hashedText);
        Assert.Equal(hashedText, hashed.PortDisplay);
        Assert.Contains(hashedText, hashed.AccessibleName, StringComparison.Ordinal);
        Assert.Equal("2222", plain.PortDisplay);
        Assert.Contains("2222", plain.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConflictWithAKeyStoredUnderAnotherSpelling_NamesThatSpelling()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
        [
            new KnownHostsPreviewRow(
                Candidate("LOCALHOST.", 2222),
                KnownHostsCandidateStatus.Conflict,
                Fingerprint,
                "localhost:2222"),
            new KnownHostsPreviewRow(
                Candidate("other", 22),
                KnownHostsCandidateStatus.Conflict,
                Fingerprint)
        ],
        []));

        Assert.Contains("localhost:2222", viewModel.Items[0].Notes, StringComparison.Ordinal);
        Assert.DoesNotContain("localhost:2222", viewModel.Items[1].Notes, StringComparison.Ordinal);
        Assert.NotEqual(viewModel.Items[0].Notes, viewModel.Items[1].Notes);
    }

    [Fact]
    public async Task AHashedRowRefusedForLackOfBudget_HasItsOwnNote()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
        [
            new KnownHostsPreviewRow(Candidate(HashedToken, 22), KnownHostsCandidateStatus.Conflict, null, null, true),
            new KnownHostsPreviewRow(Candidate("other", 22), KnownHostsCandidateStatus.Conflict, null)
        ],
        []));

        var own = localizer["NotesConflictHashedCrossCheckSkipped"];
        Assert.NotEqual("NotesConflictHashedCrossCheckSkipped", own);
        Assert.Equal(own, viewModel.Items[0].Notes);
        Assert.Equal(localizer["NotesConflictIntraFile"], viewModel.Items[1].Notes);
    }

    private static KnownHostsImportCandidate Candidate(string host, int port)
        => new()
        {
            Host = host,
            Port = port,
            Fingerprint = Fingerprint,
            SourceLineNumber = 1
        };
}
