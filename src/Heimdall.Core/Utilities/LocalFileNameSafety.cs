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
/// Decides whether one remote entry name can become a local Windows file name without changing
/// meaning, and cleans a name that cannot.
/// </summary>
/// <remarks>
/// A colon names an alternate data stream, a trailing dot or space is dropped by Win32 so the
/// file lands under another name, and a device stem (<c>aux.c</c>) opens a device instead of a
/// file. The device rules match the ones recipe values are checked against.
/// </remarks>
public static class LocalFileNameSafety
{
    private const char Replacement = '_';

    private const int FirstPrintableChar = 0x20;

    private const int MaxDeviceNameDigit = 9;

    private const string ForbiddenChars = "<>:\"/\\|?*";

    private const string SuperscriptDigits = "\u00B9\u00B2\u00B3";

    private static readonly string[] DeviceNames =
    [
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
    ];

    private static readonly string[] NumberedDeviceNames = ["COM", "LPT"];

    /// <summary>True when the single entry name is safe to use as a local Windows file name.</summary>
    public static bool IsSafe(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        foreach (char c in name)
        {
            if (IsForbidden(c))
                return false;
        }

        return !HasTrailingDotOrSpace(name) && !IsDeviceName(name);
    }

    /// <summary>A name that passes <see cref="IsSafe"/>, as close to the given one as possible.</summary>
    public static string Sanitize(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return Replacement.ToString();

        char[] chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (IsForbidden(chars[i]))
                chars[i] = Replacement;
        }

        string cleaned = new(chars);
        if (HasTrailingDotOrSpace(cleaned))
            cleaned += Replacement;

        if (IsDeviceName(cleaned))
        {
            int dot = cleaned.IndexOf('.', StringComparison.Ordinal);
            int stemEnd = (dot < 0 ? cleaned : cleaned[..dot]).TrimEnd(' ').Length;
            cleaned = cleaned.Insert(stemEnd, Replacement.ToString());
        }

        return cleaned;
    }

    private static bool IsForbidden(char c)
        => c < FirstPrintableChar || ForbiddenChars.Contains(c, StringComparison.Ordinal);

    private static bool HasTrailingDotOrSpace(string name) => name[^1] is '.' or ' ';

    private static bool IsDeviceName(string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');

        foreach (string device in DeviceNames)
        {
            if (string.Equals(stem, device, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (string prefix in NumberedDeviceNames)
        {
            if (stem.Length == prefix.Length + 1
                && stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && IsDeviceDigit(stem[^1]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDeviceDigit(char c)
        => c is >= '1' and <= (char)('0' + MaxDeviceNameDigit)
            || SuperscriptDigits.Contains(c, StringComparison.Ordinal);
}
