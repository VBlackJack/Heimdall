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
using System.Reflection;
using Heimdall.Core.Localization;

namespace Heimdall.App.Services;

/// <summary>The family of a file or folder failure, as far as the user can act on it.</summary>
internal enum FileFailureKind
{
    DiskFull,
    AccessDenied,
    InUse,
    NotFound,
    InvalidName,
    NetworkUnavailable,
    Other,
}

/// <summary>
/// The sentence a toolbox status line shows when a file operation throws: the family of the
/// failure in the user's language, or the exception type and HResult for anything unrecognised.
/// Never the exception's own message, which is framework text in English and can name a path
/// the user did not choose.
/// </summary>
public static class FileFailureText
{
    // An HRESULT built from a Win32 error code carries this facility in its high word.
    private const uint Win32HResultFacility = 0x80070000;

    private const uint HighWordMask = 0xFFFF0000;

    private const uint LowWordMask = 0x0000FFFF;

    // How many wrappers are followed before the exception is given up as unrecognised.
    private const int MaxUnwrapDepth = 4;

    private const int Win32FileNotFound = 2;

    private const int Win32PathNotFound = 3;

    private const int Win32AccessDenied = 5;

    private const int Win32SharingViolation = 32;

    private const int Win32LockViolation = 33;

    // ERROR_HANDLE_DISK_FULL: the disk filled while a handle was open, a second shape of "disk full".
    private const int Win32HandleDiskFull = 39;

    // ERROR_WRITE_PROTECT: the volume or medium is write protected, so access is refused.
    private const int Win32WriteProtect = 19;

    private const int Win32NetworkPathNotFound = 53;

    private const int Win32UnexpectedNetworkError = 59;

    private const int Win32BadNetworkPath = 51;

    private const int Win32NetworkNameDeleted = 64;

    private const int Win32BadNetworkName = 67;

    private const int Win32DiskFull = 112;

    private const int Win32InvalidName = 123;

    private const int Win32BadPathname = 161;

    private const int Win32FileNameExcedRange = 206;

    // ERROR_CONNECTION_UNAVAIL: the mapped network drive is not connected.
    private const int Win32ConnectionUnavailable = 1231;

    private const string DiskFullKey = "SftpErrorLocalDiskFull";

    private const string AccessDeniedKey = "FileFailureAccessDenied";

    private const string InUseKey = "FileFailureInUse";

    private const string NotFoundKey = "FileFailureNotFound";

    private const string InvalidNameKey = "FileFailureInvalidName";

    private const string NetworkUnavailableKey = "FileFailureNetworkUnavailable";

    private const string OtherKey = "FileFailureOther";

    /// <summary>True when the exception is a cancellation, alone or as the only content of an aggregate.</summary>
    public static bool IsCancellation(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        if (ex is OperationCanceledException)
        {
            return true;
        }

        if (ex is AggregateException aggregate)
        {
            IReadOnlyList<Exception> inner = aggregate.Flatten().InnerExceptions;
            return inner.Count > 0 && inner.All(item => item is OperationCanceledException);
        }

        return false;
    }

    /// <summary>Returns the localized sentence for an exception thrown by a file operation.</summary>
    public static string Describe(Exception ex, LocalizationManager localizer)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(localizer);

        return Classify(ex) switch
        {
            FileFailureKind.DiskFull => localizer[DiskFullKey],
            FileFailureKind.AccessDenied => localizer[AccessDeniedKey],
            FileFailureKind.InUse => localizer[InUseKey],
            FileFailureKind.NotFound => localizer[NotFoundKey],
            FileFailureKind.InvalidName => localizer[InvalidNameKey],
            FileFailureKind.NetworkUnavailable => localizer[NetworkUnavailableKey],
            _ => localizer.Format(OtherKey, $"{ex.GetType().Name} 0x{ex.HResult:X8}"),
        };
    }

    /// <summary>Classifies an exception by its type and its Win32 code, never by its message.</summary>
    internal static FileFailureKind Classify(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return Classify(ex, depth: 0);
    }

    private static FileFailureKind Classify(Exception ex, int depth)
    {
        FileFailureKind own = ClassifyOne(ex);
        if (own != FileFailureKind.Other || depth >= MaxUnwrapDepth)
        {
            return own;
        }

        Exception? inner = ex switch
        {
            TargetInvocationException => ex.InnerException,
            AggregateException aggregate => SingleInner(aggregate),
            _ => ex.InnerException,
        };

        return inner is null ? FileFailureKind.Other : Classify(inner, depth + 1);
    }

    // An aggregate of several failures has no single family: it stays unrecognised.
    private static Exception? SingleInner(AggregateException aggregate)
    {
        IReadOnlyList<Exception> inner = aggregate.Flatten().InnerExceptions;
        return inner.Count == 1 ? inner[0] : null;
    }

    // The not-found types derive from IOException, so the type tests come before the code test.
    private static FileFailureKind ClassifyOne(Exception ex)
    {
        switch (ex)
        {
            case FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException:
                return FileFailureKind.NotFound;
            case PathTooLongException:
                return FileFailureKind.InvalidName;
            case UnauthorizedAccessException:
                return FileFailureKind.AccessDenied;
        }

        // The exact type only: ArgumentNullException and ArgumentOutOfRangeException are not a bad name.
        if (ex.GetType() == typeof(ArgumentException))
        {
            return FileFailureKind.InvalidName;
        }

        return ClassifyWin32Code(ex.HResult);
    }

    private static FileFailureKind ClassifyWin32Code(int hResult)
    {
        uint value = unchecked((uint)hResult);
        if ((value & HighWordMask) != Win32HResultFacility)
        {
            return FileFailureKind.Other;
        }

        return (int)(value & LowWordMask) switch
        {
            Win32FileNotFound or Win32PathNotFound => FileFailureKind.NotFound,
            Win32InvalidName or Win32BadPathname or Win32FileNameExcedRange => FileFailureKind.InvalidName,
            Win32AccessDenied or Win32WriteProtect => FileFailureKind.AccessDenied,
            Win32DiskFull or Win32HandleDiskFull => FileFailureKind.DiskFull,
            Win32SharingViolation or Win32LockViolation => FileFailureKind.InUse,
            Win32BadNetworkPath
                or Win32NetworkPathNotFound
                or Win32UnexpectedNetworkError
                or Win32NetworkNameDeleted
                or Win32BadNetworkName
                or Win32ConnectionUnavailable => FileFailureKind.NetworkUnavailable,
            _ => FileFailureKind.Other,
        };
    }
}
