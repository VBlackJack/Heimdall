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

namespace Heimdall.Sftp;

/// <summary>A source file as it was listed when the copy of it was planned.</summary>
/// <param name="Path">The source path of the file.</param>
/// <param name="Size">Its listed size in bytes.</param>
/// <param name="LastModified">Its listed modification time.</param>
public sealed record CopiedSourceFile(string Path, long Size, DateTime LastModified);

/// <summary>
/// Removes from a source exactly what was copied out of it, and nothing else.
/// </summary>
/// <remarks>
/// A recursive delete of the source would reach files the copy never saw: entries a listing hides
/// (FTP), and entries that arrived or changed while the copy ran (any server).
/// </remarks>
public interface IRemoteCopiedTreeDeleter
{
    /// <summary>
    /// Deletes each copied file, then removes each copied directory, deepest first, only when it is
    /// empty. Never lists and never recurses.
    /// </summary>
    /// <param name="filePaths">Source paths of the files that were copied.</param>
    /// <param name="directoryPaths">Source paths of the directories that were copied.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="RemoteCopiedTreeNotRemovedException">
    /// The server refused to remove at least one of them, so the source is still there in part.
    /// </exception>
    Task DeleteCopiedTreeAsync(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string> directoryPaths,
        CancellationToken ct = default);

    /// <summary>
    /// Whether <see cref="DeleteUnchangedCopiedTreeAsync"/> compares each file with its copy, so
    /// that its size and time are worth reading.
    /// </summary>
    bool ComparesWithCopy => false;

    /// <summary>
    /// Like <see cref="DeleteCopiedTreeAsync"/>, and also keeps a file that is no longer as it was
    /// copied. A transport that does not compare removes by path alone.
    /// </summary>
    /// <param name="files">The copied files as listed when the copy was planned.</param>
    /// <param name="directoryPaths">Source paths of the directories that were copied.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="RemoteCopiedTreeNotRemovedException">At least one entry stayed.</exception>
    Task DeleteUnchangedCopiedTreeAsync(
        IReadOnlyList<CopiedSourceFile> files,
        IReadOnlyList<string> directoryPaths,
        CancellationToken ct = default)
        => DeleteCopiedTreeAsync(files.Select(static file => file.Path).ToList(), directoryPaths, ct);
}

/// <summary>
/// Exposes whether a browser can remove exactly what was copied out of it.
/// </summary>
/// <remarks>
/// Asked through this seam rather than by a type test, so that a decorator answers for the browser it
/// wraps and never claims the capability on its own behalf.
/// </remarks>
public interface IRemoteCopiedTreeDeleteCapability
{
    /// <summary>Returns the deleter to use, or <c>null</c> when the browser has none.</summary>
    IRemoteCopiedTreeDeleter? CopiedTreeDeleter { get; }
}

/// <summary>
/// Raised when some of the copied files or directories stayed on the source. The message carries no path.
/// </summary>
public sealed class RemoteCopiedTreeNotRemovedException : IOException
{
    /// <summary>Initializes the failure with the number of entries that stayed.</summary>
    /// <param name="refusedCount">How many files or directories stayed.</param>
    /// <param name="changedCount">How many of them are files kept because they changed.</param>
    public RemoteCopiedTreeNotRemovedException(int refusedCount, int changedCount = 0)
        : base($"{refusedCount} copied files or directories were left on the source.")
    {
        RefusedCount = refusedCount;
        ChangedCount = changedCount;
    }

    /// <summary>Gets how many files or directories stayed.</summary>
    public int RefusedCount { get; }

    /// <summary>
    /// Gets how many of the files that stayed were kept because they are no longer as copied.
    /// </summary>
    public int ChangedCount { get; }
}
