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

using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Writes trusted host key changes to the settings in batches. Every trust store
/// mutation raises one event, and a known_hosts sync raises one per line: persisted
/// one by one, each cost a full settings load, serialize, atomic write and a
/// settings-changed broadcast, thousands of times at start-up. Changes are now
/// gathered for a short quiet window and merged in one write, last change per key
/// winning. A write that fails keeps its changes: they go under the next one.
/// </summary>
public sealed class HostKeyPersistenceCoalescer : IDisposable, IAsyncDisposable
{
    /// <summary>Quiet window after the last change before the batch is written.</summary>
    public static readonly TimeSpan DefaultQuietWindow = TimeSpan.FromMilliseconds(250);

    /// <summary>Wait before the first retry of a failed write; it doubles with each failure.</summary>
    public static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How many timed retries follow a failed write. Past them the changes are still kept, and
    /// written with the next change or at exit.
    /// </summary>
    internal const int MaxTimedRetries = 5;

    private readonly IConfigManager _configManager;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _quietWindow;
    private readonly object _gate = new();
    private readonly Dictionary<string, PendingChange> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingAdditionalChange> _pendingAdditional = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingGatewayClears = new(StringComparer.OrdinalIgnoreCase);
    private PendingPolicySnapshot? _pendingPolicies;
    private PendingPolicySnapshot _savedPolicies = new([], []);
    private ChangeSet? _unsaved;
    private int _failedWrites;
    private bool _removalFailureReported;
    private ITimer? _timer;
    private Task _flush = Task.CompletedTask;
    private bool _disposed;

    public HostKeyPersistenceCoalescer(
        IConfigManager configManager,
        TimeProvider? timeProvider = null,
        TimeSpan? quietWindow = null)
    {
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _quietWindow = quietWindow ?? DefaultQuietWindow;
    }

    /// <summary>
    /// Raised when a removal or a revocation could not be saved: until it is, the next start
    /// trusts the key again. Raised once until a write succeeds, on a pool thread.
    /// </summary>
    public event Action? RemovalNotSaved;

    /// <summary>The write started by the last flush, for callers that need to await it.</summary>
    public Task LastFlush
    {
        get
        {
            lock (_gate)
            {
                return _flush;
            }
        }
    }

    /// <summary>Records a trusted entry to write under <paramref name="key"/>.</summary>
    public void Upsert(string key, HostKeyEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entry);
        Enqueue(key, new PendingChange(entry, entry.Fingerprint, Remove: false));
    }

    /// <summary>Records a legacy fingerprint-only trust, added only when the key is absent.</summary>
    public void UpsertFingerprint(string key, string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        Enqueue(key, new PendingChange(Entry: null, fingerprint, Remove: false));
    }

    /// <summary>Records the removal of <paramref name="key"/>.</summary>
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Enqueue(key, new PendingChange(Entry: null, Fingerprint: null, Remove: true));
    }

    /// <summary>Records an additional algorithm entry (<c>host:port|algorithm</c>) to persist.</summary>
    public void UpsertAdditional(string compositeKey, HostKeyEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compositeKey);
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingAdditional[compositeKey] = new PendingAdditionalChange(entry, Remove: false);
            ArmTimerLocked();
        }
    }

    /// <summary>Records the removal of an additional algorithm entry (<c>host:port|algorithm</c>).</summary>
    public void RemoveAdditional(string compositeKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compositeKey);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingAdditional[compositeKey] = new PendingAdditionalChange(Entry: null, Remove: true);
            ArmTimerLocked();
        }
    }

    /// <summary>
    /// Records that no trusted key is left for <paramref name="hostPortKey"/> (<c>host:port</c>): the
    /// <c>HostKeyFingerprint</c> of every gateway with that host and port is cleared in the next
    /// write, so the next load does not seed the removed key back into the trust store.
    /// </summary>
    public void ClearGatewayFingerprints(string hostPortKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPortKey);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingGatewayClears.Add(hostPortKey);
            ArmTimerLocked();
        }
    }

    /// <summary>
    /// Persists every later policy change of <paramref name="store"/>. The rules it holds now,
    /// loaded at startup without a change event, are what a failed write is judged against.
    /// </summary>
    public void WatchPolicies(HostKeyStore store)
    {
        ArgumentNullException.ThrowIfNull(store);

        PendingPolicySnapshot current = ToSnapshot(store.GetCertAuthorities(), store.GetRevokedKeys());
        lock (_gate)
        {
            _savedPolicies = current;
        }

        store.PolicyChanged += () => UpdatePolicies(store.GetCertAuthorities(), store.GetRevokedKeys());
    }

    /// <summary>Records an updated snapshot of <c>@cert-authority</c> and <c>@revoked</c> rules to persist.</summary>
    public void UpdatePolicies(
        IReadOnlyList<(string HostPatterns, string Fingerprint)> certAuthorities,
        IReadOnlyList<(string HostPatterns, string Fingerprint)> revokedKeys)
    {
        PendingPolicySnapshot snapshot = ToSnapshot(certAuthorities, revokedKeys);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingPolicies = snapshot;
            ArmTimerLocked();
        }
    }

    private static PendingPolicySnapshot ToSnapshot(
        IReadOnlyList<(string HostPatterns, string Fingerprint)> certAuthorities,
        IReadOnlyList<(string HostPatterns, string Fingerprint)> revokedKeys)
    {
        ArgumentNullException.ThrowIfNull(certAuthorities);
        ArgumentNullException.ThrowIfNull(revokedKeys);

        return new PendingPolicySnapshot(
            certAuthorities.Select(static r => new KnownHostsPolicyRuleDto(r.HostPatterns, r.Fingerprint)).ToList(),
            revokedKeys.Select(static r => new KnownHostsPolicyRuleDto(r.HostPatterns, r.Fingerprint)).ToList());
    }

    /// <summary>Writes whatever is pending now instead of waiting for the quiet window.</summary>
    public Task FlushAsync()
    {
        ChangeSet own = TakeBatch();
        lock (_gate)
        {
            // A write still running may fail, so what it owes is looked at after it.
            if (own.IsEmpty && _unsaved is null && _flush.IsCompleted)
            {
                return _flush;
            }
        }

        return WriteAsync(own);
    }

    /// <summary>
    /// Stops the quiet-window timer and starts the final write. The write is not
    /// awaited here: prefer <see cref="DisposeAsync"/>, which the container uses at
    /// exit, so a change made in the last quiet window is on disk before the process
    /// ends.
    /// </summary>
    public void Dispose()
    {
        _ = StopAndFlush();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAndFlush().ConfigureAwait(false);
    }

    private Task StopAndFlush()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return LastFlush;
            }

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        return FlushAsync();
    }

    private void Enqueue(string key, PendingChange change)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pending[key] = change;
            ArmTimerLocked();
        }
    }

    private void ArmTimerLocked() => ArmTimerLocked(_quietWindow);

    private void ArmTimerLocked(TimeSpan delay)
    {
        if (_timer is null)
        {
            _timer = _timeProvider.CreateTimer(_ => OnQuietWindowElapsed(), null, delay, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnQuietWindowElapsed()
    {
        ChangeSet own = TakeBatch();
        bool owed;
        lock (_gate)
        {
            owed = _unsaved is not null;
        }

        if (owed || !own.IsEmpty)
        {
            _ = WriteAsync(own);
        }
    }

    private ChangeSet TakeBatch()
    {
        lock (_gate)
        {
            ChangeSet taken = new(
                new Dictionary<string, PendingChange>(_pending, StringComparer.Ordinal),
                new Dictionary<string, PendingAdditionalChange>(_pendingAdditional, StringComparer.Ordinal),
                _pendingPolicies,
                new HashSet<string>(_pendingGatewayClears, StringComparer.OrdinalIgnoreCase));
            _pending.Clear();
            _pendingAdditional.Clear();
            _pendingPolicies = null;
            _pendingGatewayClears.Clear();
            return taken;
        }
    }

    private Task WriteAsync(ChangeSet own)
    {
        Task previous;
        Task write;
        lock (_gate)
        {
            previous = _flush;
            write = WriteAfterAsync(previous, own);
            _flush = write;
        }

        return write;
    }

    private async Task WriteAfterAsync(Task previous, ChangeSet own)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The previous write already logged its own failure.
        }

        // What an earlier write failed to save goes under this one's changes, which are newer.
        ChangeSet changes;
        lock (_gate)
        {
            changes = _unsaved is null ? own : _unsaved.Under(own);
            _unsaved = null;
        }

        if (changes.IsEmpty)
        {
            return;
        }

        Dictionary<string, PendingChange> batch = changes.Keys;
        Dictionary<string, PendingAdditionalChange> additional = changes.Additional;
        PendingPolicySnapshot? policies = changes.Policies;
        HashSet<string> gatewayClears = changes.GatewayClears;
        int changeCount = batch.Count + additional.Count + gatewayClears.Count + (policies is null ? 0 : 1);
        bool trustChanged = false;
        try
        {
            await _configManager.MergeSettingAsync(settings =>
            {
                // The merge may run more than once: the verdict is the one of the last run.
                trustChanged = false;
                foreach (KeyValuePair<string, PendingChange> item in batch)
                {
                    trustChanged |= ChangesTrust(settings, item.Key, item.Value);
                    Apply(settings, item.Key, item.Value);
                }

                foreach (KeyValuePair<string, PendingAdditionalChange> item in additional)
                {
                    trustChanged |= ChangesTrust(settings, item.Key, item.Value);
                    if (item.Value.Remove || item.Value.Entry is null)
                    {
                        settings.TrustedHostKeysAdditional.Remove(item.Key);
                    }
                    else
                    {
                        settings.TrustedHostKeysAdditional[item.Key] = item.Value.Entry;
                    }
                }

                if (gatewayClears.Count > 0)
                {
                    trustChanged = true;
                    foreach (string hostPortKey in gatewayClears)
                    {
                        ClearGatewayFingerprintsFor(settings, hostPortKey);
                    }
                }

                if (policies is not null)
                {
                    trustChanged = true;
                    settings.TrustedCertAuthorities = policies.CertAuthorities;
                    settings.RevokedHostKeys = policies.RevokedKeys;
                    settings.KnownHostsPoliciesManagedByHeimdall = true;
                }
            }).ConfigureAwait(false);

            lock (_gate)
            {
                _failedWrites = 0;
                _removalFailureReported = false;
                _savedPolicies = policies ?? _savedPolicies;
            }

            // A connect to a known host refreshes only the last-seen time of its entry: that write
            // happens on every connect and is not a trust change worth an Info line.
            if (trustChanged)
            {
                FileLogger.Info($"Persisted {changeCount} trusted host key change(s) in one write.");
            }
            else
            {
                FileLogger.Debug($"Refreshed the last-seen time of {changeCount} trusted host key(s) in one write.");
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"Failed to persist {changeCount} trusted host key change(s): {ex.GetType().Name} 0x{ex.HResult:X8}");
            if (KeepForLater(changes))
            {
                RemovalNotSaved?.Invoke();
            }
        }
    }

    /// <summary>Keeps the changes of a failed write and arms a timed retry.</summary>
    /// <returns>True when the user has to be told that a removal is not saved.</returns>
    private bool KeepForLater(ChangeSet changes)
    {
        lock (_gate)
        {
            _unsaved = changes;
            _failedWrites++;

            // A change already waiting has its own quiet window, and takes these with it.
            bool changeWaiting = _pending.Count > 0 || _pendingAdditional.Count > 0
                || _pendingPolicies is not null || _pendingGatewayClears.Count > 0;
            if (!_disposed && !changeWaiting && _failedWrites <= MaxTimedRetries)
            {
                ArmTimerLocked(FirstRetryDelay * (1 << (_failedWrites - 1)));
            }

            if (_removalFailureReported || !changes.WithdrawsTrust(_savedPolicies))
            {
                return false;
            }

            _removalFailureReported = true;
            return true;
        }
    }

    private static void ClearGatewayFingerprintsFor(AppSettings settings, string hostPortKey)
    {
        foreach (SshGatewayDto gateway in settings.SshGateways)
        {
            if (!string.IsNullOrEmpty(gateway.HostKeyFingerprint)
                && gateway.Host is not null
                && (string.Equals(
                        HostKeyFormats.MakeKey(gateway.Host, gateway.Port),
                        hostPortKey,
                        StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        HostKeyHostName.CanonicalKey(gateway.Host, gateway.Port),
                        HostKeyHostName.CanonicalKeyOfStored(hostPortKey),
                        StringComparison.Ordinal)))
            {
                gateway.HostKeyFingerprint = null;
            }
        }
    }

    /// <summary>
    /// True when applying <paramref name="change"/> alters what is trusted: a new pin, a replaced
    /// key or a removal. An entry equal to the stored one except for its last-seen time is not.
    /// </summary>
    private static bool ChangesTrust(AppSettings settings, string key, PendingChange change)
    {
        if (change.Remove)
        {
            return true;
        }

        if (change.Entry is not null)
        {
            return !(settings.TrustedHostKeysV2.TryGetValue(key, out HostKeyEntry? stored)
                && stored is not null
                && (stored with { LastSeen = change.Entry.LastSeen }) == change.Entry
                && settings.TrustedHostKeys.TryGetValue(key, out string? fingerprint)
                && string.Equals(fingerprint, change.Entry.Fingerprint, StringComparison.Ordinal));
        }

        return change.Fingerprint is not null && !settings.TrustedHostKeys.ContainsKey(key);
    }

    private static bool ChangesTrust(AppSettings settings, string compositeKey, PendingAdditionalChange change)
    {
        if (change.Remove || change.Entry is null)
        {
            return true;
        }

        return !(settings.TrustedHostKeysAdditional.TryGetValue(compositeKey, out HostKeyEntry? stored)
            && stored is not null
            && (stored with { LastSeen = change.Entry.LastSeen }) == change.Entry);
    }

    private static void Apply(AppSettings settings, string key, PendingChange change)
    {
        if (change.Remove)
        {
            settings.TrustedHostKeys.Remove(key);
            settings.TrustedHostKeysV2.Remove(key);
            var prefix = key + "|";
            foreach (var addKey in settings.TrustedHostKeysAdditional.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                settings.TrustedHostKeysAdditional.Remove(addKey);
            }

            return;
        }

        if (change.Entry is not null)
        {
            settings.TrustedHostKeysV2[key] = change.Entry;
            settings.TrustedHostKeys[key] = change.Entry.Fingerprint;
            return;
        }

        // Legacy fingerprint-only trust never overwrites an existing entry.
        if (change.Fingerprint is not null && !settings.TrustedHostKeys.ContainsKey(key))
        {
            settings.TrustedHostKeys[key] = change.Fingerprint;
        }
    }

    private sealed record PendingChange(HostKeyEntry? Entry, string? Fingerprint, bool Remove);

    private sealed record PendingAdditionalChange(HostKeyEntry? Entry, bool Remove);

    private sealed record PendingPolicySnapshot(
        List<KnownHostsPolicyRuleDto> CertAuthorities,
        List<KnownHostsPolicyRuleDto> RevokedKeys)
    {
        /// <summary>True when going from <paramref name="saved"/> to these rules takes trust away.</summary>
        public bool WithdrawsTrustFrom(PendingPolicySnapshot saved)
            => saved.CertAuthorities.Except(CertAuthorities).Any()
                || RevokedKeys.Except(saved.RevokedKeys).Any();
    }

    /// <summary>The changes of one write.</summary>
    private sealed record ChangeSet(
        Dictionary<string, PendingChange> Keys,
        Dictionary<string, PendingAdditionalChange> Additional,
        PendingPolicySnapshot? Policies,
        HashSet<string> GatewayClears)
    {
        public bool IsEmpty => Keys.Count == 0 && Additional.Count == 0 && Policies is null && GatewayClears.Count == 0;

        public bool WithdrawsTrust(PendingPolicySnapshot savedPolicies)
            => Keys.Values.Any(static change => change.Remove)
                || Additional.Values.Any(static change => change.Remove)
                || (Policies?.WithdrawsTrustFrom(savedPolicies) ?? false)
                || GatewayClears.Count > 0;

        /// <summary>These changes with <paramref name="newer"/> laid over them, last change per key winning.</summary>
        public ChangeSet Under(ChangeSet newer)
        {
            Dictionary<string, PendingChange> keys = new(Keys, StringComparer.Ordinal);
            Dictionary<string, PendingAdditionalChange> additional = new(Additional, StringComparer.Ordinal);
            foreach (KeyValuePair<string, PendingChange> item in newer.Keys)
            {
                if (item.Value.Remove)
                {
                    // The removal of a key takes its other algorithms with it.
                    string prefix = item.Key + "|";
                    foreach (string compositeKey in additional.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                    {
                        additional.Remove(compositeKey);
                    }
                }
                else if (item.Value.Entry is null
                    && keys.TryGetValue(item.Key, out PendingChange? older) && older.Entry is not null)
                {
                    // A fingerprint-only trust never overwrites an entry.
                    continue;
                }

                keys[item.Key] = item.Value;
            }

            foreach (KeyValuePair<string, PendingAdditionalChange> item in newer.Additional)
            {
                additional[item.Key] = item.Value;
            }

            HashSet<string> clears = new(GatewayClears, StringComparer.OrdinalIgnoreCase);
            clears.UnionWith(newer.GatewayClears);
            return new ChangeSet(keys, additional, newer.Policies ?? Policies, clears);
        }
    }
}
