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

namespace Heimdall.Sftp;

/// <summary>
/// A replacement that ended with nothing at the target. Both files named here are left on disk.
/// </summary>
public sealed class LocalReplaceStrandedException : IOException
{
    /// <summary>Creates the exception, keeping the failure code of what stopped the replacement.</summary>
    public LocalReplaceStrandedException(string finalPath, string? previousPath, string? stagedPath, Exception innerException)
        : base(
            $"The file could not be replaced and is no longer at its place: {finalPath}. "
            + $"Previous version: {previousPath ?? "none"}. New content: {stagedPath ?? "none"}.",
            innerException)
    {
        FinalPath = finalPath;
        PreviousPath = previousPath;
        StagedPath = stagedPath;
        HResult = innerException.HResult;
    }

    /// <summary>The target that is now missing.</summary>
    public string FinalPath { get; }

    /// <summary>Where the previous version is, when one was set aside.</summary>
    public string? PreviousPath { get; }

    /// <summary>Where the new content is, when it is still there.</summary>
    public string? StagedPath { get; }
}

/// <summary>
/// Provides same-directory temp-file writes for atomic local file replacement.
/// </summary>
public static class AtomicLocalFile
{
    /// <summary>
    /// Creates a unique temporary path next to the final destination path.
    /// </summary>
    /// <param name="finalPath">The final file path that will be replaced after a successful write.</param>
    /// <returns>A unique <c>.part</c> path in the same directory as <paramref name="finalPath"/>.</returns>
    public static string CreateTempPath(string finalPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);

        string fileName = Path.GetFileName(finalPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Final path must include a file name.", nameof(finalPath));
        }

        string? directory = Path.GetDirectoryName(finalPath);
        string tempFileName = StagingFileName.Build(fileName, ".part");
        return string.IsNullOrEmpty(directory)
            ? tempFileName
            : Path.Combine(directory, tempFileName);
    }

    /// <summary>
    /// Publishes the completed temporary file, replacing only when explicitly allowed.
    /// </summary>
    /// <remarks>
    /// Retried on a sharing violation. On Windows an antivirus scanner, the search indexer
    /// or a preview handler holds a freshly written file, or the one about to be replaced,
    /// for a moment; a single unretried move turned that moment into a discarded download.
    /// A replaced file held open surfaces as access denied rather than as a sharing
    /// violation, so both are retried; a real permission failure still propagates after the
    /// last attempt.
    /// </remarks>
    public static void Commit(
        string tempPath,
        string finalPath,
        bool overwrite = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tempPath, finalPath, overwrite);
                return;
            }
            catch (IOException ex) when (!overwrite && (File.Exists(finalPath) || Directory.Exists(finalPath)))
            {
                throw new LocalDestinationExistsException(finalPath, ex);
            }
            catch (Exception ex) when (IsTransientMoveFailure(ex) && attempt < CommitRetryDelays.Length)
            {
                WaitBeforeRetry(attempt, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Publishes the completed temporary file over an existing one, which keeps its own access
    /// rights: a plain move would give it those the folder hands to a new file.
    /// </summary>
    /// <remarks>
    /// Retried like <see cref="Commit"/>; on failure the existing file is left as it was. Windows
    /// can fail a replacement after it has already moved the existing file out of the way, so that
    /// file is given a set-aside name to be restored from, and removed only once the swap is done.
    /// While the target is missing a cancellation waits: the file is put back first, or failing
    /// that the complete new content takes its place.
    /// </remarks>
    /// <returns>
    /// The set-aside file that is still on disk, which the caller has to report; null when none is.
    /// </returns>
    /// <exception cref="LocalReplaceStrandedException">Nothing could be put at the target.</exception>
    public static string? Replace(string tempPath, string finalPath, CancellationToken cancellationToken = default) =>
        Replace(tempPath, finalPath, cancellationToken, File.Replace, File.Move, File.Delete);

    internal static string? Replace(
        string tempPath,
        string finalPath,
        CancellationToken cancellationToken,
        Action<string, string, string> swap,
        Action<string, string> move,
        Action<string> delete)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);

        string backupPath = Path.Combine(
            Path.GetDirectoryName(finalPath) ?? string.Empty,
            StagingFileName.Build(Path.GetFileName(finalPath), ".bak"));

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                swap(tempPath, finalPath, backupPath);
                return RemoveSetAside(backupPath, delete);
            }
            catch (Exception ex) when (IsTransientMoveFailure(ex))
            {
                if (!File.Exists(finalPath) && FillMissingTarget(tempPath, finalPath, backupPath, move, ex))
                {
                    return File.Exists(backupPath) ? backupPath : null;
                }

                if (attempt >= CommitRetryDelays.Length)
                {
                    throw;
                }

                WaitBeforeRetry(attempt, cancellationToken);
            }
        }
    }

    // Puts the previous version back when it was set aside; with none to put back, the complete new
    // content takes the empty place, since the caller would otherwise discard the only copy there.
    // The waits ignore cancellation: stopping here would leave nothing at the target. True when the
    // new content is in place; false when the target is as it was, or when no file of this
    // replacement can be seen any more and the failure that led here says more.
    private static bool FillMissingTarget(
        string tempPath,
        string finalPath,
        string backupPath,
        Action<string, string> move,
        Exception failure)
    {
        bool setAside = false;
        for (int attempt = 0; ; attempt++)
        {
            if (File.Exists(finalPath))
            {
                return false;
            }

            if (File.Exists(backupPath))
            {
                setAside = true;
                if (TryMove(move, backupPath, finalPath))
                {
                    return false;
                }
            }
            else if (TryMove(move, tempPath, finalPath))
            {
                return true;
            }

            if (attempt >= CommitRetryDelays.Length)
            {
                break;
            }

            Thread.Sleep(CommitRetryDelays[attempt]);
        }

        if (setAside && TryMove(move, tempPath, finalPath))
        {
            return true;
        }

        string? staged = File.Exists(tempPath) ? tempPath : null;
        if (!setAside && staged is null)
        {
            return false;
        }

        throw new LocalReplaceStrandedException(finalPath, setAside ? backupPath : null, staged, failure);
    }

    private static bool TryMove(Action<string, string> move, string source, string destination)
    {
        try
        {
            move(source, destination);
            return true;
        }
        catch (Exception ex) when (IsTransientMoveFailure(ex))
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"AtomicLocalFile could not fill a missing target ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return false;
        }
    }

    // The replacement is done, so a cancellation has nothing left to stop. A running program or a
    // loaded library can be renamed but not deleted: the path comes back for the caller to say so.
    private static string? RemoveSetAside(string backupPath, Action<string> delete)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(backupPath))
                {
                    delete(backupPath);
                }

                return null;
            }
            catch (Exception ex) when (IsTransientMoveFailure(ex))
            {
                if (attempt >= CommitRetryDelays.Length)
                {
                    Heimdall.Core.Logging.FileLogger.Warn(
                        $"AtomicLocalFile kept a set-aside file ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
                    return backupPath;
                }

                Thread.Sleep(CommitRetryDelays[attempt]);
            }
        }
    }

    private static void WaitBeforeRetry(int attempt, CancellationToken cancellationToken)
    {
        cancellationToken.WaitHandle.WaitOne(CommitRetryDelays[attempt]);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static bool IsTransientMoveFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    /// <summary>Waits between commit attempts; the last failure propagates.</summary>
    private static readonly TimeSpan[] CommitRetryDelays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(150),
        TimeSpan.FromMilliseconds(450),
    ];

    /// <summary>
    /// Removes an abandoned temporary file without touching the final path.
    /// </summary>
    public static void Rollback(string tempPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempPath);

        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"AtomicLocalFile rollback failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
        }
    }
}
