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

using System.Text;

namespace Heimdall.Core.Utilities;

/// <summary>Where the remote file editor stages the files it opens.</summary>
/// <remarks>
/// One definition, read by the code that creates these directories and by the code that
/// sweeps them. Two independent copies of one path is how a sweeper ends up tidying a
/// directory nobody writes to while the real one grows forever.
/// </remarks>
public static class EditorTempPaths
{
    private const string ApplicationFolderName = "Heimdall";

    private const string EditFolderName = "edit";

    /// <summary>
    /// The name of the marker file that says a working directory holds a copy of a save that
    /// never reached the server. The sweeper keeps such a directory longer than an ordinary one.
    /// </summary>
    public const string KeptMarkerFileName = ".heimdall-kept";

    private const int IdentityHexLength = 64;

    /// <summary>The editor's temporary root, one directory per open file beneath it.</summary>
    public static string Root =>
        Path.Combine(Path.GetTempPath(), ApplicationFolderName, EditFolderName);

    /// <summary>
    /// Marks a working directory as holding a kept copy: writes <see cref="KeptMarkerFileName"/>
    /// and sets the directory's write time to now, which is what the sweeper's age is counted from.
    /// </summary>
    /// <param name="directory">The working directory that holds the kept copy.</param>
    /// <param name="identity">
    /// The identity of the kept copy (see <c>KeptCopyIdentity</c>), written as the marker's content.
    /// Null, or anything that is not 64 lowercase hexadecimal characters, writes the legacy empty marker.
    /// </param>
    /// <returns>True when the directory is marked; false when the marker could not be written.</returns>
    /// <remarks>
    /// Never throws, and logs the exception type and its HResult only: a path carries the Windows
    /// account name. A directory that could not be marked is still kept, and is swept by the
    /// ordinary age.
    /// </remarks>
    public static bool TryMarkKept(string? directory, string? identity = null)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        bool marked = false;
        try
        {
            byte[] content = IsWellFormedIdentity(identity) ? Encoding.ASCII.GetBytes(identity!) : [];
            File.WriteAllBytes(Path.Combine(directory, KeptMarkerFileName), content);
            marked = true;
        }
        catch (Exception ex) when (IsMarkFailure(ex))
        {
            LogMarkFailure(ex);
        }

        // Its own attempt: a marker that could not be written must not also leave the directory
        // looking as old as it was, which is what the sweeper's ordinary age would act on.
        try
        {
            Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow);
        }
        catch (Exception ex) when (IsMarkFailure(ex))
        {
            LogMarkFailure(ex);
        }

        return marked;
    }

    /// <summary>Whether a string has the shape of an identity: 64 lowercase hexadecimal characters.</summary>
    /// <param name="value">The string to test.</param>
    public static bool IsWellFormedIdentity(string? value)
    {
        if (value is null || value.Length != IdentityHexLength)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!(c is >= '0' and <= '9' || c is >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads the identity a marker carries.</summary>
    /// <param name="directory">The working directory.</param>
    /// <returns>
    /// The 64 lowercase hexadecimal characters of the marker, or null when there is no marker, it is
    /// empty (a legacy marker), or its content is anything else. Never throws.
    /// </returns>
    public static string? TryReadIdentity(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        try
        {
            string path = Path.Combine(directory, KeptMarkerFileName);
            FileInfo info = new(path);
            if (!info.Exists || info.Length != IdentityHexLength)
            {
                return null;
            }

            string text = Encoding.ASCII.GetString(File.ReadAllBytes(path));
            return IsWellFormedIdentity(text) ? text : null;
        }
        catch (Exception ex) when (IsMarkFailure(ex))
        {
            LogFailure("The marker of a kept editor copy could not be read", ex);
            return null;
        }
    }

    /// <summary>Removes the marker of a working directory.</summary>
    /// <param name="directory">The working directory.</param>
    /// <returns>True when no marker remains; false when it could not be removed. Never throws.</returns>
    public static bool TryUnmark(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        try
        {
            File.Delete(Path.Combine(directory, KeptMarkerFileName));
            return true;
        }
        catch (Exception ex) when (IsMarkFailure(ex))
        {
            LogFailure("The marker of a kept editor copy could not be removed", ex);
            return false;
        }
    }

    private static bool IsMarkFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static void LogMarkFailure(Exception ex)
        => LogFailure("A kept editor copy could not be marked for the longer retention", ex);

    private static void LogFailure(string sentence, Exception ex)
        => Logging.FileLogger.Warn($"{sentence} ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");

    /// <summary>Whether a working directory carries the marker of a kept copy.</summary>
    /// <param name="directory">The working directory.</param>
    public static bool IsMarkedKept(string directory)
        => File.Exists(Path.Combine(directory, KeptMarkerFileName));

    /// <summary>
    /// Creates one working directory under <see cref="Root"/>, restricted on Windows to the
    /// current user, Administrators and SYSTEM.
    /// </summary>
    /// <remarks>
    /// One factory for both editors. The external editor restricted its directory and the inline
    /// editor did not, so a root-owned file read through sudo landed in a directory inheriting the
    /// DACL of the temporary folder, readable by every account that can read it, and stayed there
    /// until the sweeper's retention ran out.
    /// <para>
    /// Fail closed: a directory that cannot be restricted is removed and the call refuses, rather
    /// than returning a directory that would expose whatever is staged in it.
    /// </para>
    /// </remarks>
    /// <exception cref="EditorWorkingDirectoryUnprotectedException">
    /// The directory could not be restricted; nothing was left behind.
    /// </exception>
    public static string CreateWorkingDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return CreateWorkingDirectory(Security.AclEnforcer.SetDirectoryAcl);
        }

        return CreateWorkingDirectory(restrict: null);
    }

    /// <summary>
    /// Creates one working directory under <see cref="Root"/> and restricts it with
    /// <paramref name="restrict"/>, when one is given.
    /// </summary>
    internal static string CreateWorkingDirectory(Action<string>? restrict)
    {
        string directory = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        if (restrict is not null)
        {
            try
            {
                restrict(directory);
            }
            catch (Exception ex)
            {
                Logging.FileLogger.Error(
                    $"Failed to restrict the editor working directory ACL; refusing to stage the file ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
                RemoveUnprotectedDirectory(directory);
                throw new EditorWorkingDirectoryUnprotectedException(ex);
            }
        }

        return directory;
    }

    /// <summary>
    /// Removes a working directory that could not be restricted. It is empty, since nothing is
    /// staged before the restriction; a failure here is logged and left to the startup sweeper.
    /// </summary>
    private static void RemoveUnprotectedDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logging.FileLogger.Warn(
                $"Could not remove the unprotected editor working directory ({ex.GetType().Name}); the startup sweeper will.");
        }
    }
}
