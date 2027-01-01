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

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Heimdall.Sftp;

namespace Heimdall.App.Services;

/// <summary>
/// Copies one local file through a temporary file beside the target, so the target is either the
/// complete new content or what it was before.
/// </summary>
internal static class LocalFileCopy
{
    private const uint CopyFileFailIfExists = 0x00000001;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorRequestAborted = 1235;

    private const int HResultWin32Facility = unchecked((int)0x80070000);

    private const string DevicePrefix = @"\\?\";
    private const string UncPrefix = @"\\";
    private const string DeviceUncPrefix = @"\\?\UNC\";

    /// <summary>
    /// Copies a file, replacing an existing target only when asked to. A cancellation stops the
    /// copy inside the file and leaves the target as it was.
    /// </summary>
    /// <returns>The previous version that could not be removed and is still on disk, or null.</returns>
    public static string? Copy(string sourcePath, string targetPath, bool overwrite, CancellationToken cancellationToken) =>
        Copy(sourcePath, targetPath, overwrite, cancellationToken, AtomicLocalFile.Replace);

    internal static string? Copy(
        string sourcePath,
        string targetPath,
        bool overwrite,
        CancellationToken cancellationToken,
        Func<string, string, CancellationToken, string?> replace)
    {
        // Refused before the source is copied: the swap would only refuse it afterwards.
        if (overwrite && File.Exists(targetPath) && File.GetAttributes(targetPath).HasFlag(FileAttributes.ReadOnly))
        {
            throw ToException(ErrorAccessDenied);
        }

        string tempPath = AtomicLocalFile.CreateTempPath(targetPath);
        try
        {
            CopyInterruptibly(sourcePath, tempPath, cancellationToken);
            if (overwrite && File.Exists(targetPath))
            {
                return replace(tempPath, targetPath, cancellationToken);
            }
            else
            {
                AtomicLocalFile.Commit(tempPath, targetPath, overwrite: false, cancellationToken);
                return null;
            }
        }
        catch (Exception ex)
        {
            // With nothing at the target, the staged copy is what the user is told to pick up.
            if (ex is not LocalReplaceStrandedException)
            {
                Discard(tempPath);
            }

            throw;
        }
    }

    // File.Copy cannot be stopped; this is the same system copy, with its cancel flag.
    private static void CopyInterruptibly(string sourcePath, string targetPath, CancellationToken cancellationToken)
    {
        IntPtr cancelFlag = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(cancelFlag, 0);
            using CancellationTokenRegistration registration =
                cancellationToken.Register(() => Marshal.WriteInt32(cancelFlag, 1));
            if (CopyFileEx(
                    ToDevicePath(sourcePath),
                    ToDevicePath(targetPath),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    cancelFlag,
                    CopyFileFailIfExists))
            {
                return;
            }

            int error = Marshal.GetLastWin32Error();
            if (error == ErrorRequestAborted)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            throw ToException(error);
        }
        finally
        {
            Marshal.FreeHGlobal(cancelFlag);
        }
    }

    // The exception types and codes File.Copy gives, which the paste reads to decide whether to go on.
    private static Exception ToException(int error)
    {
        string message = new Win32Exception(error).Message;
        return error switch
        {
            ErrorFileNotFound => new FileNotFoundException(message),
            ErrorPathNotFound => new DirectoryNotFoundException(message),
            ErrorAccessDenied => new UnauthorizedAccessException(message),
            _ => new IOException(message, HResultWin32Facility | error),
        };
    }

    // A direct system call does not lift the path length limit as the framework's own calls do.
    private static string ToDevicePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.StartsWith(DevicePrefix, StringComparison.Ordinal))
        {
            return full;
        }

        return full.StartsWith(UncPrefix, StringComparison.Ordinal)
            ? DeviceUncPrefix + full[UncPrefix.Length..]
            : DevicePrefix + full;
    }

    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(
        string existingFileName,
        string newFileName,
        IntPtr progressRoutine,
        IntPtr data,
        IntPtr cancel,
        uint copyFlags);

    private static void Discard(string tempPath)
    {
        // The staged file takes the source's attributes, and a read-only one cannot be deleted.
        if (File.Exists(tempPath))
        {
            File.SetAttributes(tempPath, FileAttributes.Normal);
        }

        AtomicLocalFile.Rollback(tempPath);
    }
}
