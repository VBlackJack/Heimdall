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
using Heimdall.Sftp;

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

    /// <summary>
    /// The last save of a file open in an external editor had not reached the server, and its copy
    /// was kept on this computer. Operand: the file name, never a path.
    /// </summary>
    public const string ExternalSaveKeptStatus = "RecoveredExternalSaveKeptStatus";

    /// <summary>
    /// The last save of a file open in an external editor had not reached the server, and its copy
    /// was kept encrypted in the recovered edits. Operand: the file name, never a path.
    /// </summary>
    public const string ExternalSaveStoredStatus = "RecoveredExternalSaveStoredStatus";

    /// <summary>
    /// Opening a file again found an earlier copy of it, with changes that were not sent, in the
    /// recovered edits. Operand: the file name, never a path.
    /// </summary>
    public const string EarlierCopyStoredStatus = "RecoveredExternalEarlierCopyStoredStatus";

    /// <summary>
    /// Opening a file again found an earlier copy of it kept on this computer, which may hold
    /// changes that were not sent. Operand: the file name, never a path.
    /// </summary>
    public const string EarlierCopyKeptStatus = "RecoveredExternalEarlierCopyKeptStatus";

    /// <summary>Nothing could keep the text.</summary>
    public const string LostStatus = "RecoveredEditLostStatus";

    /// <summary>The title of the warning shown when an edit is only in the editor folder, or lost.</summary>
    public const string WarningTitle = "RecoveredEditWarningTitle";

    /// <summary>The command palette entry that opens the dialog.</summary>
    public const string PaletteCommand = "RecoveredEditsPaletteCommand";

    /// <summary>The introduction for one retention day. Operand: the retention days.</summary>
    public const string IntroOne = "RecoveredEditsIntroOne";

    /// <summary>The introduction for several retention days. Operand: the retention days.</summary>
    public const string Intro = "RecoveredEditsIntro";

    /// <summary>The introduction of the launch offer for one edit from an earlier session. Operand: the count.</summary>
    public const string LaunchIntroOne = "RecoveredEditsLaunchIntroOne";

    /// <summary>The introduction of the launch offer for several edits from earlier sessions. Operand: the count.</summary>
    public const string LaunchIntro = "RecoveredEditsLaunchIntro";

    /// <summary>Reason label: the session was torn down to reconnect.</summary>
    public const string ReasonReconnect = "RecoveredEditsReasonReconnect";

    /// <summary>Reason label: the workspace was locked.</summary>
    public const string ReasonLocked = "RecoveredEditsReasonLocked";

    /// <summary>Reason label: the application was exiting.</summary>
    public const string ReasonExit = "RecoveredEditsReasonExit";

    /// <summary>Reason label: the last save of an external editor was not sent to the server.</summary>
    public const string ReasonExternalUnsent = "RecoveredEditsReasonExternalUnsent";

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

/// <summary>The outcomes that deserve a warning on top of the status line, weakest first.</summary>
internal enum InlineEditWarning
{
    /// <summary>No warning.</summary>
    None,

    /// <summary>The edit is only in a temporary, unencrypted copy.</summary>
    KeptInEditorFolder,

    /// <summary>The edit could not be kept at all.</summary>
    Lost
}

/// <summary>A notice for the pane that comes back, taken once by <see cref="InlineEditRecovery.TakePaneNotice"/>.</summary>
/// <param name="Text">The wording, the same as the main status line carried.</param>
/// <param name="IsWarning">Whether the edit is only in a temporary copy, or lost.</param>
internal readonly record struct InlineEditPaneNotice(string Text, bool IsWarning);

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

    /// <summary>
    /// The identifier of the pane the edit belonged to, or null. A pane that comes back under the
    /// same identifier (a split-pane reconnect) is told, in its own view, what became of the edit.
    /// </summary>
    public string? PaneId { get; init; }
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
internal sealed class InlineEditRecovery : IDisposable
{
    private const string FallbackPrefix = "unsaved-";
    private const string FallbackGenericExtension = ".txt";

    /// <summary>
    /// How long <see cref="PreserveAllNow"/> keeps starting new entries. One entry can overrun it
    /// alone (two DPAPI calls, an owner-only create, a flush of up to 32 MiB and the store's own
    /// gate), so this bounds the number of entries started, not the time of the sweep.
    /// </summary>
    private static readonly TimeSpan ExitPreserveBudget = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a notice waits for its pane to come back. A reconnect that takes longer, or one
    /// that gives the pane a new identifier, is told on the main status line only.
    /// </summary>
    private static readonly TimeSpan PaneNoticeLifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long the notice of a reconnect keep waits for the connected status of the new session
    /// to take it as a suffix. A reconnect that takes longer says nothing more.
    /// </summary>
    internal static readonly TimeSpan ReconnectNoticeSuffixLifetime = TimeSpan.FromMinutes(2);

    private readonly RecoveredEditStore _store;
    private readonly IUiDispatcher _dispatcher;
    private readonly LocalizationManager _localizer;
    private readonly Func<bool> _isShuttingDown;
    private readonly Func<bool> _isWorkspaceLocked;
    private readonly Guid _processId;
    private readonly KeptCopyIdentity? _keptCopyIdentity;
    private readonly TimeProvider _time;
    private readonly ReleasedExternalCopyWatcher _releasedCopyWatcher;
    private readonly object _registryGate = new();
    private readonly List<WeakReference<IInlineEditTeardownTarget>> _live = [];
    private readonly object _noticeGate = new();
    private readonly HashSet<(string ProfileId, string Host, string RemotePath)> _earlierCopyNoticed = [];
    private readonly List<ExternalNotice> _pendingExternalKept = [];
    private readonly List<ExternalNotice> _pendingExternalUnowned = [];
    private int _pendingKept;
    private int _pendingKeptInFolder;
    private int _pendingLost;
    private InlineEditWarning _queuedWarning;
    private bool _warningDrainPosted;
    private bool _warningShowing;
    private readonly Dictionary<string, PaneCounts> _paneNotices = new(StringComparer.Ordinal);
    private bool _noticeScheduled;
    private string? _pendingReconnectProfile;
    private bool _pendingReconnectMixed;
    private string? _reconnectNoticeSuffix;
    private string? _reconnectNoticeSuffixProfile;
    private string? _reconnectExternalSuffixPart;
    private string? _suffixLeftToPaneProfile;
    private DateTimeOffset _reconnectNoticeSuffixStamp;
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
    /// <param name="keptCopyIdentity">Marks the copies the external editor keeps; none when omitted.</param>
    public InlineEditRecovery(
        RecoveredEditStore store,
        IUiDispatcher dispatcher,
        LocalizationManager localizer,
        Func<bool> isShuttingDown,
        Func<bool> isWorkspaceLocked,
        Guid? processId = null,
        TimeProvider? timeProvider = null,
        KeptCopyIdentity? keptCopyIdentity = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _isShuttingDown = isShuttingDown ?? throw new ArgumentNullException(nameof(isShuttingDown));
        _isWorkspaceLocked = isWorkspaceLocked ?? throw new ArgumentNullException(nameof(isWorkspaceLocked));
        _processId = processId ?? Guid.NewGuid();
        _time = timeProvider ?? TimeProvider.System;
        _keptCopyIdentity = keptCopyIdentity;
        _releasedCopyWatcher = new ReleasedExternalCopyWatcher(
            _store,
            _processId,
            (fileName, stored) => NotifyExternalSaveKept(fileName, stored: stored),
            _isShuttingDown,
            _time,
            RemoteFileEditor.UploadDebounceInterval);
    }

    /// <summary>
    /// Keeps what the watched copies of the external editor hold that was not kept yet, within a
    /// short budget, and stops watching them.
    /// </summary>
    public void Dispose() => _releasedCopyWatcher.Dispose();

    /// <summary>
    /// A keeper that stores the copies of an external editor in this recovery's store. Its entries
    /// carry this process's identifier: this launch does not offer them, the next one does.
    /// </summary>
    /// <param name="context">Reads where the copies come from; called from any thread.</param>
    internal ExternalKeptCopyKeeper CreateExternalKeeper(Func<ExternalKeeperContext> context)
        => new(_store, _keptCopyIdentity, _processId, context, watcher: _releasedCopyWatcher);

    /// <summary>
    /// Looks, off the calling thread, for an earlier copy of a file that is about to be opened
    /// again: an entry of the recovered edits or a marked editor folder. Never throws.
    /// </summary>
    /// <param name="identity">Computes the marker identity of the file; called off the calling thread.</param>
    /// <param name="profileId">The profile the file is opened from.</param>
    /// <param name="host">The server host.</param>
    /// <param name="remotePath">The remote path of the file.</param>
    /// <param name="ct">Stops the lookup.</param>
    internal Task<EarlierKeptCopy> FindEarlierKeptCopyAsync(
        Func<string?> identity,
        string profileId,
        string host,
        string remotePath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return Task.Run(
            () => EarlierKeptCopyFinder.Find(
                _store,
                EditorTempPaths.Root,
                identity(),
                profileId,
                host,
                remotePath,
                _time.GetUtcNow(),
                EarlierKeptCopyFinder.MaxScannedDirectories,
                ct));
    }

    /// <summary>
    /// Takes the right to say, once for this process, that a file has an earlier copy: the same
    /// file, from any pane, is told only once.
    /// </summary>
    /// <param name="profileId">The profile the file is opened from.</param>
    /// <param name="host">The server host.</param>
    /// <param name="remotePath">The remote path of the file.</param>
    /// <returns>True the first time, false after.</returns>
    internal bool TryClaimEarlierCopyNotice(string profileId, string host, string remotePath)
    {
        lock (_noticeGate)
        {
            return _earlierCopyNoticed.Add((profileId, host, remotePath));
        }
    }

    /// <summary>The identifier of this process the kept entries carry, so the launch offer can leave out its own.</summary>
    public Guid ProcessId => _processId;

    /// <summary>
    /// Where the notice goes: the main status line. Set by the session coordinator; called on the
    /// UI thread. Left null, the notice is dropped and only the log says what happened.
    /// </summary>
    public Action<string>? SetStatusText { get; set; }

    /// <summary>
    /// Where a warning goes, with its title and its message: shown when an edit is only in a
    /// temporary copy or is lost, on top of the status line. Called on the UI thread, through the
    /// dispatcher, never from inside a teardown and never while the workspace is locked or the
    /// application is shutting down. Left null (the default, and in every test), no warning is shown.
    /// </summary>
    public Action<string, string>? ShowWarning { get; set; }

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

            // After the panes, in the same budget: a save made in an editor window whose copy was
            // already released is kept like the rest before the session ends.
            foreach (Action flush in _releasedCopyWatcher.SnapshotFlushActions())
            {
                if (_time.GetElapsedTime(started) >= ExitPreserveBudget)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    flush();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failed++;
                    LogFailure("A released external copy could not be preserved at session end", ex);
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


        // A reconnect keep asks the connected status of the new session to carry its notice, whatever
        // its pane: every hosted view has an owner pane. A pane that comes back and tells its own view
        // takes the suffix back (see TakePaneNotice), so the notice is not said twice.
        string? reconnectProfile = ReasonOf(request) == RecoveredEditReason.Reconnect
            ? request.ProfileId
            : null;
        Report(result.Outcome, request.PaneId, reconnectProfile);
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
            ReasonOf(request),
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

    private RecoveredEditReason ReasonOf(InlineEditKeepRequest request)
        => MapReason(
            request.NotedReason,
            _isShuttingDown(),
            _isWorkspaceLocked(),
            request.LockNoted,
            _exitSweepActive);

    /// <summary>
    /// The notice of the last turn whose kept edits included one kept for a reconnect, taken once by
    /// the connected status of the session that follows, so the status does not overwrite it. The
    /// suffix is forgotten only when its own profile takes it or when it is older than
    /// <see cref="ReconnectNoticeSuffixLifetime"/> (null is returned then); another profile gets
    /// null and the suffix is kept for its own profile. Returns null when none is held.
    /// </summary>
    /// <param name="profileId">The profile of the session whose connected status asks.</param>
    internal string? TakeReconnectNoticeSuffix(string profileId)
    {
        lock (_noticeGate)
        {
            bool leftToPane = string.Equals(_suffixLeftToPaneProfile, profileId, StringComparison.Ordinal);
            _suffixLeftToPaneProfile = null;
            string? text = _reconnectNoticeSuffix;
            if (text is null)
            {
                return null;
            }

            bool expired = _time.GetUtcNow() - _reconnectNoticeSuffixStamp > ReconnectNoticeSuffixLifetime;
            bool ownProfile = string.Equals(_reconnectNoticeSuffixProfile, profileId, StringComparison.Ordinal);
            if (!expired && !ownProfile)
            {
                return null;
            }

            if (!expired && leftToPane)
            {
                return null;
            }

            _reconnectNoticeSuffix = null;
            _reconnectNoticeSuffixProfile = null;
            _reconnectExternalSuffixPart = null;
            if (!expired)
            {
                // The connected status says the sentence: a pane of the same profile must not say it again.
                DropExternalPaneNoticesOfProfileLocked(profileId);
            }

            return expired ? null : text;
        }
    }

    /// <summary>
    /// Asks that the very next <see cref="TakeReconnectNoticeSuffix"/> of <paramref name="profileId"/>
    /// leave the sentence alone, when a held notice of that profile carries an external save: the
    /// session being connected hosts an SFTP pane that takes it for itself (see
    /// <see cref="TakePaneNotice"/>). A connected status says a sentence once, and the next change to
    /// the tab rewrites that status. Without such a held file nothing is asked and the suffix is
    /// taken as usual.
    /// </summary>
    /// <param name="profileId">The profile of the session whose connected status is about to ask.</param>
    internal void LeaveKeptNoticeToPane(string profileId)
    {
        ArgumentNullException.ThrowIfNull(profileId);

        lock (_noticeGate)
        {
            _suffixLeftToPaneProfile = PaneHoldsExternalNoticeLocked(profileId) ? profileId : null;
        }
    }

    /// <summary>
    /// Drops the held reconnect suffix when it was kept for <paramref name="profileId"/>: a pane
    /// reconnect that failed never takes its notice, so the suffix must not wait for the next
    /// connected status of that profile. A suffix kept for another profile stays.
    /// </summary>
    /// <param name="profileId">The profile whose reconnect failed.</param>
    internal void ForgetReconnectSuffix(string profileId)
    {
        ArgumentNullException.ThrowIfNull(profileId);

        lock (_noticeGate)
        {
            if (string.Equals(_reconnectNoticeSuffixProfile, profileId, StringComparison.Ordinal))
            {
                _reconnectNoticeSuffix = null;
                _reconnectNoticeSuffixProfile = null;
                _reconnectExternalSuffixPart = null;
            }

            // A notice still queued for this profile must not store a suffix once it runs.
            if (string.Equals(_pendingReconnectProfile, profileId, StringComparison.Ordinal))
            {
                _pendingReconnectProfile = null;
            }
        }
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

        // The name never carries the remote file name: it would put that name on the local disk.
        string[] names =
        [
            $"{FallbackPrefix}{Guid.NewGuid().ToString("N")}{FallbackGenericExtension}",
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

    private void Report(InlineEditKeepOutcome outcome, string? paneId, string? reconnectProfile)
    {
        bool schedule;
        bool deferred = IsLockedAndNotShuttingDown();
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

            RecordPaneNoticeLocked(paneId, outcome, reconnectProfile);
            NoteReconnectProfileLocked(reconnectProfile);

            // While the workspace is locked the counts wait: FlushQueuedNotices posts them on unlock.
            schedule = !_noticeScheduled && !deferred;
            if (schedule)
            {
                _noticeScheduled = true;
            }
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
        if (schedule)
        {
            PostNotice();
        }
    }

    private void NoteReconnectProfileLocked(string? reconnectProfile)
    {
        if (reconnectProfile is null)
        {
            return;
        }

        if (_pendingReconnectProfile is null)
        {
            _pendingReconnectProfile = reconnectProfile;
        }
        else if (!string.Equals(_pendingReconnectProfile, reconnectProfile, StringComparison.Ordinal))
        {
            _pendingReconnectMixed = true;
        }
    }

    /// <summary>
    /// Says on the main status line that the last save of a file open in an external editor had not
    /// reached the server and that its copy was kept on this computer. It goes through the same turn
    /// as the other notices: held while the workspace is locked, skipped (and logged) at shutdown,
    /// and carried by the connected status of the next session for a reconnect.
    /// </summary>
    /// <param name="fileName">The file name only, never a path.</param>
    /// <param name="reconnectProfile">The profile being reconnected, or null when the teardown is not a reconnect.</param>
    /// <param name="paneId">
    /// The pane the file belonged to, or null when it is not known. A pane that comes back under the
    /// same identifier, or a pane of the same profile after a tab-level reconnect, says the sentence
    /// in its own status line (see <see cref="TakePaneNotice"/>); a sentence with no pane stays for
    /// the connected status of the next session.
    /// </param>
    /// <param name="stored">True when the copy was kept encrypted in the recovered edits; the sentence then says so.</param>
    internal void NotifyExternalSaveKept(string fileName, string? reconnectProfile = null, string? paneId = null, bool stored = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);

        bool schedule;
        bool deferred = IsLockedAndNotShuttingDown();
        lock (_noticeGate)
        {
            ExternalNotice external = new(fileName, stored);
            _pendingExternalKept.Add(external);
            if (string.IsNullOrEmpty(paneId))
            {
                _pendingExternalUnowned.Add(external);
            }
            else
            {
                RecordPaneExternalLocked(paneId, external, reconnectProfile);
            }

            NoteReconnectProfileLocked(reconnectProfile);
            schedule = !_noticeScheduled && !deferred;
            if (schedule)
            {
                _noticeScheduled = true;
            }
        }

        FileLogger.Info("Unsent external editor save kept: notice requested");
        if (schedule)
        {
            PostNotice();
        }
    }

    private bool IsLockedAndNotShuttingDown() => !_isShuttingDown() && _isWorkspaceLocked();

    private void PostNotice()
    {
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
            _pendingExternalKept.Clear();
            _pendingExternalUnowned.Clear();
            _pendingReconnectProfile = null;
            _pendingReconnectMixed = false;
        }
    }

    /// <summary>
    /// Posts what was kept back while the workspace was locked, now that it may be unlocked. Safe
    /// to call from any thread; does nothing while the workspace is still locked.
    /// </summary>
    public void FlushQueuedNotices()
    {
        if (IsLockedAndNotShuttingDown())
        {
            return;
        }

        bool schedule;
        lock (_noticeGate)
        {
            schedule = !_noticeScheduled
                && (_pendingKept > 0 || _pendingKeptInFolder > 0 || _pendingLost > 0 || _pendingExternalKept.Count > 0);
            if (schedule)
            {
                _noticeScheduled = true;
            }
        }

        // The notice raises the warning its counts call for, next to the one held back, and posts
        // the highest of them once; posting the held one here as well would show two.
        if (schedule)
        {
            PostNotice();
            return;
        }

        PostQueuedWarning();
    }

    private void ShowNotice()
    {
        int kept;
        int keptInFolder;
        int lost;
        ExternalNotice[] externalKept;
        ExternalNotice[] externalUnowned;
        string? reconnectProfile;
        bool deferred = IsLockedAndNotShuttingDown();
        lock (_noticeGate)
        {
            if (deferred)
            {
                // The counts stay pending; no text of any kind reaches the screen while locked.
                _noticeScheduled = false;
                return;
            }

            kept = _pendingKept;
            keptInFolder = _pendingKeptInFolder;
            lost = _pendingLost;
            externalKept = [.. _pendingExternalKept];
            externalUnowned = [.. _pendingExternalUnowned];
            reconnectProfile = _pendingReconnectMixed ? null : _pendingReconnectProfile;
            _pendingKept = 0;
            _pendingKeptInFolder = 0;
            _pendingLost = 0;
            _pendingExternalKept.Clear();
            _pendingExternalUnowned.Clear();
            _pendingReconnectProfile = null;
            _pendingReconnectMixed = false;
            _noticeScheduled = false;
        }

        if (_isShuttingDown())
        {
            FileLogger.Info(
                $"Unsaved inline edit notice skipped at shutdown: {kept} kept, {keptInFolder} in editor folder, {lost} lost, {externalKept.Length} external");
            return;
        }

        try
        {
            string? text = ComposeNotice(kept, keptInFolder, lost, externalKept);
            if (text is not null)
            {
                if (reconnectProfile is not null)
                {
                    // The reconnect's own connected status comes after this notice and would
                    // overwrite it: it takes the text once, as a suffix.
                    lock (_noticeGate)
                    {
                        _reconnectNoticeSuffix = text;
                        _reconnectExternalSuffixPart = ComposeExternal(externalUnowned);
                        _reconnectNoticeSuffixProfile = reconnectProfile;
                        _reconnectNoticeSuffixStamp = _time.GetUtcNow();
                    }
                }

                SetStatusText?.Invoke(text);
            }

            KeptCountChanged?.Invoke();

            InlineEditWarning warning = lost > 0
                ? InlineEditWarning.Lost
                : keptInFolder > 0 ? InlineEditWarning.KeptInEditorFolder : InlineEditWarning.None;
            if (warning != InlineEditWarning.None && ShowWarning is not null)
            {
                lock (_noticeGate)
                {
                    if (warning > _queuedWarning)
                    {
                        _queuedWarning = warning;
                    }
                }
            }

            PostQueuedWarning();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The task of a posted action is never awaited, so nothing may escape it.
            LogFailure("Unsaved inline edit notice could not be shown", ex);
        }
    }

    /// <summary>
    /// The wording of one turn: a lost edit outranks a copy in the editor folder, and the count of
    /// edits kept encrypted is said as well rather than dropped.
    /// </summary>
    private string? ComposeNotice(int kept, int keptInFolder, int lost, IReadOnlyList<ExternalNotice>? externalKept = null)
    {
        string? problem = lost > 0
            ? _localizer[RecoveredEditLocaleKeys.LostStatus]
            : keptInFolder > 0 ? _localizer[RecoveredEditLocaleKeys.KeptInEditorFolderStatus] : null;
        string? count = kept > 0
            ? _localizer.FormatCount(kept, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, kept)
            : null;
        string? inline = problem is null ? count : count is null ? problem : problem + " " + count;
        string? external = ComposeExternal(externalKept);
        return external is null ? inline : inline is null ? external : inline + " " + external;
    }

    /// <summary>The sentences about unsent external saves that were kept, or null when there are none.</summary>
    private string? ComposeExternal(IReadOnlyList<ExternalNotice>? externalKept)
        => externalKept is null || externalKept.Count == 0
            ? null
            : string.Join(
                " ",
                externalKept.Select(notice => _localizer.Format(
                    notice.Stored
                        ? RecoveredEditLocaleKeys.ExternalSaveStoredStatus
                        : RecoveredEditLocaleKeys.ExternalSaveKeptStatus,
                    notice.FileName)));

    /// <summary>Posts one drain of the held warning, when there is one and none is already posted.</summary>
    private void PostQueuedWarning()
    {
        lock (_noticeGate)
        {
            if (_queuedWarning == InlineEditWarning.None || _warningDrainPosted)
            {
                return;
            }

            _warningDrainPosted = true;
        }

        try
        {
            _ = _dispatcher.InvokeAsync(ShowQueuedWarning);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            lock (_noticeGate)
            {
                _warningDrainPosted = false;
            }

            LogFailure("Unsaved inline edit warning could not be posted", ex);
        }
    }

    /// <summary>
    /// Shows the highest held warning, on the UI thread. One at a time: while one is open (the hook
    /// can pump messages) a later one stays held and is shown when that one closes. Held back while
    /// the workspace is locked, dropped when the application is shutting down.
    /// </summary>
    private void ShowQueuedWarning()
    {
        InlineEditWarning warning;
        lock (_noticeGate)
        {
            _warningDrainPosted = false;
        }

        try
        {
            if (_isShuttingDown())
            {
                lock (_noticeGate)
                {
                    _queuedWarning = InlineEditWarning.None;
                }

                return;
            }

            if (_isWorkspaceLocked() || _warningShowing)
            {
                return;
            }

            Action<string, string>? hook = ShowWarning;
            lock (_noticeGate)
            {
                warning = _queuedWarning;
                if (hook is null || warning == InlineEditWarning.None)
                {
                    return;
                }

                _queuedWarning = InlineEditWarning.None;
            }

            _warningShowing = true;
            try
            {
                hook(
                    _localizer[RecoveredEditLocaleKeys.WarningTitle],
                    _localizer[warning == InlineEditWarning.Lost
                        ? RecoveredEditLocaleKeys.LostStatus
                        : RecoveredEditLocaleKeys.KeptInEditorFolderStatus]);
            }
            finally
            {
                _warningShowing = false;
            }

            PostQueuedWarning();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Unsaved inline edit warning could not be shown", ex);
        }
    }

    /// <summary>One unsent external save to tell about: the file name and whether its copy is in the encrypted store.</summary>
    private readonly record struct ExternalNotice(string FileName, bool Stored);

    private readonly record struct PaneCounts(
        int Kept,
        int KeptInFolder,
        int Lost,
        long Stamp,
        string? ReconnectProfile,
        ExternalNotice[]? ExternalKept = null);

    private void RecordPaneNoticeLocked(string? paneId, InlineEditKeepOutcome outcome, string? reconnectProfile)
    {
        if (string.IsNullOrEmpty(paneId))
        {
            return;
        }

        PrunePaneNoticesLocked();
        _ = _paneNotices.TryGetValue(paneId, out PaneCounts counts);
        counts = outcome switch
        {
            InlineEditKeepOutcome.Kept => counts with { Kept = counts.Kept + 1 },
            InlineEditKeepOutcome.KeptInEditorFolder => counts with { KeptInFolder = counts.KeptInFolder + 1 },
            _ => counts with { Lost = counts.Lost + 1 },
        };
        _paneNotices[paneId] = counts with
        {
            Stamp = _time.GetTimestamp(),
            ReconnectProfile = reconnectProfile ?? counts.ReconnectProfile,
        };
    }

    private void RecordPaneExternalLocked(string paneId, ExternalNotice notice, string? reconnectProfile)
    {
        PrunePaneNoticesLocked();
        _ = _paneNotices.TryGetValue(paneId, out PaneCounts counts);
        _paneNotices[paneId] = counts with
        {
            ExternalKept = [.. counts.ExternalKept ?? [], notice],
            Stamp = _time.GetTimestamp(),
            ReconnectProfile = reconnectProfile ?? counts.ReconnectProfile,
        };
    }

    private void DropExternalPaneNoticesOfProfileLocked(string profileId)
    {
        _ = TryTakeExternalNoticeOfProfileLocked(profileId, out _);
    }

    private bool PaneHoldsExternalNoticeLocked(string profileId)
    {
        PrunePaneNoticesLocked();
        foreach (PaneCounts counts in _paneNotices.Values)
        {
            if (counts.ExternalKept is { Length: > 0 }
                && string.Equals(counts.ReconnectProfile, profileId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes every notice held for a reconnect of <paramref name="profileId"/> that carries an
    /// external save, whatever its pane identifier, and merges them. A tab-level reconnect builds a
    /// new tab, so its panes have identifiers the teardown never knew.
    /// </summary>
    private bool TryTakeExternalNoticeOfProfileLocked(string profileId, out PaneCounts merged)
    {
        merged = default;
        List<string>? keys = null;
        foreach (KeyValuePair<string, PaneCounts> pair in _paneNotices)
        {
            if (pair.Value.ExternalKept is { Length: > 0 }
                && string.Equals(pair.Value.ReconnectProfile, profileId, StringComparison.Ordinal))
            {
                (keys ??= []).Add(pair.Key);
            }
        }

        if (keys is null)
        {
            return false;
        }

        List<ExternalNotice> external = [];
        foreach (string key in keys)
        {
            PaneCounts counts = _paneNotices[key];
            external.AddRange(counts.ExternalKept ?? []);
            merged = merged with
            {
                Kept = merged.Kept + counts.Kept,
                KeptInFolder = merged.KeptInFolder + counts.KeptInFolder,
                Lost = merged.Lost + counts.Lost,
            };
            _ = _paneNotices.Remove(key);
        }

        merged = merged with { ReconnectProfile = profileId, ExternalKept = [.. external] };
        return true;
    }

    private void PrunePaneNoticesLocked()
    {
        List<string>? expired = null;
        foreach (KeyValuePair<string, PaneCounts> pair in _paneNotices)
        {
            if (_time.GetElapsedTime(pair.Value.Stamp) >= PaneNoticeLifetime)
            {
                (expired ??= []).Add(pair.Key);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach (string key in expired)
        {
            _ = _paneNotices.Remove(key);
        }
    }

    /// <summary>
    /// Takes, once, the notice kept for a pane that comes back under the same identifier. Null for
    /// a pane that has none, for a new identifier, for a notice older than its lifetime, while the
    /// application is shutting down, and (the notice is kept) while the workspace is locked. The main status line has said the same already.
    /// </summary>
    /// <param name="paneId">The identifier of the pane that came back.</param>
    /// <param name="profileId">
    /// The profile of the pane that came back, or null. A tab-level reconnect gives its panes new
    /// identifiers: when none matches, the pane takes the notice held for a reconnect of its profile
    /// that carries an external save. Inline notices of another identifier stay for the connected status.
    /// </param>
    internal InlineEditPaneNotice? TakePaneNotice(string paneId, string? profileId = null)
    {
        ArgumentNullException.ThrowIfNull(paneId);

        // While locked nothing is said and the notice stays, until its lifetime ends.
        if (IsLockedAndNotShuttingDown())
        {
            return null;
        }

        PaneCounts counts;
        lock (_noticeGate)
        {
            PrunePaneNoticesLocked();

            // Accepted: within the lifetime, any other SFTP pane of the same profile may take the
            // notice here, once; the sentence says only that a copy was kept.
            if (!_paneNotices.Remove(paneId, out counts)
                && (profileId is null || !TryTakeExternalNoticeOfProfileLocked(profileId, out counts)))
            {
                return null;
            }
        }

        if (_isShuttingDown())
        {
            return null;
        }

        try
        {
            string? text = ComposeNotice(counts.Kept, counts.KeptInFolder, counts.Lost, counts.ExternalKept);
            if (text is null)
            {
                return null;
            }

            // The pane says it in its own view: the connected status must not say it again.
            if (counts.ReconnectProfile is not null)
            {
                lock (_noticeGate)
                {
                    if (string.Equals(_reconnectNoticeSuffixProfile, counts.ReconnectProfile, StringComparison.Ordinal))
                    {
                        // The pane words its own inline counts and external saves: what is left is
                        // the sentence about a file of no known pane, which stays for the connected
                        // status to carry.
                        _reconnectNoticeSuffix = _reconnectExternalSuffixPart;
                        if (_reconnectNoticeSuffix is null)
                        {
                            _reconnectNoticeSuffixProfile = null;
                        }
                    }
                }
            }

            return new InlineEditPaneNotice(text, counts.Lost > 0 || counts.KeptInFolder > 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure("Unsaved inline edit pane notice could not be worded", ex);
            return null;
        }
    }

    /// <summary>
    /// Takes, once, the notice held for a reconnect of <paramref name="profileId"/> that carries an
    /// external save, for a caller that says it in the main status because the SFTP pane that was
    /// to say it did not open or could not show it. Null when none is held.
    /// </summary>
    /// <param name="profileId">The profile that was reconnected.</param>
    internal InlineEditPaneNotice? TakeNoticeOfProfile(string profileId)
    {
        ArgumentNullException.ThrowIfNull(profileId);

        return TakePaneNotice(string.Empty, profileId);
    }

    /// <summary>Says a sentence in the main status line, the way a notice does when it is first shown.</summary>
    /// <param name="text">The sentence, with no file path.</param>
    internal void SayInMainStatus(string text) => SetStatusText?.Invoke(text);

    private static void LogFailure(string message, Exception ex)
        => FileLogger.Warn($"{message}: {ex.GetType().Name} 0x{ex.HResult:X8}");
}
