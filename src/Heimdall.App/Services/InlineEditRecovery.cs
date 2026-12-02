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
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Services;

/// <summary>Locale keys the recovery of unsaved inline edits surfaces.</summary>
/// <remarks>
/// Constants rather than literals so a key added later without a translation is a red test.
/// The notice itself still promises no way to reopen a kept edit; the dialog behind the menu entry does that.
/// </remarks>
internal static class RecoveredEditLocaleKeys
{
    /// <summary>One edit was kept. Operand: the count.</summary>
    public const string KeptStatusOne = "RecoveredEditsKeptStatusOne";

    /// <summary>Several edits were kept. Operand: the count.</summary>
    public const string KeptStatus = "RecoveredEditsKeptStatus";

    /// <summary>The encrypted store failed and a temporary copy was kept instead.</summary>
    public const string KeptInEditorFolderStatus = "RecoveredEditKeptInEditorFolderStatus";

    /// <summary>Nothing could keep the text.</summary>
    public const string LostStatus = "RecoveredEditLostStatus";

    /// <summary>The command palette entry that opens the dialog.</summary>
    public const string PaletteCommand = "RecoveredEditsPaletteCommand";

    /// <summary>The introduction for one retention day. Operand: the retention days.</summary>
    public const string IntroOne = "RecoveredEditsIntroOne";

    /// <summary>The introduction for several retention days. Operand: the retention days.</summary>
    public const string Intro = "RecoveredEditsIntro";

    /// <summary>Reason label: the session was torn down to reconnect.</summary>
    public const string ReasonReconnect = "RecoveredEditsReasonReconnect";

    /// <summary>Reason label: the workspace was locked.</summary>
    public const string ReasonLocked = "RecoveredEditsReasonLocked";

    /// <summary>Reason label: the application was exiting.</summary>
    public const string ReasonExit = "RecoveredEditsReasonExit";

    /// <summary>Reason label: the session was closed.</summary>
    public const string ReasonClosed = "RecoveredEditsReasonClosed";

    /// <summary>The Discard button.</summary>
    public const string ButtonDiscard = "RecoveredEditsBtnDiscard";

    /// <summary>The title of the discard confirmation.</summary>
    public const string DiscardTitle = "RecoveredEditsDiscardTitle";

    /// <summary>The discard confirmation. Operand: the file name.</summary>
    public const string DiscardMessage = "RecoveredEditsDiscardMessage";

    /// <summary>Saving to a file failed; the edit is still kept. Carries no exception text.</summary>
    public const string SaveFailed = "RecoveredEditsSaveFailed";

    /// <summary>The text has characters the file's encoding cannot hold; the edit is still kept.</summary>
    public const string SaveEncodingFailed = "RecoveredEditsSaveEncodingFailed";

    /// <summary>The title of the Save as picker.</summary>
    public const string SavePickerTitle = "RecoveredEditsSavePickerTitle";

    /// <summary>The file type filter of the Save as picker.</summary>
    public const string SavePickerFilter = "RecoveredEditsSavePickerFilter";

    /// <summary>Shown in place of a preview that could not be decrypted.</summary>
    public const string PreviewUnreadable = "RecoveredEditsPreviewUnreadable";

    /// <summary>One kept edit could not be read. Operand: the count.</summary>
    public const string UnreadableOne = "RecoveredEditsUnreadableOne";

    /// <summary>Several kept edits could not be read. Operand: the count.</summary>
    public const string Unreadable = "RecoveredEditsUnreadable";
}

/// <summary>Where an unsaved edit ended up.</summary>
internal enum InlineEditKeepOutcome
{
    /// <summary>Kept, encrypted, in the recovered edits store.</summary>
    Kept,

    /// <summary>The store failed; a distinct owner-only copy was written in the editor's working folder.</summary>
    KeptInEditorFolder,

    /// <summary>Neither could keep it.</summary>
    Lost
}

/// <summary>What <see cref="InlineEditRecovery.Keep"/> did.</summary>
/// <param name="Outcome">Where the text ended up.</param>
/// <param name="EntryId">
/// The identifier of the store entry for <see cref="InlineEditKeepOutcome.Kept"/>; for any other
/// outcome, the identifier of the caller's earlier entry when it passed one, else empty.
/// </param>
internal readonly record struct InlineEditKeepResult(InlineEditKeepOutcome Outcome, string EntryId);

/// <summary>An unsaved inline edit the teardown of its pane would lose.</summary>
/// <param name="Text">The text as the user left it. Never logged.</param>
/// <param name="ProfileId">The profile of the session.</param>
/// <param name="PaneTitle">The title of the pane.</param>
/// <param name="Host">The server host.</param>
/// <param name="RemotePath">The remote path of the file.</param>
/// <param name="FileName">The file name.</param>
/// <param name="Document">How the file was read: its encoding and byte order mark.</param>
/// <param name="NotedReason">The reason noted for the teardown, or null when none was noted.</param>
/// <param name="EditorFolder">The editor's working folder, where the fallback copy goes, or null.</param>
/// <param name="ReplaceEntryId">The caller's own earlier entry for this edit, replaced rather than duplicated.</param>
/// <remarks>
/// <see cref="LockNoted"/> is an init property rather than a positional parameter, so the shape of
/// the constructor stays what it was.
/// </remarks>
internal sealed record InlineEditKeepRequest(
    string Text,
    string ProfileId,
    string PaneTitle,
    string Host,
    string RemotePath,
    string FileName,
    RemoteTextDocument Document,
    DisconnectReason? NotedReason,
    string? EditorFolder,
    string? ReplaceEntryId)
{
    /// <summary>Whether the workspace lock noted that it is tearing the pane down.</summary>
    public bool LockNoted { get; init; }
}

/// <summary>
/// Keeps the text of an inline remote edit that the teardown of its pane would otherwise lose, and
/// says so on the main status line.
/// </summary>
/// <remarks>
/// <para>The text goes to <see cref="RecoveredEditStore"/>. When the store fails, a distinct file
/// is written in the editor's working folder with owner-only security, in the file's own encoding
/// where that can be done and UTF-8 with a byte order mark where it cannot; that copy is not
/// encrypted, because it exists for the case where the encrypted path is not available, and the
/// startup sweep of editor folders removes it after about a day.</para>
/// <para>The notice is posted through the UI dispatcher and never shown from inside the teardown:
/// the outcomes of one dispatcher turn are combined into one line. It says the edit was kept on this
/// computer and promises no way to reopen it. Logs carry an opaque identifier, counts and an
/// exception type with its HResult; never the text, host, path, file name or pane title.</para>
/// </remarks>
internal sealed class InlineEditRecovery
{
    private const string FallbackPrefix = "unsaved-";
    private const string FallbackGenericExtension = ".txt";
    private const int FallbackShortIdLength = 8;

    /// <summary>
    /// How long <see cref="PreserveAllNow"/> keeps starting new entries. One entry can overrun it
    /// alone (two DPAPI calls, an owner-only create, a flush of up to 32 MiB and the store's own
    /// gate), so this bounds the number of entries started, not the time of the sweep.
    /// </summary>
    private static readonly TimeSpan ExitPreserveBudget = TimeSpan.FromSeconds(2);

    private readonly RecoveredEditStore _store;
    private readonly IUiDispatcher _dispatcher;
    private readonly LocalizationManager _localizer;
    private readonly Func<bool> _isShuttingDown;
    private readonly Func<bool> _isWorkspaceLocked;
    private readonly Guid _processId;
    private readonly TimeProvider _time;
    private readonly object _registryGate = new();
    private readonly List<WeakReference<IInlineEditTeardownTarget>> _live = [];
    private readonly object _noticeGate = new();
    private int _pendingKept;
    private int _pendingKeptInFolder;
    private int _pendingLost;
    private bool _noticeScheduled;
    private bool _exitSweepActive;
    private int _sweepKept;
    private int _sweepInFolder;
    private int _sweepLost;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The store that keeps the encrypted entries.</param>
    /// <param name="dispatcher">Posts the notice to the UI thread.</param>
    /// <param name="localizer">Words the notice.</param>
    /// <param name="isShuttingDown">Whether the application is shutting down.</param>
    /// <param name="isWorkspaceLocked">Whether the workspace is locked.</param>
    /// <param name="processId">The identifier of this process for the entries; generated when omitted.</param>
    /// <param name="timeProvider">The clock the exit budget is measured on; the system clock when omitted.</param>
    public InlineEditRecovery(
        RecoveredEditStore store,
        IUiDispatcher dispatcher,
        LocalizationManager localizer,
        Func<bool> isShuttingDown,
        Func<bool> isWorkspaceLocked,
        Guid? processId = null,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _isShuttingDown = isShuttingDown ?? throw new ArgumentNullException(nameof(isShuttingDown));
        _isWorkspaceLocked = isWorkspaceLocked ?? throw new ArgumentNullException(nameof(isWorkspaceLocked));
        _processId = processId ?? Guid.NewGuid();
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Where the notice goes: the main status line. Set by the session coordinator; called on the
    /// UI thread. Left null, the notice is dropped and only the log says what happened.
    /// </summary>
    public Action<string>? SetStatusText { get; set; }

    /// <summary>
    /// Called on the UI thread each time a notice is flushed, so the command that opens the kept
    /// edits can read its availability again. Set by the application; null in tests that do not care.
    /// </summary>
    public Action? KeptCountChanged { get; set; }

    /// <summary>Whether the application is shutting down, which decides how a consent is honoured.</summary>
    public bool IsShuttingDown => _isShuttingDown();

    /// <summary>
    /// Why an edit is being kept. Only a noted reconnect maps to <see cref="RecoveredEditReason.Reconnect"/>;
    /// every other noted reason (the user's close, a tab close, a failed session) is no more specific
    /// than the state of the application, which is read next: shutting down, then locked, else closed.
    /// </summary>
    /// <remarks>
    /// Locking tears sessions down without waiting: when the user unlocks before the disposal runs,
    /// the reason reads <see cref="RecoveredEditReason.Closed"/>. That is accepted.
    /// </remarks>
    /// <param name="noted">The reason noted for the teardown, or null when none was.</param>
    /// <param name="shuttingDown">Whether the application is shutting down.</param>
    /// <param name="workspaceLocked">Whether the workspace is locked.</param>
    /// <param name="lockNoted">Whether the workspace lock noted its teardown on the pane.</param>
    /// <param name="shutdownFirst">
    /// Whether the keep is the one the session end asks for: shutting down then outranks a noted
    /// reconnect, which can only be a stale note at that point.
    /// </param>
    internal static RecoveredEditReason MapReason(
        DisconnectReason? noted,
        bool shuttingDown,
        bool workspaceLocked,
        bool lockNoted = false,
        bool shutdownFirst = false)
    {
        if (shutdownFirst && shuttingDown)
        {
            return RecoveredEditReason.ApplicationExit;
        }

        if (noted == DisconnectReason.ReconnectInitiated)
        {
            return RecoveredEditReason.Reconnect;
        }

        if (shuttingDown)
        {
            return RecoveredEditReason.ApplicationExit;
        }

        return lockNoted || workspaceLocked ? RecoveredEditReason.WorkspaceLocked : RecoveredEditReason.Closed;
    }

    /// <summary>
    /// Registers a live file pane so <see cref="PreserveAllNow"/> can reach it. Held weakly: a pane
    /// that is collected without being disposed drops out on its own.
    /// </summary>
    /// <param name="target">The pane.</param>
    internal void Register(IInlineEditTeardownTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        lock (_registryGate)
        {
            PruneLocked(removing: null);
            _live.Add(new WeakReference<IInlineEditTeardownTarget>(target));
        }
    }

    /// <summary>Removes a pane from the registry, when it is disposed.</summary>
    /// <param name="target">The pane.</param>
    internal void Unregister(IInlineEditTeardownTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        lock (_registryGate)
        {
            PruneLocked(removing: target);
        }
    }

    /// <summary>The number of panes the registry still holds alive.</summary>
    internal int RegisteredCount
    {
        get
        {
            lock (_registryGate)
            {
                PruneLocked(removing: null);
                return _live.Count;
            }
        }
    }

    /// <summary>
    /// Keeps the unsaved edit of every live file pane, now, because the Windows session is ending
    /// and the teardown that would have kept it may never run. Never throws.
    /// </summary>
    /// <remarks>
    /// <para>Each pane decides for itself, through the same rules as its own teardown: nothing for a
    /// clean editor, for an edit the user consented to discard, or for a revision already kept. A
    /// later teardown of the same pane therefore adds nothing, and a newer revision replaces the
    /// entry this sweep wrote. A newer revision after a fallback copy may write a second fallback
    /// file: accepted, the startup sweep of editor folders removes both.</para>
    /// <para>The reason is decided here, not noted: shutting down outranks a stale noted reconnect.
    /// After the budget no new entry is started; the one in progress is not interrupted. Runs on the
    /// UI thread, as every pane does. Logs counts only.</para>
    /// </remarks>
    internal void PreserveAllNow()
    {
        List<IInlineEditTeardownTarget> targets = [];
        lock (_registryGate)
        {
            PruneLocked(removing: null);
            foreach (WeakReference<IInlineEditTeardownTarget> weak in _live)
            {
                if (weak.TryGetTarget(out IInlineEditTeardownTarget? target))
                {
                    targets.Add(target);
                }
            }
        }

        int skipped = 0;
        int failed = 0;
        long started = _time.GetTimestamp();
        _sweepKept = 0;
        _sweepInFolder = 0;
        _sweepLost = 0;
        _exitSweepActive = true;
        try
        {
            foreach (IInlineEditTeardownTarget target in targets)
            {
                if (_time.GetElapsedTime(started) >= ExitPreserveBudget)
                {
                    // A pane skipped here that is disposed later may be labelled with a stale
                    // noted reconnect: the label only, its own teardown still keeps the edit.
                    skipped++;
                    continue;
                }

                try
                {
                    target.KeepUnsavedEdit();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failed++;
                    LogFailure("Unsaved inline edit could not be preserved at session end", ex);
                }
            }
        }
        finally
        {
            _exitSweepActive = false;
        }

        FileLogger.Info(
            $"Unsaved inline edits preserved at session end: {_sweepKept} kept, {_sweepInFolder} in editor folder, "
            + $"{_sweepLost} lost, {skipped} skipped for the time budget, {failed} failed");
    }

    private void PruneLocked(IInlineEditTeardownTarget? removing)
    {
        _live.RemoveAll(weak => !weak.TryGetTarget(out IInlineEditTeardownTarget? target)
            || (removing is not null && ReferenceEquals(target, removing)));
    }

    /// <summary>
    /// Keeps an unsaved edit: in the store when it can, else in a distinct file of the editor's
    /// working folder, else nowhere. Never throws.
    /// </summary>
    /// <param name="request">The text and where it came from.</param>
    public InlineEditKeepResult Keep(InlineEditKeepRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string earlierId = request.ReplaceEntryId ?? string.Empty;
        InlineEditKeepResult result;
        try
        {
            result = KeepCore(request, earlierId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Unsaved inline edit could not be kept", ex);
            result = new InlineEditKeepResult(InlineEditKeepOutcome.Lost, earlierId);
        }

        Report(result.Outcome);
        return result;
    }

    /// <summary>Deletes an entry this process kept, for example once the same edit was saved.</summary>
    /// <param name="entryId">The identifier a <see cref="Keep"/> returned.</param>
    public bool Delete(string entryId) => _store.Delete(entryId);

    private InlineEditKeepResult KeepCore(InlineEditKeepRequest request, string earlierId)
    {
        RecoveredEditRequest stored = new(
            request.Text,
            DateTimeOffset.UtcNow,
            _processId,
            MapReason(
                request.NotedReason,
                _isShuttingDown(),
                _isWorkspaceLocked(),
                request.LockNoted,
                _exitSweepActive),
            request.ProfileId,
            request.PaneTitle,
            request.Host,
            request.RemotePath,
            request.FileName,
            RemoteTextFileCodec.KindOf(request.Document),
            request.Document.Preamble,
            request.Document.DecodedWithFallback);

        if (earlierId.Length > 0)
        {
            if (_store.TryWriteOrReplace(earlierId, stored))
            {
                return new InlineEditKeepResult(InlineEditKeepOutcome.Kept, earlierId);
            }
        }
        else if (_store.TryWrite(stored, out string newId))
        {
            return new InlineEditKeepResult(InlineEditKeepOutcome.Kept, newId);
        }

        return TryKeepInEditorFolder(request)
            ? new InlineEditKeepResult(InlineEditKeepOutcome.KeptInEditorFolder, earlierId)
            : new InlineEditKeepResult(InlineEditKeepOutcome.Lost, earlierId);
    }

    private static bool TryKeepInEditorFolder(InlineEditKeepRequest request)
    {
        string? folder = request.EditorFolder;
        if (string.IsNullOrEmpty(folder))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            if (!Directory.Exists(folder))
            {
                return false;
            }

            bytes = RemoteTextFileCodec.EncodeForRecoveredCopy(request.Text, request.Document);
        }
        catch (Exception ex) when (IsFileFailure(ex))
        {
            LogFailure("Unsaved inline edit copy could not be prepared", ex);
            return false;
        }

        string shortId = Guid.NewGuid().ToString("N")[..FallbackShortIdLength];
        string[] names =
        [
            $"{FallbackPrefix}{shortId}-{Path.GetFileName(request.FileName)}",
            $"{FallbackPrefix}{Guid.NewGuid().ToString("N")}{FallbackGenericExtension}"
        ];

        foreach (string name in names)
        {
            if (TryWriteDistinctFile(Path.Combine(folder, name), bytes))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryWriteDistinctFile(string path, byte[] bytes)
    {
        bool created = false;
        try
        {
            using FileStream stream = SecureFileWriter.CreateOwnerOnlyFileStream(path);
            created = true;
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception ex) when (IsFileFailure(ex))
        {
            LogFailure("Unsaved inline edit copy could not be written", ex);
            if (created)
            {
                TryDelete(path);
            }

            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsFileFailure(ex))
        {
            // Nothing more to do: the editor folder is swept by age.
        }
    }

    private static bool IsFileFailure(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or NotSupportedException
            or ArgumentException;

    private void Report(InlineEditKeepOutcome outcome)
    {
        bool schedule;
        lock (_noticeGate)
        {
            switch (outcome)
            {
                case InlineEditKeepOutcome.Kept:
                    _pendingKept++;
                    break;
                case InlineEditKeepOutcome.KeptInEditorFolder:
                    _pendingKeptInFolder++;
                    break;
                default:
                    _pendingLost++;
                    break;
            }

            schedule = !_noticeScheduled;
            _noticeScheduled = true;
        }

        if (_exitSweepActive)
        {
            switch (outcome)
            {
                case InlineEditKeepOutcome.Kept:
                    _sweepKept++;
                    break;
                case InlineEditKeepOutcome.KeptInEditorFolder:
                    _sweepInFolder++;
                    break;
                default:
                    _sweepLost++;
                    break;
            }
        }

        FileLogger.Info($"Unsaved inline edit outcome: {outcome}");
        if (!schedule)
        {
            return;
        }

        try
        {
            // A dispatcher that is shutting down aborts what it was given: the task ends cancelled
            // or faulted and ShowNotice never runs. Without a reset the flag would stay set and
            // every later notice would be queued behind one that is never shown.
            _ = _dispatcher.InvokeAsync(ShowNotice).ContinueWith(
                _ => ResetPending(),
                CancellationToken.None,
                TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // No dispatcher left (the application is shutting down): the log has the outcome.
            ResetPending();
            LogFailure("Unsaved inline edit notice could not be posted", ex);
        }
    }

    private void ResetPending()
    {
        lock (_noticeGate)
        {
            _noticeScheduled = false;
            _pendingKept = 0;
            _pendingKeptInFolder = 0;
            _pendingLost = 0;
        }
    }

    private void ShowNotice()
    {
        int kept;
        int keptInFolder;
        int lost;
        lock (_noticeGate)
        {
            kept = _pendingKept;
            keptInFolder = _pendingKeptInFolder;
            lost = _pendingLost;
            _pendingKept = 0;
            _pendingKeptInFolder = 0;
            _pendingLost = 0;
            _noticeScheduled = false;
        }

        try
        {
            string? text = lost > 0
                ? _localizer[RecoveredEditLocaleKeys.LostStatus]
                : keptInFolder > 0
                    ? _localizer[RecoveredEditLocaleKeys.KeptInEditorFolderStatus]
                    : kept > 0
                        ? _localizer.FormatCount(kept, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, kept)
                        : null;
            if (text is not null)
            {
                SetStatusText?.Invoke(text);
            }

            KeptCountChanged?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The task of a posted action is never awaited, so nothing may escape it.
            LogFailure("Unsaved inline edit notice could not be shown", ex);
        }
    }

    private static void LogFailure(string message, Exception ex)
        => FileLogger.Warn($"{message}: {ex.GetType().Name} 0x{ex.HResult:X8}");
}
