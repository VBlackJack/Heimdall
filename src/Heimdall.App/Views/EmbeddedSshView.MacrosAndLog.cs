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

using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Macros;
using Heimdall.App.ViewModels;
using Heimdall.Core.Models;
using Heimdall.Terminal.Logging;
using Heimdall.Terminal.Macros;

namespace Heimdall.App.Views;

public partial class EmbeddedSshView
{
    /// <summary>Whether a transcript recording is currently active for this session.</summary>
    public bool IsTranscriptActive =>
        SessionLogService is not null
        && _sessionLogKey is not null
        && SessionLogService.IsSessionActive(_sessionLogKey);

    /// <summary>
    /// Starts (or restarts) transcript recording for this session through the shared
    /// <see cref="ISessionLogService"/>, bypassing the auto-start gate. Used by the manual
    /// Start Transcript menu action.
    /// </summary>
    /// <returns>The log file path, or <c>null</c> if recording could not start.</returns>
    public string? StartTranscript() => StartSessionLog();

    /// <summary>Stops the active transcript recording for this session, if any.</summary>
    public void StopTranscript()
    {
        if (SessionLogService is not null && _sessionLogKey is not null)
        {
            SessionLogService.StopSession(_sessionLogKey);
        }
    }

    /// <summary>Whether an asciinema (.cast v2) session recording is currently active.</summary>
    public bool IsRecordingCast => _castRecorder is { IsRecording: true };

    private void StopCastRecorderSilently()
    {
        var recorder = Interlocked.Exchange(ref _castRecorder, null);
        recorder?.Stop();
        if (recorder is not null)
        {
            LastCastRecordingStore.Shared.Keep(recorder, _sessionLogDisplayName);
        }
    }

    private void UpdateCastRecordVisual()
    {
        if (_disposed)
        {
            return;
        }

        bool active = IsRecordingCast;
        RecordCastButton.SetResourceReference(
            System.Windows.Controls.Control.ForegroundProperty,
            active ? "ErrorTextBrush" : "TextSecondaryBrush");
        RecordCastButton.ToolTip = active
            ? L("TooltipRecordAsciinemaCastActive")
            : L("TooltipRecordAsciinemaCast");
    }

    private void OnPlayCastClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_disposed || _localizer is null)
        {
            return;
        }

        var dialog = new Dialogs.AsciinemaPlayerDialog(_localizer, TerminalSettings)
        {
            Owner = System.Windows.Window.GetWindow(this)
        };
        dialog.ShowDialog();
    }

    private void OnRecordCastClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_castRecorder is null)
        {
            // A held grid is the size the remote sees; the last report is the pane capacity.
            TerminalSize? recordedSize = _heldGrid ?? LastKnownTerminalSize;
            int cols = recordedSize?.Columns ?? 120;
            int rows = recordedSize?.Rows ?? 40;
            _castRecorder = new AsciinemaCastRecorder(cols, rows, _sessionLogDisplayName);
            UpdateCastRecordVisual();
            UpdateStatus(
                CurrentPaneStatus ?? SessionStatusTokens.Connected,
                displayTextOverride: L("CastRecordStartedStatus"));
            return;
        }

        var recorder = Interlocked.Exchange(ref _castRecorder, null);
        recorder?.Stop();
        UpdateCastRecordVisual();
        if (recorder is null)
        {
            return;
        }

        if (!LastCastRecordingStore.HasEventsToExport(recorder))
        {
            UpdateStatus(
                CurrentPaneStatus ?? SessionStatusTokens.Connected,
                displayTextOverride: L("CastRecordEmptyNotKept"));
            return;
        }

        _ = SaveCastRecordingAsync(recorder);
    }

    private async Task SaveCastRecordingAsync(AsciinemaCastRecorder recorder)
    {
        var services = (System.Windows.Application.Current as App)?.Services;
        var dialogService = services?.GetService(typeof(IDialogService)) as IDialogService;

        CastExportResult result = await CastRecordingExporter.ExportAsync(
            recorder,
            _sessionLogDisplayName,
            dialogService,
            L,
            "CastRecordMaskPromptMessage").ConfigureAwait(true);

        switch (result.Outcome)
        {
            case CastExportOutcome.Saved:
                UpdateStatus(
                    CurrentPaneStatus ?? SessionStatusTokens.Connected,
                    displayTextOverride: string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        L("CastRecordSavedStatus"),
                        recorder.EventCount));
                break;
            case CastExportOutcome.Cancelled:
                ReportCastExportCancelled();
                break;
            default:
                UpdateStatus(
                    CurrentPaneStatus ?? SessionStatusTokens.Connected,
                    displayTextOverride: result.Outcome == CastExportOutcome.Refused
                        ? string.Format(
                            System.Globalization.CultureInfo.CurrentCulture,
                            L("CastRecordSaveFailed"),
                            result.Message)
                        : result.Message,
                    forceErrorBrush: true);
                break;
        }
    }

    private void ReportCastExportCancelled()
        => UpdateStatus(
            CurrentPaneStatus ?? SessionStatusTokens.Connected,
            displayTextOverride: L("CastRecordExportCancelled"));

    private async Task OpenMaskedCopyForLastCommandAsync(string outputText, bool truncated)
    {
        if (_disposed)
        {
            return;
        }

        var services = (System.Windows.Application.Current as App)?.Services;
        var workspaceLock = services?.GetService(typeof(WorkspaceLockService)) as WorkspaceLockService;
        var mainViewModel =
            System.Windows.Window.GetWindow(this)?.DataContext as MainViewModel
            ?? System.Windows.Application.Current?.MainWindow?.DataContext as MainViewModel;

        if (workspaceLock?.IsWorkspaceLocked == true || mainViewModel?.IsWorkspaceLocked == true)
        {
            return;
        }

        if (string.IsNullOrEmpty(outputText))
        {
            UpdateStatus(
                CurrentPaneStatus ?? SessionStatusTokens.Connected,
                displayTextOverride: L("Osc133NoLastCommand"));
            return;
        }

        if (_localizer is null)
        {
            return;
        }

        if (mainViewModel is not null)
        {
            await mainViewModel.MaskedCopy.RunForTextAsync(outputText, truncated).ConfigureAwait(true);
            return;
        }

        try
        {
            var dialogService = services?.GetService(typeof(IDialogService)) as IDialogService;
            var clipboard = services?.GetService(typeof(IClipboardService)) as IClipboardService
                ?? new WpfClipboardService();
            var vm = await ViewModels.Dialogs.MaskedCopyDialogViewModel
                .CreateAsync(outputText, truncated, _localizer, clipboard)
                .ConfigureAwait(true);

            void OnLocked()
            {
                if (workspaceLock?.IsWorkspaceLocked == true)
                {
                    _ = Dispatcher.BeginInvoke(vm.NotifyWorkspaceLocked);
                }
            }

            if (workspaceLock is not null)
            {
                workspaceLock.LockStateChanged += OnLocked;
            }

            try
            {
                if (workspaceLock?.IsWorkspaceLocked == true)
                {
                    return;
                }

                if (dialogService is not null)
                {
                    await dialogService.ShowMaskedCopyAsync(vm).ConfigureAwait(true);
                }
                else
                {
                    var dialog = new Dialogs.MaskedCopyDialog
                    {
                        DataContext = vm,
                        Owner = System.Windows.Window.GetWindow(this)
                    };
                    dialog.ShowDialog();
                }
            }
            finally
            {
                if (workspaceLock is not null)
                {
                    workspaceLock.LockStateChanged -= OnLocked;
                }
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"EmbeddedSSH OSC 133 masked copy failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// Auto-starts transcript recording when the gate policy allows it for this session's
    /// protocol and the global logging toggle is on. No-op otherwise.
    /// </summary>
    private void TryAutoStartSessionLog()
    {
        bool globalEnabled = TerminalSettings?.SessionLoggingEnabled ?? false;
        bool enabled = SessionLoggingResolver.ResolveSessionLogging(SessionLoggingOverride, globalEnabled);
        if (SessionLogGatePolicy.ShouldAutoStart(enabled, _sessionTab?.ConnectionType))
        {
            StartSessionLog();
        }
    }

    /// <summary>
    /// Builds the session-log context and starts recording through the service. The session key
    /// is generated once and reused for the tap, manual start/stop, and teardown.
    /// </summary>
    private string? StartSessionLog()
    {
        if (SessionLogService is null || _sessionTab is null)
        {
            return null;
        }

        _sessionLogKey ??= Guid.NewGuid().ToString("N");

        string protocol = string.IsNullOrWhiteSpace(_sessionTab.ConnectionType)
            ? "SESSION"
            : _sessionTab.ConnectionType;
        string host = string.IsNullOrWhiteSpace(_sessionLogEndpoint)
            ? _sessionLogDisplayName
            : _sessionLogEndpoint;

        SessionLogContext context = new SessionLogContext(
            _sessionLogKey,
            protocol,
            host,
            _sessionLogDisplayName,
            DateTime.UtcNow);

        return SessionLogService.StartSession(context);
    }

    /// <summary>Whether a macro recording is currently in progress.</summary>
    public bool IsRecordingMacro => _isRecording;

    /// <summary>Clears any previous recording state and begins capturing terminal input.</summary>
    public void StartRecording()
    {
        _macroEntries.Start();
        _isRecording = true;
        Core.Logging.FileLogger.Info("Macro recording started");
    }

    /// <summary>
    /// Stops recording and returns the captured entries.
    /// Returns an empty list if recording was not active.
    /// </summary>
    public List<MacroEntry> StopRecording()
    {
        _isRecording = false;
        List<MacroEntry> entries = _macroEntries.Stop();
        Core.Logging.FileLogger.Info($"Macro recording stopped ({entries.Count} entries)");
        return entries;
    }

    /// <summary>
    /// Replays a previously recorded macro by sending each entry to the terminal
    /// with the recorded inter-input delays.
    /// </summary>
    public async Task PlayMacro(TerminalMacro macro, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(macro);

        Core.Logging.FileLogger.Info($"Macro playback started: {Core.Logging.LogIdentity.Macro(macro.Id)} ({macro.Entries.Count} entries)");

        var result = await MacroPlaybackExecutor.RunAsync(
            macro.Entries,
            WaitForMacroExpectAsync,
            static (delayMs, token) => Task.Delay(delayMs, token),
            bytes => WriteToSession(bytes),
            OnMacroExpectTimedOut,
            ct);

        if (result.WasStoppedByExpectTimeout)
        {
            Core.Logging.FileLogger.Warn(
                $"Macro playback stopped after expect timeout ({result.ExpectTimeoutMs ?? 0} ms): {Core.Logging.LogIdentity.Macro(macro.Id)}");
            return;
        }

        Core.Logging.FileLogger.Info($"Macro playback completed: {Core.Logging.LogIdentity.Macro(macro.Id)}");
    }

    private async Task<MacroExpectWaitResult> WaitForMacroExpectAsync(MacroEntry entry, CancellationToken ct)
    {
        if (entry.ExpectPattern is null)
        {
            return MacroExpectWaitResult.NotRequired;
        }

        var timeoutMs = entry.GetEffectiveExpectTimeoutMs();
        var observer = new MacroExpectObserver(entry.ExpectPattern, entry.ExpectIsRegex);
        SetActiveMacroExpectObserver(observer);

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timeoutTask = Task.Delay(timeoutMs, timeoutCts.Token);
            var completedTask = await Task.WhenAny(observer.Completion, timeoutTask);
            if (completedTask == observer.Completion)
            {
                timeoutCts.Cancel();
                return await observer.Completion;
            }

            ct.ThrowIfCancellationRequested();
            return MacroExpectWaitResult.TimedOut(timeoutMs);
        }
        finally
        {
            ClearActiveMacroExpectObserver(observer);
        }
    }

    private void OnMacroExpectTimedOut(MacroEntry entry, MacroExpectWaitResult result)
    {
        Core.Logging.FileLogger.Warn(
            $"Macro expect timed out after {result.TimeoutMs} ms; action={entry.ExpectOnTimeout}.");

        if (entry.ExpectOnTimeout != ExpectTimeoutAction.Abort)
        {
            return;
        }

        BeginInvokeIfAvailable(() =>
        {
            if (_disposed)
            {
                return;
            }

            UpdateStatus(
                "MacroExpectTimeout",
                displayTextOverride: _localizer?.Format(SshLocalizationKeys.StatusMacroExpectTimedOut, result.TimeoutMs)
                    ?? SshLocalizationKeys.StatusMacroExpectTimedOut,
                forceErrorBrush: true);
        });
    }

    private void ForwardToActiveMacroExpect(ReadOnlySpan<byte> data)
    {
        MacroExpectObserver? observer;
        lock (_macroExpectSync)
        {
            observer = _activeMacroExpectObserver;
        }

        observer?.Observe(data);
    }

    private void SetActiveMacroExpectObserver(MacroExpectObserver observer)
    {
        lock (_macroExpectSync)
        {
            if (_activeMacroExpectObserver is not null)
            {
                throw new InvalidOperationException("A macro expect wait is already active.");
            }

            _activeMacroExpectObserver = observer;
        }
    }

    private void ClearActiveMacroExpectObserver(MacroExpectObserver observer)
    {
        lock (_macroExpectSync)
        {
            if (ReferenceEquals(_activeMacroExpectObserver, observer))
            {
                _activeMacroExpectObserver = null;
            }
        }
    }

    private sealed class MacroExpectObserver
    {
        private readonly object _sync = new();
        private readonly ExpectMatcher _matcher = new();
        private readonly string _pattern;
        private readonly bool _isRegex;
        private readonly TaskCompletionSource<MacroExpectWaitResult> _completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public MacroExpectObserver(string pattern, bool isRegex)
        {
            _pattern = pattern;
            _isRegex = isRegex;
        }

        public Task<MacroExpectWaitResult> Completion => _completion.Task;

        public void Observe(ReadOnlySpan<byte> data)
        {
            if (_completion.Task.IsCompleted)
            {
                return;
            }

            lock (_sync)
            {
                if (_completion.Task.IsCompleted)
                {
                    return;
                }

                _matcher.Feed(data);
                if (_matcher.TryMatch(_pattern, _isRegex))
                {
                    _completion.TrySetResult(MacroExpectWaitResult.Matched);
                }
            }
        }
    }
}
