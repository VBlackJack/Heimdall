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

using System;
using System.Collections.Generic;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Whether a tunnel failure should be reported in full, and how many identical
/// ones were left out of the log since the previous full report.
/// </summary>
/// <param name="ShouldReport">True for the first failure of its kind in the window.</param>
/// <param name="SuppressedRepeats">
/// On a full report, how many identical failures were demoted since the last
/// one. On a demoted failure, its rank among the repeats of the current window.
/// </param>
/// <param name="ChainOrdinal">
/// Per-run number of the gateway chain, 1-based, so a log line can tell two
/// chains apart without naming either. Numbers are handed out in order of first
/// appearance and never reused within a run.
/// </param>
/// <param name="DiagnosisOrdinal">
/// Per-run number of the diagnosis (chain, failure code, message), 1-based. A
/// held-back repeat carries the number of the full report it repeats, and a
/// re-report after the window expired carries it forward.
/// </param>
internal readonly record struct TunnelFailureReportDecision(
    bool ShouldReport,
    int SuppressedRepeats,
    int ChainOrdinal,
    int DiagnosisOrdinal);

/// <summary>
/// Where a tunnel failure diagnosis is written. A full report and a held-back
/// repeat go to different log levels, and a test can observe both.
/// </summary>
/// <param name="fullReport">True for a full report, false for a held-back repeat.</param>
/// <param name="message">The composed diagnosis.</param>
internal delegate void TunnelFailureLogWriter(bool fullReport, string message);

/// <summary>
/// Decides which tunnel failure is the one worth reading, and demotes its
/// identical repeats.
/// <para>
/// Reconnecting a session set dials every profile that shares a gateway. When
/// that gateway is unreachable or refuses authentication, each profile produces
/// the same diagnosis, and ten copies at the same severity bury the line that
/// mattered. This class answers <c>ShouldReport</c> once for a given
/// (gateway chain, failure code, message) triple and denies it to that triple's
/// identical repeats for a short window. A different gateway chain, a different
/// failure code, or the same code carrying a different message is a different
/// triple and is always reported - so "identical" is a comparison, not an
/// assumption. The message is only a comparison key: the caller never writes it
/// to the log.
/// </para>
/// <para>
/// What that buys is a severity, not a smaller file. The caller writes the
/// reported failure at Error and each repeat at Debug (see
/// <c>TunnelService.ReportTunnelFailure</c>), and <c>FileLogger</c> has one
/// queue and one file for every level: ten identical failures still put ten
/// lines in the log, one of them Error. Filtering on Error is what leaves one
/// line; nothing here removes a line from the file. Each line carries the
/// per-run chain number, the failure code and the per-run diagnosis number
/// handed out here, so a reader holding only the log can tell which repeats
/// belong to which report without any server, gateway or target being named.
/// </para>
/// <para>
/// This changes how a tunnel failure is recorded, never whether a connection is
/// attempted: it is not a retry policy and not a circuit breaker.
/// </para>
/// </summary>
internal sealed class TunnelFailureLogCoalescer
{
    /// <summary>
    /// How long identical failures stay demoted behind the first report. A
    /// session set reconnects within a few seconds of itself; this window covers
    /// that burst without demoting a failure the user provoked again later by
    /// hand.
    /// </summary>
    internal static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Upper bound on tracked pairs, so a long-lived session cannot grow this
    /// map without limit. Reaching it evicts the entries whose window has
    /// already closed, which cannot suppress anything.
    /// </summary>
    private const int MaxTrackedPairs = 64;

    /// <summary>
    /// Upper bound on remembered gateway chains. Reaching it forgets them all;
    /// the counter behind the numbers is never reset, so a chain seen again gets
    /// a new number and a number is never given to two chains.
    /// </summary>
    private const int MaxTrackedChains = 256;

    private readonly Dictionary<FailureKey, FailureEntry> _entries = new();
    private readonly Dictionary<string, int> _chainOrdinals = new(StringComparer.Ordinal);
    private int _lastChainOrdinal;
    private int _lastDiagnosisOrdinal;
    private readonly object _gate = new();
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;

    public TunnelFailureLogCoalescer()
        : this(TimeProvider.System, DefaultWindow)
    {
    }

    internal TunnelFailureLogCoalescer(TimeProvider timeProvider, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        _timeProvider = timeProvider;
        _window = window;
    }

    /// <summary>
    /// Records a failure and answers whether it should be reported in full.
    /// </summary>
    /// <param name="gatewayChainKey">Identity of the gateway chain that failed.</param>
    /// <param name="failureCode">Classified failure, or null when unclassified.</param>
    /// <param name="message">
    /// The composed message this failure would report. It is part of the key, so
    /// the thing being deduplicated is the thing being compared: ten profiles
    /// failing on one gateway produce one Error line because their messages are
    /// byte-identical, while the same gateway chain failing under the same code
    /// with a different message - for example a diagnosis that changed because
    /// the user loaded a key between attempts - reopens immediately instead of
    /// being demoted behind a report that no longer describes it. The message is
    /// compared, never logged.
    /// </param>
    public TunnelFailureReportDecision Evaluate(
        string? gatewayChainKey,
        SshFailureCode? failureCode,
        string? message = null)
    {
        FailureKey key = new FailureKey(gatewayChainKey ?? string.Empty, failureCode, message ?? string.Empty);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            int chainOrdinal = ChainOrdinalUnderLock(key.GatewayChainKey);

            if (_entries.TryGetValue(key, out FailureEntry entry)
                && now - entry.ReportedAt <= _window)
            {
                int repeat = entry.SuppressedRepeats + 1;
                _entries[key] = entry with { SuppressedRepeats = repeat };
                return new TunnelFailureReportDecision(false, repeat, chainOrdinal, entry.DiagnosisOrdinal);
            }

            bool known = _entries.TryGetValue(key, out FailureEntry expired);
            int carried = known ? expired.SuppressedRepeats : 0;
            int diagnosisOrdinal = known ? expired.DiagnosisOrdinal : ++_lastDiagnosisOrdinal;

            EvictClosedWindowsIfCrowdedUnderLock(key, now);
            _entries[key] = new FailureEntry(now, 0, diagnosisOrdinal);
            return new TunnelFailureReportDecision(true, carried, chainOrdinal, diagnosisOrdinal);
        }
    }

    private int ChainOrdinalUnderLock(string gatewayChainKey)
    {
        if (_chainOrdinals.TryGetValue(gatewayChainKey, out int existing))
        {
            return existing;
        }

        if (_chainOrdinals.Count >= MaxTrackedChains)
        {
            _chainOrdinals.Clear();
        }

        int assigned = ++_lastChainOrdinal;
        _chainOrdinals[gatewayChainKey] = assigned;
        return assigned;
    }

    private void EvictClosedWindowsIfCrowdedUnderLock(FailureKey incoming, DateTimeOffset now)
    {
        if (_entries.Count < MaxTrackedPairs || _entries.ContainsKey(incoming))
        {
            return;
        }

        List<FailureKey> closed = new List<FailureKey>();
        foreach (KeyValuePair<FailureKey, FailureEntry> pair in _entries)
        {
            if (now - pair.Value.ReportedAt > _window)
            {
                closed.Add(pair.Key);
            }
        }

        foreach (FailureKey key in closed)
        {
            _entries.Remove(key);
        }

        // Every tracked window is still open: they are all suppressing, and the
        // map cannot be trimmed without losing a live decision. Start over
        // rather than grow without bound; the cost is one extra full report per
        // pair, never a silenced failure.
        if (_entries.Count >= MaxTrackedPairs)
        {
            _entries.Clear();
        }
    }

    private readonly record struct FailureKey(
        string GatewayChainKey,
        SshFailureCode? FailureCode,
        string Message);

    private readonly record struct FailureEntry(DateTimeOffset ReportedAt, int SuppressedRepeats, int DiagnosisOrdinal);
}
