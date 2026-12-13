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
using System.Text.RegularExpressions;

namespace Heimdall.Core.Logging;

/// <summary>
/// Masks the account segment of the paths found in a log line: a home directory names the
/// person who owns it, and the no-username rule of the logs covers paths too. The rest of the
/// path is kept, so the line stays useful for diagnosis.
/// </summary>
/// <remarks>
/// <para>
/// Local Windows paths (case-insensitive): the current profile becomes
/// <c>%USERPROFILE%</c>, the account segment of any other <c>X:\Users\name</c> (or UNC form)
/// becomes <c>&lt;user&gt;</c>, and a path segment equal to the current user name becomes
/// <c>%USERNAME%</c>. Remote POSIX paths (case-sensitive): <c>/home/name</c>,
/// <c>/Users/name</c> and <c>~name</c> become <c>~</c>. <c>/root</c> is not a personal name and
/// stays.
/// </para>
/// <para>
/// Never throws and never drops a line. The pattern rules run under a match timeout; if one
/// fails, the line keeps the result of the literal (non-regex) rules, and if even those fail
/// a plain case-insensitive replace of the profile and the user name is applied. The masker
/// never adds a line break.
/// </para>
/// </remarks>
public static class LogPathMasker
{
    private const string ProfileToken = "%USERPROFILE%";
    private const string UserNameToken = "%USERNAME%";
    private const string OtherUserToken = "<user>";
    private const string HomeToken = "~";
    private const int MinProfileLength = 4;
    private const int MinUserNameLength = 2;
    private const int MaxRootDistance = 1024;
    private const int PatternTimeoutMilliseconds = 250;
    private const int MaxExtraAccountWords = 2;
    private const string NameChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._~-";
    private const string InvalidSegmentChars = "\\/\"'<>|:*?,;";

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(PatternTimeoutMilliseconds);

    // A "Users" segment directly after a drive, an administrative share, a UNC share root, or a UNC host.
    private static readonly Regex OtherAccount = new(
        @"(?<![A-Za-z0-9])(?<pre>(?:[A-Za-z][:$][\\/]|\\\\[^\\/\s]+\\(?:[^\\/\s]+\\)?)Users(?<sep>[\\/]))"
        + @"(?<seg>[^\\/\s""'<>|:*?,;]+(?: [^\\/\s""'<>|:*?,;]+){0,2}(?=\k<sep>)|[^\\/\s""'<>|:*?,;]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        PatternTimeout);

    private const string PosixLeft = @"(?<![^\s""'(\[=:,;<])";
    private const string PosixSeg = @"[^/\s""'<>)\],;:]+";

    private static readonly Regex PosixHome = new(
        PosixLeft + @"(?:/(?:var|usr|export|data|nfs|mnt)|/net/[^/\s]+)?/home\d*/" + PosixSeg,
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        PatternTimeout);

    private static readonly Regex MacHome = new(
        @"(?<!(?:^|[^A-Za-z0-9.\-])[A-Za-z]:)(?<!(?:^|[^A-Za-z0-9.\-])[A-Za-z]\$)" + PosixLeft + "/Users/" + PosixSeg,
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        PatternTimeout);

    private static readonly Regex TildeUser = new(
        PosixLeft + @"~[A-Za-z_][A-Za-z0-9._-]*(?=/)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        PatternTimeout);

    private static readonly string[] ProfileNeedles = BuildProfileNeedles();
    private static readonly string UserName = ReadUserName();

    /// <summary>Returns <paramref name="text"/> with the account segment of every path masked.</summary>
    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        string current;
        try
        {
            current = MaskLiteral(text);
        }
        catch (Exception)
        {
            try
            {
                current = MaskPlainReplace(text);
            }
            catch (Exception)
            {
                return text;
            }
        }

        try
        {
            return MaskPatterns(current);
        }
        catch (Exception)
        {
            return current;
        }
    }

    private static string MaskLiteral(string text)
    {
        var result = text;
        foreach (var needle in ProfileNeedles)
        {
            result = ReplaceBounded(
                result,
                needle,
                ProfileToken,
                (value, index) => !ContinuesAsLongerAccountName(value, index + needle.Length));
        }

        if (UserName.Length >= MinUserNameLength)
        {
            result = ReplaceBounded(result, "\\" + UserName, "\\" + UserNameToken, IsInsideLocalPath);
            result = ReplaceBounded(result, "/" + UserName, "/" + UserNameToken, IsInsideLocalPath);
        }

        return result;
    }

    private static string MaskPlainReplace(string text)
    {
        var result = text;
        foreach (var needle in ProfileNeedles)
        {
            result = result.Replace(needle, ProfileToken, StringComparison.OrdinalIgnoreCase);
        }

        if (UserName.Length >= MinUserNameLength)
        {
            result = result.Replace("\\" + UserName, "\\" + UserNameToken, StringComparison.OrdinalIgnoreCase);
            result = result.Replace("/" + UserName, "/" + UserNameToken, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    private static string MaskPatterns(string text)
    {
        var result = text;
        if (result.Contains("Users", StringComparison.OrdinalIgnoreCase))
        {
            var source = result;
            result = TryReplace(result, r => OtherAccount.Replace(r, match => ReplaceOtherAccount(source, match)));
        }

        if (result.Contains("/home", StringComparison.Ordinal))
        {
            result = TryReplace(result, r => PosixHome.Replace(r, HomeToken));
        }

        if (result.Contains("/Users/", StringComparison.Ordinal))
        {
            result = TryReplace(result, r => MacHome.Replace(r, HomeToken));
        }

        if (result.Contains('~'))
        {
            result = TryReplace(result, r => TildeUser.Replace(r, HomeToken));
        }

        return result;
    }

    /// <summary>Applies one pattern rule; a timeout or failure keeps the text as it was.</summary>
    private static string TryReplace(string text, Func<string, string> rule)
    {
        try
        {
            return rule(text);
        }
        catch (Exception)
        {
            return text;
        }
    }

    /// <summary>
    /// True when the hit at <paramref name="index"/> sits inside a local Windows path, so a URL
    /// or a POSIX path that merely holds the user name is left alone.
    /// </summary>
    /// <remarks>
    /// Walks back from the hit, at most <see cref="MaxRootDistance"/> characters and never past
    /// a quote, <c>&lt;</c>, <c>&gt;</c>, <c>|</c>, CR or LF, to the nearest path root: a drive
    /// (<c>X:\</c>, <c>X:/</c>, also behind <c>/</c> or <c>file:///</c>), a UNC <c>\\</c>, or
    /// the <c>%USERPROFILE%</c> token this masker writes. The hit is accepted only when the text
    /// between root and hit holds no <c>://</c>; for a backslash root it holds no <c>/</c> (and,
    /// when the hit itself starts with <c>/</c>, no whitespace); for a slash root it holds no
    /// whitespace.
    /// </remarks>
    private static bool IsInsideLocalPath(string text, int index)
    {
        var lowest = Math.Max(0, index - MaxRootDistance);
        for (var i = index - 1; i >= lowest; i--)
        {
            var c = text[i];
            if (c is '"' or '\'' or '<' or '>' or '|' or '\r' or '\n')
            {
                return false;
            }

            char rootSeparator;
            int rootEnd;
            if (c == '\\' && i + 1 < index && text[i + 1] == '\\' && (i == 0 || text[i - 1] != '\\'))
            {
                rootSeparator = '\\';
                rootEnd = i + 2;
            }
            else if (c == '%'
                && i + ProfileToken.Length <= index
                && string.CompareOrdinal(text, i, ProfileToken, 0, ProfileToken.Length) == 0)
            {
                rootSeparator = i + ProfileToken.Length < text.Length && text[i + ProfileToken.Length] == '/' ? '/' : '\\';
                rootEnd = i + ProfileToken.Length;
            }
            else if (char.IsAsciiLetter(c)
                && i + 2 <= index
                && text[i + 1] == ':'
                && (text[i + 2] == '\\' || text[i + 2] == '/')
                && (i == 0 || !char.IsAsciiLetterOrDigit(text[i - 1])))
            {
                rootSeparator = text[i + 2];
                rootEnd = i + 3;
            }
            else
            {
                continue;
            }

            var between = text.AsSpan(Math.Min(rootEnd, index), Math.Max(0, index - rootEnd));
            if (between.Contains("://", StringComparison.Ordinal))
            {
                return false;
            }

            if (rootSeparator == '\\')
            {
                return !between.Contains('/') && !(text[index] == '/' && HasWhitespace(between));
            }

            return !HasWhitespace(between);
        }

        return false;
    }

    private static bool HasWhitespace(ReadOnlySpan<char> span)
    {
        foreach (var c in span)
        {
            if (char.IsWhiteSpace(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="end"/> sits before one or two space-separated path segment runs
    /// followed by <c>\</c> or <c>/</c>, so a sibling account whose name starts with the current
    /// profile is left for <see cref="OtherAccount"/> to mask as a whole.
    /// </summary>
    private static bool ContinuesAsLongerAccountName(string text, int end)
    {
        var pos = end;
        var runs = 0;
        while (runs < MaxExtraAccountWords && pos < text.Length && text[pos] == ' ')
        {
            pos++;
            var runStart = pos;
            while (pos < text.Length && IsAccountSegmentChar(text[pos]))
            {
                pos++;
            }

            if (pos == runStart)
            {
                return false;
            }

            runs++;
            if (pos < text.Length && (text[pos] == '\\' || text[pos] == '/'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAccountSegmentChar(char c)
        => !char.IsWhiteSpace(c) && InvalidSegmentChars.IndexOf(c) < 0;

    private static string ReplaceOtherAccount(string source, Match match)
    {
        var seg = match.Groups["seg"].Value;
        var isShared = seg.Equals("Public", StringComparison.OrdinalIgnoreCase)
            || seg.Equals("Default", StringComparison.OrdinalIgnoreCase)
            || seg.Equals("Default User", StringComparison.OrdinalIgnoreCase)
            || seg.Equals("All Users", StringComparison.OrdinalIgnoreCase)
            || (seg.Equals("All", StringComparison.OrdinalIgnoreCase)
                && string.Compare(source, match.Index + match.Length, " Users", 0, 6, StringComparison.OrdinalIgnoreCase) == 0);
        return isShared ? match.Value : match.Groups["pre"].Value + OtherUserToken;
    }

    /// <summary>
    /// Replaces each occurrence of <paramref name="needle"/> that is not the start of a longer
    /// name, so <c>C:\Users\jo</c> never matches inside <c>C:\Users\john</c>.
    /// </summary>
    private static string ReplaceBounded(
        string text,
        string needle,
        string replacement,
        Func<string, int, bool>? accept = null)
    {
        if (needle.Length == 0)
        {
            return text;
        }

        var index = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        var last = 0;
        while (index >= 0)
        {
            var end = index + needle.Length;
            if ((end >= text.Length || NameChars.IndexOf(text[end]) < 0)
                && (accept is null || accept(text, index)))
            {
                sb.Append(text, last, index - last).Append(replacement);
                last = end;
            }

            index = text.IndexOf(needle, end, StringComparison.OrdinalIgnoreCase);
        }

        return sb.Append(text, last, text.Length - last).ToString();
    }

    private static string[] BuildProfileNeedles()
    {
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                .TrimEnd('\\', '/');
            var needles = new List<string>();
            AddProfileForms(needles, profile);
            AddProfileForms(needles, SafeShortFormOf(profile));
            return [.. needles];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static void AddProfileForms(List<string> needles, string? profile)
    {
        if (string.IsNullOrEmpty(profile) || profile.Length < MinProfileLength)
        {
            return;
        }

        foreach (var form in new[] { profile, profile.Replace('\\', '/') })
        {
            if (!needles.Contains(form, StringComparer.OrdinalIgnoreCase))
            {
                needles.Add(form);
            }
        }
    }

    /// <summary>
    /// The 8.3 alias of the profile (<c>X:\Users\RUNNER~1</c>) when the temp path exposes one,
    /// read from the string without any native call.
    /// </summary>
    private static string? SafeShortFormOf(string profile)
    {
        try
        {
            return ShortFormOf(profile);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ShortFormOf(string profile)
    {
        var temp = Path.GetTempPath();
        const string usersMarker = @"\Users\";
        var usersAt = temp.IndexOf(usersMarker, StringComparison.OrdinalIgnoreCase);
        if (usersAt < 0)
        {
            return null;
        }

        var segStart = usersAt + usersMarker.Length;
        var segEnd = temp.IndexOf('\\', segStart);
        if (segEnd < 0)
        {
            return null;
        }

        var alias = temp[..segEnd];
        return alias.Contains('~', StringComparison.Ordinal)
            && !alias.Equals(profile, StringComparison.OrdinalIgnoreCase)
            ? alias
            : null;
    }

    private static string ReadUserName()
    {
        try
        {
            return Environment.UserName ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }
}
