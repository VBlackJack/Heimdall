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

using Heimdall.Core.Utilities;

namespace Heimdall.Core.Configuration;

/// <summary>What became of a name typed for a folder on the session tab strip.</summary>
public enum FolderTabGroupNameStatus
{
    /// <summary>The name was kept, or cleared when it was empty.</summary>
    Saved,

    /// <summary>The name holds a control or invisible character that could not be shown as typed.</summary>
    InvalidName,

    /// <summary>The name is longer than <see cref="FolderTabGroupName.MaxLength"/>.</summary>
    NameTooLong,

    /// <summary>The folder belongs to a shared source and cannot be changed.</summary>
    SharedFolder,

    /// <summary>The settings could not be written.</summary>
    SaveFailed,
}

/// <summary>
/// The rules for the name a folder carries on the session tab strip: what may be typed, and how a
/// stored value is made safe to draw.
/// </summary>
public static class FolderTabGroupName
{
    /// <summary>The longest name a folder may be given for the tabs.</summary>
    public const int MaxLength = 60;

    /// <summary>
    /// Checks a name typed by the user. An empty or blank name is valid and means "no name of its
    /// own": <paramref name="normalized"/> is then null.
    /// </summary>
    public static FolderTabGroupNameStatus Validate(string? requested, out string? normalized)
    {
        normalized = null;
        string trimmed = requested?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return FolderTabGroupNameStatus.Saved;
        }

        if (trimmed.Any(char.IsControl))
        {
            return FolderTabGroupNameStatus.InvalidName;
        }

        if (trimmed.Length > MaxLength)
        {
            return FolderTabGroupNameStatus.NameTooLong;
        }

        // Whatever Clean would change (a zero-width joiner, a bidi override...) is refused here, so
        // a stored name always reads back exactly as it was typed.
        if (!string.Equals(UntrustedText.MakeVisible(trimmed, MaxLength), trimmed, StringComparison.Ordinal))
        {
            return FolderTabGroupNameStatus.InvalidName;
        }

        normalized = trimmed;
        return FolderTabGroupNameStatus.Saved;
    }

    /// <summary>
    /// The text to offer when a stored name is edited: the stored name when it would be accepted
    /// as typed, otherwise nothing. Never an escaped or cut text, which pressing OK would store.
    /// </summary>
    public static string Prefill(string? stored)
        => Validate(stored, out string? normalized) == FolderTabGroupNameStatus.Saved ? normalized ?? string.Empty : string.Empty;

    /// <summary>
    /// Makes a stored name safe to draw. settings.json can be edited by hand, so a value may hold
    /// control or invisible characters or be far too long; it is shown escaped and cut rather than
    /// refused. Null when nothing readable is left.
    /// </summary>
    public static string? Clean(string? stored)
    {
        string trimmed = stored?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return null;
        }

        string visible = UntrustedText.MakeVisible(trimmed, MaxLength);
        return visible.Length == 0 ? null : visible;
    }
}
