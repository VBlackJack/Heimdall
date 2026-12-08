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

namespace Heimdall.App.Services;

/// <summary>
/// Writes trusted host key changes to the settings in batches. Every trust store
/// mutation raises one event, and a known_hosts sync raises one per line: persisted
/// one by one, each cost a full settings load, serialize, atomic write and a
/// settings-changed broadcast, thousands of times at start-up. Changes are now
/// gathered for a short quiet window and merged in one write, last change per key
/// winning.
/// </summary>
public sealed class HostKeyPersistenceCoalescer : IDisposable, IAsyncDisposable
{
    /// <summary>Quiet window after the last change before the batch is written.</summary>
    public static readonly TimeSpan DefaultQuietWindow = TimeSpan.FromMilliseconds(250);

    private readonly IConfigManager _configManager;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _quietWindow;
    private readonly object _gate = new();
    private readonly Dictionary<string, PendingChange> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingAdditionalChange> _pendingAdditional = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingGatewayClears = new(StringComparer.OrdinalIgnoreCase);
    private PendingPolicySnapshot? _pendingPolicies;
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

    /// <summary>Records an updated snapshot of <c>@cert-authority</c> and <c>@revoked</c> rules to persist.</summary>
    public void UpdatePolicies(
        IReadOnlyList<(string HostPatterns, string Fingerprint)> certAuthorities,
        IReadOnlyList<(string HostPatterns, string Fingerprint)> revokedKeys)
    {
        ArgumentNullException.ThrowIfNull(certAuthorities);
        ArgumentNullException.ThrowIfNull(revokedKeys);

        var caList = certAuthorities
            .Select(static r => new KnownHostsPolicyRuleDto(r.HostPatterns, r.Fingerprint))
            .ToList();
        var revokedList = revokedKeys
            .Select(static r => new KnownHostsPolicyRuleDto(r.HostPatterns, r.Fingerprint))
            .ToList();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingPolicies = new PendingPolicySnapshot(caList, revokedList);
            ArmTimerLocked();
        }
    }

    /// <summary>Writes whatever is pending now instead of waiting for the quiet window.</summary>
    public Task FlushAsync()
    {
        var (batch, additional, policies, gatewayClears) = TakeBatch();
        return batch is null && additional is null && policies is null && gatewayClears is null
            ? LastFlush
            : WriteAsync(batch, additional, policies, gatewayClears);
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

    private void ArmTimerLocked()
    {
        if (_timer is null)
        {
            _timer = _timeProvider.CreateTimer(_ => OnQuietWindowElapsed(), null, _quietWindow, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer.Change(_quietWindow, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnQuietWindowElapsed()
    {
        var (batch, additional, policies, gatewayClears) = TakeBatch();
        if (batch is not null || additional is not null || policies is not null || gatewayClears is not null)
        {
            _ = WriteAsync(batch, additional, policies, gatewayClears);
        }
    }

    private (
        Dictionary<string, PendingChange>? Batch,
        Dictionary<string, PendingAdditionalChange>? Additional,
        PendingPolicySnapshot? Policies,
        List<string>? GatewayClears) TakeBatch()
    {
        lock (_gate)
        {
            Dictionary<string, PendingChange>? batch = null;
            if (_pending.Count > 0)
            {
                batch = new Dictionary<string, PendingChange>(_pending, StringComparer.Ordinal);
                _pending.Clear();
            }

            Dictionary<string, PendingAdditionalChange>? additional = null;
            if (_pendingAdditional.Count > 0)
            {
                additional = new Dictionary<string, PendingAdditionalChange>(_pendingAdditional, StringComparer.Ordinal);
                _pendingAdditional.Clear();
            }

            PendingPolicySnapshot? policies = _pendingPolicies;
            _pendingPolicies = null;

            List<string>? gatewayClears = null;
            if (_pendingGatewayClears.Count > 0)
            {
                gatewayClears = [.. _pendingGatewayClears];
                _pendingGatewayClears.Clear();
            }

            return (batch, additional, policies, gatewayClears);
        }
    }

    private Task WriteAsync(
        Dictionary<string, PendingChange>? batch,
        Dictionary<string, PendingAdditionalChange>? additional,
        PendingPolicySnapshot? policies,
        List<string>? gatewayClears)
    {
        Task previous;
        Task write;
        lock (_gate)
        {
            previous = _flush;
            write = WriteAfterAsync(previous, batch, additional, policies, gatewayClears);
            _flush = write;
        }

        return write;
    }

    private async Task WriteAfterAsync(
        Task previous,
        Dictionary<string, PendingChange>? batch,
        Dictionary<string, PendingAdditionalChange>? additional,
        PendingPolicySnapshot? policies,
        List<string>? gatewayClears)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The previous write already logged its own failure.
        }

        int changeCount = (batch?.Count ?? 0) + (additional?.Count ?? 0) + (gatewayClears?.Count ?? 0) + (policies is null ? 0 : 1);
        bool trustChanged = false;
        try
        {
            await _configManager.MergeSettingAsync(settings =>
            {
                // The merge may run more than once: the verdict is the one of the last run.
                trustChanged = false;
                if (batch is not null)
                {
                    foreach (KeyValuePair<string, PendingChange> item in batch)
                    {
                        trustChanged |= ChangesTrust(settings, item.Key, item.Value);
                        Apply(settings, item.Key, item.Value);
                    }
                }

                if (additional is not null)
                {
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
                }

                if (gatewayClears is not null)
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
        List<KnownHostsPolicyRuleDto> RevokedKeys);
}
