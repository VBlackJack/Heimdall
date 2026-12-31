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
using System.Text.Json.Serialization;
using Heimdall.Core.Configuration;
using TwinShell.Core.Constants;
using TwinShell.Core.Enums;
using TwinShell.Core.Helpers;
using TwinShell.Core.Interfaces;
using ActionModel = TwinShell.Core.Models.Action;
using CommandBatch = TwinShell.Core.Models.CommandBatch;
using CommandExample = TwinShell.Core.Models.CommandExample;
using CommandTemplate = TwinShell.Core.Models.CommandTemplate;

namespace Heimdall.App.Services.Import;

/// <summary>
/// Pure import/export workflow for the Command Library. Builds and writes the
/// JSON envelope on export and parses/merges actions on import without touching
/// WPF, dialogs, or view-model busy state. The maximum import file size is
/// injectable so the limit can be exercised in tests.
/// </summary>
public sealed class CommandLibraryTransferService(
    long maxImportFileSizeBytes = AppConstants.MaxImportFileSizeBytes) : ICommandLibraryTransferService
{
    private static readonly JsonSerializerOptions ExportOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions ImportOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 32,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <inheritdoc/>
    public Task<int> ExportAsync(IReadOnlyList<ActionModel> actions, string path)
        => ExportAsync(actions, [], path);

    /// <inheritdoc/>
    public async Task<int> ExportAsync(IReadOnlyList<ActionModel> actions, IReadOnlyList<CommandBatch> runbooks, string path)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(runbooks);

        // Keys written as they appear in the file: the naming policy does not reach dictionary keys.
        var envelope = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schemaVersion"] = "1.0",
            ["exportDate"] = DateTime.UtcNow,
            ["totalActions"] = actions.Count,
            ["actions"] = actions
        };

        // Optional: a file without runbooks reads exactly as it did before they existed.
        if (runbooks.Count > 0)
        {
            envelope["runbooks"] = runbooks.Select(RunbookTransferModel.FromRunbook).ToList();
        }

        var json = JsonSerializer.Serialize(envelope, ExportOptions);
        await File.WriteAllTextAsync(path, json);

        return actions.Count;
    }

    /// <inheritdoc/>
    public Task<CommandLibraryImportResult> ImportAsync(IActionService actionService, string path)
        => ImportAsync(actionService, null, path);

    /// <inheritdoc/>
    public async Task<CommandLibraryImportResult> ImportAsync(
        IActionService actionService,
        IBatchService? batchService,
        string path)
    {
        string json;
        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length > maxImportFileSizeBytes)
            {
                return CommandLibraryImportResult.FileTooLarge();
            }

            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Reading the length of a file that has gone away, or that another process
            // holds, throws here rather than returning an outcome. Left uncaught it
            // reached the view model's generic envelope, which showed the raw exception
            // message - unlocalized, and carrying the full path into a dialog.
            Heimdall.Core.Logging.FileLogger.Warn(
                "[CommandLibrary] Import could not read the file", ex);
            return CommandLibraryImportResult.FileUnreadable();
        }

        var actions = ParseImportJson(json) ?? [];
        var runbooks = batchService is null ? [] : ParseRunbooks(json);
        if (actions.Count == 0 && runbooks.Count == 0)
        {
            return CommandLibraryImportResult.InvalidFormat();
        }

        var (result, actionIds) = await MergeActionsAsync(actionService, actions);
        if (runbooks.Count == 0)
        {
            return result;
        }

        var (runbooksImported, runbooksUpdated, runbooksSkipped) = await MergeRunbooksAsync(batchService!, runbooks, actionIds);
        return result.WithRunbooks(runbooksImported, runbooksUpdated, runbooksSkipped);
    }

    /// <summary>
    /// Merges imported runbooks by public id, the way actions are merged: one the operator owns is
    /// updated in place, keeping its local identity, creation date and last run; a new one is
    /// added; one without a name, or matching a runbook the operator does not own, is skipped.
    /// A step whose action is in <paramref name="actionIds"/>, keyed by the id the file gives it,
    /// is pointed at the id that action has here; any other step keeps its own.
    /// </summary>
    internal static async Task<(int Imported, int Updated, int Skipped)> MergeRunbooksAsync(
        IBatchService batchService,
        IReadOnlyList<RunbookTransferModel> runbooks,
        IReadOnlyDictionary<string, string>? actionIds = null)
    {
        int imported = 0, updated = 0, skipped = 0;

        foreach (var model in runbooks)
        {
            if (model is null
                || string.IsNullOrWhiteSpace(model.Name)
                || model.Name.Length > AppConstants.MaxImportActionTitleLength)
            {
                skipped++;
                continue;
            }

            var runbook = model.ToRunbook();
            foreach (var step in runbook.Commands)
            {
                if (step.ActionId is not null && actionIds?.TryGetValue(step.ActionId, out var localId) == true)
                {
                    step.ActionId = localId;
                }
            }

            var existing = model.PublicId == Guid.Empty
                ? null
                : await batchService.GetBatchByPublicIdAsync(model.PublicId);

            if (existing is null)
            {
                if (runbook.PublicId == Guid.Empty)
                {
                    runbook.PublicId = Guid.NewGuid();
                }

                await batchService.CreateBatchAsync(runbook);
                imported++;
            }
            else if (existing.IsUserCreated)
            {
                runbook.Id = existing.Id;
                runbook.PublicId = existing.PublicId;
                runbook.CreatedAt = existing.CreatedAt;
                runbook.LastExecutedAt = existing.LastExecutedAt;
                foreach (var step in runbook.Commands)
                {
                    step.BatchId = existing.Id;
                }

                await batchService.UpdateBatchAsync(runbook);
                updated++;
            }
            else
            {
                skipped++;
            }
        }

        return (imported, updated, skipped);
    }

    private static async Task<(CommandLibraryImportResult Result, Dictionary<string, string> ActionIds)> MergeActionsAsync(
        IActionService actionService,
        List<ActionModel> actions)
    {
        int imported = 0, updated = 0, skipped = 0, truncatedExamples = 0;

        // The id each action has in the file, against the id it is stored under here.
        var actionIds = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var action in actions)
        {
            if (action is null
                || string.IsNullOrWhiteSpace(action.Title)
                || string.IsNullOrWhiteSpace(action.Category)
                || action.Title.Length > AppConstants.MaxImportActionTitleLength
                || action.Category.Length > AppConstants.MaxImportActionCategoryLength)
            {
                skipped++;
                continue;
            }

            // An export taken before the categories became keys carries the old shipped
            // strings; they land in the group the shipped actions now use.
            action.Category = CategoryMigration.Normalize(action.Category);
            NormalizeEnumDomains(action);
            NormalizeParameterQuoting(action);
            var truncatedHere = TruncateExampleLists(action);

            // A file may say "id": null, which no step can refer to.
            string? fileId = action.Id;
            var existing = await actionService.GetActionByPublicIdAsync(action.PublicId)
                ?? await actionService.GetActionByIdAsync(action.Id);
            if (existing is not null)
            {
                if (fileId is not null)
                {
                    actionIds[fileId] = existing.Id;
                }

                if (existing.IsUserCreated)
                {
                    action.Id = existing.Id;
                    action.PublicId = existing.PublicId;
                    action.IsUserCreated = existing.IsUserCreated;
                    action.UpdatedAt = DateTime.UtcNow;
                    await actionService.UpdateActionAsync(action);
                    updated++;
                    truncatedExamples += truncatedHere;
                }
                else
                {
                    skipped++;
                }
            }
            else
            {
                action.IsUserCreated = true;
                action.CreatedAt = DateTime.UtcNow;
                action.UpdatedAt = DateTime.UtcNow;
                await actionService.CreateActionAsync(action);
                if (fileId is not null)
                {
                    actionIds[fileId] = action.Id;
                }

                imported++;
                truncatedExamples += truncatedHere;
            }
        }

        if (truncatedExamples > 0)
        {
            Heimdall.Core.Logging.FileLogger.Warn(
                $"[CommandLibrary] Import kept the first {ValidationConstants.MaxActionExamplesCount} examples per list; {truncatedExamples} example(s) beyond that were dropped");
        }

        return (CommandLibraryImportResult.Success(imported, updated, skipped, truncatedExamples), actionIds);
    }

    /// <summary>
    /// Cuts each example list of <paramref name="action"/> to
    /// <see cref="ValidationConstants.MaxActionExamplesCount"/>, keeping the first entries,
    /// and returns how many examples were dropped.
    /// </summary>
    /// <remarks>
    /// Truncated rather than rejected: an action with too many examples is still a good
    /// action, and the shipped catalogue is held to the same bound by a guard test, so an
    /// export of it re-imports unchanged. The count goes into the result the way skipped
    /// actions do; the import summary shows per-action counts only, so it is logged rather
    /// than shown.
    /// </remarks>
    private static int TruncateExampleLists(ActionModel action)
    {
        return Truncate(action.Examples) + Truncate(action.WindowsExamples) + Truncate(action.LinuxExamples);

        static int Truncate(List<CommandExample>? examples)
        {
            if (examples is null || examples.Count <= ValidationConstants.MaxActionExamplesCount)
            {
                return 0;
            }

            var dropped = examples.Count - ValidationConstants.MaxActionExamplesCount;
            examples.RemoveRange(ValidationConstants.MaxActionExamplesCount, dropped);
            return dropped;
        }
    }

    /// <summary>
    /// Brings <see cref="ActionModel.Level"/> and <see cref="ActionModel.Platform"/> back
    /// inside their declared enum domains.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="JsonStringEnumConverter"/> accepts raw numbers as well as names and does
    /// not check them against the enum, so an import file can declare <c>"level": 99</c>
    /// and have it persist verbatim. Out-of-domain values then split decisions that are
    /// meant to be one: the list filter matches the level exactly and never shows such an
    /// action, while <c>DangerousCommandGuard</c> reads the same value as at-or-above
    /// <see cref="CriticalityLevel.Dangerous"/> and prompts.
    /// </para>
    /// <para>
    /// Each field is snapped to the safe end of its domain rather than rejecting the whole
    /// action, matching what <see cref="NormalizeParameterQuoting"/> already does for
    /// quoting: an unreadable risk becomes <see cref="CriticalityLevel.Dangerous"/>, and an
    /// unreadable platform becomes <see cref="Platform.Both"/>, which is what the platform
    /// label already displayed for unknown values.
    /// </para>
    /// </remarks>
    private static void NormalizeEnumDomains(ActionModel action)
    {
        if (!Enum.IsDefined(action.Level))
        {
            action.Level = CriticalityLevel.Dangerous;
        }

        if (!Enum.IsDefined(action.Platform))
        {
            action.Platform = Platform.Both;
        }
    }

    /// <summary>
    /// Re-validates the trust assumption that <see cref="QuotingMode.InlineInQuotes"/>
    /// carries at persistence time: the parameter placeholder must already sit inside a
    /// single-quoted span of its command pattern. An imported file can declare
    /// <c>InlineInQuotes</c> on a placeholder that lives outside any quotes, which would
    /// inject the value with neither surrounding quotes nor full escaping. Any such
    /// parameter is reset to the safe default so the generator falls back to
    /// <see cref="QuotingMode.ShellQuote"/> (full single-quote wrapping).
    /// </summary>
    private static void NormalizeParameterQuoting(ActionModel action)
    {
        NormalizeTemplateQuoting(action.WindowsCommandTemplate);
        NormalizeTemplateQuoting(action.LinuxCommandTemplate);
    }

    private static void NormalizeTemplateQuoting(CommandTemplate? template)
    {
        if (template?.Parameters is not { Count: > 0 } parameters)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            if (parameter is null || parameter.Quoting != QuotingMode.InlineInQuotes)
            {
                continue;
            }

            if (!CommandPatternQuoting.IsPlaceholderOnlyInSingleQuotedSpans(
                    template.CommandPattern, parameter.Name ?? string.Empty, template.Platform == Platform.Windows))
            {
                parameter.Quoting = QuotingMode.ShellQuote;
            }
        }
    }

    /// <summary>
    /// The runbooks of a bulk envelope's optional <c>runbooks</c> array; empty when the file has
    /// none or the array cannot be read.
    /// </summary>
    internal static List<RunbookTransferModel> ParseRunbooks(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("runbooks", out var runbooksElement)
                && runbooksElement.ValueKind == JsonValueKind.Array)
            {
                return JsonSerializer.Deserialize<List<RunbookTransferModel>>(
                    runbooksElement.GetRawText(), ImportOptions)?
                    .Where(model => model is not null)
                    .ToList() ?? [];
            }

            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static List<ActionModel>? ParseImportJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Bulk format: { "actions": [...] }
            if (root.TryGetProperty("actions", out var actionsElement)
                && actionsElement.ValueKind == JsonValueKind.Array)
            {
                return JsonSerializer.Deserialize<List<ActionModel>>(
                    actionsElement.GetRawText(), ImportOptions);
            }

            // Single-action format: { "id": "...", "title": "..." }
            if (root.TryGetProperty("id", out _) && root.TryGetProperty("title", out _))
            {
                var single = JsonSerializer.Deserialize<ActionModel>(json, ImportOptions);
                return single is not null ? [single] : null;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }
}
