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
using Heimdall.Core.Utilities;

namespace Heimdall.App.Services;

/// <summary>
/// Offers, once per process and at the next launch, the unsaved remote edits an earlier session
/// kept when the application exited or the workspace was locked, and the saves of an external editor that never reached the server.
/// </summary>
/// <remarks>
/// <para>Only the entries of those reasons are candidates, never one this process wrote, never
/// one that was already offered. The dialog lists everything that is kept; the candidates are the
/// ones it marks offered, and only after it is up, so an offer that could not open is made again
/// at the next launch. An entry that was offered stays in the menu until it is saved, discarded
/// or expires.</para>
/// <para>The entries are listed off the UI thread, then the dialog opens when the dispatcher is
/// idle. If another dialog or the onboarding overlay is up at that moment, this launch skips the
/// offer and marks nothing: stacking a modal over another one would hide the first from the user.
/// If the workspace locked in between, the offer waits for the next unlock.</para>
/// <para>Logs carry counts only.</para>
/// </remarks>
internal sealed class RecoveredEditsLaunchOffer
{
    private readonly RecoveredEditStore _store;
    private readonly Guid _processId;
    private readonly RecoveredEditsService _service;
    private readonly ICountLocalizer _localizer;
    private readonly Func<bool> _isWorkspaceLocked;
    private readonly Func<bool> _isStartupDialogOpen;
    private readonly Action<Action> _postWhenIdle;
    private readonly TimeProvider _time;
    private readonly object _gate = new();

    private int _started;
    private string[]? _pending;
    private bool _deferredForLock;

    /// <summary>Creates the offer.</summary>
    /// <param name="store">The store that keeps the entries.</param>
    /// <param name="processId">The identifier of this process, which the entries it wrote carry.</param>
    /// <param name="service">Opens the dialog.</param>
    /// <param name="localizer">Words the introduction.</param>
    /// <param name="isWorkspaceLocked">Whether the workspace is locked.</param>
    /// <param name="isStartupDialogOpen">Whether another dialog, or the onboarding overlay, is up.</param>
    /// <param name="postWhenIdle">Runs an action on the UI thread once it is idle; callable from any thread.</param>
    /// <param name="timeProvider">The clock the store's retention is judged by; the system clock when omitted.</param>
    public RecoveredEditsLaunchOffer(
        RecoveredEditStore store,
        Guid processId,
        RecoveredEditsService service,
        ICountLocalizer localizer,
        Func<bool> isWorkspaceLocked,
        Func<bool> isStartupDialogOpen,
        Action<Action> postWhenIdle,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _processId = processId;
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _isWorkspaceLocked = isWorkspaceLocked ?? throw new ArgumentNullException(nameof(isWorkspaceLocked));
        _isStartupDialogOpen = isStartupDialogOpen ?? throw new ArgumentNullException(nameof(isStartupDialogOpen));
        _postWhenIdle = postWhenIdle ?? throw new ArgumentNullException(nameof(postWhenIdle));
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// The identifiers of the entries a launch offer is for: kept by an earlier process because the
    /// application exited or the workspace was locked, and not offered before. Empty means no offer.
    /// </summary>
    /// <remarks>
    /// The store lists only the entries it could read, so an unreadable entry, which cannot be
    /// marked, never makes an offer by itself.
    /// </remarks>
    /// <param name="entries">What the store lists.</param>
    /// <param name="processId">The identifier of this process.</param>
    internal static IReadOnlyList<string> ShouldOfferAtLaunch(IReadOnlyList<RecoveredEditEntry> entries, Guid processId)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return [.. entries
            .Where(entry => !entry.Offered
                && entry.ProcessId != processId
                && entry.Reason is RecoveredEditReason.ApplicationExit
                    or RecoveredEditReason.WorkspaceLocked
                    or RecoveredEditReason.ExternalSaveNotSent)
            .Select(entry => entry.Id)];
    }

    /// <summary>
    /// Lists the kept edits off the UI thread and, when some are to be offered, opens the dialog
    /// once the dispatcher is idle. Does nothing after the first call. Never throws.
    /// </summary>
    public async Task StartAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        if (_isStartupDialogOpen())
        {
            FileLogger.Info("Recovered edits launch offer skipped: another startup dialog is open");
            return;
        }

        IReadOnlyList<RecoveredEditEntry> entries;
        try
        {
            DateTimeOffset now = _time.GetUtcNow();
            entries = await Task.Run(() => _store.List(now)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Recovered edits launch offer could not list the entries: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return;
        }

        IReadOnlyList<string> candidates = ShouldOfferAtLaunch(entries, _processId);
        FileLogger.Info($"Recovered edits launch offer: {entries.Count} listed, {candidates.Count} to offer");
        if (candidates.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            _pending = [.. candidates];
        }

        _postWhenIdle(OfferWhenIdle);
    }

    /// <summary>
    /// The lock state of the workspace changed. An offer that waited for an unlock goes on once
    /// the workspace is unlocked. Safe to call from any thread.
    /// </summary>
    public void OnWorkspaceLockStateChanged()
    {
        if (_isWorkspaceLocked())
        {
            return;
        }

        bool resume;
        lock (_gate)
        {
            resume = _deferredForLock && _pending is not null;
            _deferredForLock = false;
        }

        if (resume)
        {
            _postWhenIdle(OfferWhenIdle);
        }
    }

    // Runs on the UI thread, when it is idle. The conditions are read here, not when the offer
    // was queued: the user may have locked the workspace or an other dialog may have come up since.
    private void OfferWhenIdle()
    {
        int candidateCount;
        lock (_gate)
        {
            if (_pending is null)
            {
                return;
            }

            candidateCount = _pending.Length;
        }

        if (_isStartupDialogOpen())
        {
            // Skipped for this launch, nothing marked: the entries are offered at the next one.
            lock (_gate)
            {
                _pending = null;
            }

            FileLogger.Info($"Recovered edits launch offer skipped: another startup dialog is open, {candidateCount} not offered");
            return;
        }

        // The flag goes up before the lock is read: an unlock that lands between the two finds it
        // and resumes the offer, so it is never lost.
        lock (_gate)
        {
            _deferredForLock = true;
        }

        if (_isWorkspaceLocked())
        {
            FileLogger.Info($"Recovered edits launch offer deferred: the workspace is locked, {candidateCount} waiting");
            return;
        }

        string[] ids;
        lock (_gate)
        {
            _deferredForLock = false;
            if (_pending is null)
            {
                return;
            }

            ids = _pending;
            _pending = null;
        }

        // Runs from a dispatcher callback: nothing may escape it, and nothing is marked on failure.
        try
        {
            string intro = _localizer.FormatCount(
                ids.Length,
                RecoveredEditLocaleKeys.LaunchIntroOne,
                RecoveredEditLocaleKeys.LaunchIntro,
                ids.Length);
            FileLogger.Info($"Recovered edits launch offer: offering {ids.Length}");
            _ = _service.OpenAsync(intro, ids);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Recovered edits launch offer could not open: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }
}
