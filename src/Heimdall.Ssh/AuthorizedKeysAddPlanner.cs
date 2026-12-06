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

namespace Heimdall.Ssh;

/// <summary>What adding a key would find in the inspected files.</summary>
public enum AuthorizedKeysAddClassification
{
    /// <summary>The key is not in any inspected file: it can be appended.</summary>
    Absent,

    /// <summary>The key is there, and every line that carries it already has the requested options (or none were requested).</summary>
    AlreadyPresent,

    /// <summary>The key is there with options other than the requested ones: a restricted replacement can be offered.</summary>
    PresentWithOtherOptions
}

/// <summary>Decides, from the lines read on the host, whether a key is added, left alone, or offered a replacement.</summary>
public static class AuthorizedKeysAddPlanner
{
    /// <summary>
    /// Classifies the key against every inspected line. It is only <see cref="AuthorizedKeysAddClassification.AlreadyPresent"/>
    /// when every line that carries the key has exactly the requested options; an unrestricted request never offers to
    /// loosen an existing line.
    /// </summary>
    /// <param name="entries">Lines read from all inspected files.</param>
    /// <param name="normalizedKey">The validated public key line (<c>type blob [comment]</c>).</param>
    /// <param name="normalizedOptions">The validated requested options, empty for none.</param>
    public static AuthorizedKeysAddClassification Classify(
        IReadOnlyList<AuthorizedKeyEntry> entries,
        string normalizedKey,
        string? normalizedOptions)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(normalizedKey);

        string[] parts = normalizedKey.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return AuthorizedKeysAddClassification.Absent;
        }

        List<AuthorizedKeyEntry> carriers = entries
            .Where(e => string.Equals(e.KeyType, parts[0], StringComparison.Ordinal)
                && string.Equals(e.KeyBase64, parts[1], StringComparison.Ordinal))
            .ToList();
        if (carriers.Count == 0)
        {
            return AuthorizedKeysAddClassification.Absent;
        }

        string requested = normalizedOptions?.Trim() ?? string.Empty;
        if (requested.Length == 0
            || carriers.All(e => string.Equals(e.Options, requested, StringComparison.Ordinal)))
        {
            return AuthorizedKeysAddClassification.AlreadyPresent;
        }

        return AuthorizedKeysAddClassification.PresentWithOtherOptions;
    }
}

/// <summary>The last-key rule and the non-UTF-8 removal offer, kept pure so every caller applies the same rule.</summary>
public static class AuthorizedKeysScopeRules
{
    /// <summary>
    /// Whether a key held in <paramref name="otherFile"/> keeps the host reachable when the last key of
    /// <paramref name="targetFile"/> is removed: every inspected file when the server really reads them all (effective
    /// configuration), the file itself, and, for the default configuration only, the primary file when the target is
    /// the secondary one (sshd reads both by default; the reverse does not hold).
    /// </summary>
    public static bool CountsForLastKey(string targetFile, string otherFile, AuthorizedKeysFileSource source)
        => source == AuthorizedKeysFileSource.Effective
            || string.Equals(otherFile, targetFile, StringComparison.Ordinal)
            || (source == AuthorizedKeysFileSource.Default
                && string.Equals(targetFile, AuthorizedKeysFileResolver.DefaultSecondaryPath, StringComparison.Ordinal)
                && string.Equals(otherFile, AuthorizedKeysFileResolver.DefaultPrimaryPath, StringComparison.Ordinal));

    /// <summary>
    /// Number of key lines that count for the last-key guard of a line in <paramref name="sourceFile"/>
    /// (see <see cref="CountsForLastKey"/>).
    /// </summary>
    public static int KeysInScope(IReadOnlyList<AuthorizedKeyEntry> entries, string sourceFile, AuthorizedKeysFileSource source)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return entries.Count(e => CountsForLastKey(sourceFile, e.SourceFile, source));
    }

    /// <summary>
    /// The same count from per-file totals (the fleet view). The total is used when the configuration is effective or
    /// the file is not in <paramref name="countsByFile"/>.
    /// </summary>
    public static int KeysInScope(
        IReadOnlyDictionary<string, int> countsByFile,
        int totalKeyCount,
        string sourceFile,
        AuthorizedKeysFileSource source)
    {
        ArgumentNullException.ThrowIfNull(countsByFile);

        if (source == AuthorizedKeysFileSource.Effective || !countsByFile.ContainsKey(sourceFile))
        {
            return totalKeyCount;
        }

        return countsByFile
            .Where(pair => CountsForLastKey(sourceFile, pair.Key, source))
            .Sum(static pair => pair.Value);
    }

    /// <summary>Returns <see langword="true"/> when removing one line would leave no key in scope.</summary>
    public static bool IsLastKey(IReadOnlyList<AuthorizedKeyEntry> entries, AuthorizedKeyEntry target, AuthorizedKeysFileSource source)
    {
        ArgumentNullException.ThrowIfNull(target);

        return KeysInScope(entries, target.SourceFile, source) <= 1;
    }

    /// <summary>
    /// Number of lines an explicit "remove every line with this key" would delete, or 0 when no such offer applies:
    /// the exact removal did not find the line, the selected line holds a character that is not valid UTF-8 (it was
    /// read back as U+FFFD, so it can never match byte for byte), and the fresh list still holds the same key in the
    /// same file.
    /// </summary>
    public static int CountLinesForIdentityRemovalOffer(
        SshAuthorizedKeysMutationResult mutation,
        AuthorizedKeyEntry target,
        IReadOnlyList<AuthorizedKeyEntry>? freshEntries)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        ArgumentNullException.ThrowIfNull(target);

        if (mutation.Success
            || mutation.ErrorCode != SshAuthorizedKeysErrorCode.KeyNotFound
            || freshEntries is null
            || !target.RawLine.Contains('\uFFFD', StringComparison.Ordinal))
        {
            return 0;
        }

        return freshEntries.Count(e =>
            string.Equals(e.SourceFile, target.SourceFile, StringComparison.Ordinal)
            && string.Equals(e.KeyType, target.KeyType, StringComparison.Ordinal)
            && string.Equals(e.KeyBase64, target.KeyBase64, StringComparison.Ordinal));
    }
}

/// <summary>How a restricted replacement ended, for the message the user sees.</summary>
public enum AuthorizedKeysReplaceOutcomeKind
{
    /// <summary>The restricted line is written and the old copies are gone from every inspected file.</summary>
    Replaced,

    /// <summary>The restricted line is written, but some files could not be read and may still hold the old line.</summary>
    ReplacedWithUninspectedFiles,

    /// <summary>The restricted line is written, but the old line was kept in another file.</summary>
    OldLineKept,

    /// <summary>Nothing usable was written.</summary>
    Failed
}

/// <summary>Maps the outcome of a restricted replacement to what the user is told.</summary>
public static class AuthorizedKeysReplaceOutcome
{
    /// <summary>Classifies a replacement result; a refusal in another file after the write is not a plain failure.</summary>
    public static AuthorizedKeysReplaceOutcomeKind Classify(SshAuthorizedKeysMutationResult mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);

        if (!mutation.Success)
        {
            return mutation.ErrorCode == SshAuthorizedKeysErrorCode.LastKeyProtected
                && mutation.WrittenToDisplay is not null
                && mutation.KeptInDisplay is not null
                ? AuthorizedKeysReplaceOutcomeKind.OldLineKept
                : AuthorizedKeysReplaceOutcomeKind.Failed;
        }

        return mutation.NotInspected.Count > 0
            ? AuthorizedKeysReplaceOutcomeKind.ReplacedWithUninspectedFiles
            : AuthorizedKeysReplaceOutcomeKind.Replaced;
    }
}
