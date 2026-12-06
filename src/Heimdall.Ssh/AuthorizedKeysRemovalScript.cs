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
using Heimdall.Core.Security;

namespace Heimdall.Ssh;

/// <summary>Raised when the line selected for removal cannot be used as an exact removal target.</summary>
internal sealed class InvalidRemovalTargetException : ArgumentException
{
    public InvalidRemovalTargetException(string message, InvalidRemovalTargetReason reason = InvalidRemovalTargetReason.Unusable)
        : base(message)
    {
        Reason = reason;
    }

    /// <summary>Why the line cannot be used, so the caller can tell the user what to fix.</summary>
    public InvalidRemovalTargetReason Reason { get; }
}

/// <summary>The reason a line selected for removal cannot be used as an exact target.</summary>
internal enum InvalidRemovalTargetReason
{
    /// <summary>The line is blank, spans several lines or is otherwise not a key line.</summary>
    Unusable,

    /// <summary>The line holds a carriage return or a NUL character that a remote line match cannot carry.</summary>
    ControlCharacter
}

/// <summary>
/// Builds the single remote script that removes one key from <c>~/.ssh/authorized_keys</c> and reports the truth:
/// the file is replaced only when at least one line was really removed, and a key that is not there is reported
/// with <see cref="KeyNotFoundMarker"/> instead of a success.
/// </summary>
/// <remarks>
/// The script is built by concatenation with no CR or LF anywhere, sent base64-encoded, and run as
/// <c>printf '%s' B64 | base64 -d | sh</c> so the remote login shell does not matter. The filtering is done
/// by <c>awk</c> (target passed through the environment, never interpolated); awk's stdout is the staged
/// file, so its outcome is signalled by exit code only: 0 removed at least one line, 3 nothing matched,
/// anything else is an error. Whitespace is trimmed with plain character comparisons (no regex classes) so
/// mawk, gawk and BusyBox awk behave the same. Lines whose edges hold non-ASCII whitespace never match
/// (fail closed).
/// </remarks>
internal static class AuthorizedKeysRemovalScript
{
    internal const string NoAwkMarker = "HEIMDALL_AK_NO_AWK";
    internal const string KeyNotFoundMarker = "HEIMDALL_AK_NOT_FOUND";

    internal const int AwkExitRemoved = 0;
    internal const int AwkExitNotFound = 3;
    internal const int AwkExitInvalidTarget = 4;

    private const string ModeExact = "exact";
    private const string ModeIdentity = "identity";

    // Awk program, one segment per concern. Single-line raw strings keep the text free of CR/LF whatever
    // the line endings of this source file are. Octal escapes (011 tab, 013 VT, 014 FF, 015 CR, 042 quote,
    // 134 backslash) are used because they behave identically in every awk.
    private const string AwkHelpers =
        """function isws(c) { return c == " " || c == "\011" || c == "\015" || c == "\013" || c == "\014" }; """ +
        """function trim(s,   i, j) { i = 1; j = length(s); while (i <= j && isws(substr(s, i, 1))) i++; while (j >= i && isws(substr(s, j, 1))) j--; return substr(s, i, j - i + 1) }; """ +
        """function tok(s, out,   n, i, len, c, cur, has, inq, esc) { n = 0; cur = ""; has = 0; inq = 0; esc = 0; len = length(s); """ +
        """for (i = 1; i <= len; i++) { c = substr(s, i, 1); """ +
        """if (esc) { esc = 0; cur = cur c; has = 1; continue }; """ +
        """if (c == bs && inq) { esc = 1; cur = cur c; has = 1; continue }; """ +
        """if (c == q) { inq = !inq; cur = cur c; has = 1; continue }; """ +
        """if (!inq && isws(c)) { if (has) { out[++n] = cur; cur = ""; has = 0; if (n >= 3) return n }; continue }; """ +
        """cur = cur c; has = 1 }; if (has) out[++n] = cur; return n }; """;

    private const string AwkBegin =
        """BEGIN { q = "\042"; bs = "\134"; split("", f); mode = ENVIRON["mode"]; t = trim(ENVIRON["target"]); ty = ENVIRON["ktype"]; kb = ENVIRON["kblob"]; """ +
        """if (mode == "exact") { if (t == "") { bad = 1; exit 4 } } """ +
        """else if (mode == "identity") { if (ty == "" || kb == "") { bad = 1; exit 4 } } """ +
        """else { bad = 1; exit 4 } }; """;

    private const string AwkMain =
        """{ n = trim($0); h = 0; """ +
        """if (mode == "exact") { h = (n == t) } """ +
        """else if (n != "" && substr(n, 1, 1) != "#") { k = tok(n, f); if ((f[1] == ty && f[2] == kb) || (k >= 3 && f[2] == ty && f[3] == kb)) h = 1 }; """ +
        """split("", f); if (h) removed++; else { print $0; printed++ } }; """;

    private const string AwkEnd =
        """END { if (bad) exit 4; print printed + 0 > "/dev/stderr"; if (removed > 0) exit 0; exit 3 }""";

    /// <summary>
    /// Builds the full command to run over SSH.
    /// </summary>
    /// <param name="keyType">Validated OpenSSH key type (identity mode).</param>
    /// <param name="keyBase64">Validated key blob (identity mode).</param>
    /// <param name="exactRawLine">
    /// When non-null, the one line to remove (compared after trimming). A non-null value that is empty or
    /// holds CR/LF/NUL is rejected: it never falls back to identity mode.
    /// </param>
    /// <param name="guardShell">Shell fragment run on the staged file before it replaces the original; it must refuse with its own marker and <c>exit 1</c>.</param>
    /// <param name="symlinkMarker">Marker printed when authorized_keys is a symbolic link.</param>
    /// <param name="removedMarker">Marker printed once the file was replaced.</param>
    /// <param name="relativePath">
    /// File to work on, relative to the remote home. <see langword="null"/> (or the default
    /// <c>.ssh/authorized_keys</c>) keeps the historical script text byte for byte.
    /// </param>
    /// <param name="appendLine">
    /// When non-null, one line appended to the staged file after the removal, so a single <c>mv</c> swaps the old
    /// content for the new one (an atomic replace).
    /// </param>
    internal static string Build(
        string keyType,
        string keyBase64,
        string? exactRawLine,
        string guardShell,
        string symlinkMarker,
        string removedMarker,
        string? relativePath = null,
        string? appendLine = null)
    {
        ArgumentNullException.ThrowIfNull(guardShell);

        bool customFile = relativePath is not null
            && !string.Equals(relativePath, AuthorizedKeysFileResolver.DefaultPrimaryPath, StringComparison.Ordinal);
        if (customFile && !AuthorizedKeysFileResolver.IsSafeRelativePath(relativePath))
        {
            throw new InvalidRemovalTargetException("The authorized_keys file to work on is not usable.");
        }

        string? appended = null;
        if (appendLine is not null)
        {
            string trimmedAppend = appendLine.Trim();
            if (trimmedAppend.Length == 0
                || appendLine.Contains('\r')
                || appendLine.Contains('\n')
                || appendLine.Contains('\0'))
            {
                throw new InvalidRemovalTargetException("The authorized_keys line to add is not usable.");
            }

            appended = trimmedAppend;
        }

        string mode;
        string target = string.Empty;
        string identityType = string.Empty;
        string identityBlob = string.Empty;
        if (exactRawLine is not null)
        {
            string trimmed = exactRawLine.Trim();
            if (trimmed.Length == 0 || exactRawLine.Contains('\n'))
            {
                throw new InvalidRemovalTargetException("The authorized_keys line to remove is not usable.");
            }

            if (exactRawLine.Contains('\r') || exactRawLine.Contains('\0'))
            {
                throw new InvalidRemovalTargetException(
                    "The authorized_keys line to remove holds a carriage return or a NUL character.",
                    InvalidRemovalTargetReason.ControlCharacter);
            }

            mode = ModeExact;
            target = trimmed;
        }
        else
        {
            mode = ModeIdentity;
            identityType = keyType;
            identityBlob = keyBase64;
        }

        string akAssign = customFile
            ? $"ak=\"$HOME/\"{InputValidator.EscapeShellArg(relativePath!)}; "
            : "ak=\"$HOME/.ssh/authorized_keys\"; ";
        string tmpAssign = customFile
            ? "tmp=$(mktemp \"${ak%/*}/.authorized_keys.heimdall.XXXXXX\") || exit 1; "
            : "tmp=$(mktemp \"$HOME/.ssh/.authorized_keys.heimdall.XXXXXX\") || exit 1; ";
        string appendDecode = appended is null
            ? string.Empty
            : $"nl=$(printf '%s' '{Encode(appended)}' | base64 -d); ";
        string appendStep = appended is null
            ? string.Empty
            : "printf '%s\\n' \"$nl\" >> \"$tmp\" || { rm -f \"$tmp\"; exit 1; }; ";

        string script =
            $"command -v awk >/dev/null 2>&1 || {{ echo {NoAwkMarker}; exit 1; }}; " +
            $"mode={mode}; " +
            $"target=$(printf '%s' '{Encode(target)}' | base64 -d); " +
            $"ktype=$(printf '%s' '{Encode(identityType)}' | base64 -d); " +
            $"kblob=$(printf '%s' '{Encode(identityBlob)}' | base64 -d); " +
            appendDecode +
            akAssign +
            $"if [ -L \"$ak\" ]; then echo {symlinkMarker}; exit 1; fi; " +
            $"if [ ! -f \"$ak\" ]; then echo {KeyNotFoundMarker}; exit 1; fi; " +
            tmpAssign +
            "chmod 600 \"$tmp\" || { rm -f \"$tmp\"; exit 1; }; " +
            // awk's stdout is the staged file; its stderr (captured) carries the number of lines it printed, so a
            // write that failed silently (disk full on a BusyBox awk that still exits 0) is caught below.
            "cnt=$(mode=\"$mode\" target=\"$target\" ktype=\"$ktype\" kblob=\"$kblob\" LC_ALL=C " +
            $"awk '{AwkHelpers}{AwkBegin}{AwkMain}{AwkEnd}' \"$ak\" 2>&1 >\"$tmp\"); rc=$?; " +
            $"if [ \"$rc\" -eq {AwkExitNotFound} ]; then rm -f \"$tmp\"; echo {KeyNotFoundMarker}; exit 1; fi; " +
            "if [ \"$rc\" -ne 0 ]; then rm -f \"$tmp\"; printf '%s\\n' \"$cnt\" >&2; exit 1; fi; " +
            "lines=$(wc -l < \"$tmp\" | tr -d ' '); " +
            "if [ \"$cnt\" != \"$lines\" ]; then rm -f \"$tmp\"; printf '%s\\n' \"$cnt\" >&2; exit 1; fi; " +
            appendStep +
            guardShell +
            "mv -f \"$tmp\" \"$ak\" || { rm -f \"$tmp\"; exit 1; }; " +
            // The file is replaced: report it before the permission touch-up, whose failure must not turn a
            // finished removal into a failure (the staged file already had mode 600).
            $"echo {removedMarker}; chmod 600 \"$ak\" || true";

        return $"printf '%s' '{Encode(script)}' | base64 -d | sh";
    }

    /// <summary>Returns the shell script carried by a command produced by <see cref="Build"/> (test and diagnostics helper).</summary>
    internal static string DecodeScript(string command)
    {
        ArgumentNullException.ThrowIfNull(command);

        const string prefix = "printf '%s' '";
        const string suffix = "' | base64 -d | sh";
        if (!command.StartsWith(prefix, StringComparison.Ordinal) || !command.EndsWith(suffix, StringComparison.Ordinal))
        {
            throw new ArgumentException("Not a removal command.", nameof(command));
        }

        string b64 = command[prefix.Length..^suffix.Length];
        return Encoding.UTF8.GetString(Convert.FromBase64String(b64));
    }

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
