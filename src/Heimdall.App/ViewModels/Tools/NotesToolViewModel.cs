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
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.ViewModels.Tools;

internal sealed partial class NotesToolViewModel : ObservableObject, IDisposable
{
    private readonly INotesStorageService _storage;
    private readonly LocalizationManager _localizer;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IDialogService? _dialogService;
    private readonly Stack<string> _backStack = new();
    private readonly Stack<string> _forwardStack = new();

    /// <summary>
    /// Serializes every write of the open note (autosave, explicit save, pre-switch save) with
    /// the operations that change which file the open note is (delete, rename, move), so an
    /// autosave can never recreate a file that is being deleted or moved.
    /// </summary>
    private readonly SemaphoreSlim _noteMutationGate = new(1, 1);

    /// <summary>How many times one save call writes again because edits landed during the write.</summary>
    private const int MaxSavePasses = 3;

    private const string DefaultFailureTemplateKey = "ToolNotesStatusError";

    /// <summary>
    /// Bumped whenever the open document changes (its text or which note it is), so a save can
    /// tell that edits arrived while it was writing.
    /// </summary>
    private long _documentRevision;

    /// <summary>
    /// The note whose file a delete, rename or move is changing right now, set and cleared under
    /// the gate. The synchronous save (close paths) cannot take the gate, so it reads this instead:
    /// writing the old path then would recreate a deleted note or leave a stale copy.
    /// </summary>
    private volatile InFlightMutation? _mutationInFlight;

    private sealed record InFlightMutation(string Path, bool IsDelete);

    /// <summary>What the file of the open note held when it was last read or written here.</summary>
    private string? _diskContent;

    /// <summary>The text of the asynchronous save in flight, which may already be on disk.</summary>
    private string? _pendingWrite;

    /// <summary>The second note the conflict notice names, or null when no notice shows.</summary>
    private string? _conflictCopyPath;

    /// <summary>The note the conflict notice says was changed elsewhere.</summary>
    private string? _conflictOriginalPath;
    private IReadOnlyList<NoteListItem> _allNotes = Array.Empty<NoteListItem>();
    private CancellationTokenSource? _refreshCts;
    private ToolContext? _context;
    private bool _disposed;
    private bool _initialized;
    private bool _suppressCriteriaReload = false;
    private bool _suppressTagReload;
    private bool _syncingTagFilter;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private NoteSortOrder _sortOrder = NoteSortOrder.DateDescending;
    [ObservableProperty] private string? _selectedTag;
    [ObservableProperty] private NoteTreeNode? _selectedNote;
    [ObservableProperty] private string? _currentNotePath;
    [ObservableProperty] private string _currentMarkdown = string.Empty;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _statusIsError;
    [ObservableProperty] private bool _canGoBack;
    [ObservableProperty] private bool _canGoForward;
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private bool _hasTagFilters;
    [ObservableProperty] private NoteTagFilterChip? _selectedTagFilter;
    [ObservableProperty] private string _selectedNoteTitle = string.Empty;
    [ObservableProperty] private string _selectedNotePathDisplay = string.Empty;
    [ObservableProperty] private string _listFooterText = string.Empty;
    [ObservableProperty] private string _conflictNotice = string.Empty;
    [ObservableProperty] private string _imageNotice = string.Empty;


    /// <summary>
    /// Set by the view. A tab on screen follows what another tab saves; a tab off screen reads
    /// the file when it comes back.
    /// </summary>
    internal bool IsOnScreen { get; set; }

    public ObservableCollection<string> AvailableTags { get; } = [];
    public ObservableCollection<NoteTagFilterChip> TagFilters { get; } = [];
    public ObservableCollection<NoteTreeNode> Notes { get; } = [];

    /// <summary>
    /// Raised with the path of the second note just before it becomes the open note: the editor
    /// already holds its text and must not be reloaded.
    /// </summary>
    public event EventHandler<string>? ConflictCopyAdopted;

    public event EventHandler<string>? CopyConfluenceRequested;
    public event EventHandler<string>? ExportConfluenceRequested;
    public event EventHandler<string>? ExportHtmlRequested;

    public NotesToolViewModel(
        INotesStorageService storage,
        LocalizationManager localizer,
        IUiDispatcher uiDispatcher,
        IDialogService? dialogService = null)
    {
        _dialogService = dialogService;
        _storage = storage;
        _localizer = localizer;
        _uiDispatcher = uiDispatcher;
        SelectedNoteTitle = L("ToolNotesNoSelection");
        SelectedNotePathDisplay = storage.NotesRootPath;
        ListFooterText = FormatNoteCount(0);
        StatusMessage = L("ToolNotesStatusReady");
        _storage.NoteSaved += OnNoteSaved;
    }

    public string NotesRootPath => _storage.NotesRootPath;

    public IReadOnlyList<NoteListItem> AllNotes => _allNotes;

    public void SetContext(ToolContext? context)
    {
        _context = context;
    }

    public Task InitializeAsync()
    {
        ThrowIfDisposed();
        _storage.EnsureInitialized();
        _initialized = true;
        SetStatus(L("ToolNotesStatusReady"));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Writes the open note without awaiting and without any dialog: the silent teardown paths,
    /// a workspace lock among them, run it and must not be held by one.
    /// </summary>
    public bool TrySaveSynchronously() => TrySaveSynchronously(out _);

    /// <param name="keptAsCopy">
    /// True when the edits went to a second note, which an interactive caller says with
    /// <see cref="WarnAboutConflictCopy"/>.
    /// </param>
    public bool TrySaveSynchronously(out bool keptAsCopy)
    {
        ThrowIfDisposed();
        keptAsCopy = false;

        if (!IsDirty || CurrentNotePath is null)
        {
            return true;
        }

        try
        {
            string path = CurrentNotePath;

            if (_mutationInFlight is { } mutation
                && string.Equals(mutation.Path, path, StringComparison.Ordinal))
            {
                if (mutation.IsDelete)
                {
                    // The note is on its way out: there is nothing to keep, and writing it
                    // would bring the deleted file back.
                    IsDirty = false;
                    return true;
                }

                // The file is being moved: refused, so the caller asks about discarding instead
                // of writing a stale copy at the old path.
                return false;
            }

            string content = CurrentMarkdown;
            long revision = Interlocked.Read(ref _documentRevision);

            // A save that could not take the write lock wrote nothing: the note stays
            // dirty and the close is refused, rather than closing over the lost edits.
            if (!_storage.SaveNote(path, content, BuildWriteGuard(), out string writtenPath))
            {
                return false;
            }

            bool unchanged = string.Equals(CurrentNotePath, path, StringComparison.Ordinal)
                && Interlocked.Read(ref _documentRevision) == revision;

            if (!string.Equals(writtenPath, path, StringComparison.Ordinal))
            {
                AdoptConflictCopy(path, writtenPath, content);
                keptAsCopy = true;
            }
            else if (string.Equals(CurrentNotePath, path, StringComparison.Ordinal))
            {
                _diskContent = content;
            }

            // Only what was written is marked clean: a document that moved on meanwhile stays
            // dirty and the close is refused.
            if (!unchanged)
            {
                return !IsDirty;
            }

            IsDirty = false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Says in a dialog that the edits went to a second note, for a close the user asked for: the
    /// notice on the tab goes with the tab.
    /// </summary>
    public void WarnAboutConflictCopy() =>
        _dialogService?.ShowWarning(L("ToolNotesConflictTitle"), ConflictNotice);

    /// <summary>
    /// Takes the markdown the editor reports for the open note. A note that is not dirty and
    /// whose reported markdown is exactly what was loaded has nothing to save, so it stays clean:
    /// the editor reports a change when it only opened the note (a trailing paragraph it adds),
    /// and saving that would rewrite a file nobody edited.
    /// </summary>
    /// <returns>True when the note now has unsaved edits; false when it stays as loaded.</returns>
    public bool TryApplyEditorMarkdown(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        if (!IsDirty && string.Equals(markdown, CurrentMarkdown, StringComparison.Ordinal))
        {
            return false;
        }

        CurrentMarkdown = markdown;
        IsDirty = true;
        return true;
    }

    public bool IsUnderNotesRoot(string filePath) => _storage.IsUnderNotesRoot(filePath);

    public string GetRelativePath(string filePath) => _storage.GetRelativePath(filePath);

    public void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    /// <summary>
    /// Shows a storage failure as its cause in the user's language, never as the exception text,
    /// which can name the notes root under the user profile. A cancellation is not a failure.
    /// </summary>
    internal void ReportFailure(Exception ex, string templateKey = DefaultFailureTemplateKey)
    {
        ArgumentNullException.ThrowIfNull(ex);

        if (FileFailureText.IsCancellation(ex))
        {
            return;
        }

        SetStatus(string.Format(L(templateKey), FileFailureText.Describe(ex, _localizer, argumentMeansInvalidName: true)),
            isError: true);
    }

    /// <param name="openEvenIfFilteredOut">
    /// True when <paramref name="preferredPath"/> names a note the user just asked for, which is
    /// opened even though the search text or the tag filter keeps it out of the list.
    /// </param>
    public async Task ReloadAsync(
        string? preferredPath = null,
        bool allowFallbackSelection = true,
        bool preserveCurrentNoteWhenFilteredOut = false,
        bool openEvenIfFilteredOut = false)
    {
        ThrowIfDisposed();

        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();

        try
        {
            IsBusy = true;
            var notes = await _storage
                .ListNotesAsync(SearchText, SortOrder, _refreshCts.Token)
                .ConfigureAwait(true);

            if (_refreshCts.IsCancellationRequested)
            {
                return;
            }

            _allNotes = notes;
            await RunOnUiAsync(RebuildAvailableTags);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshVisibleNotesAsync(
            preferredPath,
            allowFallbackSelection,
            preserveCurrentNoteWhenFilteredOut,
            openEvenIfFilteredOut).ConfigureAwait(true);
    }

    public async Task CreateFolderAsync(string folderName, string? parentFolder)
    {
        ThrowIfDisposed();
        _storage.CreateFolder(folderName, parentFolder);
        await ReloadAsync(CurrentNotePath, preserveCurrentNoteWhenFilteredOut: true).ConfigureAwait(true);
    }

    /// <summary>
    /// True when <paramref name="path"/> identifies the currently open note.
    /// </summary>
    public bool IsCurrentNote(string? path) =>
        !string.IsNullOrEmpty(path)
        && string.Equals(CurrentNotePath, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Moves a note into <paramref name="targetFolder"/>. When it is the open note, its unsaved
    /// edits are written first, so the move carries them.
    /// </summary>
    /// <returns>The new path, or null when the edits could not be saved and the user kept the note
    /// open: nothing is moved then.</returns>
    public async Task<string?> MoveNoteToFolderAsync(string filePath, string targetFolder)
    {
        ThrowIfDisposed();
        bool movesCurrentNote = string.Equals(CurrentNotePath, filePath, StringComparison.OrdinalIgnoreCase);
        bool adoptsMovedNote = false;
        string newPath;

        // The gate is held for the file operation only: the reload below opens a note, which
        // saves under the gate itself.
        if (movesCurrentNote)
        {
            await _noteMutationGate.WaitAsync().ConfigureAwait(true);
        }

        try
        {
            if (movesCurrentNote && !await TrySaveOrConfirmDiscardAsync(gateHeld: true).ConfigureAwait(true))
            {
                return null;
            }

            // The save may have sent the edits to a second note: the tab holds that one then.
            adoptsMovedNote = movesCurrentNote
                && string.Equals(CurrentNotePath, filePath, StringComparison.OrdinalIgnoreCase);

            if (adoptsMovedNote)
            {
                _mutationInFlight = new InFlightMutation(filePath, IsDelete: false);
            }

            try
            {
                newPath = await _storage.MoveNoteToFolderAsync(filePath, targetFolder).ConfigureAwait(true);
            }
            finally
            {
                _mutationInFlight = null;
            }

            RenameInConflictNotice(filePath, newPath);

            if (adoptsMovedNote)
            {
                CurrentNotePath = newPath;
                long revision = Interlocked.Read(ref _documentRevision);
                RewriteHistoryPath(filePath, newPath);
                _diskContent = null;

                // What the editor shows is what the file holds now: after a declined save and a
                // discard the screen would otherwise keep the discarded text as if it were clean.
                // Edits typed during the move are newer than the file and are kept, dirty.
                string content = await _storage.LoadNoteAsync(newPath).ConfigureAwait(true);
                _diskContent = content;
                if (Interlocked.Read(ref _documentRevision) == revision)
                {
                    CurrentMarkdown = content;
                    IsDirty = false;

                    // Under a filter the reload below selects nothing, so it tells the view nothing.
                    OnPropertyChanged(nameof(SelectedNote));
                }
            }
        }
        finally
        {
            if (movesCurrentNote)
            {
                _noteMutationGate.Release();
            }
        }

        await ReloadAsync(
                adoptsMovedNote ? newPath : CurrentNotePath,
                preserveCurrentNoteWhenFilteredOut: true,
                openEvenIfFilteredOut: adoptsMovedNote)
            .ConfigureAwait(true);
        return newPath;
    }

    /// <summary>
    /// Points the back and forward history at <paramref name="newPath"/> wherever it holds
    /// <paramref name="oldPath"/>, after the note was moved or renamed: otherwise going back would
    /// open a blank note at the old path and the next autosave would recreate it.
    /// </summary>
    private void RewriteHistoryPath(string oldPath, string newPath)
    {
        RewriteStack(_backStack, oldPath, newPath);
        RewriteStack(_forwardStack, oldPath, newPath);
        UpdateNavigationState();
    }

    private void RemoveHistoryPath(string path)
    {
        RemoveFromStack(_backStack, path);
        RemoveFromStack(_forwardStack, path);
        UpdateNavigationState();
    }

    private static void RemoveFromStack(Stack<string> stack, string path)
    {
        string[] entries = stack.Reverse().Where(entry =>
            !string.Equals(entry, path, StringComparison.OrdinalIgnoreCase)).ToArray();
        stack.Clear();
        foreach (string entry in entries)
        {
            stack.Push(entry);
        }
    }

    /// <summary>Pops the next history entry whose file is still there, dropping the others.</summary>
    private bool TryPopExistingNote(Stack<string> stack, out string target)
    {
        while (stack.TryPop(out string? entry))
        {
            if (_storage.NoteExists(entry))
            {
                target = entry;
                return true;
            }
        }

        target = string.Empty;
        return false;
    }

    private static void RewriteStack(Stack<string> stack, string oldPath, string newPath)
    {
        // Stack enumeration runs from the top, so pushing the reversed copy restores the order.
        string[] entries = stack.Reverse().Select(entry =>
            string.Equals(entry, oldPath, StringComparison.OrdinalIgnoreCase) ? newPath : entry).ToArray();
        stack.Clear();
        foreach (string entry in entries)
        {
            stack.Push(entry);
        }
    }

    public async Task OpenLinkedNoteAsync(string noteReference)
    {
        ThrowIfDisposed();

        // The current note is written first: a link followed from an unsaved note must neither
        // create the target nor move the history when that write fails.
        if (!await TrySaveOrConfirmDiscardAsync().ConfigureAwait(true))
        {
            return;
        }

        var notePath = await _storage.ResolveOrCreateNoteAsync(noteReference).ConfigureAwait(true);
        if (string.Equals(CurrentNotePath, notePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (CurrentNotePath is not null)
        {
            _backStack.Push(CurrentNotePath);
            _forwardStack.Clear();
            UpdateNavigationState();
        }

        await ReloadAsync(notePath, openEvenIfFilteredOut: true).ConfigureAwait(true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _storage.NoteSaved -= OnNoteSaved;
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        GC.SuppressFinalize(this);
    }

    [RelayCommand]
    private async Task NewNoteFromTemplateAsync(string templateKind)
    {
        ThrowIfDisposed();

        if (!Enum.TryParse<NoteTemplateKind>(templateKind, ignoreCase: true, out var kind))
        {
            return;
        }

        try
        {
            IsBusy = true;
            if (!await TrySaveOrConfirmDiscardAsync().ConfigureAwait(true))
            {
                return;
            }

            var notePath = await _storage.CreateNoteAsync(kind, _context, _localizer).ConfigureAwait(true);
            await ReloadAsync(notePath, openEvenIfFilteredOut: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task OpenNoteAsync(string path) => OpenNoteCoreAsync(path, pushCurrentToBackStack: true);

    [RelayCommand]
    private async Task SaveAsync() => await TrySaveCurrentNoteAsync().ConfigureAwait(true);

    /// <summary>
    /// Asks a WebView-hosted editor to send its debounced content synchronously via flush before
    /// switching or saving.
    /// </summary>
    internal Func<Task>? PendingEditorFlush { get; set; }

    /// <summary>
    /// Writes the open note when it has unsaved edits.
    /// </summary>
    /// <returns>
    /// True when there was nothing to save or the note was written. False when the write failed:
    /// the note is still dirty then, the status line says why, and a caller about to replace the
    /// editor content must stop, or the edits are lost.
    /// </returns>
    private async Task<bool> TrySaveOrConfirmDiscardAsync(bool gateHeld = false)
    {
        await FlushPendingEditorAsync().ConfigureAwait(true);

        if (await TrySaveCurrentNoteAsync(gateHeld).ConfigureAwait(true))
        {
            return true;
        }

        // No dead end: a note that cannot be written would otherwise hold the user in it for
        // good. They may give the edits up, or keep the note open and dirty.
        return ConfirmDiscardUnsavedChanges();
    }

    private async Task FlushPendingEditorAsync()
    {
        if (PendingEditorFlush is not { } flush)
        {
            return;
        }

        try
        {
            await flush().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Pending editor flush failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Asks whether the unsaved edits of the open note may be given up after a save failed.
    /// True means they were discarded and the caller may carry on; false keeps the note open and
    /// dirty. Without a dialog service nothing can be asked, so the answer is no.
    /// </summary>
    /// <remarks>
    /// Synchronous because the tab and application close paths are: the shell's confirm dialog
    /// is modal and returns an already completed task, so reading its result cannot block.
    /// </remarks>
    public bool ConfirmDiscardUnsavedChanges()
    {
        if (_dialogService is null || !IsDirty)
        {
            return false;
        }

        bool discard = _dialogService.ShowConfirmAsync(
                L("ToolNotesDiscardTitle"),
                string.Format(L("ToolNotesDiscardBody"), SelectedNoteTitle),
                "warning",
                L("ToolNotesDiscardConfirm"),
                L("ToolNotesDiscardKeep"))
            .GetAwaiter()
            .GetResult();
        if (discard)
        {
            IsDirty = false;
        }

        return discard;
    }

    /// <summary>
    /// Writes the open note until it is clean. Edits that land while a write is in flight are
    /// written by the next pass (at most <see cref="MaxSavePasses"/>); the note is marked clean
    /// only when the document is exactly what was written.
    /// </summary>
    /// <param name="gateHeld">True when the caller already holds the mutation gate.</param>
    private async Task<bool> TrySaveCurrentNoteAsync(bool gateHeld = false)
    {
        ThrowIfDisposed();

        if (!IsDirty || CurrentNotePath is null)
        {
            return true;
        }

        if (!gateHeld)
        {
            await _noteMutationGate.WaitAsync().ConfigureAwait(true);
        }

        try
        {
            return await SaveUnderGateAsync().ConfigureAwait(true);
        }
        finally
        {
            if (!gateHeld)
            {
                _noteMutationGate.Release();
            }
        }
    }

    private async Task<bool> SaveUnderGateAsync()
    {
        for (int pass = 0; pass < MaxSavePasses; pass++)
        {
            if (!IsDirty || CurrentNotePath is null)
            {
                return true;
            }

            string path = CurrentNotePath;
            string content = CurrentMarkdown;
            long revision = Interlocked.Read(ref _documentRevision);
            NoteWriteGuard guard = BuildWriteGuard();
            string writtenPath;

            try
            {
                IsBusy = true;
                SetStatus(L("ToolNotesStatusSaving"));
                _pendingWrite = content;
                writtenPath = await _storage.SaveNoteAsync(path, content, guard).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ReportFailure(ex, "ToolNotesStatusSaveFailed");
                return false;
            }
            finally
            {
                _pendingWrite = null;
                IsBusy = false;
            }

            bool conflict = !string.Equals(writtenPath, path, StringComparison.Ordinal);
            bool unchanged = Interlocked.Read(ref _documentRevision) == revision;
            if (conflict)
            {
                AdoptConflictCopy(path, writtenPath, content);
            }

            if (!string.Equals(CurrentNotePath, writtenPath, StringComparison.Ordinal))
            {
                // Another note is open now: what was written belongs to the old one, and the
                // dirty flag is the new note's.
                return true;
            }

            // A synchronous save that ran meanwhile knows better what the file holds.
            if (!conflict && string.Equals(_diskContent, guard.ExpectedContent, StringComparison.Ordinal))
            {
                _diskContent = content;
            }

            if (unchanged)
            {
                IsDirty = false;
                SetStatus(string.Format(L("ToolNotesStatusSaved"), DateTime.Now.ToString("HH:mm:ss")));
            }

            if (conflict)
            {
                // The second note joins the list; the open note is left as it is.
                await ReloadAsync(preserveCurrentNoteWhenFilteredOut: true).ConfigureAwait(true);
            }

            if (unchanged)
            {
                return true;
            }

            // Edits landed during the write: they are not on disk, so the note stays dirty and
            // the next pass writes them.
        }

        if (!IsDirty || CurrentNotePath is null)
        {
            return true;
        }

        SetStatus(L("ToolNotesStatusModified"));
        return false;
    }

    private NoteWriteGuard BuildWriteGuard() =>
        new(_diskContent, L("ToolNotesConflictSuffix"), _pendingWrite);

    /// <summary>
    /// The file of the open note held someone else's text, so the edits went to a second note:
    /// the tab now holds that one, and says so until the notice is dismissed.
    /// </summary>
    private void AdoptConflictCopy(string originalPath, string copyPath, string content)
    {
        ShowConflictNotice(originalPath, copyPath);

        if (!string.Equals(CurrentNotePath, originalPath, StringComparison.Ordinal))
        {
            return;
        }

        _diskContent = content;
        ConflictCopyAdopted?.Invoke(this, copyPath);
        CurrentNotePath = copyPath;
        UpdateSelectionMetadata();
    }

    private void ShowConflictNotice(string originalPath, string copyPath)
    {
        _conflictOriginalPath = originalPath;
        _conflictCopyPath = copyPath;
        ConflictNotice = string.Format(
            L("ToolNotesConflictNotice"),
            _storage.GetRelativePath(copyPath),
            _storage.GetRelativePath(originalPath));
    }

    /// <summary>Keeps the notice naming both notes after one of them was renamed or moved.</summary>
    private void RenameInConflictNotice(string oldPath, string newPath)
    {
        if (_conflictOriginalPath is not { } original || _conflictCopyPath is not { } copy)
        {
            return;
        }

        if (string.Equals(copy, oldPath, StringComparison.OrdinalIgnoreCase))
        {
            ShowConflictNotice(original, newPath);
        }
        else if (string.Equals(original, oldPath, StringComparison.OrdinalIgnoreCase))
        {
            ShowConflictNotice(newPath, copy);
        }
    }

    [RelayCommand]
    private void DismissConflictNotice()
    {
        _conflictOriginalPath = null;
        _conflictCopyPath = null;
        ConflictNotice = string.Empty;
    }

    [RelayCommand]
    private void DismissImageNotice() => ImageNotice = string.Empty;

    private void OnNoteSaved(object? sender, string path)
    {
        // Raised on the thread that wrote, which is not always the UI one. This tab's own save
        // ends here too: it is still dirty then, or already holds what the file holds.
        _ = _uiDispatcher.InvokeAsync(async () =>
        {
            if (!_disposed && IsOnScreen && IsCurrentNote(path))
            {
                await ReloadIfChangedOnDiskAsync().ConfigureAwait(true);
            }
        });
    }

    /// <summary>
    /// Shows what the file of a clean open note holds now, for a tab coming back on screen or
    /// told that the note was saved: the same note may have been edited in another tab.
    /// </summary>
    internal async Task ReloadIfChangedOnDiskAsync()
    {
        if (_disposed || IsDirty || CurrentNotePath is null)
        {
            return;
        }

        await _noteMutationGate.WaitAsync().ConfigureAwait(true);
        try
        {
            // Text typed and not reported by the editor yet is an edit too: the reload below
            // must not replace it.
            await FlushPendingEditorAsync().ConfigureAwait(true);

            // Read after the wait: another note may have been opened meanwhile.
            if (_disposed || IsDirty || CurrentNotePath is not { } path)
            {
                return;
            }

            long revision = Interlocked.Read(ref _documentRevision);
            string content = await _storage.LoadNoteAsync(path).ConfigureAwait(true);

            // An empty answer is also what a removed file gives: the tab keeps its text then.
            if (_disposed
                || IsDirty
                || Interlocked.Read(ref _documentRevision) != revision
                || content.Length == 0
                || string.Equals(content, _diskContent, StringComparison.Ordinal))
            {
                return;
            }

            _diskContent = content;
            CurrentMarkdown = content;
            IsDirty = false;

            // The view re-reads the open note when told its selection changed.
            OnPropertyChanged(nameof(SelectedNote));
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            _noteMutationGate.Release();
        }
    }

    [RelayCommand]
    private async Task DeleteCurrentNoteAsync()
    {
        ThrowIfDisposed();

        if (CurrentNotePath is null)
        {
            return;
        }

        try
        {
            IsBusy = true;
            string deletedPath;
            await _noteMutationGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (CurrentNotePath is null)
                {
                    return;
                }

                deletedPath = CurrentNotePath;

                // A note on its way out has nothing left to save: clean before the delete, so no
                // autosave queued behind the gate writes the file back, and the in-flight marker
                // makes the synchronous save of the close paths treat it as clean too (it cannot
                // take the gate, and edits typed during the delete set the flag again).
                bool wasDirty = IsDirty;
                IsDirty = false;
                _mutationInFlight = new InFlightMutation(deletedPath, IsDelete: true);
                try
                {
                    await _storage.DeleteNoteAsync(deletedPath).ConfigureAwait(true);
                }
                catch
                {
                    if (wasDirty && string.Equals(CurrentNotePath, deletedPath, StringComparison.Ordinal))
                    {
                        IsDirty = true;
                    }

                    throw;
                }
                finally
                {
                    _mutationInFlight = null;
                }

                if (string.Equals(_conflictCopyPath, deletedPath, StringComparison.OrdinalIgnoreCase))
                {
                    DismissConflictNotice();
                }

                // Going back to it would open an empty note whose first edit recreates the file.
                RemoveHistoryPath(deletedPath);

                // Edits typed during the delete would otherwise recreate the file.
                CurrentNotePath = null;
                IsDirty = false;
            }
            finally
            {
                _noteMutationGate.Release();
            }

            await ReloadAsync().ConfigureAwait(true);
            SetStatus(string.Format(L("ToolNotesStatusDeleted"), Path.GetFileNameWithoutExtension(deletedPath)));
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RenameCurrentNoteAsync(string newName)
    {
        ThrowIfDisposed();

        if (CurrentNotePath is null || string.IsNullOrWhiteSpace(newName))
        {
            return;
        }

        try
        {
            IsBusy = true;
            string newPath;
            await _noteMutationGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (!await TrySaveOrConfirmDiscardAsync(gateHeld: true).ConfigureAwait(true)
                    || CurrentNotePath is null)
                {
                    return;
                }

                var oldPath = CurrentNotePath;
                _mutationInFlight = new InFlightMutation(oldPath, IsDelete: false);
                try
                {
                    newPath = await _storage.RenameNoteAsync(oldPath, newName).ConfigureAwait(true);
                }
                finally
                {
                    _mutationInFlight = null;
                }

                CurrentNotePath = newPath;
                long revision = Interlocked.Read(ref _documentRevision);
                RewriteHistoryPath(oldPath, newPath);
                RenameInConflictNotice(oldPath, newPath);

                // Unknown until the file is read back just below.
                _diskContent = null;

                // The rename rewrote the heading on disk: the open document takes that text now,
                // because the reload below sees an already open path and would keep the old
                // heading, which the next autosave would write back. Edits typed during the
                // rename are newer than the file and are kept, dirty.
                string content = await _storage.LoadNoteAsync(newPath).ConfigureAwait(true);
                _diskContent = content;
                if (Interlocked.Read(ref _documentRevision) == revision)
                {
                    CurrentMarkdown = content;
                    IsDirty = false;

                    // Under a filter the reload below selects nothing, so it tells the view nothing.
                    OnPropertyChanged(nameof(SelectedNote));
                }
            }
            finally
            {
                _noteMutationGate.Release();
            }

            await ReloadAsync(newPath, openEvenIfFilteredOut: true).ConfigureAwait(true);
            SetStatus(string.Format(L("ToolNotesStatusRenamed"), _storage.GetRelativePath(newPath)));
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DuplicateCurrentNoteAsync()
    {
        ThrowIfDisposed();

        if (CurrentNotePath is null)
        {
            return;
        }

        try
        {
            IsBusy = true;
            if (!await TrySaveOrConfirmDiscardAsync().ConfigureAwait(true))
            {
                return;
            }

            var copyPath = await _storage
                .DuplicateNoteAsync(CurrentNotePath, L("ToolNotesDuplicateSuffix"))
                .ConfigureAwait(true);
            await ReloadAsync(copyPath, openEvenIfFilteredOut: true).ConfigureAwait(true);
            SetStatus(string.Format(L("ToolNotesStatusDuplicated"), _storage.GetRelativePath(copyPath)));
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CopyConfluenceAsync()
    {
        ThrowIfDisposed();

        if (!TryBuildConfluencePayload(out var payload))
        {
            return;
        }

        await RunBusyAsync(() =>
        {
            CopyConfluenceRequested?.Invoke(this, payload);
            return Task.CompletedTask;
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ExportConfluenceAsync()
    {
        ThrowIfDisposed();

        if (!TryBuildConfluencePayload(out var payload))
        {
            return;
        }

        await RunBusyAsync(() =>
        {
            ExportConfluenceRequested?.Invoke(this, payload);
            return Task.CompletedTask;
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ExportHtmlAsync()
    {
        ThrowIfDisposed();

        if (!TryBuildHtmlPayload(out var payload))
        {
            return;
        }

        await RunBusyAsync(() =>
        {
            ExportHtmlRequested?.Invoke(this, payload);
            return Task.CompletedTask;
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private void SelectTag(string? tag)
    {
        SelectedTag = string.IsNullOrWhiteSpace(tag) ? null : tag;
    }

    [RelayCommand]
    private async Task GoBack()
    {
        ThrowIfDisposed();

        if (_backStack.Count == 0)
        {
            return;
        }

        if (!await TrySaveOrConfirmDiscardAsync().ConfigureAwait(true))
        {
            return;
        }

        if (!TryPopExistingNote(_backStack, out string target))
        {
            UpdateNavigationState();
            return;
        }

        if (CurrentNotePath is not null)
        {
            _forwardStack.Push(CurrentNotePath);
        }

        UpdateNavigationState();
        await OpenNoteCoreAsync(target, pushCurrentToBackStack: false).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task GoForward()
    {
        ThrowIfDisposed();

        if (_forwardStack.Count == 0)
        {
            return;
        }

        if (!await TrySaveOrConfirmDiscardAsync().ConfigureAwait(true))
        {
            return;
        }

        if (!TryPopExistingNote(_forwardStack, out string target))
        {
            UpdateNavigationState();
            return;
        }

        if (CurrentNotePath is not null)
        {
            _backStack.Push(CurrentNotePath);
        }

        UpdateNavigationState();
        await OpenNoteCoreAsync(target, pushCurrentToBackStack: false).ConfigureAwait(true);
    }

    partial void OnCurrentMarkdownChanged(string value) => Interlocked.Increment(ref _documentRevision);

    partial void OnCurrentNotePathChanged(string? value) => Interlocked.Increment(ref _documentRevision);

    partial void OnSearchTextChanged(string value)
    {
        if (_initialized && !_suppressCriteriaReload)
        {
            _ = ReloadAsync(CurrentNotePath, allowFallbackSelection: false, preserveCurrentNoteWhenFilteredOut: true);
        }
    }

    partial void OnSortOrderChanged(NoteSortOrder value)
    {
        if (_initialized && !_suppressCriteriaReload)
        {
            _ = ReloadAsync(CurrentNotePath, allowFallbackSelection: false, preserveCurrentNoteWhenFilteredOut: true);
        }
    }

    /// <summary>
    /// The chip list's own selection, written by the list when the user picks a chip. A null is
    /// not "nothing": a single-select list reports it when the chosen chip is toggled off, and
    /// the only filter a chip can clear is the one it set, so it reads as the "all" chip.
    /// </summary>
    partial void OnSelectedTagFilterChanged(NoteTagFilterChip? value)
    {
        if (_syncingTagFilter)
        {
            return;
        }

        SelectTag(value?.Value);
        SyncSelectedTagFilter();
    }

    partial void OnSelectedTagChanged(string? value)
    {
        RebuildTagFilters();

        if (_initialized && !_suppressTagReload)
        {
            _ = RefreshVisibleNotesAsync(
                CurrentNotePath,
                allowFallbackSelection: false,
                preserveCurrentNoteWhenFilteredOut: true);
        }
    }

    private async Task RefreshVisibleNotesAsync(
        string? preferredPath = null,
        bool allowFallbackSelection = true,
        bool preserveCurrentNoteWhenFilteredOut = false,
        bool openEvenIfFilteredOut = false)
    {
        ThrowIfDisposed();

        var visibleNotes = GetVisibleNotes();
        var tree = NoteTreeNode.BuildTree(visibleNotes, _storage.NotesRootPath);
        await RunOnUiAsync(() =>
        {
            ReplaceCollection(Notes, tree);
            ListFooterText = FormatNoteCount(visibleNotes.Count);
            SelectedNote = FindNodeByPath(Notes, preferredPath ?? CurrentNotePath);
        });

        var targetPath = preferredPath ?? CurrentNotePath;
        var target = visibleNotes.FirstOrDefault(n =>
            string.Equals(n.FilePath, targetPath, StringComparison.OrdinalIgnoreCase));

        if (target is not null)
        {
            await OpenNoteCoreAsync(target.FilePath, pushCurrentToBackStack: false).ConfigureAwait(true);
        }
        else if (openEvenIfFilteredOut && preferredPath is not null)
        {
            await OpenNoteCoreAsync(preferredPath, pushCurrentToBackStack: false).ConfigureAwait(true);
        }
        else if (!preserveCurrentNoteWhenFilteredOut || CurrentNotePath is null)
        {
            await ClearCurrentNoteAsync().ConfigureAwait(true);
        }
    }

    private IReadOnlyList<NoteListItem> GetVisibleNotes()
    {
        if (string.IsNullOrWhiteSpace(SelectedTag))
        {
            return _allNotes;
        }

        return _allNotes
            .Where(note => note.Tags.Any(tag => string.Equals(tag, SelectedTag, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void RebuildAvailableTags()
    {
        var availableTags = _allNotes
            .SelectMany(note => note.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (SelectedTag is not null
            && !availableTags.Contains(SelectedTag, StringComparer.OrdinalIgnoreCase))
        {
            _suppressTagReload = true;
            try
            {
                SelectedTag = null;
            }
            finally
            {
                _suppressTagReload = false;
            }
        }

        ReplaceCollection(AvailableTags, availableTags);
        RebuildTagFilters();
    }

    private void RebuildTagFilters()
    {
        // Emptying the collection makes the bound list report a null selection, and refilling it
        // a pick of its own; neither is the user choosing a chip, and read as one the first would
        // clear the filter that this rebuild is only redrawing.
        bool wasSyncing = _syncingTagFilter;
        _syncingTagFilter = true;
        try
        {
            HasTagFilters = AvailableTags.Count > 0;
            if (!HasTagFilters)
            {
                TagFilters.Clear();
                SelectedTagFilter = null;
                return;
            }

            var tagFilters = new List<NoteTagFilterChip>
            {
                new(null, L("ToolNotesAllTags"), string.IsNullOrWhiteSpace(SelectedTag))
            };

            tagFilters.AddRange(AvailableTags.Select(tag =>
                new NoteTagFilterChip(
                    tag,
                    tag,
                    string.Equals(tag, SelectedTag, StringComparison.OrdinalIgnoreCase))));

            ReplaceCollection(TagFilters, tagFilters);
            SelectedTagFilter = TagFilters.FirstOrDefault(chip => chip.IsSelected);
        }
        finally
        {
            _syncingTagFilter = wasSyncing;
        }
    }

    /// <summary>Points the chip list's selection back at the chip the active filter names.</summary>
    private void SyncSelectedTagFilter()
    {
        bool wasSyncing = _syncingTagFilter;
        _syncingTagFilter = true;
        try
        {
            SelectedTagFilter = TagFilters.FirstOrDefault(chip => chip.IsSelected);
        }
        finally
        {
            _syncingTagFilter = wasSyncing;
        }
    }

    private async Task OpenNoteCoreAsync(string filePath, bool pushCurrentToBackStack)
    {
        ThrowIfDisposed();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            await ClearCurrentNoteAsync().ConfigureAwait(true);
            return;
        }

        if (string.Equals(CurrentNotePath, filePath, StringComparison.OrdinalIgnoreCase))
        {
            SelectedNote = FindNodeByPath(Notes, filePath);
            UpdateSelectionMetadata();
            return;
        }

        if (!await TrySaveOrConfirmDiscardAsync().ConfigureAwait(true))
        {
            // The tree already moved to the note that was clicked; the open note is still this
            // one, so the selection goes back to it. Raised by hand because the value did not
            // change, and the view only re-reads the selection when told.
            SelectedNote = FindNodeByPath(Notes, CurrentNotePath);
            OnPropertyChanged(nameof(SelectedNote));
            return;
        }

        try
        {
            IsBusy = true;

            if (pushCurrentToBackStack && CurrentNotePath is not null)
            {
                _backStack.Push(CurrentNotePath);
                _forwardStack.Clear();
                UpdateNavigationState();
            }

            var content = await _storage.LoadNoteAsync(filePath).ConfigureAwait(true);
            ImageNotice = string.Empty;
            CurrentMarkdown = content;
            IsDirty = false;
            SelectedNote = FindNodeByPath(Notes, filePath);
            CurrentNotePath = filePath;
            _diskContent = content;
            HasSelection = true;
            UpdateSelectionMetadata();
            SetStatus(string.Format(L("ToolNotesStatusOpened"), _storage.GetRelativePath(filePath)));
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Task ClearCurrentNoteAsync()
    {
        ImageNotice = string.Empty;
        CurrentMarkdown = string.Empty;
        IsDirty = false;
        SelectedNote = null;
        CurrentNotePath = null;
        HasSelection = false;
        SelectedNoteTitle = L("ToolNotesNoSelection");
        SelectedNotePathDisplay = _storage.NotesRootPath;
        return Task.CompletedTask;
    }

    private void UpdateSelectionMetadata()
    {
        if (CurrentNotePath is null)
        {
            HasSelection = false;
            SelectedNoteTitle = L("ToolNotesNoSelection");
            SelectedNotePathDisplay = _storage.NotesRootPath;
            return;
        }

        HasSelection = true;
        SelectedNoteTitle = SelectedNote?.Note?.Title ?? Path.GetFileNameWithoutExtension(CurrentNotePath);
        SelectedNotePathDisplay = _storage.GetRelativePath(CurrentNotePath);
    }

    private void UpdateNavigationState()
    {
        CanGoBack = _backStack.Count > 0;
        CanGoForward = _forwardStack.Count > 0;
    }

    private static NoteTreeNode? FindNodeByPath(IEnumerable<NoteTreeNode> nodes, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        foreach (var node in nodes)
        {
            if (string.Equals(node.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }

            if (node.Children.Count == 0)
            {
                continue;
            }

            var match = FindNodeByPath(node.Children, filePath);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static void ReplaceCollection<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private async Task RunOnUiAsync(Action action)
    {
        if (_uiDispatcher.CheckAccess())
        {
            action();
            return;
        }

        await _uiDispatcher.InvokeAsync(action);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private bool TryBuildConfluencePayload(out string payload)
    {
        payload = string.Empty;

        if (!HasSelection || CurrentNotePath is null)
        {
            SetStatus(string.Format(L("ToolNotesStatusError"), L("ToolNotesNoSelection")), isError: true);
            return false;
        }

        payload = ConfluenceStorageConverter.Convert(CurrentMarkdown ?? string.Empty);
        return true;
    }

    private bool TryBuildHtmlPayload(out string payload)
    {
        payload = string.Empty;

        if (!HasSelection || CurrentNotePath is null)
        {
            SetStatus(string.Format(L("ToolNotesStatusError"), L("ToolNotesNoSelection")), isError: true);
            return false;
        }

        payload = MarkdownPreviewBuilder.BuildHtmlDocument(CurrentMarkdown ?? string.Empty, SelectedNoteTitle);
        return true;
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        try
        {
            IsBusy = true;
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string L(string key) => _localizer[key];

    private string FormatNoteCount(int count) =>
        _localizer.FormatCount(count, "ToolNotesCountOne", "ToolNotesCount", count);
}

internal sealed record NoteTagFilterChip(string? Value, string DisplayLabel, bool IsSelected);
