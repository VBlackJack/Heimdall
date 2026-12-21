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

/// <summary>
/// Removes from a source exactly what was copied out of it, and nothing else.
/// </summary>
/// <remarks>
/// For a transport whose listing can hide entries: a recursive delete of the source would reach
/// files the copy never saw. A browser whose listing shows everything does not need this and keeps
/// <see cref="IRemoteBrowser.DeleteAsync"/>.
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
/// Raised when the server kept some of the copied files or directories. The message carries no path.
/// </summary>
public sealed class RemoteCopiedTreeNotRemovedException : IOException
{
    /// <summary>Initializes the failure with the number of refused removals.</summary>
    /// <param name="refusedCount">How many files or directories the server refused to remove.</param>
    public RemoteCopiedTreeNotRemovedException(int refusedCount)
        : base($"The server refused to remove {refusedCount} copied files or directories.")
    {
        RefusedCount = refusedCount;
    }

    /// <summary>Gets how many files or directories the server refused to remove.</summary>
    public int RefusedCount { get; }
}
