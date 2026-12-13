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

namespace Heimdall.Core.Utilities;

/// <summary>
/// Converts Win32 extended-length paths returned by handle-resolution APIs back to plain drive or
/// UNC paths accepted by shells and external tools.
/// </summary>
public static class ExtendedLengthPath
{
    private const string ExtendedPathPrefix = @"\\?\";

    private const string ExtendedUncPrefix = @"\\?\UNC\";

    /// <summary>
    /// Removes <c>\\?\</c> from a drive path and converts <c>\\?\UNC\</c> to the plain UNC form
    /// (<c>\\server\share\...</c>). Paths without an extended-length prefix are returned unchanged.
    /// </summary>
    public static string Strip(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (path.StartsWith(ExtendedUncPrefix, StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[ExtendedUncPrefix.Length..];

        return path.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal)
            ? path[ExtendedPathPrefix.Length..]
            : path;
    }
}
