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

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Heimdall.Core.Configuration;
using Heimdall.Core.Recipes;

namespace Heimdall.App.ViewModels.Settings;

/// <summary>A setting a settings file changes, with the value it has and the value it would take.</summary>
/// <param name="Key">The <see cref="AppSettings"/> property name.</param>
/// <param name="Before">The current value, as JSON.</param>
/// <param name="After">The value from the file, as JSON.</param>
internal sealed record SettingsTransferChange(string Key, JsonNode? Before, JsonNode? After);

/// <summary>
/// Builds and reads the portable settings file: the preferences the settings panel edits, and
/// nothing that is a secret or belongs to this machine.
/// </summary>
/// <remarks>
/// <para>What travels is an allow-list, derived from the panel: a setting is exported only when
/// the panel edits it. Everything else in <see cref="AppSettings"/> stays behind by construction -
/// the vault material, the PIN hash and its lockout, the Git access token, the gateways and
/// their stored passwords, window geometry, the last selection, the migration markers - so a
/// secret added to the settings type later cannot leak through an export nobody updated.</para>
/// <para>One marker travels besides the allow-list: <see cref="AppSettings.RecipesPackMigrated"/>, so an
/// import can tell a file written by a build that knows the Recipes pack from an older one. An older
/// file lists only the packs of its day, so laying its list over the settings must not turn Recipes on;
/// only a file that carries the marker and does not list the pack, whose owner turned it on, does.</para>
/// <para>Two panel settings are held back as well: the credential provider unlock secret, which is
/// a secret the panel happens to edit, and the tools panel toggle, which is window state. A path
/// under the user's own profile is machine-specific and is left out unless the user asks for it.
/// The same allow-list filters an import, so a hand-edited file cannot slip a PIN hash in.</para>
/// </remarks>
internal static partial class SettingsTransfer
{
    /// <summary>The value of <see cref="FormatProperty"/> in a settings file.</summary>
    internal const string FormatName = "heimdall-settings";

    /// <summary>The version this build writes and reads.</summary>
    internal const int FormatVersion = 1;

    internal const string FormatProperty = "format";

    internal const string VersionProperty = "version";

    internal const string SettingsProperty = "settings";

    /// <summary>
    /// The key of the change that stands for "this file turns the Recipes pack on". It is not a
    /// setting: the preview words it as a line of its own, among the sensitive ones.
    /// </summary>
    internal const string RecipesPackTurnedOnKey = "RecipesPackTurnedOn";

    /// <summary>Panel settings that are never exported, although the panel edits them.</summary>
    private static readonly HashSet<string> HeldBack = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.CredentialProviderUnlockSecretEncrypted),
        nameof(AppSettings.ShowToolsPanel),
    };

    /// <summary>The <see cref="AppSettings"/> properties a settings file may carry.</summary>
    internal static IReadOnlySet<string> TransferableKeys { get; } = BuildTransferableKeys();

    private static HashSet<string> BuildTransferableKeys()
    {
        HashSet<string> settingNames = typeof(AppSettings)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (string panelName in SettingsViewModel.PersistedPropertyNames)
        {
            string settingName = SettingsViewModel.SettingNameOf(panelName);
            if (settingNames.Contains(settingName) && !HeldBack.Contains(settingName))
            {
                keys.Add(settingName);
            }
        }

        // TerminalHighlightRules is edited through a collection rather than PersistedPropertyNames
        // (which drives reference-compared dirty tracking and default markers), so add it here.
        if (settingNames.Contains(nameof(AppSettings.TerminalHighlightRules)))
        {
            keys.Add(nameof(AppSettings.TerminalHighlightRules));
        }

        // Travels with the rules: without it an emptied list reads as never configured.
        if (settingNames.Contains(nameof(AppSettings.TerminalHighlightRulesEmptied)))
        {
            keys.Add(nameof(AppSettings.TerminalHighlightRulesEmptied));
        }

        return keys;
    }

    /// <summary>
    /// Builds the settings file for <paramref name="settings"/>.
    /// </summary>
    /// <param name="settings">The settings to export.</param>
    /// <param name="includeUserPaths">Whether values naming the user's profile folder travel too.</param>
    /// <param name="userProfile">The user's profile folder.</param>
    /// <param name="heldBackPaths">How many values were left out because they name that folder.</param>
    internal static JsonObject Export(
        AppSettings settings,
        bool includeUserPaths,
        string userProfile,
        out int heldBackPaths)
    {
        ArgumentNullException.ThrowIfNull(settings);

        JsonObject all = JsonSerializer.SerializeToNode(settings)!.AsObject();
        JsonObject exported = new();
        heldBackPaths = 0;

        foreach (string key in TransferableKeys.Order(StringComparer.Ordinal))
        {
            if (!all.TryGetPropertyValue(key, out JsonNode? value))
            {
                continue;
            }

            if (!includeUserPaths && NamesUserProfile(value, userProfile))
            {
                heldBackPaths++;
                continue;
            }

            JsonNode? carried = key == nameof(AppSettings.CmdLibGitSyncUrl)
                ? WithoutCredentials(value)
                : value?.DeepClone();

            // An address left behind is omitted, not nulled, so an import keeps the one it has.
            if (carried is null && value is not null)
            {
                continue;
            }

            exported[key] = carried;
        }

        if (settings.RecipesPackMigrated)
        {
            exported[nameof(AppSettings.RecipesPackMigrated)] = true;
        }

        return new JsonObject
        {
            [FormatProperty] = FormatName,
            [VersionProperty] = FormatVersion,
            [SettingsProperty] = exported,
        };
    }

    /// <summary>
    /// Lays the settings of a settings file over <paramref name="current"/>.
    /// </summary>
    /// <param name="current">The settings the file is laid over.</param>
    /// <param name="document">The parsed settings file.</param>
    /// <param name="recipesPackForbidden">Whether the organisation policy forbids the Recipes pack.</param>
    /// <returns>The merged settings, and the settings whose value changed with both values.</returns>
    /// <exception cref="FormatException">The document is not a settings file this build reads.</exception>
    internal static (AppSettings Merged, IReadOnlyList<SettingsTransferChange> Changed) Import(
        AppSettings current,
        JsonNode? document,
        bool recipesPackForbidden = false)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (document is not JsonObject root
            || root[FormatProperty]?.GetValueKind() != JsonValueKind.String
            || root[FormatProperty]!.GetValue<string>() != FormatName
            || root[VersionProperty] is not JsonValue versionValue
            || !versionValue.TryGetValue(out int version)
            || version != FormatVersion
            || root[SettingsProperty] is not JsonObject imported)
        {
            throw new FormatException("Not a Heimdall settings file of a supported version.");
        }

        JsonObject merged = JsonSerializer.SerializeToNode(current)!.AsObject();
        List<SettingsTransferChange> changed = [];
        bool turnsRecipesPackOn = false;
        foreach ((string key, JsonNode? fileValue) in imported)
        {
            if (!TransferableKeys.Contains(key))
            {
                continue;
            }

            // A null for a setting that cannot be null, or a null inside a list, passed the import
            // and threw only once the panel loaded it, after the user had confirmed.
            if ((fileValue is null && !AcceptsNull(key))
                || (fileValue is JsonArray items && items.Any(item => item is null)))
            {
                throw new FormatException($"The settings file holds an empty value for {key}.");
            }

            // A folder a recipe may run programs from has to pass the same rule as one added in the
            // panel: a network or device path in a settings file is dropped, not carried over.
            JsonNode? value = key == nameof(AppSettings.RecipeProgramFolders) ? KeepAcceptableFolders(fileValue) : fileValue;
            if (key == nameof(AppSettings.DisabledToolPacks))
            {
                value = KeepRecipesPackOff(current, fileValue, imported, recipesPackForbidden, out bool turnsOn);
                turnsRecipesPackOn |= turnsOn;
            }

            JsonNode? before = merged[key];
            if (!JsonNode.DeepEquals(before, value))
            {
                changed.Add(new SettingsTransferChange(key, before?.DeepClone(), value?.DeepClone()));
            }

            merged[key] = value?.DeepClone();
        }

        // A file written before the flag existed: its empty list means the built-in rules, whatever
        // the flag of these settings says.
        if (imported[nameof(AppSettings.TerminalHighlightRules)] is JsonArray { Count: 0 }
            && !imported.ContainsKey(nameof(AppSettings.TerminalHighlightRulesEmptied))
            && merged[nameof(AppSettings.TerminalHighlightRulesEmptied)]?.GetValueKind() == JsonValueKind.True)
        {
            changed.Add(new SettingsTransferChange(
                nameof(AppSettings.TerminalHighlightRulesEmptied), JsonValue.Create(true), JsonValue.Create(false)));
            merged[nameof(AppSettings.TerminalHighlightRulesEmptied)] = false;
        }

        if (turnsRecipesPackOn)
        {
            merged[nameof(AppSettings.RecipesPackMigrated)] = true;
            changed.Add(new SettingsTransferChange(RecipesPackTurnedOnKey, JsonValue.Create(false), JsonValue.Create(true)));
        }

        AppSettings result = merged.Deserialize<AppSettings>()
            ?? throw new FormatException("The settings file could not be read.");
        return (result, changed);
    }

    /// <summary>
    /// The repository address as a settings file may carry it, or null to leave it out:
    /// no "@": as typed, except a "://" address that is not an absolute URI, which is left out;
    /// more than one "@": left out, whatever the form;
    /// one "@": a "://" address whose user part .NET reads loses its credentials (SSH keeps the
    /// user name and loses the password only), user@host:path travels as typed, and anything
    /// else is left out.
    /// </summary>
    internal static JsonNode? WithoutCredentials(JsonNode? value)
    {
        if (value is not JsonValue scalar || scalar.GetValueKind() != JsonValueKind.String)
        {
            return value?.DeepClone();
        }

        string address = scalar.GetValue<string>();
        bool hasScheme = address.Contains(Uri.SchemeDelimiter, StringComparison.Ordinal);
        bool parsed = Uri.TryCreate(address, UriKind.Absolute, out Uri? uri);
        if (hasScheme && !parsed)
        {
            return null;
        }

        int atSigns = address.AsSpan().Count('@');
        if (atSigns == 0)
        {
            return value.DeepClone();
        }

        if (atSigns > 1)
        {
            return null;
        }

        if (!hasScheme)
        {
            return ScpAddress().IsMatch(address) ? value.DeepClone() : null;
        }

        if (string.IsNullOrEmpty(uri!.UserInfo))
        {
            return null;
        }

        if (uri.Scheme == Uri.UriSchemeSsh)
        {
            if (!uri.UserInfo.Contains(':', StringComparison.Ordinal))
            {
                return value.DeepClone();
            }

            // AbsoluteUri keeps the escapes of the user name and the path.
            UriBuilder withoutPassword = new(uri) { Password = string.Empty };
            return JsonValue.Create(withoutPassword.Uri.AbsoluteUri);
        }

        UriBuilder builder = new(uri) { UserName = string.Empty, Password = string.Empty };
        return JsonValue.Create(builder.Uri.ToString());
    }

    /// <summary>The scp form, user@host:path.</summary>
    [GeneratedRegex(@"\A[^:/\s@]+@[^:/\s]+:", RegexOptions.CultureInvariant)]
    private static partial Regex ScpAddress();

    /// <summary>
    /// The list of switched-off packs a settings file would set, with the Recipes pack kept in it when
    /// it is in the list now and the file does not speak for it: a file written before the pack
    /// existed lists only the packs of its day, and no file turns a pack that runs programs on by
    /// leaving it out. A file that carries <see cref="AppSettings.RecipesPackMigrated"/> was written by
    /// a build that knows the pack, so leaving it out of the list is the owner's choice.
    /// </summary>
    private static JsonNode? KeepRecipesPackOff(AppSettings current, JsonNode? fileValue, JsonObject imported, bool forbidden, out bool turnsOn)
    {
        turnsOn = false;
        if (fileValue is not JsonArray fileList
            || !SettingsViewModel.ListsPack(current.DisabledToolPacks, Heimdall.Core.Models.ToolPack.Recipes)
            || fileList.Any(IsRecipesPackName))
        {
            return fileValue;
        }

        // Under a policy veto the pack stays off whatever the file says, so the file does not get to set the marker.
        if (!forbidden
            && imported[nameof(AppSettings.RecipesPackMigrated)] is JsonValue marker
            && marker.GetValueKind() == JsonValueKind.True)
        {
            turnsOn = true;
            return fileValue;
        }

        JsonArray kept = (JsonArray)fileList.DeepClone();
        kept.Add(nameof(Heimdall.Core.Models.ToolPack.Recipes));
        return kept;
    }

    private static bool IsRecipesPackName(JsonNode? item)
        => item is JsonValue scalar
            && scalar.GetValueKind() == JsonValueKind.String
            && SettingsViewModel.ListsPack([scalar.GetValue<string>()], Heimdall.Core.Models.ToolPack.Recipes);

    /// <summary>The folders of a settings file that pass <see cref="RecipeFolderRule"/>, in their stored form; other values are left alone.</summary>
    private static JsonNode? KeepAcceptableFolders(JsonNode? value)
    {
        if (value is not JsonArray folders)
        {
            return value;
        }

        JsonArray kept = [];
        List<string> seen = [];
        foreach (JsonNode? item in folders)
        {
            if (item is not JsonValue scalar || !scalar.TryGetValue(out string? text)
                || RecipeFolderRule.Check(text, seen) != RecipeFolderRefusal.None)
            {
                continue;
            }

            string normalized = RecipeFolderRule.Normalize(text);
            seen.Add(normalized);
            kept.Add(normalized);
        }

        return kept;
    }

    private static readonly System.Reflection.NullabilityInfoContext Nullability = new();

    /// <summary>Whether the setting saved under <paramref name="key"/> may hold null.</summary>
    private static bool AcceptsNull(string key)
    {
        System.Reflection.PropertyInfo? property = typeof(AppSettings).GetProperty(key);
        if (property is null)
        {
            return false;
        }

        lock (Nullability)
        {
            return Nullability.Create(property).WriteState == System.Reflection.NullabilityState.Nullable;
        }
    }

    /// <summary>Whether a value names the user's profile folder anywhere inside it.</summary>
    internal static bool NamesUserProfile(JsonNode? value, string userProfile)
    {
        if (value is null || string.IsNullOrWhiteSpace(userProfile))
        {
            return false;
        }

        return value switch
        {
            JsonValue scalar when scalar.GetValueKind() == JsonValueKind.String =>
                scalar.GetValue<string>().Contains(userProfile, StringComparison.OrdinalIgnoreCase),
            JsonArray array => array.Any(item => NamesUserProfile(item, userProfile)),
            JsonObject obj => obj.Any(property => NamesUserProfile(property.Value, userProfile)),
            _ => false,
        };
    }
}
