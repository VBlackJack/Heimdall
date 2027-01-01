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

using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Services;

/// <summary>
/// What a note file may hold for a save to replace it. Anything else was written by someone else
/// (another tab, another program) and is kept: the save goes to a second note instead.
/// </summary>
/// <param name="ExpectedContent">The text the writer last read or wrote; null skips the check.</param>
/// <param name="ConflictLabel">Names the second note, after the name of the first.</param>
/// <param name="PendingContent">
/// The text of a write by the same writer that is still in flight and may already be on disk.
/// </param>
public sealed record NoteWriteGuard(string? ExpectedContent, string ConflictLabel, string? PendingContent = null);

/// <summary>
/// Narrow storage contract consumed by <c>NotesToolViewModel</c> and the
/// remaining view-side NotesTool plumbing.
/// </summary>
public interface INotesStorageService
{
    string NotesRootPath { get; }

    void EnsureInitialized();

    /// <summary>
    /// Raised with the path a save has written, on the thread that wrote it, so another tab
    /// holding that note can read it again.
    /// </summary>
    event EventHandler<string>? NoteSaved;

    Task<IReadOnlyList<NoteListItem>> ListNotesAsync(
        string? searchText,
        NoteSortOrder sortOrder = NoteSortOrder.DateDescending,
        CancellationToken cancellationToken = default);

    Task<string> ResolveOrCreateNoteAsync(string noteReference, CancellationToken cancellationToken = default);

    Task<string> CreateNoteAsync(
        NoteTemplateKind templateKind,
        ToolContext? context,
        LocalizationManager? localizer = null,
        CancellationToken cancellationToken = default);

    string CreateFolder(string folderName, string? parentFolder = null);

    Task<string> MoveNoteToFolderAsync(string filePath, string targetFolder, CancellationToken cancellationToken = default);

    Task<string> LoadNoteAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>Whether a note file is still there: loading a missing one gives an empty text.</summary>
    bool NoteExists(string filePath);

    /// <summary>
    /// Writes a note, unless the file was changed, moved or removed since the writer last saw it:
    /// the content then goes to a second note beside it and the file is left as it is.
    /// </summary>
    /// <returns>The path that was written: <paramref name="filePath"/> or the second note.</returns>
    Task<string> SaveNoteAsync(
        string filePath,
        string content,
        NoteWriteGuard guard,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Synchronous save for the close and dispose paths, which cannot await. Guarded like
    /// <see cref="SaveNoteAsync"/>.
    /// </summary>
    /// <returns>
    /// False when the note was not written because another write held the lock past the
    /// wait: the caller must keep the note dirty rather than report it saved.
    /// </returns>
    bool SaveNote(string filePath, string content, NoteWriteGuard guard, out string writtenPath);

    Task DeleteNoteAsync(string filePath, CancellationToken cancellationToken = default);

    Task<string> RenameNoteAsync(string filePath, string newName, CancellationToken cancellationToken = default);

    Task<string> DuplicateNoteAsync(string filePath, string duplicateLabel, CancellationToken cancellationToken = default);

    string GetRelativePath(string filePath);

    bool IsUnderNotesRoot(string filePath);
}
