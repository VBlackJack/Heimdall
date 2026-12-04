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
/// Gives a downloaded local file the modification time the server listed for it, so a copy does
/// not look newer than the file it came from.
/// </summary>
public static class DownloadedFileTime
{
    /// <summary>
    /// Sets the last-write time of a downloaded file to the time the server listed, when that time
    /// is usable. An unknown time (the Unix epoch or earlier), a time in the future, or a failure to
    /// set it leaves the file with the time of the download.
    /// </summary>
    /// <param name="localPath">The downloaded local file.</param>
    /// <param name="serverLastWriteUtc">The modification time the server listed; its kind is normalized to UTC.</param>
    /// <param name="utcNow">The current UTC time, the upper bound of a usable value.</param>
    /// <returns><see langword="true"/> when the time was applied; otherwise <see langword="false"/>. Never throws.</returns>
    public static bool TryApply(string localPath, DateTime serverLastWriteUtc, DateTime utcNow)
    {
        DateTime value = serverLastWriteUtc.Kind switch
        {
            DateTimeKind.Local => serverLastWriteUtc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(serverLastWriteUtc, DateTimeKind.Utc),
            _ => serverLastWriteUtc,
        };

        if (!(DateTime.UnixEpoch < value && value <= utcNow))
        {
            return false;
        }

        try
        {
            File.SetLastWriteTimeUtc(localPath, value);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentOutOfRangeException or NotSupportedException)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[SftpDownload] could not keep the server modification time ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            return false;
        }
    }
}
