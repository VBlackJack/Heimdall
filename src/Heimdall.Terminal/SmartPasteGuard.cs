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
using Heimdall.Core.Utilities;

namespace Heimdall.Terminal;

/// <summary>
/// What a clipboard paste would send, and what the user must be shown before it does.
/// </summary>
/// <param name="Text">The text to hand to the terminal, without bracketed-paste markers.</param>
/// <param name="Preview">
/// The clipboard text itself, or, when it holds control characters, a copy with each of them
/// written out.
/// </param>
/// <param name="Risk">The risk level of <paramref name="Text"/>.</param>
/// <param name="ControlCharacterCount">How many control characters the clipboard held.</param>
public sealed record ClipboardPasteReview(
    string Text,
    string Preview,
    SmartPasteGuard.PasteRisk Risk,
    int ControlCharacterCount)
{
    /// <summary>Whether the user has to agree before anything is sent.</summary>
    public bool RequiresConfirmation =>
        Risk != SmartPasteGuard.PasteRisk.Safe || ControlCharacterCount > 0;
}

/// <summary>
/// Evaluates clipboard text before pasting into a terminal session.
/// Detects multi-line pastes and dangerous shell commands that could
/// cause data loss or unintended system changes.
/// </summary>
public static partial class SmartPasteGuard
{
    /// <summary>
    /// The sequences that open and close a bracketed paste, with the 7-bit and the 8-bit CSI.
    /// A paste holding the closing one leaves the bracket, and what follows is typed input.
    /// </summary>
    private static readonly string[] BracketedPasteMarkers =
        ["\u001b[200~", "\u001b[201~", "\u009b200~", "\u009b201~"];

    /// <summary>The character every bracketed-paste marker ends with.</summary>
    private const char PasteMarkerEnd = '~';

    /// <summary>
    /// Risk level of pasted text.
    /// </summary>
    public enum PasteRisk
    {
        /// <summary>Single-line, no dangerous commands detected.</summary>
        Safe,

        /// <summary>Text contains newline characters (implicit command execution).</summary>
        MultiLine,

        /// <summary>Text matches a known destructive command pattern.</summary>
        Dangerous
    }

    /// <summary>
    /// The set of regex patterns used to detect dangerous commands.
    /// Each pattern is case-insensitive and anchored to word boundaries
    /// to reduce false positives on path fragments.
    /// </summary>
    private static readonly (string Label, Regex Pattern)[] DangerousPatterns =
    [
        ("rm -rf",     RmRfRegex()),
        ("rm -fr",     RmFrRegex()),
        ("mkfs",       MkfsRegex()),
        ("dd if=",     DdIfRegex()),
        ("format",     FormatRegex()),
        ("shutdown",   ShutdownRegex()),
        ("Remove-Item -Recurse -Force", RemoveItemRecursiveForceRegex()),
        ("Stop-Computer", StopComputerRegex()),
        ("Restart-Computer", RestartComputerRegex()),
        ("Format-Volume", FormatVolumeRegex()),
        ("Clear-Disk", ClearDiskRegex()),
        ("Remove-Partition", RemovePartitionRegex()),
        ("reg delete", RegDeleteRegex()),
        ("bcdedit", BcdeditRegex()),
        ("diskpart", DiskpartRegex()),
        ("reboot",     RebootRegex()),
        ("init 0/6",   InitRegex()),
        ("halt",       HaltRegex()),
        ("poweroff",   PoweroffRegex()),
        ("> /dev/sda", DevSdaRegex()),
        (":(){ :|:&};:", ForkBombRegex()),
        ("chmod -R 777", ChmodRegex()),
        ("chown -R",   ChownRecursiveRegex()),
        ("wget | sh",  WgetPipeRegex()),
        ("curl | sh",  CurlPipeRegex()),
    ];

    /// <summary>
    /// Evaluates the risk level of pasting <paramref name="text"/> into a terminal.
    /// </summary>
    /// <param name="text">The clipboard text to evaluate.</param>
    /// <param name="isProduction">
    /// When true, multi-line pastes are elevated to <see cref="PasteRisk.Dangerous"/>
    /// as an extra safety measure in production environments.
    /// </param>
    /// <returns>The highest risk level detected.</returns>
    public static PasteRisk Evaluate(string text, bool isProduction = false)
    {
        if (string.IsNullOrEmpty(text))
            return PasteRisk.Safe;

        // Check for dangerous commands first (highest priority).
        string normalized = text.Trim();
        foreach ((string Label, Regex Pattern) dangerousPattern in DangerousPatterns)
        {
            if (dangerousPattern.Pattern.IsMatch(normalized))
                return PasteRisk.Dangerous;
        }

        // Check for sudo prefixed dangerous commands.
        if (SudoPrefixRegex().IsMatch(normalized))
        {
            string afterSudo = SudoPrefixRegex().Replace(normalized, string.Empty).TrimStart();
            foreach ((string Label, Regex Pattern) dangerousPattern in DangerousPatterns)
            {
                if (dangerousPattern.Pattern.IsMatch(afterSudo))
                    return PasteRisk.Dangerous;
            }
        }

        // Check for multi-line text (newlines trigger implicit command execution).
        bool hasNewlines = text.Contains('\n') || text.Contains('\r');
        if (hasNewlines)
            return isProduction ? PasteRisk.Dangerous : PasteRisk.MultiLine;

        return PasteRisk.Safe;
    }

    /// <summary>
    /// Reviews text read from the clipboard: bracketed-paste markers are removed, and any
    /// control character other than a tab or a line break requires the user's agreement.
    /// </summary>
    /// <remarks>
    /// Clipboard only. Typed input is full of control characters (arrows, Backspace, Ctrl+C),
    /// so <see cref="Evaluate"/>, which broadcast typing also goes through, does not look for them.
    /// </remarks>
    public static ClipboardPasteReview ReviewClipboard(string text, bool isProduction = false)
    {
        ArgumentNullException.ThrowIfNull(text);

        string sendable = RemoveBracketedPasteMarkers(text);
        int controlCharacterCount = text.Count(IsUnexpectedControl);
        return new ClipboardPasteReview(
            sendable,
            controlCharacterCount == 0 ? text : WriteOutControls(text),
            Evaluate(sendable, isProduction),
            controlCharacterCount);
    }

    private static bool IsUnexpectedControl(char character)
        => char.IsControl(character) && character is not ('\t' or '\r' or '\n');

    /// <summary>
    /// Removes every marker, including one that only forms once another is gone: each character
    /// is checked against the end of what has been kept, so the pass stays linear.
    /// </summary>
    private static string RemoveBracketedPasteMarkers(string text)
    {
        StringBuilder kept = new(text.Length);
        foreach (char character in text)
        {
            kept.Append(character);
            if (character != PasteMarkerEnd)
            {
                continue;
            }

            foreach (string marker in BracketedPasteMarkers)
            {
                if (EndsWith(kept, marker))
                {
                    kept.Length -= marker.Length;
                    break;
                }
            }
        }

        return kept.ToString();
    }

    private static bool EndsWith(StringBuilder builder, string suffix)
    {
        int offset = builder.Length - suffix.Length;
        if (offset < 0)
        {
            return false;
        }

        for (int index = 0; index < suffix.Length; index++)
        {
            if (builder[offset + index] != suffix[index])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Writes each control character out, leaving tabs and line breaks as they are so that the
    /// preview keeps the shape of the text.
    /// </summary>
    private static string WriteOutControls(string text)
    {
        // Not ReplaceLineEndings: it would also turn a form feed or U+0085 into a line break
        // and hide the very character the preview has to show.
        string lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        StringBuilder preview = new(lines.Length);
        foreach (char character in lines)
        {
            if (IsUnexpectedControl(character))
            {
                preview.Append(UntrustedText.MakeVisible(character.ToString(), UntrustedText.NoLengthLimit));
            }
            else
            {
                preview.Append(character);
            }
        }

        return preview.ToString();
    }

    /// <summary>
    /// Returns the human-readable labels of all dangerous command patterns.
    /// Useful for displaying in confirmation dialogs.
    /// </summary>
    public static IReadOnlyList<string> GetDangerousPatterns()
        => DangerousPatterns.Select(p => p.Label).ToArray();

    // ========================================================================
    // Source-generated regex patterns (compiled at build time)
    // ========================================================================

    [GeneratedRegex(@"\brm\s+.*-\w*r\w*f", RegexOptions.IgnoreCase)]
    private static partial Regex RmRfRegex();

    [GeneratedRegex(@"\brm\s+.*-\w*f\w*r", RegexOptions.IgnoreCase)]
    private static partial Regex RmFrRegex();

    [GeneratedRegex(@"\bmkfs\b", RegexOptions.IgnoreCase)]
    private static partial Regex MkfsRegex();

    [GeneratedRegex(@"\bdd\s+if=", RegexOptions.IgnoreCase)]
    private static partial Regex DdIfRegex();

    [GeneratedRegex(@"\bformat\s+[a-z]:", RegexOptions.IgnoreCase)]
    private static partial Regex FormatRegex();

    [GeneratedRegex(@"\bshutdown\b", RegexOptions.IgnoreCase)]
    private static partial Regex ShutdownRegex();

    [GeneratedRegex(@"\bRemove-Item\b(?=[^\r\n]*\s-Recurse\b)(?=[^\r\n]*\s-Force\b)", RegexOptions.IgnoreCase)]
    private static partial Regex RemoveItemRecursiveForceRegex();

    [GeneratedRegex(@"\bStop-Computer\b", RegexOptions.IgnoreCase)]
    private static partial Regex StopComputerRegex();

    [GeneratedRegex(@"\bRestart-Computer\b", RegexOptions.IgnoreCase)]
    private static partial Regex RestartComputerRegex();

    [GeneratedRegex(@"\bFormat-Volume\b", RegexOptions.IgnoreCase)]
    private static partial Regex FormatVolumeRegex();

    [GeneratedRegex(@"\bClear-Disk\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClearDiskRegex();

    [GeneratedRegex(@"\bRemove-Partition\b", RegexOptions.IgnoreCase)]
    private static partial Regex RemovePartitionRegex();

    [GeneratedRegex(@"\breg(?:\.exe)?\s+delete\b", RegexOptions.IgnoreCase)]
    private static partial Regex RegDeleteRegex();

    [GeneratedRegex(@"\bbcdedit(?:\.exe)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex BcdeditRegex();

    [GeneratedRegex(@"\bdiskpart(?:\.exe)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex DiskpartRegex();

    [GeneratedRegex(@"\breboot\b", RegexOptions.IgnoreCase)]
    private static partial Regex RebootRegex();

    [GeneratedRegex(@"\binit\s+[06]\b", RegexOptions.IgnoreCase)]
    private static partial Regex InitRegex();

    [GeneratedRegex(@"\bhalt\b", RegexOptions.IgnoreCase)]
    private static partial Regex HaltRegex();

    [GeneratedRegex(@"\bpoweroff\b", RegexOptions.IgnoreCase)]
    private static partial Regex PoweroffRegex();

    [GeneratedRegex(@">\s*/dev/sd[a-z]", RegexOptions.IgnoreCase)]
    private static partial Regex DevSdaRegex();

    [GeneratedRegex(@":\(\)\s*\{\s*:\s*\|\s*:\s*&\s*\}\s*;?\s*:", RegexOptions.None)]
    private static partial Regex ForkBombRegex();

    [GeneratedRegex(@"\bchmod\s+.*-\w*R\w*\s+777\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChmodRegex();

    [GeneratedRegex(@"\bchown\s+.*-\w*R\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChownRecursiveRegex();

    [GeneratedRegex(@"\bwget\b.*\|\s*(ba)?sh\b", RegexOptions.IgnoreCase)]
    private static partial Regex WgetPipeRegex();

    [GeneratedRegex(@"\bcurl\b.*\|\s*(ba)?sh\b", RegexOptions.IgnoreCase)]
    private static partial Regex CurlPipeRegex();

    [GeneratedRegex(@"^\s*sudo\s+", RegexOptions.IgnoreCase)]
    private static partial Regex SudoPrefixRegex();
}
