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

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.App.ViewModels.Dialogs;

/// <summary>One kept edit as the dialog lists it: its metadata, never its text.</summary>
public sealed class RecoveredEditItemViewModel : IAccessibleItemViewModel
{
    /// <summary>Creates the row of one kept edit.</summary>
    /// <param name="entry">The entry as listed.</param>
    /// <param name="keptText">When the edit was kept, in local time, worded for the row.</param>
    /// <param name="reasonText">Why the edit was kept, worded for the row.</param>
    public RecoveredEditItemViewModel(RecoveredEditEntry entry, string keptText, string reasonText)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        KeptText = keptText;
        ReasonText = reasonText;
        Folder = FolderOf(entry.RemotePath);
    }

    /// <summary>The entry as listed. Its identifier is opaque.</summary>
    public RecoveredEditEntry Entry { get; }

    /// <summary>The opaque identifier of the entry.</summary>
    public string Id => Entry.Id;

    /// <summary>The file name.</summary>
    public string FileName => Entry.FileName;

    /// <summary>The server host.</summary>
    public string Server => Entry.Host;

    /// <summary>The remote folder of the file.</summary>
    public string Folder { get; }

    /// <summary>When the edit was kept, in local time.</summary>
    public string KeptText { get; }

    /// <summary>Why the edit was kept.</summary>
    public string ReasonText { get; }

    /// <inheritdoc />
    public string AccessibleName => string.Join(", ", FileName, Server, KeptText);

    /// <inheritdoc />
    public string? AccessibleHelpText => null;

    private static string FolderOf(string remotePath)
    {
        int slash = remotePath.LastIndexOfAny(['/', '\\']);
        return slash switch
        {
            < 0 => string.Empty,
            0 => remotePath[..1],
            _ => remotePath[..slash]
        };
    }
}

/// <summary>
/// The dialog that lists the unsaved remote edits kept on this computer, previews the selected one
/// read-only, saves it to a file, or discards it.
/// </summary>
/// <remarks>
/// <para>The text of an entry is decrypted when it is selected and nowhere else; closing the dialog
/// drops it from this view model. A string cannot be zeroed, so "cleared" here means no longer
/// referenced. The preview is read-only, but copying from it stays allowed: the user is looking at
/// their own text.</para>
/// <para>An entry is deleted only after the file was written, and only when it is still the entry
/// that was saved: the same identifier can be replaced by a later edit of the same pane, and the
/// text written is exactly the text previewed. The store counts the unreadable entries too, so a
/// store that holds only unreadable ones shows just the count line.</para>
/// <para>Once the dialog is closed or the workspace is locked, nothing more is written or deleted:
/// every step that waits (the picker, the confirmation, the write) checks that before it goes on.
/// Logs carry exception types and HResults only, never a text, host, path or file name.</para>
/// </remarks>
public sealed partial class RecoveredEditsDialogViewModel : ObservableObject
{
    private const string FallbackFileName = "recovered-edit.txt";
    private const string ConfirmSeverity = "warning";
    private const string KeptTextFormat = "g";

    private readonly RecoveredEditStore _store;
    private readonly IRecoveredEditFileDialogs _files;
    private readonly IDialogService _dialogs;
    private readonly LocalizationManager _localizer;
    private readonly Func<DateTimeOffset> _now;

    private readonly CancellationTokenSource _lifetime = new();

    private string? _previewedText;
    private bool _closedOrLocked;

    /// <summary>Creates the view model and lists what is kept.</summary>
    /// <param name="store">The store that keeps the encrypted entries.</param>
    /// <param name="files">The picker Save as writes through.</param>
    /// <param name="dialogs">Asks the discard confirmation.</param>
    /// <param name="localizer">Words the dialog.</param>
    /// <param name="now">The clock the store's retention is judged by; the system clock when omitted.</param>
    /// <param name="introText">The introduction to show in place of the usual one (the launch offer's); the usual one when omitted.</param>
    public RecoveredEditsDialogViewModel(
        RecoveredEditStore store,
        IRecoveredEditFileDialogs files,
        IDialogService dialogs,
        LocalizationManager localizer,
        Func<DateTimeOffset>? now = null,
        string? introText = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _now = now ?? (() => DateTimeOffset.UtcNow);

        IntroText = introText ?? _localizer.FormatCount(
            AppConstants.RecoveredEditsRetentionDays,
            RecoveredEditLocaleKeys.IntroOne,
            RecoveredEditLocaleKeys.Intro,
            AppConstants.RecoveredEditsRetentionDays);
        DiscardLabel = _localizer[RecoveredEditLocaleKeys.ButtonDiscard];

        Load(keepSelectedId: null);
    }

    /// <summary>Raised when the dialog should close: the Close button, or a lock of the workspace.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The introduction: what is kept, and for how many days.</summary>
    public string IntroText { get; }

    /// <summary>The Discard button label, also the confirm button of its question.</summary>
    public string DiscardLabel { get; }

    /// <summary>The kept edits, newest first.</summary>
    public ObservableCollection<RecoveredEditItemViewModel> Items { get; } = [];

    /// <summary>The selected edit, or null.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private RecoveredEditItemViewModel? _selectedItem;

    /// <summary>The text of the selected edit, decrypted on selection; empty when none or unreadable.</summary>
    [ObservableProperty]
    private string _previewText = string.Empty;

    /// <summary>Shown in place of a preview that could not be read; empty otherwise.</summary>
    [ObservableProperty]
    private string _previewNotice = string.Empty;

    /// <summary>The outcome of the last Save as when it failed; empty otherwise.</summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>The line that counts the entries that could not be read; empty when there are none.</summary>
    [ObservableProperty]
    private string _unreadableText = string.Empty;

    /// <summary>Whether the empty line shows: nothing is listed and nothing is unreadable.</summary>
    [ObservableProperty]
    private bool _isEmpty;

    /// <summary>Whether the count line of unreadable entries shows.</summary>
    public bool HasUnreadable => UnreadableText.Length > 0;

    /// <summary>Whether the preview notice shows.</summary>
    public bool HasPreviewNotice => PreviewNotice.Length > 0;

    /// <summary>Whether the status message shows.</summary>
    public bool HasStatusMessage => StatusMessage.Length > 0;

    /// <summary>Whether the list shows: something is listed.</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// The workspace was locked: nothing more is written or deleted, the preview is dropped and
    /// the dialog is asked to close. Called by the service that owns the dialog, on the UI thread.
    /// </summary>
    public void NotifyWorkspaceLocked()
    {
        if (_closedOrLocked)
        {
            return;
        }

        Release();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The dialog was closed, by whatever means: the preview is dropped.</summary>
    public void NotifyClosed() => Release();

    private void Release()
    {
        _closedOrLocked = true;

        // A question that is open (the discard confirmation) closes with the dialog.
        _lifetime.Cancel();
        _previewedText = null;
        PreviewText = string.Empty;
        PreviewNotice = string.Empty;
    }

    partial void OnSelectedItemChanged(RecoveredEditItemViewModel? value)
    {
        StatusMessage = string.Empty;
        ShowPreviewOf(value);
    }

    partial void OnUnreadableTextChanged(string value) => OnPropertyChanged(nameof(HasUnreadable));

    partial void OnPreviewNoticeChanged(string value) => OnPropertyChanged(nameof(HasPreviewNotice));

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatusMessage));

    private void ShowPreviewOf(RecoveredEditItemViewModel? item)
    {
        _previewedText = null;
        PreviewNotice = string.Empty;
        if (item is null || _closedOrLocked)
        {
            PreviewText = string.Empty;
            return;
        }

        string? text = _store.TryReadText(item.Id);
        _previewedText = text;
        PreviewText = text ?? string.Empty;
        if (text is null)
        {
            PreviewNotice = _localizer[RecoveredEditLocaleKeys.PreviewUnreadable];
        }
    }

    private void Load(string? keepSelectedId)
    {
        IReadOnlyList<RecoveredEditEntry> entries = _store.List(_now());
        int unreadable = _store.UnreadableCount;

        Items.Clear();
        foreach (RecoveredEditEntry entry in entries)
        {
            Items.Add(new RecoveredEditItemViewModel(entry, KeptTextOf(entry), ReasonTextOf(entry.Reason)));
        }

        UnreadableText = unreadable > 0
            ? _localizer.FormatCount(
                unreadable,
                RecoveredEditLocaleKeys.UnreadableOne,
                RecoveredEditLocaleKeys.Unreadable,
                unreadable)
            : string.Empty;
        IsEmpty = Items.Count == 0 && unreadable == 0;
        OnPropertyChanged(nameof(HasItems));
        FileLogger.Info($"Recovered edits dialog lists {Items.Count} entries, {unreadable} unreadable");

        RecoveredEditItemViewModel? selection = keepSelectedId is null
            ? Items.FirstOrDefault()
            : Items.FirstOrDefault(item => string.Equals(item.Id, keepSelectedId, StringComparison.Ordinal))
                ?? Items.FirstOrDefault();

        // A selection that is the same row object does not raise a change, so the preview is
        // shown by hand: the list was rebuilt and the text may be another version.
        if (ReferenceEquals(selection, SelectedItem))
        {
            ShowPreviewOf(selection);
        }
        else
        {
            SelectedItem = selection;
        }
    }

    private string KeptTextOf(RecoveredEditEntry entry)
        => entry.CreatedUtc.ToLocalTime().ToString(KeptTextFormat, CultureInfo.CurrentCulture);

    private string ReasonTextOf(RecoveredEditReason reason) => reason switch
    {
        RecoveredEditReason.Reconnect => _localizer[RecoveredEditLocaleKeys.ReasonReconnect],
        RecoveredEditReason.WorkspaceLocked => _localizer[RecoveredEditLocaleKeys.ReasonLocked],
        RecoveredEditReason.ApplicationExit => _localizer[RecoveredEditLocaleKeys.ReasonExit],
        RecoveredEditReason.ExternalSaveNotSent => _localizer[RecoveredEditLocaleKeys.ReasonExternalUnsent],
        _ => _localizer[RecoveredEditLocaleKeys.ReasonClosed]
    };

    private bool HasSelection() => SelectedItem is not null;

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task SaveAsAsync()
    {
        RecoveredEditItemViewModel? item = SelectedItem;
        if (item is null || _closedOrLocked)
        {
            return;
        }

        StatusMessage = string.Empty;

        // The text that was previewed is the text that is written. When it could not be read there
        // is nothing to write: an empty file would look like a save and the entry would be deleted.
        string? text = _previewedText;
        if (text is null)
        {
            StatusMessage = _localizer[RecoveredEditLocaleKeys.PreviewUnreadable];
            return;
        }

        string? target;
        try
        {
            target = await _files.PickSaveTargetAsync(SuggestedFileNameOf(item)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Recovered edit save target could not be picked: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return;
        }

        if (_closedOrLocked || target is null)
        {
            return;
        }

        try
        {
            RemoteTextDocument document = RemoteTextFileCodec.DocumentFor(
                item.Entry.EncodingKind,
                item.Entry.Preamble);
            await RemoteTextFileCodec.WriteAsync(target, text, document).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A character the encoding has no place for is a failure like any other: the entry
            // stays, and nothing of the exception reaches the user or the log but its type.
            FileLogger.Warn($"Recovered edit could not be saved: {ex.GetType().Name} 0x{ex.HResult:X8}");
            if (!_closedOrLocked)
            {
                StatusMessage = _localizer[ex is EncoderFallbackException
                    ? RecoveredEditLocaleKeys.SaveEncodingFailed
                    : RecoveredEditLocaleKeys.SaveFailed];
            }

            return;
        }

        if (_closedOrLocked)
        {
            return;
        }

        DeleteIfUnchanged(item);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DiscardAsync()
    {
        RecoveredEditItemViewModel? item = SelectedItem;
        if (item is null || _closedOrLocked)
        {
            return;
        }

        StatusMessage = string.Empty;
        bool confirmed = await _dialogs.ShowConfirmAsync(
            _localizer[RecoveredEditLocaleKeys.DiscardTitle],
            _localizer.Format(RecoveredEditLocaleKeys.DiscardMessage, item.FileName),
            ConfirmSeverity,
            DiscardLabel,
            _localizer["BtnCancel"],
            topmost: true,
            _lifetime.Token).ConfigureAwait(true);
        if (_closedOrLocked || !confirmed)
        {
            return;
        }

        DeleteIfUnchanged(item);
    }

    /// <summary>
    /// Deletes the entry the user acted on, unless a later edit of the same pane replaced it under
    /// the same identifier while the user was choosing: that newer text was never saved or
    /// confirmed, so it stays, and the list shows it.
    /// </summary>
    private void DeleteIfUnchanged(RecoveredEditItemViewModel item)
    {
        RecoveredEditEntry? current = _store
            .List(_now())
            .FirstOrDefault(entry => string.Equals(entry.Id, item.Id, StringComparison.Ordinal));

        if (current is not null && current.CreatedUtc == item.Entry.CreatedUtc)
        {
            _ = _store.Delete(item.Id);
            Load(keepSelectedId: null);
            return;
        }

        Load(keepSelectedId: current is null ? null : item.Id);
    }

    private static string SuggestedFileNameOf(RecoveredEditItemViewModel item)
    {
        string name = Path.GetFileName(item.FileName);
        return name.Length > 0 ? name : FallbackFileName;
    }
}
