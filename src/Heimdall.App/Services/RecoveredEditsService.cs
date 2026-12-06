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

using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Services;

/// <summary>
/// Opens the dialog of the unsaved remote edits kept on this computer, and keeps it from outliving
/// a lock of the workspace.
/// </summary>
/// <remarks>
/// <para>Whether the command that opens the dialog is available is decided from the store's
/// in-memory count and the lock state, never from the disk. That count includes entries that
/// cannot be read, so the dialog may open on nothing but the line that counts them; that is
/// accepted.</para>
/// <para>A lock of the workspace reaches <see cref="OnWorkspaceLockStateChanged"/>; when it is a
/// lock, the dialog that is open is told, and it closes without writing or deleting anything more.
/// The reference to that dialog is dropped as soon as it returns, so a later lock touches nothing.</para>
/// </remarks>
internal sealed class RecoveredEditsService
{
    private readonly RecoveredEditStore _store;
    private readonly IRecoveredEditFileDialogs _files;
    private readonly IDialogService _dialogs;
    private readonly LocalizationManager _localizer;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<bool> _isWorkspaceLocked;

    private RecoveredEditsDialogViewModel? _open;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The store that keeps the entries.</param>
    /// <param name="files">The picker Save as writes through.</param>
    /// <param name="dialogs">Shows the dialog.</param>
    /// <param name="localizer">Words the dialog.</param>
    /// <param name="dispatcher">Runs the lock handler on the UI thread.</param>
    /// <param name="isWorkspaceLocked">Whether the workspace is locked.</param>
    public RecoveredEditsService(
        RecoveredEditStore store,
        IRecoveredEditFileDialogs files,
        IDialogService dialogs,
        LocalizationManager localizer,
        IUiDispatcher dispatcher,
        Func<bool> isWorkspaceLocked)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _isWorkspaceLocked = isWorkspaceLocked ?? throw new ArgumentNullException(nameof(isWorkspaceLocked));
    }

    /// <summary>Whether the dialog is open.</summary>
    public bool IsOpen => _open is not null;

    /// <summary>
    /// Whether the dialog can be opened: the workspace is unlocked, the dialog is not already open,
    /// and the store holds something. Read from memory; the disk is never touched.
    /// </summary>
    public bool CanOpen() => !_isWorkspaceLocked() && _open is null && _store.CountCached > 0;

    /// <summary>Opens the dialog and returns when it closes. Never throws.</summary>
    public Task OpenAsync() => OpenCoreAsync(intro: null, offerIds: []);

    /// <summary>
    /// Opens the dialog for the launch offer, with its own introduction, and returns when it
    /// closes. The entries named by <paramref name="offerIds"/> are marked offered once the dialog
    /// is up, never before: a dialog that could not open marks nothing, so the next launch offers
    /// them again. Never throws.
    /// </summary>
    /// <param name="intro">The introduction of the launch offer.</param>
    /// <param name="offerIds">The identifiers of the entries this offer is for.</param>
    public Task OpenAsync(string? intro, IReadOnlyCollection<string> offerIds)
    {
        ArgumentNullException.ThrowIfNull(offerIds);
        return OpenCoreAsync(intro, offerIds);
    }

    private async Task OpenCoreAsync(string? intro, IReadOnlyCollection<string> offerIds)
    {
        // Re-checked here: the palette runs a command after it closes, and the lock may have
        // come in between.
        if (!CanOpen())
        {
            return;
        }

        RecoveredEditsDialogViewModel viewModel;
        try
        {
            viewModel = new RecoveredEditsDialogViewModel(_store, _files, _dialogs, _localizer, introText: intro);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Recovered edits dialog could not be prepared: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return;
        }

        _open = viewModel;
        PostMarkOffered(offerIds, viewModel);
        try
        {
            await _dialogs.ShowRecoveredEditsDialogAsync(viewModel).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Recovered edits dialog failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
        finally
        {
            _open = null;
            viewModel.NotifyClosed();
        }
    }

    /// <summary>
    /// The lock state of the workspace changed. When it is locked, the dialog that is open is told
    /// to close. Safe to call from any thread.
    /// </summary>
    public void OnWorkspaceLockStateChanged()
    {
        if (!_isWorkspaceLocked())
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            CloseOpenDialog();
            return;
        }

        _dispatcher.Invoke(CloseOpenDialog);
    }

    private void CloseOpenDialog() => _open?.NotifyWorkspaceLocked();

    // Posted rather than run inline: a modal dialog pumps the queue, so the mark runs once the
    // window is shown, and the writes themselves stay off the UI thread.
    private void PostMarkOffered(IReadOnlyCollection<string> offerIds, RecoveredEditsDialogViewModel viewModel)
    {
        if (offerIds.Count == 0)
        {
            return;
        }

        string[] ids = [.. offerIds];
        _ = _dispatcher.InvokeAsync(() =>
        {
            // A dialog that failed to show, or is already gone, was never offered.
            if (!ReferenceEquals(_open, viewModel))
            {
                return;
            }

            _ = Task.Run(() =>
            {
                foreach (string id in ids)
                {
                    _ = _store.MarkOffered(id);
                }
            });
        });
    }
}
