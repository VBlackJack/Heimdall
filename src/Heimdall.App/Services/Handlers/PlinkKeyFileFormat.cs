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
using System.Security;

namespace Heimdall.App.Services.Handlers;

/// <summary>Tells whether a private key file is one Plink can read.</summary>
/// <remarks>
/// Plink reads PuTTY key files only. A file that starts with something else (an OpenSSH or PEM key)
/// makes a retry through Plink fail again, later and with a less useful message than the one the
/// embedded client already produced.
/// </remarks>
internal static class PlinkKeyFileFormat
{
    private const string PuttyHeaderPrefix = "PuTTY-User-Key-File-";
    private const int HeaderReadLimitBytes = 64;
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Whether the file was read and is certainly not a PuTTY key file.
    /// </summary>
    /// <remarks>
    /// Every doubt answers false so the retry is still attempted: an unreadable, empty or short
    /// file is not known to be anything. A UTF-8 byte order mark before the header is skipped.
    /// </remarks>
    /// <param name="path">The configured key file path.</param>
    /// <returns>True only when the first bytes read are long enough and are not a PuTTY header.</returns>
    public static bool IsKnownNotPutty(string path)
    {
        byte[] buffer = new byte[HeaderReadLimitBytes];
        int read;
        try
        {
            using FileStream stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            read = ReadFully(stream, buffer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or SecurityException)
        {
            return false;
        }

        ReadOnlySpan<byte> head = buffer.AsSpan(0, read);
        if (head.StartsWith(Utf8Bom))
        {
            head = head[Utf8Bom.Length..];
        }

        if (head.Length < PuttyHeaderPrefix.Length)
        {
            return false;
        }

        for (int i = 0; i < PuttyHeaderPrefix.Length; i++)
        {
            if (head[i] != PuttyHeaderPrefix[i])
            {
                return true;
            }
        }

        return false;
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }
}
