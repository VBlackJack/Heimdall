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

using System.IO;
using System.Text.Json;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Services;

/// <summary>
/// Persists and loads terminal macros beneath the user-writable application data root.
/// </summary>
public static class MacroService
{
    internal const int MaxMacroIdLength = 128;

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly string MacroDirectory =
        ApplicationDataPathResolver.GetMacrosDirectory(
            ApplicationDataPathResolver.Resolve());

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Saves a macro to a JSON file named after its ID. A macro can hold typed commands, so the
    /// directory and the file are readable only by the current user, Administrators and SYSTEM.
    /// </summary>
    public static async Task SaveMacroAsync(TerminalMacro macro)
    {
        ArgumentNullException.ThrowIfNull(macro);

        EnsureMacroDirectory();

        var filePath = ResolveMacroFilePath(MacroDirectory, macro.Id);
        var json = JsonSerializer.Serialize(macro, JsonOptions);
        await SecureFileWriter.WriteAllTextAtomicAsync(filePath, json).ConfigureAwait(false);

        Core.Logging.FileLogger.Info($"Macro saved: {Core.Logging.LogIdentity.Macro(macro.Id)}");
    }

    internal static string ResolveMacroFilePath(string directory, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        if (!IsValidMacroId(id))
        {
            throw new ArgumentException("Macro identifier is invalid.", nameof(id));
        }

        string fullDirectory = Path.GetFullPath(directory);
        string directoryPrefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(Path.Combine(fullDirectory, $"{id}.json"));

        if (!fullPath.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Macro path resolves outside the macros directory.", nameof(id));
        }

        return fullPath;
    }

    internal static TerminalMacro? ParseMacroFile(string filePath, string json)
    {
        string? baseName = string.IsNullOrWhiteSpace(filePath)
            ? null
            : Path.GetFileNameWithoutExtension(filePath);

        if (!IsValidMacroId(baseName))
        {
            Core.Logging.FileLogger.Warn("Skipping macro file with an invalid identifier.");
            return null;
        }

        var macro = JsonSerializer.Deserialize<TerminalMacro>(json, ReadOptions);
        if (macro is null)
        {
            return null;
        }

        macro.Id = baseName!;
        return macro;
    }

    private static bool IsValidMacroId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaxMacroIdLength)
        {
            return false;
        }

        if (id is "." or "..")
        {
            return false;
        }

        return id.IndexOfAny(InvalidFileNameChars) < 0;
    }

    private static void EnsureMacroDirectory()
    {
        if (Directory.Exists(MacroDirectory))
        {
            return;
        }

        try
        {
            SecureFileWriter.CreateRestrictedDirectory(MacroDirectory);
        }
        catch (IOException) when (Directory.Exists(MacroDirectory))
        {
            // Created by another writer between the check and the call: nothing to do.
        }
    }

    /// <summary>Loads all saved macros from the macros directory.</summary>
    public static async Task<List<TerminalMacro>> LoadMacrosAsync()
    {
        var macros = new List<TerminalMacro>();

        if (!Directory.Exists(MacroDirectory))
        {
            return macros;
        }

        foreach (var file in Directory.GetFiles(MacroDirectory, "*.json"))
        {
            try
            {
                var json = await File.ReadAllTextAsync(file, System.Text.Encoding.UTF8).ConfigureAwait(false);
                var macro = ParseMacroFile(file, json);
                if (macro is not null)
                {
                    macros.Add(macro);
                }
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Warn($"Failed to load a macro file", ex);
            }
        }

        return macros.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Loads all saved macros synchronously. Use for UI-thread context menu population.</summary>
    public static List<TerminalMacro> LoadMacros()
    {
        var macros = new List<TerminalMacro>();

        if (!Directory.Exists(MacroDirectory))
        {
            return macros;
        }

        foreach (var file in Directory.GetFiles(MacroDirectory, "*.json"))
        {
            try
            {
                var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
                var macro = ParseMacroFile(file, json);
                if (macro is not null)
                {
                    macros.Add(macro);
                }
            }
            catch (Exception ex)
            {
                Core.Logging.FileLogger.Warn($"Failed to load a macro file", ex);
            }
        }

        return macros.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Deletes a macro file by its ID.</summary>
    public static void DeleteMacro(string id)
    {
        var filePath = ResolveMacroFilePath(MacroDirectory, id);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
            Core.Logging.FileLogger.Info($"Macro deleted: {Core.Logging.LogIdentity.Macro(id)}");
        }
    }
}
