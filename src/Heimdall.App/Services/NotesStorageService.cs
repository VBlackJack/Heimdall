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

using System.Buffers;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;

namespace Heimdall.App.Services;

public enum NoteSortOrder
{
    DateDescending,
    DateAscending,
    NameAscending,
    NameDescending
}

public sealed record NoteListItem(
    string FilePath,
    string RelativePath,
    string Title,
    string Summary,
    IReadOnlyList<string> Tags,
    DateTime LastModifiedUtc,
    string LastModifiedDisplay);

public sealed class NoteTreeNode
{
    public string Name { get; init; } = "";
    public string Icon { get; init; } = "";
    public string? FilePath { get; init; }
    public string? FolderPath { get; init; }
    public NoteListItem? Note { get; init; }
    public List<NoteTreeNode> Children { get; } = new();
    public bool IsFolder => FilePath is null;
    public string DisplayTitle => Note?.Title ?? Name;
    public string DisplaySummary => Note?.Summary ?? string.Empty;
    public string DisplayMeta => Note is null
        ? string.Empty
        : $"{Note.LastModifiedDisplay} | {Name}";
    public string DisplayTags => Note?.Tags.Count > 0
        ? string.Join("   ", Note.Tags.Select(tag => $"#{tag}"))
        : string.Empty;

    /// <summary>
    /// What the row shows besides its title, as plain comma-separated text for a screen reader:
    /// date, file name and tags, without the pipe and the hash marks that only read well on screen.
    /// Carries no localized word, so the storage model stays free of the localizer; the word that
    /// says "note" or "folder" is added by the view, which re-evaluates it on a locale change.
    /// </summary>
    public string DisplayDetail
    {
        get
        {
            if (Note is null)
            {
                return string.Empty;
            }

            string[] parts =
            [
                Note.LastModifiedDisplay,
                Name,
                string.Join(", ", Note.Tags)
            ];
            return string.Join(", ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
    }

    public static List<NoteTreeNode> BuildTree(IReadOnlyList<NoteListItem> notes, string notesRootPath)
    {
        var root = new NoteTreeNode { FolderPath = notesRootPath };

        foreach (var note in notes)
        {
            var segments = note.RelativePath.Split('/');
            var current = root;
            var currentPath = notesRootPath;

            for (var i = 0; i < segments.Length - 1; i++)
            {
                currentPath = Path.Combine(currentPath, segments[i]);
                var folder = current.Children.FirstOrDefault(
                    c => c.IsFolder && string.Equals(c.Name, segments[i], StringComparison.OrdinalIgnoreCase));
                if (folder is null)
                {
                    folder = new NoteTreeNode { Name = segments[i], Icon = "\U0001F4C1 ", FolderPath = currentPath };
                    current.Children.Add(folder);
                }
                current = folder;
            }

            var fileName = segments[^1];
            current.Children.Add(new NoteTreeNode
            {
                Name = fileName,
                Icon = "",
                FilePath = note.FilePath,
                Note = note
            });
        }

        // Also add empty folders that exist on disk
        AddEmptyFolders(root, notesRootPath);
        SortChildren(root);
        return root.Children;
    }

    private static void AddEmptyFolders(NoteTreeNode parent, string folderPath)
    {
        if (!Directory.Exists(folderPath)) return;

        foreach (var subDir in Directory.EnumerateDirectories(folderPath))
        {
            var dirName = Path.GetFileName(subDir);
            var existing = parent.Children.FirstOrDefault(
                c => c.IsFolder && string.Equals(c.Name, dirName, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                existing = new NoteTreeNode { Name = dirName, Icon = "\U0001F4C1 ", FolderPath = subDir };
                parent.Children.Add(existing);
            }

            AddEmptyFolders(existing, subDir);
        }
    }

    private static void SortChildren(NoteTreeNode node)
    {
        node.Children.Sort((a, b) =>
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        foreach (var child in node.Children.Where(c => c.IsFolder))
        {
            SortChildren(child);
        }
    }
}

public sealed class NotesStorageService : INotesStorageService
{
    private const string HeadingPrefix = "# ";
    private const int MinimumFenceLength = 3;
    private const int IndentedCodeColumns = 4;

    private const string TemporaryRenameExtension = ".rename.tmp";
    private const string FallbackConflictSuffix = "conflict";
    private const string EscapableBracket = "[";
    private const string EscapedBracket = "\\[";
    private const string DataUrlScheme = "data:";
    private const string Base64Marker = ";base64,";

    /// <summary>How far after "data:" the base64 marker is looked for: a media type and its parameters.</summary>
    private const int MaxDataUrlHeaderLength = 128;

    private static readonly SearchValues<char> Base64Characters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=");

    /// <summary>A line made of Markdown images only, each with its optional quoted caption.</summary>
    private static readonly Regex ImageOnlyLine = new(
        """^(?:!\[(?:\\.|[^\]\\])*\]\((?:<[^>]*>|[^\s)]*)(?:\s+(?:"(?:\\.|[^"\\])*"|'[^']*'))?\s*\)\s*)+$""",
        RegexOptions.NonBacktracking);

    private sealed record NoteLookupCandidate(
        string FilePath,
        string Title,
        string FileNameWithoutExtension,
        string RelativePathWithoutExtension);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const char ByteOrderMark = '\uFEFF';

    /// <summary>How long the synchronous save waits for a write already in progress.</summary>
    private static readonly TimeSpan SyncSaveLockWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A staged note file older than this is the leftover of a crash: a write takes milliseconds,
    /// so nothing alive still needs it.
    /// </summary>
    private static readonly TimeSpan OrphanedTempAge = TimeSpan.FromDays(1);

    private readonly string _notesRootPath;
    private readonly SemaphoreSlim _writeLock;
    private readonly TimeSpan _syncSaveLockWait;
    private readonly NoteFileWriter _fileWriter;
    private int _orphanSweepDone;

    public NotesStorageService(string notesRootPath)
        : this(notesRootPath, new SemaphoreSlim(1, 1), SyncSaveLockWait)
    {
    }

    /// <summary>
    /// Takes the write lock and the synchronous wait from the caller, so a test can hold
    /// the lock the way a slow asynchronous save does.
    /// </summary>
    internal NotesStorageService(string notesRootPath, SemaphoreSlim writeLock, TimeSpan syncSaveLockWait)
        : this(notesRootPath, writeLock, syncSaveLockWait, new NoteFileWriter())
    {
    }

    /// <summary>Also takes the file writer, so a test can fail a write while it is staged.</summary>
    internal NotesStorageService(
        string notesRootPath,
        SemaphoreSlim writeLock,
        TimeSpan syncSaveLockWait,
        NoteFileWriter fileWriter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(notesRootPath);
        ArgumentNullException.ThrowIfNull(writeLock);
        ArgumentNullException.ThrowIfNull(fileWriter);
        _notesRootPath = notesRootPath;
        _writeLock = writeLock;
        _syncSaveLockWait = syncSaveLockWait;
        _fileWriter = fileWriter;
    }

    public string NotesRootPath => _notesRootPath;

    public event EventHandler<string>? NoteSaved;

    public void EnsureInitialized() => Directory.CreateDirectory(_notesRootPath);

    public Task<IReadOnlyList<NoteListItem>> ListNotesAsync(
        string? searchText,
        NoteSortOrder sortOrder = NoteSortOrder.DateDescending,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<NoteListItem>>(() =>
        {
            EnsureInitialized();
            SweepOrphanedTempFilesOnce();

            var normalizedSearch = searchText?.Trim();
            var results = new List<NoteListItem>();

            foreach (var filePath in Directory.EnumerateFiles(_notesRootPath, "*.md", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A pasted image is stored in the note as a data: URL: megabytes of base64 that
                // would match almost any short word and stand for the summary.
                var content = RemoveDataUrlPayloads(File.ReadAllText(filePath, Utf8NoBom));
                var title = ExtractTitle(filePath, content);
                var relativePath = GetRelativePath(filePath);

                if (!string.IsNullOrWhiteSpace(normalizedSearch)
                    && !ContentContainsSearch(content, normalizedSearch)
                    && title.IndexOf(normalizedSearch, StringComparison.OrdinalIgnoreCase) < 0
                    && relativePath.IndexOf(normalizedSearch, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                results.Add(new NoteListItem(
                    filePath,
                    relativePath,
                    title,
                    ExtractSummary(content),
                    ExtractTags(content),
                    File.GetLastWriteTimeUtc(filePath),
                    File.GetLastWriteTime(filePath).ToString("yyyy-MM-dd HH:mm")));
            }

            IEnumerable<NoteListItem> sorted = sortOrder switch
            {
                NoteSortOrder.DateAscending => results
                    .OrderBy(n => n.LastModifiedUtc)
                    .ThenBy(n => n.RelativePath, StringComparer.OrdinalIgnoreCase),
                NoteSortOrder.NameAscending => results
                    .OrderBy(n => n.Title, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(n => n.LastModifiedUtc),
                NoteSortOrder.NameDescending => results
                    .OrderByDescending(n => n.Title, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(n => n.LastModifiedUtc),
                _ => results
                    .OrderByDescending(n => n.LastModifiedUtc)
                    .ThenBy(n => n.RelativePath, StringComparer.OrdinalIgnoreCase),
            };

            return sorted.ToList();
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes staged note files that a crash left behind, once per service instance, on the
    /// first listing. Best effort: a file that cannot be removed is left for the next start.
    /// </summary>
    private void SweepOrphanedTempFilesOnce()
    {
        if (Interlocked.Exchange(ref _orphanSweepDone, 1) != 0)
        {
            return;
        }

        try
        {
            var threshold = DateTime.UtcNow - OrphanedTempAge;
            foreach (var tempPath in Directory.EnumerateFiles(
                         _notesRootPath, NoteFileWriter.OrphanSearchPattern, SearchOption.AllDirectories))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(tempPath) < threshold)
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    FileLogger.Warn($"Could not remove an orphaned staged note: {ex.GetType().Name} 0x{ex.HResult:X8}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn($"Orphaned staged note sweep failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    public Task<string?> FindNotePathAsync(string noteReference, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(noteReference);

        return Task.Run<string?>(() =>
        {
            EnsureInitialized();

            var titleReference = NormalizeNoteReference(noteReference);
            var pathReference = NormalizeRelativeReference(StripMarkdownExtension(titleReference));
            var fileNameReference = GetReferenceFileName(pathReference);
            var slugifiedFileNameReference = NotesTemplateFactory.SlugifyValue(fileNameReference);
            var slugifiedRelativeReference = SlugifyRelativeReference(pathReference);

            var candidates = EnumerateLookupCandidates(cancellationToken)
                .OrderBy(candidate => candidate.RelativePathWithoutExtension, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Accent-insensitive title match (e.g., [[Procedure]] finds "Procédure")
            return candidates.FirstOrDefault(candidate =>
                    string.Equals(candidate.Title, titleReference, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        NotesTemplateFactory.RemoveDiacritics(candidate.Title),
                        NotesTemplateFactory.RemoveDiacritics(titleReference),
                        StringComparison.OrdinalIgnoreCase))?.FilePath
                ?? candidates.FirstOrDefault(candidate =>
                    string.Equals(candidate.FileNameWithoutExtension, fileNameReference, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.FileNameWithoutExtension, slugifiedFileNameReference, StringComparison.OrdinalIgnoreCase))?.FilePath
                ?? candidates.FirstOrDefault(candidate =>
                    string.Equals(candidate.RelativePathWithoutExtension, pathReference, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.RelativePathWithoutExtension, slugifiedRelativeReference, StringComparison.OrdinalIgnoreCase))?.FilePath;
        }, cancellationToken);
    }

    public async Task<string> ResolveOrCreateNoteAsync(string noteReference, CancellationToken cancellationToken = default)
    {
        var existingPath = await FindNotePathAsync(noteReference, cancellationToken).ConfigureAwait(false);
        if (existingPath is not null)
        {
            return existingPath;
        }

        return await CreateLinkedNoteAsync(noteReference, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> CreateNoteAsync(
        NoteTemplateKind templateKind,
        ToolContext? context,
        Heimdall.Core.Localization.LocalizationManager? localizer = null,
        CancellationToken cancellationToken = default)
    {
        EnsureInitialized();

        var nowLocal = DateTime.Now;
        var draft = NotesTemplateFactory.Create(templateKind, context, nowLocal, localizer);
        var desiredPath = Path.Combine(_notesRootPath, draft.RelativePath);

        // The daily note of a day is opened, not duplicated: that check and the unique-path
        // pick are made under the write lock, so two creations cannot choose the same path.
        return await WriteNewNoteLockedAsync(
                desiredPath,
                draft.Content,
                reuseExisting: templateKind == NoteTemplateKind.Daily,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public string CreateFolder(string folderName, string? parentFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        var sanitized = SanitizeFileName(folderName);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            throw new ArgumentException("Invalid folder name.", nameof(folderName));
        }

        var parent = parentFolder ?? _notesRootPath;
        ValidatePathWithinRoot(Path.Combine(parent, "x"));
        var folderPath = Path.Combine(parent, sanitized);
        Directory.CreateDirectory(folderPath);
        return folderPath;
    }

    public async Task<string> MoveNoteToFolderAsync(string filePath, string targetFolder, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);
        ValidatePathWithinRoot(Path.Combine(targetFolder, "x"));

        var fileName = Path.GetFileName(filePath);
        string newPath;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            newPath = GetUniquePath(Path.Combine(targetFolder, fileName));
            Directory.CreateDirectory(targetFolder);
            File.Move(filePath, newPath);
        }
        finally
        {
            _writeLock.Release();
        }

        RemoveEmptyDirectories(Path.GetDirectoryName(filePath));
        return newPath;
    }

    public async Task<string> LoadNoteAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);

        cancellationToken.ThrowIfCancellationRequested();
        EnsureInitialized();

        if (!File.Exists(filePath))
        {
            return string.Empty;
        }

        return await File.ReadAllTextAsync(filePath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
    }

    public bool NoteExists(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);
        return File.Exists(filePath);
    }

    public Task SaveNoteAsync(string filePath, string content, CancellationToken cancellationToken = default)
        => SaveNoteCoreAsync(filePath, content, guard: null, cancellationToken);

    public Task<string> SaveNoteAsync(
        string filePath,
        string content,
        NoteWriteGuard guard,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return SaveNoteCoreAsync(filePath, content, guard, cancellationToken);
    }

    private async Task<string> SaveNoteCoreAsync(
        string filePath,
        string content,
        NoteWriteGuard? guard,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);

        var targetPath = filePath;
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (guard?.ExpectedContent is not null)
            {
                var onDisk = await ReadForGuardAsync(filePath, cancellationToken).ConfigureAwait(false);
                targetPath = ResolveWriteTarget(filePath, onDisk, content ?? string.Empty, guard);
            }

            var directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await _fileWriter.WriteAsync(targetPath, content ?? string.Empty, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }

        NoteSaved?.Invoke(this, targetPath);
        return targetPath;
    }

    /// <summary>
    /// Synchronous save for use in <see cref="IToolView.CanClose"/> and
    /// <see cref="IDisposable.Dispose"/>, which cannot be async.
    /// </summary>
    /// <remarks>
    /// A wait that expires is reported, not swallowed: returning normally let the Notes tab
    /// mark the note clean and close, and the last edits were lost without a word.
    /// </remarks>
    public bool SaveNote(string filePath, string content)
        => SaveNoteCore(filePath, content, guard: null, out _);

    public bool SaveNote(string filePath, string content, NoteWriteGuard guard, out string writtenPath)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return SaveNoteCore(filePath, content, guard, out writtenPath);
    }

    private bool SaveNoteCore(string filePath, string content, NoteWriteGuard? guard, out string writtenPath)
    {
        writtenPath = filePath;
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);

        if (!_writeLock.Wait(_syncSaveLockWait))
        {
            FileLogger.Warn("SaveNote timed out waiting for write lock");
            return false;
        }

        try
        {
            if (guard?.ExpectedContent is not null)
            {
                var onDisk = ReadForGuard(filePath);
                writtenPath = ResolveWriteTarget(filePath, onDisk, content ?? string.Empty, guard);
            }

            var directory = Path.GetDirectoryName(writtenPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _fileWriter.Write(writtenPath, content ?? string.Empty);
        }
        finally
        {
            _writeLock.Release();
        }

        NoteSaved?.Invoke(this, writtenPath);
        return true;
    }

    public async Task DeleteNoteAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        finally
        {
            _writeLock.Release();
        }

        RemoveEmptyDirectories(Path.GetDirectoryName(filePath));
    }

    public async Task<string> RenameNoteAsync(string filePath, string newName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        ValidatePathWithinRoot(filePath);

        var desiredTitle = StripMarkdownExtension(newName).Trim();
        var sanitized = SanitizeFileName(newName);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            throw new ArgumentException("Invalid file name.", nameof(newName));
        }

        if (!sanitized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            sanitized += ".md";
        }

        var directory = Path.GetDirectoryName(filePath) ?? _notesRootPath;
        var newPath = Path.Combine(directory, sanitized);
        ValidatePathWithinRoot(newPath);

        if (string.Equals(filePath, newPath, StringComparison.Ordinal))
        {
            return filePath;
        }

        var caseOnlyRename = string.Equals(filePath, newPath, StringComparison.OrdinalIgnoreCase);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var content = File.ReadAllText(filePath, Utf8NoBom);
            if (caseOnlyRename)
            {
                MoveViaTemporaryName(filePath, newPath, directory);
            }
            else
            {
                newPath = GetUniquePath(newPath);
                File.Move(filePath, newPath);
            }

            var updatedContent = UpdatePrimaryHeading(content, desiredTitle);
            if (!string.Equals(updatedContent, content, StringComparison.Ordinal))
            {
                _fileWriter.Write(newPath, updatedContent);
            }
        }
        finally
        {
            _writeLock.Release();
        }

        return newPath;
    }

    public async Task<string> DuplicateNoteAsync(string filePath, CancellationToken cancellationToken = default)
        => await DuplicateNoteAsync(filePath, "Copy", cancellationToken).ConfigureAwait(false);

    public async Task<string> DuplicateNoteAsync(string filePath, string duplicateLabel, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ValidatePathWithinRoot(filePath);

        var content = await LoadNoteAsync(filePath, cancellationToken).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(filePath) ?? _notesRootPath;
        var baseName = Path.GetFileNameWithoutExtension(filePath);
        var fileSuffix = NotesTemplateFactory.SlugifyValue(duplicateLabel);
        if (string.IsNullOrWhiteSpace(fileSuffix))
        {
            fileSuffix = "copy";
        }

        var desiredPath = Path.Combine(directory, $"{baseName}-{fileSuffix}.md");
        var desiredTitle = BuildDuplicatedTitle(ExtractTitle(filePath, content), duplicateLabel);
        var duplicatedContent = UpdatePrimaryHeading(content, desiredTitle);

        return await WriteNewNoteLockedAsync(desiredPath, duplicatedContent, reuseExisting: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public string GetRelativePath(string filePath)
        => Path.GetRelativePath(_notesRootPath, filePath).Replace('\\', '/');

    public bool IsUnderNotesRoot(string filePath)
    {
        var fullRoot = Path.GetFullPath(_notesRootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullFile = Path.GetFullPath(filePath);

        return fullFile.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fullFile, fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private void ValidatePathWithinRoot(string filePath)
    {
        if (!IsUnderNotesRoot(filePath))
        {
            throw new UnauthorizedAccessException(
                $"Path '{filePath}' is outside the notes directory.");
        }
    }

    /// <summary>
    /// The text a guarded save compares with, or null when the file is gone. A file another
    /// program holds for a moment is waited for as long as the publish step would.
    /// </summary>
    private static string? ReadForGuard(string filePath)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(filePath))
                {
                    return null;
                }

                using var reader = OpenForGuard(filePath);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (NoteFileWriter.IsTransient(ex)
                                       && attempt < NoteFileWriter.RetryDelays.Count)
            {
                Thread.Sleep(NoteFileWriter.RetryDelays[attempt]);
            }
        }
    }

    /// <inheritdoc cref="ReadForGuard"/>
    private static async Task<string?> ReadForGuardAsync(string filePath, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(filePath))
                {
                    return null;
                }

                using var reader = OpenForGuard(filePath);
                return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (NoteFileWriter.IsTransient(ex)
                                       && attempt < NoteFileWriter.RetryDelays.Count)
            {
                await Task.Delay(NoteFileWriter.RetryDelays[attempt], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Shares everything, so a program that holds the note open does not block the read.</summary>
    private static StreamReader OpenForGuard(string filePath) =>
        new(new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            Utf8NoBom);

    /// <summary>
    /// The path a guarded save writes: the note itself when the file holds what the writer
    /// expects, else a second note beside it.
    /// </summary>
    /// <param name="onDisk">The text of the file, or null when it is gone.</param>
    /// <remarks>Callers hold the write lock: the check and the write must not be split.</remarks>
    private string ResolveWriteTarget(string filePath, string? onDisk, string content, NoteWriteGuard guard)
    {
        if (onDisk is not null
            && (IsSameText(onDisk, guard.ExpectedContent)
                || IsSameText(onDisk, content)
                || IsSameText(onDisk, guard.PendingContent)))
        {
            return filePath;
        }

        var suffix = NotesTemplateFactory.SlugifyValue(guard.ConflictLabel);
        if (string.IsNullOrWhiteSpace(suffix))
        {
            suffix = FallbackConflictSuffix;
        }

        var directory = Path.GetDirectoryName(filePath) ?? _notesRootPath;
        var baseName = Path.GetFileNameWithoutExtension(filePath);
        var preferred = Path.Combine(directory, $"{baseName}-{suffix}.md");
        return FindSecondNoteHolding(preferred, content, guard.PendingContent) ?? GetUniquePath(preferred);
    }

    /// <summary>
    /// The second note that a write by the same writer already made, among the names
    /// <see cref="GetUniquePath"/> gives, or null. A tab closed while its conflicting save is
    /// still completing would otherwise write the same text to two of them.
    /// </summary>
    private static string? FindSecondNoteHolding(string preferred, string content, string? pendingContent)
    {
        var directory = Path.GetDirectoryName(preferred)!;
        var name = Path.GetFileNameWithoutExtension(preferred);
        var candidate = preferred;
        for (var index = 2; File.Exists(candidate); index++)
        {
            var onDisk = ReadCandidate(candidate);
            if (onDisk is not null && (IsSameText(onDisk, content) || IsSameText(onDisk, pendingContent)))
            {
                return candidate;
            }

            candidate = Path.Combine(directory, $"{name}-{index}{Path.GetExtension(preferred)}");
        }

        return null;
    }

    /// <summary>
    /// The text of an older second note, or null when it cannot be read. Such a note is passed
    /// over and the save goes on to a free name: it must not fail for a file it would not write.
    /// Read once, since the only thing lost by not waiting is reusing that note.
    /// </summary>
    private static string? ReadCandidate(string filePath)
    {
        try
        {
            using var reader = OpenForGuard(filePath);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (NoteFileWriter.IsTransient(ex))
        {
            FileLogger.Warn($"An older second note could not be read: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return null;
        }
    }

    /// <summary>
    /// True when the file holds <paramref name="text"/>, as it is or as it reads back once
    /// written: a leading byte order mark is stripped and an unpaired surrogate replaced, so the
    /// writer's own text would otherwise look like someone else's.
    /// </summary>
    private static bool IsSameText(string onDisk, string? text)
    {
        if (text is null)
        {
            return false;
        }

        if (string.Equals(onDisk, text, StringComparison.Ordinal))
        {
            return true;
        }

        var readBack = Utf8NoBom.GetString(Utf8NoBom.GetBytes(text));
        if (readBack.StartsWith(ByteOrderMark))
        {
            readBack = readBack[1..];
        }

        return string.Equals(onDisk, readBack, StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates a note at <paramref name="desiredPath"/> or, when that name is taken, at the next
    /// free one, picking the path and writing under one write lock: two creations racing for
    /// the same name get distinct files instead of one overwriting the other.
    /// </summary>
    /// <param name="reuseExisting">True returns an existing file at the desired path untouched.</param>
    private async Task<string> WriteNewNoteLockedAsync(
        string desiredPath,
        string content,
        bool reuseExisting,
        CancellationToken cancellationToken)
    {
        ValidatePathWithinRoot(desiredPath);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (reuseExisting && File.Exists(desiredPath))
            {
                return desiredPath;
            }

            var targetPath = GetUniquePath(desiredPath);
            var directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await _fileWriter.WriteAsync(targetPath, content ?? string.Empty, cancellationToken)
                .ConfigureAwait(false);
            return targetPath;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Renames a file to a name that differs only by letter case. The file system compares names
    /// ignoring case, so the move goes through a temporary name in the same folder; if the second
    /// move fails the original name is restored so the note is never lost.
    /// </summary>
    private static void MoveViaTemporaryName(string filePath, string newPath, string directory)
    {
        var temporaryPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + TemporaryRenameExtension);
        File.Move(filePath, temporaryPath);
        try
        {
            File.Move(temporaryPath, newPath);
        }
        catch
        {
            try
            {
                File.Move(temporaryPath, filePath);
            }
            catch (Exception restoreEx)
            {
                FileLogger.Error(
                    $"Case-only note rename: restoring the original name failed: {restoreEx.GetType().Name} 0x{restoreEx.HResult:X8}");
            }

            throw;
        }
    }

    /// <remarks>Callers hold the write lock: the pick and the write that follows must not be split.</remarks>
    private string GetUniquePath(string targetPath)
    {
        if (!File.Exists(targetPath))
        {
            return targetPath;
        }

        var directory = Path.GetDirectoryName(targetPath) ?? _notesRootPath;
        var fileName = Path.GetFileNameWithoutExtension(targetPath);
        var extension = Path.GetExtension(targetPath);

        for (var index = 2; index < 1000; index++)
        {
            var candidate = Path.Combine(directory, $"{fileName}-{index}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{fileName}-{DateTime.Now:HHmmssfff}{extension}");
    }

    private void RemoveEmptyDirectories(string? startDirectory)
    {
        var current = startDirectory;
        while (!string.IsNullOrEmpty(current)
            && current.StartsWith(_notesRootPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(current, _notesRootPath, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.EnumerateFileSystemEntries(current).Any())
            {
                break;
            }

            Directory.Delete(current);
            current = Path.GetDirectoryName(current);
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sanitized.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        var result = sanitized.ToString().Trim().Trim('.');
        return result.Contains("..", StringComparison.Ordinal) ? string.Empty : result;
    }

    /// <summary>
    /// Whether the note's text holds the search text. A note saved by the editor before it wrote
    /// [[X]] unescaped holds \[\[X]]; a search for [[X]] finds it as well.
    /// </summary>
    internal static bool ContentContainsSearch(string content, string search)
    {
        if (content.Contains(search, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return search.Contains(EscapableBracket)
            && content.Replace(EscapedBracket, EscapableBracket, StringComparison.Ordinal)
                .Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The text without the base64 payload of its data: URLs, for searching and summarizing.
    /// The file is not touched.
    /// </summary>
    internal static string RemoveDataUrlPayloads(string content)
    {
        StringBuilder? kept = null;
        var copied = 0;
        var from = 0;
        int start;
        while ((start = content.IndexOf(DataUrlScheme, from, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            from = start + DataUrlScheme.Length;
            var header = content.AsSpan(from, Math.Min(MaxDataUrlHeaderLength, content.Length - from));
            var marker = header.IndexOf(Base64Marker, StringComparison.OrdinalIgnoreCase);
            if (marker < 0 || header[..marker].ContainsAny(' ', '\r', '\n'))
            {
                continue;
            }

            var payload = from + marker + Base64Marker.Length;
            var length = content.AsSpan(payload).IndexOfAnyExcept(Base64Characters);
            from = length < 0 ? content.Length : payload + length;
            (kept ??= new StringBuilder()).Append(content, copied, payload - copied);
            copied = from;
        }

        return kept is null ? content : kept.Append(content, copied, content.Length - copied).ToString();
    }

    /// <summary>The first level 1 heading of the note, else its file name.</summary>
    internal static string ExtractTitle(string filePath, string content)
    {
        string[] lines = content.Split('\n');
        int index = FindPrimaryHeadingLine(lines);
        return index < 0
            ? Path.GetFileNameWithoutExtension(filePath)
            : lines[index].Trim()[HeadingPrefix.Length..].Trim();
    }

    /// <summary>
    /// The index of the first level 1 heading outside a fenced code block, or -1: a comment of a
    /// script is not the title of the note, and must never be rewritten as one.
    /// </summary>
    private static int FindPrimaryHeadingLine(string[] lines)
    {
        char fence = default;
        int fenceLength = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            // Code by its indentation alone: neither a heading nor a fence.
            if (IsIndentedCode(lines[i]))
            {
                continue;
            }

            string line = lines[i].Trim();
            char first = line.Length > 0 ? line[0] : default;
            int run = first is '`' or '~' ? line.Length - line.TrimStart(first).Length : 0;

            if (fenceLength > 0)
            {
                // A fence closes on its own character, at least as long, with nothing after it.
                if (first == fence && run >= fenceLength && run == line.Length)
                {
                    fenceLength = 0;
                }
            }
            else if (run >= MinimumFenceLength && (first == '~' || line.IndexOf(first, run) < 0))
            {
                fence = first;
                fenceLength = run;
            }
            else if (line.StartsWith(HeadingPrefix, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsIndentedCode(string line)
    {
        int spaces = line.Length - line.TrimStart(' ').Length;
        return spaces >= IndentedCodeColumns || (spaces < line.Length && line[spaces] == '\t');
    }

    private static string BuildDuplicatedTitle(string title, string duplicateLabel)
    {
        var normalizedLabel = string.IsNullOrWhiteSpace(duplicateLabel) ? "Copy" : duplicateLabel.Trim();
        return $"{title} ({normalizedLabel})";
    }

    private static string UpdatePrimaryHeading(string content, string newTitle)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(newTitle))
        {
            return content;
        }

        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n');

        var index = FindPrimaryHeadingLine(lines);
        if (index < 0)
        {
            return content;
        }

        var rawLine = lines[index];
        var indentation = rawLine[..(rawLine.Length - rawLine.TrimStart().Length)];
        lines[index] = $"{indentation}{HeadingPrefix}{newTitle}";

        // A final newline is the last, empty element of the split: the join restores it.
        var updated = string.Join('\n', lines);
        return newline == "\r\n"
            ? updated.Replace("\n", "\r\n", StringComparison.Ordinal)
            : updated;
    }

    private static string ExtractSummary(string content)
    {
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line)
                || line.StartsWith("#", StringComparison.Ordinal)
                || line.StartsWith(">", StringComparison.Ordinal)
                || line.StartsWith("```", StringComparison.Ordinal)
                || ImageOnlyLine.IsMatch(line))
            {
                continue;
            }

            return line.Length <= 120 ? line : $"{line[..117]}...";
        }

        return string.Empty;
    }

    private async Task<string> CreateLinkedNoteAsync(string noteReference, CancellationToken cancellationToken)
    {
        var title = StripMarkdownExtension(NormalizeNoteReference(noteReference));
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Invalid note reference.", nameof(noteReference));
        }

        var fileName = NotesTemplateFactory.SlugifyValue(title);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Invalid note reference.", nameof(noteReference));
        }

        var desiredPath = Path.Combine(_notesRootPath, $"{fileName}.md");
        var content = new StringBuilder()
            .AppendLine($"# {title}")
            .AppendLine()
            .ToString();

        return await WriteNewNoteLockedAsync(desiredPath, content, reuseExisting: false, cancellationToken)
            .ConfigureAwait(false);
    }

    private IEnumerable<NoteLookupCandidate> EnumerateLookupCandidates(CancellationToken cancellationToken)
    {
        foreach (var filePath in Directory.EnumerateFiles(_notesRootPath, "*.md", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var content = File.ReadAllText(filePath, Utf8NoBom);
            var relativePath = GetRelativePath(filePath);

            yield return new NoteLookupCandidate(
                filePath,
                ExtractTitle(filePath, content),
                Path.GetFileNameWithoutExtension(filePath),
                StripMarkdownExtension(relativePath));
        }
    }

    private static IReadOnlyList<string> ExtractTags(string content)
    {
        var uniqueTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tags = new List<string>();

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!TryGetMetadataPayload(line, out var payload)
                || !payload.StartsWith("tags:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var tag in payload["tags:".Length..]
                         .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (uniqueTags.Add(tag))
                {
                    tags.Add(tag);
                }
            }
        }

        return tags;
    }

    private static bool TryGetMetadataPayload(string line, out string payload)
    {
        payload = string.Empty;
        if (!line.StartsWith(">", StringComparison.Ordinal))
        {
            return false;
        }

        var value = line.Length > 1 && line[1] == ' '
            ? line[2..]
            : line[1..];

        payload = value.Trim();
        return payload.Length > 0;
    }

    private static string NormalizeNoteReference(string noteReference)
        => noteReference.Trim();

    private static string NormalizeRelativeReference(string noteReference)
        => noteReference.Replace('\\', '/').Trim().Trim('/');

    private static string StripMarkdownExtension(string value)
        => value.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? value[..^3]
            : value;

    private static string GetReferenceFileName(string pathReference)
        => pathReference.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? pathReference;

    private static string SlugifyRelativeReference(string pathReference)
    {
        if (string.IsNullOrWhiteSpace(pathReference))
        {
            return string.Empty;
        }

        return string.Join(
            '/',
            pathReference
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(NotesTemplateFactory.SlugifyValue)
                .Where(segment => segment.Length > 0));
    }
}
