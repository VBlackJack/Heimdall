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

using System.Security.Cryptography;
using System.Text;

namespace Heimdall.Sftp;

/// <summary>
/// Builds the name of a staging file (a <c>.part</c> upload or download, a <c>.bak</c> set-aside
/// copy) so it never goes past the 255-byte component limit of the common file systems.
/// </summary>
/// <remarks>
/// A staging name is the final name plus a GUID token and a suffix, which adds 37 to 38 bytes. A
/// final name of 218 bytes or more therefore produced a staging name every server and Windows
/// refused, and the upload failed before a byte was sent. Past the limit the final name is cut to
/// a run of whole characters and a short fingerprint of the original is added, so two long names
/// with the same beginning keep different staging names. The final name itself is never changed.
/// </remarks>
public static class StagingFileName
{
    /// <summary>The longest file-name component, in UTF-8 bytes, the staging name may have.</summary>
    public const int MaxComponentBytes = 255;

    /// <summary>Marker between the kept prefix and the fingerprint.</summary>
    public const char FingerprintMarker = '~';

    /// <summary>Number of lowercase hex digits of the fingerprint.</summary>
    public const int FingerprintLength = 8;

    /// <summary>Length of the GUID token, as <c>Guid.ToString("N")</c> writes it.</summary>
    private const int TokenLength = 32;

    /// <summary>Separator between the name and the token.</summary>
    private const int SeparatorLength = 1;

    /// <summary>
    /// Builds <c>{name}.{token}{suffix}</c>, shortened when it would exceed the limit.
    /// </summary>
    /// <param name="finalComponent">The last path component of the final name, without a directory.</param>
    /// <param name="suffix">The suffix, such as <c>.part</c> or <c>.bak</c>.</param>
    public static string Build(string finalComponent, string suffix)
    {
        ArgumentException.ThrowIfNullOrEmpty(finalComponent);
        ArgumentException.ThrowIfNullOrEmpty(suffix);

        string token = Guid.NewGuid().ToString("N");
        string stem = TryShortenStem(finalComponent, suffix) ?? finalComponent;
        return $"{stem}.{token}{suffix}";
    }

    /// <summary>
    /// Builds a staging path next to <paramref name="finalRemotePath"/>: the directory part and its
    /// <c>/</c> are kept, only the last component is shortened.
    /// </summary>
    public static string BuildRemotePath(string finalRemotePath, string suffix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalRemotePath);

        int slash = finalRemotePath.LastIndexOf('/');
        string directory = finalRemotePath[..(slash + 1)];
        string component = finalRemotePath[(slash + 1)..];
        return component.Length == 0
            ? $"{finalRemotePath}.{Guid.NewGuid():N}{suffix}"
            : directory + Build(component, suffix);
    }

    /// <summary>
    /// The shortened stem (<c>prefix~fingerprint</c>) a name needs, or <see langword="null"/> when
    /// the name fits and is used as it is.
    /// </summary>
    public static string? TryShortenStem(string finalComponent, string suffix)
    {
        ArgumentNullException.ThrowIfNull(finalComponent);
        ArgumentNullException.ThrowIfNull(suffix);

        int overhead = SeparatorLength + TokenLength + Encoding.UTF8.GetByteCount(suffix);
        if (Encoding.UTF8.GetByteCount(finalComponent) + overhead <= MaxComponentBytes)
        {
            return null;
        }

        int budget = MaxComponentBytes - overhead - 1 - FingerprintLength;
        var prefix = new StringBuilder();
        int used = 0;
        foreach (Rune rune in finalComponent.EnumerateRunes())
        {
            int width = rune.Utf8SequenceLength;
            if (used + width > budget)
            {
                break;
            }

            used += width;
            prefix.Append(rune.ToString());
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(finalComponent));
        string fingerprint = Convert.ToHexStringLower(hash)[..FingerprintLength];
        return $"{prefix}{FingerprintMarker}{fingerprint}";
    }
}
