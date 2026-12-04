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
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Services;

/// <summary>Where an earlier copy of a remote file was found when it is opened again.</summary>
internal enum EarlierKeptCopy
{
    /// <summary>No earlier copy was found.</summary>
    None,

    /// <summary>An earlier copy is a marked editor folder kept on this computer.</summary>
    KeptOnComputer,

    /// <summary>An earlier copy is an entry of the encrypted recovered edits.</summary>
    InRecoveredEdits,
}

/// <summary>
/// Looks for an earlier copy of a remote file that was kept when its external editor session ended,
/// so that opening the file again can say so. It reads metadata only, never a copy's text, and
/// restores or deletes nothing.
/// </summary>
/// <remarks>
/// Logs carry an exception type and its HResult: never a path, a host, a profile or a file name.
/// </remarks>
internal static class EarlierKeptCopyFinder
{
    /// <summary>How many editor folders one lookup reads at most.</summary>
    internal const int MaxScannedDirectories = 256;

    /// <summary>Looks for an earlier copy of one remote file; never throws.</summary>
    /// <param name="store">The recovered edits, or null when there are none.</param>
    /// <param name="editRoot">The folder that holds the editor working folders.</param>
    /// <param name="identity">The marker identity of the file, or null when none can be computed.</param>
    /// <param name="profileId">The profile the file is opened from.</param>
    /// <param name="host">The server host.</param>
    /// <param name="remotePath">The remote path of the file.</param>
    /// <param name="now">The current time, for the store's own expiry.</param>
    /// <param name="maxDirectories">How many editor folders to read at most.</param>
    /// <param name="ct">Stops the lookup between two folders.</param>
    /// <returns>Where the copy was found, the recovered edits first, or <see cref="EarlierKeptCopy.None"/>.</returns>
    internal static EarlierKeptCopy Find(
        RecoveredEditStore? store,
        string editRoot,
        string? identity,
        string profileId,
        string host,
        string remotePath,
        DateTimeOffset now,
        int maxDirectories,
        CancellationToken ct)
    {
        try
        {
            if (store is not null && InStore(store, profileId, host, remotePath, now))
            {
                return EarlierKeptCopy.InRecoveredEdits;
            }

            return identity is not null && InFolders(editRoot, identity, maxDirectories, ct)
                ? EarlierKeptCopy.KeptOnComputer
                : EarlierKeptCopy.None;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Earlier kept copy lookup failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return EarlierKeptCopy.None;
        }
    }

    private static bool InStore(RecoveredEditStore store, string profileId, string host, string remotePath, DateTimeOffset now)
    {
        foreach (RecoveredEditEntry entry in store.List(now))
        {
            if (string.Equals(entry.ProfileId, profileId, StringComparison.Ordinal)
                && string.Equals(entry.Host, host, StringComparison.Ordinal)
                && string.Equals(entry.RemotePath, remotePath, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InFolders(string editRoot, string identity, int maxDirectories, CancellationToken ct)
    {
        if (!Directory.Exists(editRoot))
        {
            return false;
        }

        byte[] wanted = Encoding.ASCII.GetBytes(identity);
        foreach (string directory in Directory.EnumerateDirectories(editRoot).Take(maxDirectories))
        {
            ct.ThrowIfCancellationRequested();
            string? found = EditorTempPaths.TryReadIdentity(directory);
            if (found is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(found), wanted))
            {
                return true;
            }
        }

        return false;
    }
}
