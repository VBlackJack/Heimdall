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
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// What the user reads when a key is left to its first connection because only an unattached hashed pin holds
/// it: the note of the import dialog row and the sentence of the Settings import status.
/// </summary>
public sealed class UnattachedHashedPinPresentationTests
{
    [Fact]
    public async Task ImportDialog_ARowHeldOnlyByAnUnattachedHashedPin_ShowsItsOwnNoteAndCannotBeSelected()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
        [
            new KnownHostsPreviewRow(
                new KnownHostsImportCandidate
                {
                    Host = "host",
                    Port = 22,
                    Fingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                    Algorithm = "ssh-rsa",
                    SourceLineNumber = 1
                },
                KnownHostsCandidateStatus.Conflict,
                null,
                HeldOnlyByUnattachedHashedPin: true)
        ],
        []));

        var item = Assert.Single(viewModel.Items);
        Assert.Equal(localizer["NotesConflictUnattachedHashedPin"], item.Notes);
        Assert.NotEqual(localizer["NotesConflictIntraFile"], item.Notes);
        Assert.False(item.IsSelectable);
        Assert.False(item.IsSelected);
    }

    [Theory]
    [InlineData(1, "1 key was not imported")]
    [InlineData(2, "2 keys were not imported")]
    public async Task SettingsImport_WithKeysLeftToTheirFirstConnection_SaysSoWithoutAConflictRow(int count, string expected)
    {
        var (viewModel, _) = await CreateAsync(new KnownHostsImportReport(1, 0, [], UnattachedHashedPins: count));

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains(expected, viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("first connect", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "1 key was not imported")]
    [InlineData(2, "2 keys were not imported")]
    public async Task SettingsImport_ACancelledConflictDialog_StillSaysKeysWereLeftToTheirFirstConnection(int count, string expected)
    {
        var conflicts = new[]
        {
            new KnownHostsImportConflict("conflict.example.com", 22, "SHA256:existing", "SHA256:imported", "ssh-rsa", 4, "AAAAimported")
        };
        var (viewModel, _) = await CreateAsync(new KnownHostsImportReport(0, 0, conflicts, UnattachedHashedPins: count));

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains(expected, viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsImport_WithNoKeyLeftToItsFirstConnection_SaysNothingAboutIt()
    {
        var (viewModel, _) = await CreateAsync(new KnownHostsImportReport(1, 0, []));

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.DoesNotContain("not imported", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    private static async Task<(TrustedHostKeysSettingsViewModel ViewModel, HostKeyStore Store)> CreateAsync(
        KnownHostsImportReport report)
    {
        var store = new HostKeyStore();
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var dialog = DispatchProxy.Create<IDialogService, CancelledConflictDialog>();
        var viewModel = new TrustedHostKeysSettingsViewModel(
            new HostKeyTrustService(store),
            _ => report,
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            dialog,
            new StubClipboardService(),
            new FakeUiDispatcher(),
            new DefaultPathImportFileDialogs());
        return (viewModel, store);
    }

    private sealed class StubClipboardService : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }

    /// <summary>A dialog service whose only answer is a cancelled conflict dialog.</summary>
    public class CancelledConflictDialog : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDialogService.ShowImportKnownHostsConflictAsync))
            {
                return Task.FromResult<ImportKnownHostsConflictResolution?>(null);
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }
}
