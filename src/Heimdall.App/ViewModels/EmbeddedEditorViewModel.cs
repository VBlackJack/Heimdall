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
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Services;
using Heimdall.Core.Localization;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel for the embedded text editor. Manages file state, load/save logic,
/// and editor metadata while AvalonEdit interop stays in the code-behind.
/// </summary>
public sealed partial class EmbeddedEditorViewModel : ObservableObject
{
    /// <summary>
    /// The largest local file the editor opens, the same ceiling as the inline remote editor.
    /// Without one a multi-gigabyte log was read whole into a string and the window froze.
    /// </summary>
    internal const long MaxLocalFileBytes = 16L * 1024 * 1024;

    /// <summary>
    /// The encoder used for a local file when no encoding was captured on load - a load that failed,
    /// or a path the editor never opened. It reproduces what
    /// <see cref="File.WriteAllTextAsync(string, string?, CancellationToken)"/> applied here
    /// implicitly, so nothing regresses; naming it makes that outcome a decision rather than a
    /// default nobody chose. The absence of a byte order mark is NOT carried by this encoder -
    /// <see cref="Encoding.GetBytes(string)"/> never emits one - but by the empty preamble handed to
    /// <see cref="RemoteTextFileCodec.WriteAsync"/> at the call site.
    /// </summary>
    private static readonly Encoding LocalFallbackEncoding = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false);

    private readonly LocalizationManager? _localizer;

    /// <summary>
    /// Serializes saves. Deliberately never disposed: a save can still hold it after the view
    /// that owns this model has been torn down (the pane is closed while an upload unwinds, and
    /// the typed text must survive that), and a release on a disposed semaphore throws inside
    /// that save's finally. A SemaphoreSlim that never allocated its wait handle holds no
    /// operating-system resource, so leaving it to the collector costs nothing.
    /// </summary>
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private IDialogService? _dialogService;
    private long _contentRevision;
    private long _modifiedTransitions;

    // The notice a failed save replaced, the text that failure put up, and whether one is up. Read
    // and written only while a save holds the gate (the failure is reported by the save's own
    // handler or catch), and cleared by every load.
    private bool _saveFailureShown;
    private string _noticeBeforeSaveFailure = string.Empty;
    private string _saveFailureText = string.Empty;

    /// <summary>
    /// The encoding and byte order mark observed when the current local file was read, kept so the
    /// save writes the same bytes back. Null whenever nothing was captured: a remote document, a load
    /// that failed, or a path never opened through <see cref="LoadFileAsync"/>.
    /// </summary>
    private RemoteTextDocument? _localDocument;

    // The Latin-1 document the user agreed to save as UTF-8, and what replaced it: a save that was
    // queued behind that question still holds the old one.
    private (RemoteTextDocument From, RemoteTextDocument To)? _utf8Replacement;

    private bool _convertedToUtf8;

    [ObservableProperty]
    private string _displayTitle = "";

    [ObservableProperty]
    private string _cursorPositionText = "";

    [ObservableProperty]
    private string _syntaxName = "Plain Text";

    /// <summary>A notice about this editor, shown in its own status bar.</summary>
    /// <remarks>
    /// The pane's status bar lives inside the browser surface, which showing this
    /// overlay collapses. Without a line here, an act taken from the overlay has
    /// nowhere to report - which is how a button comes to do something and say nothing.
    /// </remarks>
    [ObservableProperty]
    private string _noticeText = "";

    /// <summary>True when a notice should be shown.</summary>
    public bool HasNotice => !string.IsNullOrEmpty(NoticeText);

    partial void OnNoticeTextChanged(string value) =>
        OnPropertyChanged(nameof(HasNotice));

    [ObservableProperty]
    private bool _isModified;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedEditorViewModel"/> class.
    /// </summary>
    /// <param name="localizer">Optional localization manager used for dialog strings.</param>
    /// <param name="dialogService">Optional dialog service used for user prompts and notifications.</param>
    public EmbeddedEditorViewModel(
        LocalizationManager? localizer = null,
        IDialogService? dialogService = null)
    {
        _localizer = localizer;
        _dialogService = dialogService;
    }

    /// <summary>
    /// Gets the current file path or remote file name displayed by the editor.
    /// </summary>
    public string? FilePath { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the current content represents a remote file.
    /// </summary>
    public bool IsRemote { get; private set; }

    /// <summary>
    /// Gets the last load error message, if any.
    /// </summary>
    public string? LoadErrorMessage { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a save may write to the current local file. False after a
    /// load that failed for any reason other than the file not existing yet: the buffer then holds
    /// an error message, and writing it would replace the real file.
    /// </summary>
    public bool CanSave
    {
        get => _canSave;
        private set => SetProperty(ref _canSave, value);
    }

    private bool _canSave = true;

    /// <summary>
    /// Requests durable persistence of the current remote content.
    /// </summary>
    public event Func<string, string, Task<bool>>? SaveRequested;

    /// <summary>
    /// Raised when the editor requests to close.
    /// </summary>
    public event Action? CloseRequested;

    /// <summary>
    /// Lets the host that mounted this editor veto a close before anything is asked of the user.
    /// Returns <see langword="true"/> to refuse. Unset means no host veto, which is what a
    /// standalone local-file editor needs.
    /// </summary>
    /// <remarks>
    /// A veto, never a bypass: when it declines, the unsaved-changes prompt still runs exactly as
    /// before. The host is expected to have told the user why it refused - this side only stops.
    /// </remarks>
    internal Func<bool>? CloseRefusedByHost { get; set; }

    /// <summary>
    /// Updates the dialog service after construction when the view resolves it lazily from DI.
    /// </summary>
    /// <param name="dialogService">The dialog service to use for prompts and notifications.</param>
    internal void SetDialogService(IDialogService? dialogService)
    {
        _dialogService = dialogService;
    }

    /// <summary>
    /// Loads a local file and updates the editor state.
    /// </summary>
    /// <param name="filePath">The path of the local file to open.</param>
    /// <returns>The file content on success; otherwise <see langword="null"/>.</returns>
    public async Task<string?> LoadFileAsync(string filePath)
    {
        Interlocked.Increment(ref _contentRevision);
        FilePath = filePath;
        IsRemote = false;
        IsModified = false;
        LoadErrorMessage = null;
        CanSave = true;
        NoticeText = string.Empty;
        ClearSaveFailure();
        _convertedToUtf8 = false;
        UpdateDisplayTitle();

        try
        {
            long length = new FileInfo(filePath).Length;
            if (length > MaxLocalFileBytes)
            {
                _localDocument = null;
                CanSave = false;
                LoadErrorMessage = string.Format(L("EditorFileTooLarge"), Path.GetFileName(filePath));
                Heimdall.Core.Logging.FileLogger.Warn(
                    $"EmbeddedEditor refused to open {filePath}: {length} bytes exceeds the {MaxLocalFileBytes} byte ceiling.");
                return null;
            }

            // Read through the codec rather than File.ReadAllTextAsync so the encoding and the byte
            // order mark survive until the save. A file that is neither BOM-carrying nor valid UTF-8
            // is opened as Latin-1 and says so; it used to fail here and land in LoadErrorMessage.
            RemoteTextDocument document = await RemoteTextFileCodec.ReadAsync(filePath);
            _localDocument = document;
            NoticeText = document.DecodedWithFallback ? L("EditorEncodingFallbackNotice") : string.Empty;
            return document.Text;
        }
        catch (Exception ex)
        {
            _localDocument = null;
            CanSave = ex is FileNotFoundException or DirectoryNotFoundException;
            SyntaxName = "Plain Text";
            LoadErrorMessage = ex.Message;
            if (CanSave)
            {
                // A file that does not exist yet opens as an empty buffer: the reason is said in
                // the notice area, never put in the text a save would write into the new file.
                NoticeText = string.Format(L("EditorLoadErrorBody"), ex.Message);
            }

            Heimdall.Core.Logging.FileLogger.Warn("EmbeddedEditor failed to open", ex);
            return null;
        }
    }

    /// <summary>
    /// Loads provided content for remote editing and updates the editor state.
    /// </summary>
    /// <param name="fileName">The displayed file name or remote path.</param>
    /// <param name="syntaxOverride">Optional explicit syntax name.</param>
    public void LoadContent(string fileName, string? syntaxOverride = null)
    {
        Interlocked.Increment(ref _contentRevision);
        FilePath = fileName;
        IsRemote = true;
        CanSave = true;
        IsModified = false;
        LoadErrorMessage = null;

        // A failure notice belongs to the document it was about: a new one does not inherit it.
        if (_saveFailureShown && string.Equals(NoticeText, _saveFailureText, StringComparison.Ordinal))
        {
            NoticeText = string.Empty;
        }

        ClearSaveFailure();
        _convertedToUtf8 = false;
        SyntaxName = string.IsNullOrWhiteSpace(syntaxOverride) ? "Plain Text" : syntaxOverride;
        UpdateDisplayTitle();
    }

    /// <summary>
    /// Says in the editor's own notice area that a save did not happen, and why.
    /// </summary>
    /// <remarks>
    /// The pane's status bar sits inside the browser surface, which the editor overlay collapses,
    /// so a failure reported only there is invisible while the user is looking at the editor.
    /// The text is never saved, never touches <see cref="IsModified"/>, and what it replaced is put
    /// back by the next save that succeeds.
    /// </remarks>
    /// <param name="reason">The localized reason shown to the user.</param>
    /// <param name="logDetail">What goes to the log: a type name and a path, never the reason.</param>
    internal void ReportSaveFailure(string reason, string logDetail)
    {
        // Captured on the first failure only, so a second failure does not take the first one's
        // text for the notice to give back.
        if (!_saveFailureShown)
        {
            _noticeBeforeSaveFailure = NoticeText;
        }

        _saveFailureText = string.Format(L("EditorSaveErrorMessage"), reason);
        _saveFailureShown = true;
        NoticeText = _saveFailureText;
        Heimdall.Core.Logging.FileLogger.Warn($"EmbeddedEditor save failed: {logDetail}");
    }

    private void ClearSaveFailure()
    {
        _saveFailureShown = false;
        _noticeBeforeSaveFailure = string.Empty;
        _saveFailureText = string.Empty;
    }

    private void RestoreNoticeAfterSaveFailure()
    {
        if (!_saveFailureShown)
        {
            return;
        }

        // Only while the failure text is still what is shown: any other notice was put there after
        // it, by something that meant it.
        if (string.Equals(NoticeText, _saveFailureText, StringComparison.Ordinal))
        {
            NoticeText = _noticeBeforeSaveFailure;
        }

        ClearSaveFailure();
    }

    /// <summary>
    /// Records that the Latin-1 document is now written as UTF-8, so the notice saying it is
    /// written back as Latin-1 goes with the next save that succeeds.
    /// </summary>
    internal void NoteConvertedToUtf8() => _convertedToUtf8 = true;

    /// <summary>
    /// Asks whether to save as UTF-8 a text Latin-1 cannot hold. Keeping on editing takes Enter and
    /// Escape, and is the answer when <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    internal static Task<bool> ConfirmSaveAsUtf8Async(
        IDialogService dialogService,
        Func<string, string> localize,
        CancellationToken cancellationToken)
        => dialogService.ShowConfirmAsync(
            localize("EditorEncodingConvertTitle"),
            localize("EditorEncodingConvertMessage"),
            "warning",
            localize("EditorEncodingConvertConfirm"),
            localize("EditorEncodingConvertKeep"),
            topmost: false,
            cancellationToken);

    /// <summary>
    /// Saves a revisioned snapshot of the current content.
    /// </summary>
    /// <param name="currentText">The current editor text to persist.</param>
    /// <returns>
    /// <see langword="true"/> only after persistence succeeds; otherwise <see langword="false"/>.
    /// The modified state is cleared only when no newer content revision exists.
    /// </returns>
    public async Task<bool> SaveAsync(string currentText)
    {
        string? currentFilePath = FilePath;
        if (string.IsNullOrEmpty(currentFilePath))
        {
            return false;
        }

        string filePath = currentFilePath;
        bool isRemote = IsRemote;
        if (!isRemote && !CanSave)
        {
            NoticeText = L("EditorSaveUnavailableNotice");
            return false;
        }

        // Captured with the other state, before the gate, so a load running concurrently cannot swap
        // the encoding under a save already in flight.
        RemoteTextDocument? loadedDocument = _localDocument;
        long saveRevision = Interlocked.Read(ref _contentRevision);
        await _saveGate.WaitAsync();
        try
        {
            bool persisted;
            if (!isRemote)
            {
                RemoteTextDocument target = loadedDocument is null
                    ? new RemoteTextDocument(currentText, LocalFallbackEncoding, ReadOnlyMemory<byte>.Empty)
                    : loadedDocument;
                if (_utf8Replacement is { } replacement && ReferenceEquals(replacement.From, target))
                {
                    target = replacement.To;
                }

                persisted = await WriteLocalAsync(filePath, currentText, target);
            }
            else
            {
                persisted = await PersistRemoteAsync(filePath, currentText);
            }

            if (persisted)
            {
                RestoreNoticeAfterSaveFailure();
                if (_convertedToUtf8
                    && string.Equals(NoticeText, L("EditorEncodingFallbackNotice"), StringComparison.Ordinal))
                {
                    NoticeText = string.Empty;
                }
            }

            if (persisted && saveRevision == Interlocked.Read(ref _contentRevision))
            {
                IsModified = false;
            }

            return persisted;
        }
        catch (Exception ex)
        {
            string title = L("EditorSaveErrorTitle");
            string message = string.Format(L("EditorSaveErrorMessage"), ex.Message);

            if (_dialogService is not null)
            {
                _dialogService.ShowError(title, message);

                // The dialog is the report; the log still says that it happened. The type only:
                // the message can quote a path or an account.
                Heimdall.Core.Logging.FileLogger.Warn($"EmbeddedEditor save failed: {ex.GetType().Name}");
            }
            else
            {
                ReportSaveFailure(ex.Message, ex.GetType().Name);
            }

            return false;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    // False when the user keeps editing rather than convert the file: nothing was written and
    // nothing failed. Every other encoding failure is an ordinary save failure.
    private async Task<bool> WriteLocalAsync(string filePath, string text, RemoteTextDocument target)
    {
        try
        {
            await RemoteTextFileCodec.WriteAsync(filePath, text, target);
            return true;
        }
        catch (EncoderFallbackException) when (target.DecodedWithFallback && _dialogService is not null)
        {
            if (!await ConfirmSaveAsUtf8Async(_dialogService, L, CancellationToken.None))
            {
                return false;
            }

            RemoteTextDocument converted = RemoteTextFileCodec.Utf8Document(text);
            await RemoteTextFileCodec.WriteAsync(filePath, text, converted);
            _utf8Replacement = (target, converted);
            if (ReferenceEquals(_localDocument, target))
            {
                _localDocument = converted;
            }

            NoteConvertedToUtf8();
            return true;
        }
    }

    /// <summary>
    /// Requests to close the editor, prompting for confirmation when unsaved changes exist.
    /// </summary>
    /// <remarks>
    /// The host veto is consulted FIRST, above the unsaved-changes prompt, and the order carries
    /// the whole point. <see cref="IsModified"/> stays true for the entire duration of a save - it
    /// is cleared only once the write has been persisted - so asking first would put a question to
    /// the user that a refusing host is then going to ignore, which is worse than saying nothing.
    /// </remarks>
    public async Task RequestClose()
    {
        if (CloseRefusedByHost?.Invoke() == true)
        {
            return;
        }

        if (IsModified)
        {
            if (_dialogService is null)
            {
                return;
            }

            bool confirmed = await _dialogService.ShowConfirmAsync(
                L("EditorUnsavedTitle"),
                L("EditorUnsavedMessage"),
                "warning");

            if (!confirmed)
            {
                return;
            }
        }

        if (CloseRequested is null)
        {
            // A close nobody hosts is a button that does nothing; say so in the log rather than
            // leave the user clicking.
            Heimdall.Core.Logging.FileLogger.Warn(
                "EmbeddedEditor close requested with no host attached; the editor stays open.");
            return;
        }

        CloseRequested.Invoke();
    }

    /// <summary>
    /// Updates the formatted cursor position shown in the status bar.
    /// </summary>
    /// <param name="line">The current caret line number.</param>
    /// <param name="column">The current caret column number.</param>
    public void UpdateCursorPosition(int line, int column)
    {
        CursorPositionText = _localizer?.Format("EditorCursorPosition", line.ToString(), column.ToString())
            ?? $"Ln {line}, Col {column}";
    }

    /// <summary>
    /// Marks the document as modified when the editor text changes.
    /// </summary>
    public void NotifyTextChanged()
    {
        Interlocked.Increment(ref _contentRevision);
        if (!IsModified)
        {
            IsModified = true;
        }
    }

    partial void OnIsModifiedChanged(bool value)
    {
        _ = value;
        Interlocked.Increment(ref _modifiedTransitions);
        UpdateDisplayTitle();
    }

    /// <summary>
    /// A counter that only ever increases, moved on every change of <see cref="IsModified"/>; the
    /// close guard folds it into its stamp so a consent cannot outlive the edit that followed it.
    /// </summary>
    public long ModifiedTransitions => Interlocked.Read(ref _modifiedTransitions);

    /// <summary>
    /// A counter that only ever increases, moved by every load and every edit of the text. A
    /// consent to discard the text is valid only for the revision the user was shown.
    /// </summary>
    public long ContentRevision => Interlocked.Read(ref _contentRevision);

    private void UpdateDisplayTitle()
    {
        string name = Path.GetFileName(FilePath) ?? (_localizer?["EditorUntitled"] ?? "Untitled");
        DisplayTitle = IsModified ? $"{name} *" : name;
    }

    private async Task<bool> PersistRemoteAsync(string filePath, string currentText)
    {
        Func<string, string, Task<bool>>? handlers = SaveRequested;
        if (handlers is null)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                "EmbeddedEditor remote save has no persistence handler.");
            return false;
        }

        foreach (Delegate handlerDelegate in handlers.GetInvocationList())
        {
            Func<string, string, Task<bool>> handler =
                (Func<string, string, Task<bool>>)handlerDelegate;
            if (!await handler(filePath, currentText))
            {
                return false;
            }
        }

        return true;
    }

    private string L(string key) => _localizer?[key] ?? key;
}
