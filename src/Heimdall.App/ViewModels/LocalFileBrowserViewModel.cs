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
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;

namespace Heimdall.App.ViewModels;

/// <summary>
/// ViewModel for the local filesystem browser panel. Manages directory state,
/// navigation history, file listing, filtering, and file operations while
/// delegating user prompts and notifications to <see cref="IDialogService"/>.
/// </summary>
public sealed partial class LocalFileBrowserViewModel : ObservableObject
{
    private static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".bat", ".cmd", ".sh"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".json", ".xml", ".yaml", ".yml", ".conf", ".cfg", ".ini",
        ".ps1", ".bat", ".cmd", ".sh", ".bash", ".py", ".rb", ".js", ".ts", ".css", ".html",
        ".htm", ".cs", ".java", ".c", ".cpp", ".h", ".hpp", ".sql", ".csv", ".env",
        ".toml", ".properties", ".service", ".timer", ".socket", ".gitignore", ".editorconfig"
    };

    /// <summary>Identity of the column the listing is sorted by until the user picks another.</summary>
    internal const string SortColumnName = "Name";

    private const string SortColumnSize = "Size";
    private const string SortColumnModified = "Modified";

    /// <summary>How many of the items a paste could not copy are named in its summary.</summary>
    private const int ListedPasteFailures = 5;

    // Win32 codes of a lost destination that the shared failure classification does not name.
    private const int Win32DeviceNotReady = 21;
    private const int Win32DeviceNotExist = 55;
    private const int Win32SemaphoreTimeout = 121;

    private const int HResultFacilityMask = unchecked((int)0xFFFF0000);
    private const int HResultWin32Facility = unchecked((int)0x80070000);
    private const int HResultCodeMask = 0xFFFF;

    private static readonly HashSet<int> PasteStoppingWin32Errors =
    [
        Win32DeviceNotReady,
        Win32DeviceNotExist,
        Win32SemaphoreTimeout,
    ];

    private readonly Stack<string> _history = new();
    private readonly List<LocalFileEntry> _allFiles = [];
    private readonly LocalizationManager? _localizer;
    private IDialogService? _dialogService;
    private IFileConflictDialogPresenter? _fileConflictDialogPresenter;
    private int _loadGeneration;
    private readonly LocalCopyRegistry _copies;
    private LocalCopyOperation? _runningCopy;

    [ObservableProperty]
    private string _currentPath = "";

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isLoading;

    /// <summary>Whether a paste started by this pane is still copying.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isPasteRunning;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private string _filterText = "";

    [ObservableProperty]
    private bool _showHidden = true;

    [ObservableProperty]
    private string _emptyFolderText = "";

    [ObservableProperty]
    private bool _showEmptyFolder;

    /// <summary>Whether the current status reports a failure, so the view can colour it.</summary>
    [ObservableProperty]
    private bool _isErrorStatus;

    /// <summary>The identity of the column the listing is sorted by.</summary>
    [ObservableProperty]
    private string _sortColumn = SortColumnName;

    /// <summary>The direction of the sort.</summary>
    [ObservableProperty]
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalFileBrowserViewModel"/> class.
    /// </summary>
    /// <param name="startPath">The initial directory path for the browser.</param>
    /// <param name="localizer">Optional localization manager for UI strings.</param>
    /// <param name="editorPath">Optional external editor path used by the view.</param>
    /// <param name="copies">Where running copies are recorded for the application's exit.</param>
    public LocalFileBrowserViewModel(
        string startPath,
        LocalizationManager? localizer = null,
        string? editorPath = null,
        LocalCopyRegistry? copies = null)
    {
        _localizer = localizer;
        _copies = copies ?? new LocalCopyRegistry();

        var validatedPath = Directory.Exists(startPath)
            ? startPath
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        SessionRoot = validatedPath;
        EditorPath = editorPath;
        Files = [];
        CurrentPath = validatedPath;

        _ = LoadDirectoryCoreAsync(validatedPath, pushToHistory: false);
    }

    /// <summary>
    /// Gets the currently displayed files and directories after filtering.
    /// </summary>
    public BulkObservableCollection<LocalFileEntry> Files { get; }

    /// <summary>
    /// Gets the root directory associated with the local shell session.
    /// </summary>
    public string SessionRoot { get; }

    /// <summary>
    /// Gets the configured external editor path, if any.
    /// </summary>
    public string? EditorPath { get; }

    /// <summary>
    /// Raised when the user requests navigation to a directory path in the terminal.
    /// </summary>
    public event Action<string>? NavigateToPathRequested;

    /// <summary>
    /// Raised when the user requests execution of a script file in the terminal.
    /// </summary>
    public event Action<string>? RunInShellRequested;

    /// <summary>
    /// Raised when the user wants to edit a file in the embedded editor.
    /// </summary>
    public event Action<string>? EditInEditorRequested;

    /// <summary>
    /// Loads a directory and refreshes the unfiltered file cache.
    /// </summary>
    /// <param name="path">The directory path to load.</param>
    public Task LoadDirectory(string path)
    {
        return LoadDirectoryCoreAsync(path, pushToHistory: true);
    }

    /// <summary>
    /// Navigates to the previous directory in the back stack when available.
    /// </summary>
    public Task NavigateBack()
    {
        if (_history.TryPop(out string? previousPath) && previousPath is not null)
        {
            return LoadDirectoryCoreAsync(previousPath, pushToHistory: false);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Navigates to the parent directory of the current path.
    /// </summary>
    public Task NavigateUp()
    {
        DirectoryInfo? parent = Directory.GetParent(CurrentPath);
        if (parent is not null)
        {
            return LoadDirectory(parent.FullName);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Navigates back to the session root directory.
    /// </summary>
    public Task NavigateHome()
    {
        return LoadDirectory(SessionRoot);
    }

    /// <summary>
    /// Reloads the current directory contents without modifying history.
    /// </summary>
    public Task Refresh()
    {
        return LoadDirectoryCoreAsync(CurrentPath, pushToHistory: false);
    }

    /// <summary>
    /// Navigates to a user-entered path. The load runs off the UI thread and reports a path that
    /// cannot be listed, so nothing probes it here first.
    /// </summary>
    /// <param name="path">The requested directory path.</param>
    public Task NavigateToPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.CompletedTask;
        }

        return LoadDirectory(path.Trim());
    }

    /// <summary>
    /// Handles the logical part of a double-click action.
    /// Returns <see langword="true"/> when the action was handled inside the ViewModel.
    /// </summary>
    /// <param name="entry">The selected file system entry.</param>
    /// <returns><see langword="true"/> if handled; otherwise <see langword="false"/>.</returns>
    public bool HandleFileDoubleClick(LocalFileEntry entry)
    {
        if (entry.IsDirectory)
        {
            _ = LoadDirectory(entry.FullPath);
            return true;
        }

        if (IsTextFile(entry.Name) && EditInEditorRequested is not null)
        {
            EditInEditorRequested.Invoke(entry.FullPath);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Raises the terminal navigation request for the supplied path.
    /// </summary>
    /// <param name="path">The path that should become the shell working directory.</param>
    public void InvokeNavigateToPath(string path)
    {
        NavigateToPathRequested?.Invoke(path);
    }

    /// <summary>
    /// Raises the run-in-shell request for the supplied file path.
    /// </summary>
    /// <param name="path">The file path to execute in the terminal.</param>
    public void InvokeRunInShell(string path)
    {
        RunInShellRequested?.Invoke(path);
    }

    /// <summary>
    /// Determines whether the supplied file should open in the embedded text editor.
    /// </summary>
    /// <param name="fileName">The file name to inspect.</param>
    /// <returns><see langword="true"/> for known text extensions; otherwise <see langword="false"/>.</returns>
    public bool IsTextFile(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(extension) && TextExtensions.Contains(extension);
    }

    /// <summary>
    /// Determines whether the supplied file can be run directly in the shell.
    /// </summary>
    /// <param name="fileName">The file name to inspect.</param>
    /// <returns><see langword="true"/> for runnable extensions; otherwise <see langword="false"/>.</returns>
    public bool IsRunnableFile(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(extension) && RunnableExtensions.Contains(extension);
    }

    /// <summary>
    /// Updates the dialog service after construction when the view resolves it lazily from DI.
    /// </summary>
    /// <param name="dialogService">The dialog service used for prompts and notifications.</param>
    internal void SetDialogService(IDialogService? dialogService)
    {
        _dialogService = dialogService;
    }

    internal static IReadOnlyList<FileConflictPlanItem> BuildConflictPlanItems(
        IReadOnlyList<LocalPasteOp> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);

        List<FileConflictPlanItem> planItems = new(operations.Count);
        foreach (LocalPasteOp operation in operations)
        {
            FileConflictItemKind kind = operation.Kind switch
            {
                LocalPasteOpKind.CopyFile => FileConflictItemKind.File,
                LocalPasteOpKind.CreateDirectory => FileConflictItemKind.Directory,
                _ => throw new ArgumentOutOfRangeException(nameof(operations), operation.Kind, "Unknown paste operation."),
            };
            planItems.Add(new FileConflictPlanItem(operation.SourcePath, operation.TargetPath, kind));
        }

        return planItems;
    }

    internal static bool ShouldOverwriteOnCopy(
        FileConflictAnalysisItem analysis,
        FileConflictEffectiveAction action)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        return action == FileConflictEffectiveAction.Proceed && analysis.HasConflict;
    }

    internal static LocalRenameCollisionAction DetermineRenameCollisionAction(
        bool isDirectory,
        string sourceFullPath,
        string newPath,
        bool targetFileExists,
        bool targetDirectoryExists)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFullPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);

        if (!targetFileExists && !targetDirectoryExists)
        {
            return LocalRenameCollisionAction.None;
        }

        if (string.Equals(sourceFullPath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            return LocalRenameCollisionAction.None;
        }

        if (isDirectory || targetDirectoryExists)
        {
            return LocalRenameCollisionAction.BlockExistingTarget;
        }

        return targetFileExists
            ? LocalRenameCollisionAction.ConfirmOverwriteFile
            : LocalRenameCollisionAction.None;
    }

    /// <summary>
    /// Deletes the provided entries after one confirmation for the whole selection, which Enter
    /// declines, and refreshes the current directory.
    /// </summary>
    /// <param name="entries">The selected file system entries to delete.</param>
    public async Task DeleteEntriesAsync(IReadOnlyList<LocalFileEntry> entries)
    {
        if (entries.Count == 0 || !TryGetDialogService(out var dialogService))
        {
            return;
        }

        var title = L10n("FileBrowserConfirmDeleteTitle");
        var message = entries.Count == 1
            ? string.Format(L10n("FileBrowserConfirmDeleteMessage"), entries[0].Name)
            : string.Format(L10n("FileBrowserConfirmDeleteManyMessage"), entries.Count);
        if (!await dialogService.ShowConfirmAsync(title, message, "warning", L10n("BtnDelete"), L10n("BtnCancel")))
        {
            return;
        }

        foreach (var entry in entries)
        {
            bool isRealFolder = false;
            try
            {
                // Read before the delete: a link is removed alone, so its content is never at stake.
                isRealFolder = entry.IsDirectory && await Task.Run(() => IsRealFolder(entry.FullPath));
                await Task.Run(() =>
                {
                    if (entry.IsDirectory)
                    {
                        Directory.Delete(entry.FullPath, recursive: true);
                    }
                    else
                    {
                        File.Delete(entry.FullPath);
                    }
                });
            }
            catch (Exception ex)
            {
                // A folder is emptied as it is walked, so a failure can leave it with content already gone.
                string key = isRealFolder ? "FileBrowserDeleteFolderPartialError" : "FileBrowserDeleteError";
                var errorMessage = string.Format(L10n(key), entry.Name, ex.Message);
                dialogService.ShowError(title, errorMessage);
            }
        }

        await Refresh();
    }

    private static bool IsRealFolder(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    /// <summary>
    /// Prompts the user for a new name and renames the selected entry.
    /// </summary>
    /// <param name="entry">The selected file system entry to rename.</param>
    public async Task RenameEntryAsync(LocalFileEntry entry)
    {
        if (!TryGetDialogService(out var dialogService))
        {
            return;
        }

        var title = L10n("FileBrowserRenameTitle");
        var prompt = L10n("FileBrowserRenamePrompt");
        var newName = (await dialogService.ShowInputAsync(title, prompt, entry.Name))?.Trim();

        if (string.IsNullOrWhiteSpace(newName) || newName == entry.Name)
        {
            return;
        }

        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.Contains("..", StringComparison.Ordinal))
        {
            dialogService.ShowWarning(title, L10n("ErrorInvalidFileName"));
            return;
        }

        try
        {
            string parentDir = Path.GetDirectoryName(entry.FullPath)!;
            string newPath = Path.GetFullPath(Path.Combine(parentDir, newName));
            string safeParentDir = parentDir.EndsWith(Path.DirectorySeparatorChar)
                ? parentDir
                : parentDir + Path.DirectorySeparatorChar;

            if (!newPath.StartsWith(safeParentDir, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(newPath, parentDir, StringComparison.OrdinalIgnoreCase))
            {
                dialogService.ShowWarning(title, L10n("ErrorInvalidFileName"));
                return;
            }

            var collisionAction = DetermineRenameCollisionAction(
                entry.IsDirectory,
                entry.FullPath,
                newPath,
                File.Exists(newPath),
                Directory.Exists(newPath));
            if (collisionAction == LocalRenameCollisionAction.ConfirmOverwriteFile)
            {
                var overwriteMessage = string.Format(L10n("FileBrowserPasteOverwriteMessage"), newName);
                var overwrite = await dialogService.ShowConfirmAsync(
                    title,
                    overwriteMessage,
                    "warning",
                    L10n("DialogFileConflictActionReplace"),
                    L10n("BtnCancel"));
                if (!overwrite)
                {
                    return;
                }
            }
            else if (collisionAction == LocalRenameCollisionAction.BlockExistingTarget)
            {
                var warningMessage = string.Format(L10n("FileBrowserRenameTargetExists"), newName);
                dialogService.ShowWarning(title, warningMessage);
                return;
            }

            await Task.Run(() =>
            {
                if (entry.IsDirectory)
                {
                    Directory.Move(entry.FullPath, newPath);
                }
                else
                {
                    File.Move(
                        entry.FullPath,
                        newPath,
                        overwrite: collisionAction == LocalRenameCollisionAction.ConfirmOverwriteFile);
                }
            });

            await Refresh();
        }
        catch (Exception ex)
        {
            var errorMessage = string.Format(L10n("FileBrowserRenameError"), entry.Name, ex.Message);
            dialogService.ShowError(title, errorMessage);
        }
    }

    /// <summary>
    /// Prompts the user for a folder name and creates it in the current directory.
    /// </summary>
    public async Task CreateFolderAsync()
    {
        if (!TryGetDialogService(out var dialogService))
        {
            return;
        }

        var title = L10n("FileBrowserNewFolderTitle");
        var prompt = L10n("FileBrowserNewFolderPrompt");
        var folderName = (await dialogService.ShowInputAsync(title, prompt))?.Trim();

        if (string.IsNullOrWhiteSpace(folderName))
        {
            return;
        }

        if (folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folderName.Contains("..", StringComparison.Ordinal))
        {
            dialogService.ShowWarning(title, L10n("ErrorInvalidFileName"));
            return;
        }

        try
        {
            string newPath = Path.GetFullPath(Path.Combine(CurrentPath, folderName));
            string safeCurrentPath = CurrentPath.EndsWith(Path.DirectorySeparatorChar)
                ? CurrentPath
                : CurrentPath + Path.DirectorySeparatorChar;

            if (!newPath.StartsWith(safeCurrentPath, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(newPath, CurrentPath, StringComparison.OrdinalIgnoreCase))
            {
                dialogService.ShowWarning(title, L10n("ErrorInvalidFileName"));
                return;
            }

            Directory.CreateDirectory(newPath);
            await Refresh();
        }
        catch (Exception ex)
        {
            var errorMessage = string.Format(L10n("FileBrowserNewFolderError"), ex.Message);
            dialogService.ShowError(title, errorMessage);
        }
    }

    /// <summary>
    /// Pastes files and directories from the supplied source paths into the current or target directory.
    /// </summary>
    /// <param name="sourcePaths">The clipboard or dropped file paths provided by the view.</param>
    /// <param name="targetDirectoryOverride">Optional target folder override when dropping onto a directory row.</param>
    /// <param name="moveRequested">Whether the clipboard asked for a move; the paste still copies, and says so.</param>
    public async Task PasteFilesAsync(
        IReadOnlyList<string> sourcePaths,
        string? targetDirectoryOverride = null,
        bool moveRequested = false)
    {
        if (sourcePaths.Count == 0 || !TryGetDialogService(out IDialogService dialogService))
        {
            return;
        }

        if (IsPasteRunning)
        {
            StatusText = L10n("FileBrowserPasteAlreadyRunning");
            IsErrorStatus = true;
            return;
        }

        using PasteRun run = BeginPaste();
        string title = L10n("FileBrowserPasteOverwriteTitle");
        string targetDirectory = PasteTarget(CurrentPath, targetDirectoryOverride);

        // Planned off the UI thread: the walk probes every entry of the source tree, and on a big
        // tree or a slow share it froze the window for its whole duration.
        LocalPastePlan plan = await Task.Run(() => PlanPasteRoots(sourcePaths, targetDirectory, File.GetAttributes));
        List<(string SourcePath, IReadOnlyList<LocalPasteOp> Operations)> plannedRoots = plan.Roots;
        List<LocalPasteOp> operations = [.. plannedRoots.SelectMany(root => root.Operations)];

        // Stopped by the exit: no dialog, which could open over a locked workspace. The status line
        // still says it, for the application can stay open when the installer cannot be started.
        if (run.CancelledByExit)
        {
            run.Dispose();
            ReportPasteCancelled(0, operations.Count(operation => operation.Kind == LocalPasteOpKind.CopyFile));
            return;
        }

        foreach ((string sourceName, string message) in plan.Errors)
        {
            string errorMessage = string.Format(L10n("FileBrowserPasteError"), sourceName, message);
            dialogService.ShowError(title, errorMessage);
        }

        if (plan.RefusedSelfTargets.Count > 0)
        {
            string refusedNames = string.Join(", ", plan.RefusedSelfTargets);
            string errorMessage = string.Format(L10n("FileBrowserPasteRefusedSelfTarget"), refusedNames);
            dialogService.ShowError(title, errorMessage);
        }

        if (plan.RefusedLinks.Count > 0)
        {
            string refusedNames = string.Join(", ", plan.RefusedLinks);
            string errorMessage = string.Format(L10n("FileBrowserPasteRefusedLinks"), refusedNames);
            dialogService.ShowError(title, errorMessage);
        }

        if (plan.MissingSources.Count > 0)
        {
            string missingNames = string.Join(", ", plan.MissingSources);
            string errorMessage = string.Format(L10n("FileBrowserPasteSourceMissing"), missingNames);
            dialogService.ShowError(title, errorMessage);
        }

        // Both planner passes probe every target, so they stay off the UI thread like the source walk.
        IReadOnlyList<FileConflictAnalysisItem> analysis = await Task.Run(() => AnalyzeTargets(operations));
        IReadOnlyList<FileConflictAnalysisItem> conflicts = analysis
            .Where(item => item.HasConflict)
            .ToList();

        // Cancelled while the sources were being listed: no question about a paste that will not happen.
        if (run.Token.IsCancellationRequested)
        {
            run.Dispose();
            ReportPasteCancelled(0, operations.Count(operation => operation.Kind == LocalPasteOpKind.CopyFile));
            return;
        }

        IReadOnlyList<FileConflictDecision> decisions = [];
        if (conflicts.Count > 0)
        {
            _fileConflictDialogPresenter ??= new WpfFileConflictDialogPresenter();
            FileConflictDialogViewModel dialogViewModel = new(conflicts, _localizer);
            FileConflictDialogResult? dialogResult = await _fileConflictDialogPresenter
                .ShowAsync(dialogViewModel);
            if (dialogResult is null)
            {
                return;
            }

            decisions = dialogResult.Decisions;
        }

        IReadOnlyList<FileConflictResolvedItem> resolvedOperations = await Task.Run(() => ResolveTargets(analysis, decisions));

        PasteCopyReport report = new();
        await Task.Run(() => CopyPlannedOperations(operations, analysis, resolvedOperations, report, run.Token));
        bool cancelled = run.Token.IsCancellationRequested;

        // Over before the dialog and the refresh: neither is part of the copy.
        run.Dispose();
        if (report.Failures.Count > 0)
        {
            FileLogger.Warn($"[LocalFileBrowser] paste could not copy {report.Failures.Count} item(s)");
        }

        if (report.KeptVersions.Count > 0)
        {
            FileLogger.Warn($"[LocalFileBrowser] paste kept {report.KeptVersions.Count} previous version(s)");
        }

        // Stopped by the exit: no dialog. The application can still stay open, so the pane says how
        // far the copy got and names what was left on the disk.
        if (run.CancelledByExit)
        {
            await Refresh();
            ReportPasteCancelled(report.CopiedFiles, report.TotalFiles);
            ReportLeftOnDisk(report, targetDirectory);
            return;
        }

        if (report.Failures.Count > 0)
        {
            dialogService.ShowError(title, BuildPasteIncompleteText(report));
        }

        if (report.KeptVersions.Count > 0)
        {
            dialogService.ShowWarning(title, BuildKeptVersionsText(report.KeptVersions, targetDirectory));
        }

        await Refresh();

        // Said after the refresh, which writes the item count over the status line.
        if (cancelled)
        {
            ReportPasteCancelled(report.CopiedFiles, report.TotalFiles);
        }

        ReportSkippedLinks(plan.SkippedLinks.Count, keepCurrent: cancelled);
        if (moveRequested && report.CopiedFiles > 0)
        {
            AppendStatus(
                L10n("FileBrowserPasteCutKeptOriginals"),
                cancelled || plan.SkippedLinks.Count > 0);
        }
    }

    /// <summary>Stops the running paste, inside the file being copied.</summary>
    internal void CancelPaste() => _runningCopy?.Cancel();

    /// <summary>Whether the pane is loading a folder or copying into one.</summary>
    public bool IsBusy => IsLoading || IsPasteRunning;

    private PasteRun BeginPaste()
    {
        LocalCopyOperation copy = _copies.Begin();
        _runningCopy = copy;
        IsPasteRunning = true;
        StatusText = L10n("FileBrowserPasteRunning");
        IsErrorStatus = false;
        return new PasteRun(this, copy);
    }

    private void EndPaste(LocalCopyOperation copy)
    {
        if (!ReferenceEquals(_runningCopy, copy))
        {
            return;
        }

        _runningCopy = null;
        IsPasteRunning = false;
        copy.Dispose();

        // A paste given up before it copied anything leaves nothing else to take the line back.
        if (string.Equals(StatusText, L10n("FileBrowserPasteRunning"), StringComparison.Ordinal))
        {
            UpdateStatusText();
        }
    }

    /// <summary>Says how far a cancelled paste got. The user asked for it, so it is not an error.</summary>
    private void ReportPasteCancelled(int copiedFiles, int totalFiles)
    {
        StatusText = string.Format(L10n("FileBrowserPasteCancelled"), copiedFiles, totalFiles);
        IsErrorStatus = false;
    }

    private sealed class PasteRun(LocalFileBrowserViewModel owner, LocalCopyOperation copy) : IDisposable
    {
        public CancellationToken Token => copy.Token;

        public bool CancelledByExit => copy.CancelledByExit;

        public void Dispose() => owner.EndPaste(copy);
    }

    /// <summary>Writes a sentence on the status line, after the one this paste already put there.</summary>
    private void AppendStatus(string text, bool keepCurrent) =>
        StatusText = keepCurrent ? $"{StatusText} {text}" : text;

    private void ReportSkippedLinks(int count, bool keepCurrent)
    {
        if (count == 0)
        {
            return;
        }

        FileLogger.Warn($"[LocalFileBrowser] paste left out {count} link(s) found inside the pasted folders");
        string text = _localizer?.FormatCount(
                count,
                "FileBrowserPasteSkippedLinksOne",
                "FileBrowserPasteSkippedLinks",
                count)
            ?? string.Format(L10n("FileBrowserPasteSkippedLinks"), count);
        AppendStatus(text, keepCurrent);
        IsErrorStatus = true;
    }

    /// <summary>
    /// Copies every planned operation, going on past the ones that fail. Only the content of a folder
    /// that could not be created is left alone, and a full disk or a lost drive ends the attempts,
    /// since every later one would fail the same way. The files are counted in all cases.
    /// </summary>
    private static void CopyPlannedOperations(
        IReadOnlyList<LocalPasteOp> operations,
        IReadOnlyList<FileConflictAnalysisItem> analysis,
        IReadOnlyList<FileConflictResolvedItem> resolvedOperations,
        PasteCopyReport report,
        CancellationToken cancellationToken)
    {
        List<string> failedDirectories = [];
        for (int index = 0; index < operations.Count; index++)
        {
            LocalPasteOp operation = operations[index];
            FileConflictResolvedItem resolved = resolvedOperations[index];
            if (resolved.Action == FileConflictEffectiveAction.Skip)
            {
                continue;
            }

            bool isFile = operation.Kind == LocalPasteOpKind.CopyFile;
            if (isFile)
            {
                report.TotalFiles++;
            }

            if (report.IsStopped || cancellationToken.IsCancellationRequested || failedDirectories.Any(
                    failed => LocalPasteTreePlanner.IsSameOrDescendantPath(failed, operation.SourcePath)))
            {
                continue;
            }

            try
            {
                switch (operation.Kind)
                {
                    case LocalPasteOpKind.CreateDirectory:
                        Directory.CreateDirectory(resolved.EffectiveTargetPath);
                        break;
                    case LocalPasteOpKind.CopyFile:
                        string? kept = LocalFileCopy.Copy(
                            operation.SourcePath,
                            resolved.EffectiveTargetPath,
                            ShouldOverwriteOnCopy(analysis[index], resolved.Action),
                            cancellationToken);
                        report.CopiedFiles++;
                        if (kept is not null)
                        {
                            report.KeptVersions.Add(kept);
                        }

                        break;
                    default:
                        throw new ArgumentOutOfRangeException(
                            nameof(operations),
                            operation.Kind,
                            "Unknown paste operation.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Asked for: the file in hand is not a failure.
            }
            catch (Exception ex)
            {
                report.Failures.Add((Path.GetFileName(operation.SourcePath), ex));
                report.IsStopped = IsPasteStoppingError(ex)
                    || IsDriveGone(ex, operation.SourcePath, resolved.EffectiveTargetPath);
                if (!isFile)
                {
                    failedDirectories.Add(operation.SourcePath);
                }
            }
        }
    }

    /// <summary>
    /// Whether a copy failed for a reason that every later copy would meet too: a full disk, or a
    /// drive or network location that is gone.
    /// </summary>
    internal static bool IsPasteStoppingError(Exception exception) =>
        FileFailureText.Classify(exception) is FileFailureKind.DiskFull or FileFailureKind.NetworkUnavailable
        || (exception is IOException
            && (exception.HResult & HResultFacilityMask) == HResultWin32Facility
            && PasteStoppingWin32Errors.Contains(exception.HResult & HResultCodeMask));

    /// <summary>
    /// Whether a path was not found because its whole drive or share is gone. A pulled stick or a
    /// dropped mapped letter answers as a missing folder does, so only its root tells them apart.
    /// </summary>
    internal static bool IsDriveGone(Exception exception, string sourcePath, string targetPath) =>
        exception is DirectoryNotFoundException
        && (IsRootGone(sourcePath) || IsRootGone(targetPath));

    private static bool IsRootGone(string path) =>
        Path.GetPathRoot(path) is { Length: > 0 } root && !Directory.Exists(root);

    /// <summary>Says which files a replacement that ended with an empty target left behind.</summary>
    internal static string DescribeStranded(Func<string, string> l10n, LocalReplaceStrandedException stranded)
    {
        List<string> sentences = [string.Format(l10n("FileBrowserPasteReplaceStranded"), stranded.FinalPath)];
        if (stranded.PreviousPath is not null)
        {
            sentences.Add(string.Format(l10n("FileBrowserPasteReplaceStrandedPrevious"), stranded.PreviousPath));
        }

        if (stranded.StagedPath is not null)
        {
            sentences.Add(string.Format(l10n("FileBrowserPasteReplaceStrandedNew"), stranded.StagedPath));
        }

        return string.Join(' ', sentences);
    }

    private string BuildKeptVersionsText(IReadOnlyList<string> keptPaths, string targetDirectory)
    {
        string names = string.Join(
            ", ",
            keptPaths.Take(ListedPasteFailures).Select(path => Path.GetRelativePath(targetDirectory, path)));
        if (keptPaths.Count > ListedPasteFailures)
        {
            names = $"{names}, {string.Format(L10n("FileBrowserPasteIncompleteMore"), keptPaths.Count - ListedPasteFailures)}";
        }

        string key = _localizer?.SelectCountKey(
                keptPaths.Count,
                "FileBrowserPasteKeptPreviousOne",
                "FileBrowserPasteKeptPrevious")
            ?? "FileBrowserPasteKeptPrevious";
        return string.Format(L10n(key), keptPaths.Count, names);
    }

    private void ReportLeftOnDisk(PasteCopyReport report, string targetDirectory)
    {
        List<string> sentences = [.. report.Failures
            .Select(failure => failure.Error)
            .OfType<LocalReplaceStrandedException>()
            .Select(stranded => DescribeStranded(L10n, stranded))];
        if (report.KeptVersions.Count > 0)
        {
            sentences.Add(BuildKeptVersionsText(report.KeptVersions, targetDirectory));
        }

        if (sentences.Count == 0)
        {
            return;
        }

        AppendStatus(string.Join(' ', sentences), keepCurrent: true);
        IsErrorStatus = true;
    }

    private string BuildPasteIncompleteText(PasteCopyReport report)
    {
        // A target left empty is listed first and never cut off: the sentence is where its files are named.
        int stranded = report.Failures.Count(failure => failure.Error is LocalReplaceStrandedException);
        int listed = Math.Max(ListedPasteFailures, stranded);
        string failures = string.Join(
            Environment.NewLine,
            report.Failures
                .OrderByDescending(failure => failure.Error is LocalReplaceStrandedException)
                .Take(listed)
                .Select(failure => failure.Error is LocalReplaceStrandedException empty
                    ? $"{failure.Name}: {DescribeStranded(L10n, empty)}"
                    : $"{failure.Name}: {failure.Error.Message}"));
        string key = _localizer?.SelectCountKey(
                report.TotalFiles,
                "FileBrowserPasteIncompleteOne",
                "FileBrowserPasteIncomplete")
            ?? "FileBrowserPasteIncomplete";
        StringBuilder text = new(string.Format(L10n(key), report.CopiedFiles, report.TotalFiles, failures));

        if (report.Failures.Count > listed)
        {
            text.AppendLine();
            text.AppendFormat(L10n("FileBrowserPasteIncompleteMore"), report.Failures.Count - listed);
        }

        if (report.IsStopped)
        {
            text.AppendLine();
            text.Append(L10n("FileBrowserPasteStopped"));
        }

        return text.ToString();
    }

    private sealed class PasteCopyReport
    {
        public int TotalFiles { get; set; }

        public int CopiedFiles { get; set; }

        public bool IsStopped { get; set; }

        public List<(string Name, Exception Error)> Failures { get; } = [];

        public List<string> KeptVersions { get; } = [];
    }

    private static IReadOnlyList<FileConflictAnalysisItem> AnalyzeTargets(IReadOnlyList<LocalPasteOp> operations) =>
        FileConflictPlanner.Analyze(
            BuildConflictPlanItems(operations),
            path => File.Exists(path)
                ? FileConflictItemKind.File
                : Directory.Exists(path)
                    ? FileConflictItemKind.Directory
                    : null,
            StringComparer.OrdinalIgnoreCase,
            FileConflictPolicy.Transfer);

    private static IReadOnlyList<FileConflictResolvedItem> ResolveTargets(
        IReadOnlyList<FileConflictAnalysisItem> analysis,
        IReadOnlyList<FileConflictDecision> decisions) =>
        FileConflictPlanner.Resolve(
            analysis,
            decisions,
            path => File.Exists(path) || Directory.Exists(path),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Plans every root of a paste. Pure apart from the file system it is handed, so the walk can
    /// run off the UI thread and be tested with attributes of the test's choosing.
    /// </summary>
    /// <remarks>
    /// A root that is a reparse point (a junction, a symbolic link) is refused rather than copied
    /// through: the planner would otherwise traverse a junction to wherever it points, and copy a
    /// file link by value.
    /// </remarks>
    internal static LocalPastePlan PlanPasteRoots(
        IReadOnlyList<string> sourcePaths,
        string targetDirectory,
        Func<string, FileAttributes> getAttributes)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentNullException.ThrowIfNull(getAttributes);

        // The leaf names this paste already writes, so a folder duplicated beside itself takes none.
        HashSet<string> takenNames = new(
            sourcePaths.Select(path => Path.GetFileName(path) ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);
        List<(string SourcePath, IReadOnlyList<LocalPasteOp> Operations)> roots = [];
        List<string> refusedSelfTargets = [];
        List<string> refusedLinks = [];
        List<(string SourceName, string Message)> errors = [];
        List<string> skippedLinks = [];
        List<string> missingSources = [];

        foreach (string sourcePath in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                continue;
            }

            try
            {
                bool isDirectory;
                if (File.Exists(sourcePath))
                {
                    isDirectory = false;
                }
                else if (Directory.Exists(sourcePath))
                {
                    isDirectory = true;
                }
                else
                {
                    // Both probes also answer false when a share or a drive cannot be reached.
                    missingSources.Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath)) is { Length: > 0 } leaf
                        ? leaf
                        : sourcePath);
                    continue;
                }

                if (isDirectory && LocalPasteTreePlanner.IsSameOrDescendantPath(sourcePath, targetDirectory))
                {
                    refusedSelfTargets.Add(Path.GetFileName(sourcePath));
                    continue;
                }

                FileAttributes attributes = getAttributes(sourcePath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    refusedLinks.Add(Path.GetFileName(sourcePath));
                    continue;
                }

                string name = Path.GetFileName(sourcePath);
                if (isDirectory && IsDirectChild(sourcePath, targetDirectory))
                {
                    name = FreeFolderCopyName(name, targetDirectory, takenNames);
                    takenNames.Add(name);
                }

                LocalPasteEntry root = new(
                    sourcePath,
                    name,
                    isDirectory,
                    IsReparsePoint: false);
                List<string> rootSkippedLinks = [];
                IReadOnlyList<LocalPasteOp> rootOperations = LocalPasteTreePlanner.Plan(
                    [root],
                    targetDirectory,
                    directoryPath => Directory
                        .EnumerateFileSystemEntries(directoryPath)
                        .Select(childPath =>
                        {
                            FileAttributes childAttributes = getAttributes(childPath);
                            return new LocalPasteEntry(
                                childPath,
                                Path.GetFileName(childPath),
                                (childAttributes & FileAttributes.Directory) != 0,
                                (childAttributes & FileAttributes.ReparsePoint) != 0);
                        })
                        .ToList(),
                    rootSkippedLinks);
                roots.Add((sourcePath, rootOperations));
                skippedLinks.AddRange(rootSkippedLinks);
            }
            catch (Exception ex)
            {
                errors.Add((Path.GetFileName(sourcePath), ex.Message));
            }
        }

        return new LocalPastePlan(roots, refusedSelfTargets, refusedLinks, errors, skippedLinks, missingSources);
    }

    private static bool IsDirectChild(string sourcePath, string targetDirectory) =>
        string.Equals(
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath))),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The first "name (copy)" that nothing holds. The suffix goes at the very end: a dot in a folder
    /// name does not start an extension.
    /// </summary>
    private static string FreeFolderCopyName(string name, string targetDirectory, HashSet<string> takenNames)
    {
        string candidate = $"{name} (copy)";
        for (int counter = 2; ; counter++)
        {
            string path = Path.Combine(targetDirectory, candidate);
            if (!takenNames.Contains(candidate) && !File.Exists(path) && !Directory.Exists(path))
            {
                return candidate;
            }

            candidate = $"{name} (copy {counter})";
        }
    }

    /// <summary>
    /// Builds and shows the properties dialog for the selected entry.
    /// </summary>
    /// <param name="entry">The selected file system entry.</param>
    public void ShowProperties(LocalFileEntry entry)
    {
        if (!TryGetDialogService(out var dialogService))
        {
            return;
        }

        try
        {
            dialogService.ShowInfo(L10n("FileBrowserPropertiesTitle"), BuildPropertiesText(entry));
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn("Properties read failed", ex);
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        ApplyFilter();
        UpdateStatusText();
    }

    /// <summary>
    /// The folder a paste or a drop lands in: the folder under the pointer when the drop names
    /// one, else the folder shown.
    /// </summary>
    internal static string PasteTarget(string currentPath, string? targetDirectoryOverride) =>
        string.IsNullOrWhiteSpace(targetDirectoryOverride) ? currentPath : targetDirectoryOverride;

    /// <summary>
    /// Whether an entry counts as hidden for the "show hidden files" toggle: the Windows hidden
    /// attribute, or a dot name, the convention of the remote lists this one sits beside.
    /// </summary>
    internal static bool IsHiddenEntry(FileSystemInfo info) =>
        (info.Attributes & FileAttributes.Hidden) != 0 || info.Name.StartsWith('.');

    partial void OnShowHiddenChanged(bool value)
    {
        ApplyFilter();
        UpdateStatusText();
    }

    private async Task LoadDirectoryCoreAsync(string path, bool pushToHistory)
    {
        int generation = ++_loadGeneration;
        IsLoading = true;

        try
        {
            List<LocalFileEntry> entries = await Task.Run(() => EnumerateDirectory(path));
            if (generation != _loadGeneration)
            {
                return;
            }

            if (pushToHistory && !string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase))
            {
                _history.Push(CurrentPath);
            }

            CurrentPath = path;
            _allFiles.Clear();
            _allFiles.AddRange(entries);

            ApplyFilter();
            CanGoBack = _history.Count > 0;
            UpdateStatusText();
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn("LocalFileBrowser load failed", ex);
            if (generation == _loadGeneration)
            {
                StatusText = L10n("FileBrowserLoadError");
                IsErrorStatus = true;

                // The path bar still holds what was typed; this puts the shown folder back.
                OnPropertyChanged(nameof(CurrentPath));
            }
        }
        finally
        {
            if (generation == _loadGeneration)
            {
                IsLoading = false;
            }
        }
    }

    private static List<LocalFileEntry> EnumerateDirectory(string path)
    {
        List<LocalFileEntry> entries = [];

        foreach (string directoryPath in Directory.EnumerateDirectories(path))
        {
            try
            {
                DirectoryInfo info = new DirectoryInfo(directoryPath);
                entries.Add(new LocalFileEntry(info.Name, info.FullName, true, 0, info.LastWriteTime, IsHiddenEntry(info)));
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn("[LocalFileBrowser] skip inaccessible directory", ex);
            }
        }

        foreach (string filePath in Directory.EnumerateFiles(path))
        {
            try
            {
                FileInfo info = new FileInfo(filePath);
                entries.Add(new LocalFileEntry(info.Name, info.FullName, false, info.Length, info.LastWriteTime, IsHiddenEntry(info)));
            }
            catch (Exception ex)
            {
                Heimdall.Core.Logging.FileLogger.Warn("[LocalFileBrowser] skip inaccessible file", ex);
            }
        }

        return entries
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Sorts by a column, or reverses the order when it already is the sort column.</summary>
    public void ToggleSortColumn(string column)
    {
        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDirection = SortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
        }
        else
        {
            SortColumn = column;
            SortDirection = ListSortDirection.Ascending;
        }

        ApplyFilter();
    }

    /// <summary>
    /// Shows that opening an entry failed. The failure used to be written to the log alone, so a
    /// double-click that did nothing gave no hint why.
    /// </summary>
    public void ReportOpenFailure(string name, string reason)
    {
        StatusText = _localizer?.Format("FileBrowserOpenFailed", name, reason) ?? L10n("FileBrowserOpenFailed");
        IsErrorStatus = true;
    }

    /// <summary>Orders entries: folders first, then by the column, in the given direction.</summary>
    internal static IEnumerable<LocalFileEntry> OrderEntries(
        IEnumerable<LocalFileEntry> entries,
        string column,
        ListSortDirection direction)
    {
        IOrderedEnumerable<LocalFileEntry> folderFirst = entries.OrderByDescending(entry => entry.IsDirectory);
        bool ascending = direction == ListSortDirection.Ascending;

        return column switch
        {
            SortColumnSize => ascending
                ? folderFirst.ThenBy(entry => entry.Size).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : folderFirst.ThenByDescending(entry => entry.Size).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            SortColumnModified => ascending
                ? folderFirst.ThenBy(entry => entry.LastModified).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : folderFirst.ThenByDescending(entry => entry.LastModified).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            _ => ascending
                ? folderFirst.ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : folderFirst.ThenByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
        };
    }

    private void ApplyFilter()
    {
        var filter = FilterText.Trim();

        IEnumerable<LocalFileEntry> source = ShowHidden
            ? _allFiles
            : _allFiles.Where(entry => !entry.IsHidden);

        if (!string.IsNullOrEmpty(filter))
        {
            source = source.Where(entry => entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        Files.ReplaceAll(OrderEntries(source, SortColumn, SortDirection).ToList());

        ShowEmptyFolder = Files.Count == 0;
        EmptyFolderText = ShowEmptyFolder ? L10n("FileBrowserEmptyFolder") : string.Empty;
    }

    /// <summary>
    /// Says that the clipboard could not take a copied path, and takes that message back when a
    /// later copy works.
    /// </summary>
    internal void ReportCopyPathResult(bool copied) =>
        ReportClipboardResult(copied, "PropertiesCopyFailed");

    /// <summary>
    /// Says that the clipboard could not take the copied files, which would leave the next paste on
    /// whatever it held before, and takes that message back when a later copy works.
    /// </summary>
    internal void ReportCopyFilesResult(bool copied) =>
        ReportClipboardResult(copied, "FileBrowserCopyFilesFailed");

    private void ReportClipboardResult(bool copied, string failureKey)
    {
        string failure = L10n(failureKey);
        if (!copied)
        {
            StatusText = failure;
            IsErrorStatus = true;
        }
        else if (string.Equals(StatusText, failure, StringComparison.Ordinal))
        {
            UpdateStatusText();
        }
    }

    private void UpdateStatusText()
    {
        IsErrorStatus = false;
        if (IsPasteRunning)
        {
            StatusText = L10n("FileBrowserPasteRunning");
            return;
        }

        StatusText = _localizer?.FormatCount(Files.Count, "FileBrowserStatusItemsOne", "FileBrowserStatusItems", Files.Count)
            ?? string.Format(L10n("FileBrowserStatusItems"), Files.Count);
    }

    private string BuildPropertiesText(LocalFileEntry entry)
    {
        var builder = new StringBuilder();

        builder.AppendLine($"{L10n("FileBrowserPropertiesName")}: {entry.Name}");
        builder.AppendLine($"{L10n("FileBrowserPropertiesPath")}: {entry.FullPath}");

        if (entry.IsDirectory)
        {
            var dirInfo = new DirectoryInfo(entry.FullPath);
            builder.AppendLine($"{L10n("FileBrowserPropertiesType")}: {L10n("FileBrowserPropertiesTypeFolder")}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesCreated")}: {dirInfo.CreationTime:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesModified")}: {dirInfo.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesAttributes")}: {dirInfo.Attributes}");
        }
        else
        {
            var fileInfo = new FileInfo(entry.FullPath);
            builder.AppendLine($"{L10n("FileBrowserPropertiesType")}: {fileInfo.Extension}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesSize")}: {FileSize.Format(fileInfo.Length)}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesCreated")}: {fileInfo.CreationTime:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesModified")}: {fileInfo.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesAccessed")}: {fileInfo.LastAccessTime:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"{L10n("FileBrowserPropertiesAttributes")}: {fileInfo.Attributes}");
        }

        return builder.ToString();
    }

    private bool TryGetDialogService(out IDialogService dialogService)
    {
        if (_dialogService is not null)
        {
            dialogService = _dialogService;
            return true;
        }

        Heimdall.Core.Logging.FileLogger.Warn("[LocalFileBrowser] dialog service unavailable.");
        dialogService = null!;
        return false;
    }

    private string L10n(string key) => _localizer?.GetString(key) ?? key;
}

/// <summary>
/// Represents a local filesystem entry displayed by the file browser ListView.
/// </summary>
public sealed record LocalFileEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long Size,
    DateTime LastModified,
    bool IsHidden = false);

internal enum LocalRenameCollisionAction
{
    None,
    ConfirmOverwriteFile,
    BlockExistingTarget
}
