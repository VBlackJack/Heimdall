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
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;

namespace Heimdall.App.Services;

/// <summary>
/// "Copy output, secrets masked": reads the text of a terminal pane, masks its secrets, shows the
/// masked text for review and, on Copy, places exactly that text on the clipboard. The context
/// menu, the keyboard shortcut and the command palette all start it here.
/// </summary>
/// <remarks>
/// <para>
/// Offline by construction: no network, no provider, nothing written to disk. The unmasked text
/// lives in memory between the read and the end of the dialog.
/// </para>
/// <para>
/// One run at a time. The dialog is modal and runs a nested message loop, so a key pressed again
/// while it is open (auto-repeat, a queued key event) reaches this entry point again; that second
/// call does nothing instead of stacking a second dialog.
/// </para>
/// </remarks>
public sealed class MaskedTerminalCopyService
{
    private readonly IDialogService _dialogService;
    private readonly LocalizationManager _localizer;
    private readonly IClipboardService _clipboard;
    private readonly Action<string> _showStatus;
    private readonly Func<bool> _isWorkspaceLocked;
    private bool _running;
    private MaskedCopyDialogViewModel? _open;

    /// <summary>Creates the service.</summary>
    /// <param name="dialogService">Shows the review dialog.</param>
    /// <param name="localizer">Words the status messages.</param>
    /// <param name="clipboard">Receives the masked text.</param>
    /// <param name="showStatus">Shows a one-line message to the user (the status bar).</param>
    /// <param name="isWorkspaceLocked">
    /// Whether the workspace is locked. Nothing is read from a terminal while it is: the sessions
    /// are only masked behind the lock overlay. Null means never locked.
    /// </param>
    public MaskedTerminalCopyService(
        IDialogService dialogService,
        LocalizationManager localizer,
        IClipboardService clipboard,
        Action<string> showStatus,
        Func<bool>? isWorkspaceLocked = null)
    {
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _showStatus = showStatus ?? throw new ArgumentNullException(nameof(showStatus));
        _isWorkspaceLocked = isWorkspaceLocked ?? (static () => false);
    }

    /// <summary>True while a run is reading, masking or showing the dialog.</summary>
    internal bool IsRunning => _running;

    /// <summary>True when the tab has a terminal pane this command can read right now.</summary>
    /// <param name="session">The tab.</param>
    /// <param name="clickedPane">The pane the user right-clicked, if the gesture was a pointer one.</param>
    public bool CanRun(SessionTabViewModel? session, SessionPaneModel? clickedPane = null) =>
        !_isWorkspaceLocked() && TerminalTextSourceResolver.Resolve(session, clickedPane) is not null;

    /// <summary>
    /// The workspace locked: a review dialog that is open closes without copying, so the terminal
    /// text it shows does not stay on screen above the lock overlay. Call on the UI thread.
    /// </summary>
    public void OnWorkspaceLocked() => _open?.NotifyWorkspaceLocked();

    /// <summary>
    /// Synchronous entry for gestures that cannot await (a shortcut action, a menu click): starts
    /// the run and never lets an exception out of the fire-and-forget task.
    /// </summary>
    /// <param name="session">The tab.</param>
    /// <param name="clickedPane">The pane the user right-clicked, if the gesture was a pointer one.</param>
    public void Start(SessionTabViewModel? session, SessionPaneModel? clickedPane = null)
    {
        _ = RunAsync(session, clickedPane);
    }

    /// <summary>
    /// Runs the flow. Never throws: a failure is logged and reported through the status line.
    /// </summary>
    /// <param name="session">The tab.</param>
    /// <param name="clickedPane">The pane the user right-clicked, if the gesture was a pointer one.</param>
    public async Task RunAsync(SessionTabViewModel? session, SessionPaneModel? clickedPane = null)
    {
        if (_running || _isWorkspaceLocked())
        {
            return;
        }

        _running = true;
        ITerminalTextSource? source = null;
        try
        {
            source = TerminalTextSourceResolver.Resolve(session, clickedPane);
            if (source is null)
            {
                _showStatus(_localizer["MaskedCopyStatusNoTerminal"]);
                return;
            }

            TerminalTextReadResult read = await source.ReadTextAsync(CancellationToken.None);
            if (read.Status != TerminalTextReadStatus.Ok)
            {
                _showStatus(_localizer[StatusKey(read.Status)]);
                return;
            }

            // The lock may have come in while the terminal was read.
            if (_isWorkspaceLocked())
            {
                return;
            }

            await ShowMaskedTextAsync(read.Text, read.Truncated);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Masked copy failed: {ex.GetType().Name}");
            _showStatus(_localizer["MaskedCopyStatusFailed"]);
        }
        finally
        {
            _running = false;

            // Behind the lock overlay the terminal must not take the focus back from it.
            if (!_isWorkspaceLocked())
            {
                RestoreFocus(source);
            }
        }
    }

    /// <summary>
    /// Masks <paramref name="text"/> and opens the review dialog when the workspace is unlocked,
    /// closing the dialog without copying if the workspace locks while it is open. Used for text
    /// delivered directly by the terminal page (OSC 133 last command output).
    /// </summary>
    /// <param name="text">The unmasked text.</param>
    /// <param name="truncated">Whether the text was truncated before delivery.</param>
    public async Task RunForTextAsync(string text, bool truncated)
    {
        if (_running || _isWorkspaceLocked() || string.IsNullOrEmpty(text))
        {
            return;
        }

        _running = true;
        try
        {
            await ShowMaskedTextAsync(text, truncated);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Masked copy failed: {ex.GetType().Name}");
            _showStatus(_localizer["MaskedCopyStatusFailed"]);
        }
        finally
        {
            _running = false;
        }
    }

    private async Task ShowMaskedTextAsync(string text, bool truncated)
    {
        MaskedCopyDialogViewModel viewModel = await MaskedCopyDialogViewModel.CreateAsync(
            text,
            truncated,
            _localizer,
            _clipboard);

        if (_isWorkspaceLocked())
        {
            return;
        }

        _open = viewModel;
        try
        {
            await _dialogService.ShowMaskedCopyAsync(viewModel);
        }
        finally
        {
            _open = null;
        }

        if (viewModel.Copied)
        {
            _showStatus(_localizer["MaskedCopyCopied"]);
        }
    }

    private static string StatusKey(TerminalTextReadStatus status) => status switch
    {
        TerminalTextReadStatus.NotReady => "MaskedCopyStatusNotReady",
        TerminalTextReadStatus.Timeout => "MaskedCopyStatusTimeout",
        _ => "MaskedCopyStatusFailed",
    };

    private static void RestoreFocus(ITerminalTextSource? source)
    {
        if (source is null)
        {
            return;
        }

        try
        {
            source.FocusTerminal();
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Masked copy could not give the focus back to the terminal: {ex.GetType().Name}");
        }
    }
}
