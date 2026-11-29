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

using Heimdall.Core.Logging;
using Heimdall.Terminal.Logging;

namespace Heimdall.App.Services;

/// <summary>How an export of a .cast recording ended.</summary>
public enum CastExportOutcome
{
    /// <summary>The file was written.</summary>
    Saved,

    /// <summary>The user declined, at the mask prompt or the save dialog.</summary>
    Cancelled,

    /// <summary>Masking was required but a redaction rule timed out; nothing was written.</summary>
    Refused,

    /// <summary>Another error stopped the export.</summary>
    Failed
}

/// <summary>The outcome of an export and, for a refusal or a failure, the text to show.</summary>
/// <param name="Outcome">How the export ended.</param>
/// <param name="Message">Localized refusal or failure text; null otherwise.</param>
public readonly record struct CastExportResult(CastExportOutcome Outcome, string? Message = null);

/// <summary>
/// The one export flow of a .cast recording: ask whether to mask secrets (masked by default),
/// serialize, then ask where to save. Shared by the explicit stop and by the kept recording.
/// </summary>
public static class CastRecordingExporter
{
    /// <summary>Runs the export flow.</summary>
    /// <param name="recorder">The stopped recorder.</param>
    /// <param name="displayName">Session display name the file name is based on.</param>
    /// <param name="dialogService">Shows the mask prompt; when null the export is masked without asking.</param>
    /// <param name="localize">Resolves a locale key.</param>
    /// <param name="promptMessageKey">Locale key of the mask prompt message.</param>
    public static async Task<CastExportResult> ExportAsync(
        AsciinemaCastRecorder recorder,
        string? displayName,
        IDialogService? dialogService,
        Func<string, string> localize,
        string promptMessageKey)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(localize);
        ArgumentException.ThrowIfNullOrEmpty(promptMessageKey);

        try
        {
            var decision = CastExportMaskChoice.Mask;
            if (dialogService is not null)
            {
                int? picked = await dialogService.ShowChoiceAsync(
                    localize("CastRecordMaskPromptTitle"),
                    localize(promptMessageKey),
                    CastExportMaskDecision.Choices(localize),
                    CastExportMaskDecision.MaskIndex,
                    localize("BtnCancel")).ConfigureAwait(true);
                decision = CastExportMaskDecision.FromChoice(picked);
            }

            if (decision == CastExportMaskChoice.Cancel)
            {
                return new CastExportResult(CastExportOutcome.Cancelled);
            }

            bool maskSecrets = decision == CastExportMaskChoice.Mask;

            (string serialized, bool refused, string? ruleId) = await Task.Run(() =>
            {
                string content = recorder.SerializeToCastV2(maskSecrets, out bool wasRefused, out string? rule);
                return (content, wasRefused, rule);
            }).ConfigureAwait(true);

            if (refused)
            {
                return new CastExportResult(
                    CastExportOutcome.Refused,
                    string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        localize("CastRecordMaskRefused"),
                        ruleId ?? "unknown"));
            }

            string safeBase = string.IsNullOrWhiteSpace(displayName)
                ? "session"
                : new string(displayName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            var saveDialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "asciinema v2 (*.cast)|*.cast",
                FileName = $"{safeBase}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.cast"
            };

            if (saveDialog.ShowDialog() != true)
            {
                return new CastExportResult(CastExportOutcome.Cancelled);
            }

            await System.IO.File.WriteAllTextAsync(
                saveDialog.FileName,
                serialized,
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(true);

            return new CastExportResult(CastExportOutcome.Saved);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"asciinema cast save failed: {ex.GetType().Name}");
            return new CastExportResult(
                CastExportOutcome.Failed,
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    localize("CastRecordSaveFailed"),
                    ex.Message));
        }
    }
}
