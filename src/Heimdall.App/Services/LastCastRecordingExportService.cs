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

using Heimdall.Core.Localization;
using Heimdall.Core.Logging;

namespace Heimdall.App.Services;

/// <summary>
/// "Export the last recording": runs the shared .cast export flow on the recording kept when its
/// session ended. Cancelling at any prompt keeps the recording for a later attempt; only a saved
/// file clears it. Never logs the recording or its display name.
/// </summary>
public sealed class LastCastRecordingExportService
{
    private readonly IDialogService _dialogService;
    private readonly LocalizationManager _localizer;
    private readonly LastCastRecordingStore _store;
    private readonly Action<string> _showStatus;
    private bool _running;

    /// <summary>Creates the service.</summary>
    /// <param name="dialogService">Shows the mask prompt.</param>
    /// <param name="localizer">Words the prompts and status messages.</param>
    /// <param name="store">The slot holding the kept recording.</param>
    /// <param name="showStatus">Shows a one-line message to the user (the status bar).</param>
    public LastCastRecordingExportService(
        IDialogService dialogService,
        LocalizationManager localizer,
        LastCastRecordingStore store,
        Action<string> showStatus)
    {
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _showStatus = showStatus ?? throw new ArgumentNullException(nameof(showStatus));
    }

    /// <summary>True when a recording is kept and no export is running.</summary>
    public bool CanRun() => !_running && _store.Current is not null;

    /// <summary>Runs the export. Never throws.</summary>
    public async Task StartAsync()
    {
        if (_running)
        {
            return;
        }

        KeptCastRecording? snapshot = _store.Current;
        if (snapshot is null)
        {
            return;
        }

        _running = true;
        try
        {
            CastExportResult result = await CastRecordingExporter.ExportAsync(
                snapshot.Recorder,
                snapshot.DisplayName,
                _dialogService,
                key => _localizer[key],
                "CastKeptPromptMessage").ConfigureAwait(true);

            switch (result.Outcome)
            {
                case CastExportOutcome.Saved:
                    _store.TryClear(snapshot);
                    _showStatus(string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _localizer["CastRecordSavedStatus"],
                        snapshot.Recorder.EventCount));
                    break;
                case CastExportOutcome.Cancelled:
                    _showStatus(_localizer["CastKeptExportCancelled"]);
                    break;
                case CastExportOutcome.Refused:
                    _showStatus(string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        _localizer["CastRecordSaveFailed"],
                        result.Message));
                    break;
                default:
                    _showStatus(result.Message ?? _localizer["CastRecordSaveFailed"]);
                    break;
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Kept cast export failed: {ex.GetType().Name}");
        }
        finally
        {
            _running = false;
        }
    }
}
