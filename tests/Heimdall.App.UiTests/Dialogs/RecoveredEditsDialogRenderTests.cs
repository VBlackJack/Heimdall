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

using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Import;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;
using ICSharpCode.AvalonEdit;

namespace Heimdall.App.UiTests.Dialogs;

/// <summary>
/// What the recovered edits dialog shows: the kept entries in a read-only grid, a read-only preview
/// of the selected one, and nothing of the text once the dialog is closed or the workspace locked.
/// </summary>
/// <remarks>
/// Shown far off screen without taking focus and never with <c>ShowDialog</c>: the dialog is
/// modal in the product, and a modal loop would hold the test host. A real store in a temporary
/// data root; the dialog service and the picker are doubles the dialog never calls here.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
[Trait("Category", "RequiresDesktop")]
public sealed class RecoveredEditsDialogRenderTests
{
    private const double OffscreenPosition = -10_000;
    private const string NewestText = "newest text line one\nnewest text line two";
    private const string OlderText = "older text";

    [StaFact]
    public void TheDialog_ListsTheEntriesReadOnly_AndPreviewsTheSelectedOneReadOnly()
    {
        using TemporaryStore temporary = new();
        WpfTestHost.ResetLocale();

        WpfTestHost.Invoke(() =>
        {
            RecoveredEditsDialog? dialog = null;
            try
            {
                RecoveredEditsDialogViewModel viewModel = temporary.NewViewModel();
                dialog = Show(viewModel);

                DataGrid grid = (DataGrid)dialog.FindName("KeptEditsGrid");
                TextEditor preview = (TextEditor)dialog.FindName("Preview");

                Assert.Equal(2, grid.Items.Count);
                Assert.True(grid.IsReadOnly);
                Assert.Equal(5, grid.Columns.Count);
                Assert.True(preview.IsReadOnly);
                Assert.Equal(NewestText, preview.Document.Text);

                viewModel.SelectedItem = viewModel.Items[1];
                Settle(dialog);
                Assert.Equal(OlderText, preview.Document.Text);
            }
            finally
            {
                if (dialog is { IsLoaded: true })
                {
                    dialog.Close();
                }
            }
        });
    }

    [StaFact]
    public void ALockOfTheWorkspace_ClosesTheDialog_AndDropsTheText()
    {
        using TemporaryStore temporary = new();
        WpfTestHost.ResetLocale();

        WpfTestHost.Invoke(() =>
        {
            RecoveredEditsDialog? dialog = null;
            try
            {
                RecoveredEditsDialogViewModel viewModel = temporary.NewViewModel();
                dialog = Show(viewModel);
                TextEditor preview = (TextEditor)dialog.FindName("Preview");
                bool closed = false;
                dialog.Closed += (_, _) => closed = true;
                Assert.Equal(NewestText, preview.Document.Text);

                viewModel.NotifyWorkspaceLocked();
                Settle(dialog);

                Assert.True(closed);
                Assert.Equal(string.Empty, viewModel.PreviewText);
                Assert.Equal(string.Empty, preview.Document.Text);
            }
            finally
            {
                if (dialog is { IsLoaded: true })
                {
                    dialog.Close();
                }
            }
        });
    }

    [StaFact]
    public void TheCloseButton_ClosesTheDialog_AndKeepsTheEntries()
    {
        using TemporaryStore temporary = new();
        WpfTestHost.ResetLocale();

        WpfTestHost.Invoke(() =>
        {
            RecoveredEditsDialog? dialog = null;
            try
            {
                RecoveredEditsDialogViewModel viewModel = temporary.NewViewModel();
                dialog = Show(viewModel);
                bool closed = false;
                dialog.Closed += (_, _) => closed = true;

                viewModel.CloseCommand.Execute(null);
                Settle(dialog);

                Assert.True(closed);
                Assert.Equal(2, temporary.Store.List(DateTimeOffset.UtcNow).Count);
            }
            finally
            {
                if (dialog is { IsLoaded: true })
                {
                    dialog.Close();
                }
            }
        });
    }

    private static RecoveredEditsDialog Show(RecoveredEditsDialogViewModel viewModel)
    {
        RecoveredEditsDialog dialog = new()
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = OffscreenPosition,
            Top = OffscreenPosition,
            ShowActivated = false,
            ShowInTaskbar = false,
            DataContext = viewModel
        };

        dialog.Show();
        Settle(dialog);
        return dialog;
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private sealed class TemporaryStore : IDisposable
    {
        private static readonly DateTimeOffset Kept = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "heimdall-recovered-ui-" + Guid.NewGuid().ToString("N"));

        public TemporaryStore()
        {
            Directory.CreateDirectory(_root);
            Store = new RecoveredEditStore(_root);
            Assert.True(Store.TryWrite(Request("newest.conf", NewestText, Kept.AddHours(1)), out _));
            Assert.True(Store.TryWrite(Request("older.conf", OlderText, Kept), out _));
        }

        public RecoveredEditStore Store { get; }

        public RecoveredEditsDialogViewModel NewViewModel()
            => new(
                Store,
                new UnusedFileDialogs(),
                new UnusedDialogService(),
                WpfTestHost.Localizer,
                () => Kept.AddHours(2));

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a temporary folder the next run cleans up.
            }
        }

        private static RecoveredEditRequest Request(string fileName, string text, DateTimeOffset created)
            => new(
                text,
                created,
                Guid.NewGuid(),
                RecoveredEditReason.Closed,
                "profile-1",
                "Pane title",
                "host.example",
                "/etc/app/" + fileName,
                fileName,
                RecoveredEditEncodingKind.Utf8,
                ReadOnlyMemory<byte>.Empty,
                DecodedWithFallback: false);
    }

    private sealed class UnusedFileDialogs : IRecoveredEditFileDialogs
    {
        public Task<string?> PickSaveTargetAsync(string suggestedFileName) => throw new NotSupportedException();
    }

    private sealed class UnusedDialogService : IDialogService
    {
        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info")
            => throw new NotSupportedException();

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message)
            => throw new NotSupportedException();

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null)
            => throw new NotSupportedException();

        public Task<string?> ShowPasswordInputAsync(string title, string prompt, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null)
            => throw new NotSupportedException();

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null)
            => throw new NotSupportedException();

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(ScheduledTaskDialogViewModel? editVm = null)
            => throw new NotSupportedException();

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(SnapshotRestoreDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult)
            => throw new NotSupportedException();

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult)
            => throw new NotSupportedException();

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview)
            => throw new NotSupportedException();

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null)
            => throw new NotSupportedException();

        public Task<int?> ShowBulkEditPortAsync(int count, int? initialPort, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<string?> ShowBulkEditUsernameAsync(int count, string? initialUsername, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<string?> ShowBulkEditPasswordAsync(int count, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public void ShowError(string title, string message)
            => throw new NotSupportedException();

        public void ShowInfo(string title, string message)
            => throw new NotSupportedException();

        public void ShowWarning(string title, string message)
            => throw new NotSupportedException();
    }
}
