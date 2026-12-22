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

using System.Globalization;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh;

/// <summary>Why a rotation refused to deploy: the restrictions of the old key could not be carried over.</summary>
public enum SshKeyRestrictionRefusal
{
    None,

    /// <summary>The server did not answer the reading of the key files as asked.</summary>
    ListingNotAnswered,

    /// <summary>A key file is a symbolic link, unreadable or larger than the read limit.</summary>
    FileNotRead,

    /// <summary>A line holds the old key but cannot be parsed, so its restrictions are unknown.</summary>
    UnreadableKeyLine,

    /// <summary>Two lines hold the old key with different options.</summary>
    ConflictingOptions,

    /// <summary>The options hold <c>command=</c>, <c>cert-authority</c> or <c>principals=</c>.</summary>
    ForcedCommandOrCertificate,

    /// <summary>The options cannot be copied: backslash, control character, length or unreadable date.</summary>
    UnusableOptions,

    /// <summary>The old key's <c>expiry-time=</c> is already past.</summary>
    Expired
}

/// <summary>Outcome of installing the new key of a rotation.</summary>
/// <param name="Deployment">What happened to the new key line.</param>
/// <param name="Refusal">Why nothing was written, when the old key's restrictions were the reason.</param>
public sealed record SshKeyRotationDeployResult(
    SshPublicKeyDeployResult Deployment,
    SshKeyRestrictionRefusal Refusal = SshKeyRestrictionRefusal.None)
{
    /// <summary>The options written in front of the new key; empty when none were found. Never logged.</summary>
    public string CopiedOptions { get; init; } = string.Empty;

    /// <summary>The date of a copied <c>expiry-time=</c>.</summary>
    public DateTime? ExpiresOn { get; init; }

    /// <summary>The old key asked for a hardware touch or PIN that the new software key cannot ask.</summary>
    public bool HardwareProtectionLost { get; init; }

    /// <summary>The key files were read for the old key; false when there is no readable old public key.</summary>
    public bool OldKeyChecked { get; init; }
}

// The options in front of the old key on the server, or the reason the rotation must not write anything.
internal sealed record SshKeyRestrictionScan(
    SshKeyRestrictionRefusal Refusal,
    string Options = "",
    DateTime? ExpiresOn = null,
    bool HardwareProtectionLost = false)
{
    private const string ExpiryOption = "expiry-time";
    private const string HardwareKeyTypePrefix = "sk-";

    // What a byte that is not UTF-8 reads as: copying it would write other bytes than the server holds.
    private const char ReplacementCharacter = '\uFFFD';

    // The furthest a zone is behind UTC.
    private static readonly TimeSpan LatestZoneLag = TimeSpan.FromHours(12);

    // A new key cannot be tried out with a forced command, and a certificate line is not a key line.
    private static readonly string[] RefusedOptions = ["command", "cert-authority", "principals"];

    private static readonly string[] HardwareOptions = ["verify-required", "no-touch-required"];

    private static readonly string[] ExpiryFormats = ["yyyyMMdd", "yyyyMMddHHmm", "yyyyMMddHHmmss"];

    /// <summary>Reads the answer of the listing command for the two default files.</summary>
    internal static SshKeyRestrictionScan FromListing(
        int? exitStatus,
        string output,
        string error,
        string nonce,
        string oldIdentity,
        DateTimeOffset now)
    {
        SshAuthorizedKeysListResult list = SshAuthorizedKeysService.ParseListResponse(
            exitStatus, output, error, AuthorizedKeysFileSet.Default, nonce);
        if (!list.Success)
        {
            return new(list.ErrorCode == SshAuthorizedKeysErrorCode.SymlinkRefused
                ? SshKeyRestrictionRefusal.FileNotRead
                : SshKeyRestrictionRefusal.ListingNotAnswered);
        }

        string[] lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string markerPrefix = $"{SshAuthorizedKeysService.FileSectionMarker}_{nonce} ";

        // The first file's marker is always printed: without it, something else answered.
        if (!lines.Any(line => string.Equals(line.TrimEnd(), markerPrefix + "0", StringComparison.Ordinal)))
        {
            return new(SshKeyRestrictionRefusal.ListingNotAnswered);
        }

        if (list.NotInspected.Count > 0)
        {
            return new(SshKeyRestrictionRefusal.FileNotRead);
        }

        string[] identity = oldIdentity.Split(' ');
        string keyType = identity[0];
        string blob = identity[1];

        // A line the parser skips must never read as "the old key is not there".
        int holding = lines
            .Select(static line => line.Trim())
            .Count(line => !line.StartsWith('#')
                && !line.StartsWith(markerPrefix, StringComparison.Ordinal)
                && line.Contains(blob, StringComparison.Ordinal));
        AuthorizedKeyEntry[] entries = list.Entries
            .Where(entry => string.Equals(entry.KeyBase64, blob, StringComparison.Ordinal))
            .ToArray();
        if (holding != entries.Length)
        {
            return new(SshKeyRestrictionRefusal.UnreadableKeyLine);
        }

        string[] options = entries.Select(static entry => entry.Options).Distinct(StringComparer.Ordinal).ToArray();
        if (options.Length > 1)
        {
            return new(SshKeyRestrictionRefusal.ConflictingOptions);
        }

        return FromOptions(options.Length == 0 ? string.Empty : options[0], keyType, now);
    }

    private static SshKeyRestrictionScan FromOptions(string options, string keyType, DateTimeOffset now)
    {
        bool hardwareKey = keyType.StartsWith(HardwareKeyTypePrefix, StringComparison.Ordinal);
        if (options.Length == 0)
        {
            return new(SshKeyRestrictionRefusal.None, HardwareProtectionLost: hardwareKey);
        }

        if (options.Contains('\\')
            || options.Contains(ReplacementCharacter)
            || options.Any(char.IsControl)
            || !SshAuthorizedKeysService.TryValidateOptions(options, out string normalized))
        {
            return new(SshKeyRestrictionRefusal.UnusableOptions);
        }

        List<(string Name, string Value)> items = Split(normalized);
        if (items.Any(item => RefusedOptions.Contains(item.Name, StringComparer.OrdinalIgnoreCase)))
        {
            return new(SshKeyRestrictionRefusal.ForcedCommandOrCertificate);
        }

        DateTime? expiresOn = null;
        foreach ((string _, string value) in items.Where(
            static item => string.Equals(item.Name, ExpiryOption, StringComparison.OrdinalIgnoreCase)))
        {
            if (!TryParseExpiry(value, out DateTime expiry, out bool inUtc))
            {
                return new(SshKeyRestrictionRefusal.UnusableOptions);
            }

            // The zone of a time without a suffix is the server's, unknown here: it is refused only once it
            // has passed in every zone, and the verification of the new key decides until then.
            DateTime passedEverywhere = inUtc ? expiry : expiry + LatestZoneLag;
            if (passedEverywhere <= now.UtcDateTime)
            {
                return new(SshKeyRestrictionRefusal.Expired);
            }

            expiresOn = expiresOn is { } earlier && earlier <= expiry.Date ? earlier : expiry.Date;
        }

        bool hardwareOption = items.Any(
            item => HardwareOptions.Contains(item.Name, StringComparer.OrdinalIgnoreCase));
        return new(SshKeyRestrictionRefusal.None, normalized, expiresOn, hardwareKey || hardwareOption);
    }

    // Splits on the commas that are outside quotes; the text holds no backslash, so a quote always toggles.
    private static List<(string Name, string Value)> Split(string options)
    {
        var items = new List<(string, string)>();
        bool inQuotes = false;
        int start = 0;
        for (int i = 0; i <= options.Length; i++)
        {
            if (i < options.Length)
            {
                inQuotes ^= options[i] == '"';
                if (inQuotes || options[i] != ',')
                {
                    continue;
                }
            }

            string item = options[start..i];
            int equals = item.IndexOf('=', StringComparison.Ordinal);
            items.Add(equals < 0 ? (item, string.Empty) : (item[..equals], item[(equals + 1)..].Trim('"')));
            start = i + 1;
        }

        return items;
    }

    private static bool TryParseExpiry(string value, out DateTime expiry, out bool inUtc)
    {
        inUtc = value.EndsWith('Z');
        string digits = inUtc ? value[..^1] : value;
        return DateTime.TryParseExact(
            digits,
            ExpiryFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out expiry);
    }
}
