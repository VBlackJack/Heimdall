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

namespace Heimdall.Ssh.Agents;

/// <summary>
/// The agent signing confirmations the user declined during one authentication method's life,
/// and how far through the ordered attempts the connection has got.
/// </summary>
/// <remarks>
/// One instance belongs to one agent authentication method, which a connection builds anew
/// each time it is created: a new connection starts clean and the user is asked again. The
/// attempt sources consult the ledger before they offer their algorithm, so a declined key
/// is never offered, and never confirmed, a second time in the same connection.
/// </remarks>
internal sealed class SshAgentDeclineLedger
{
    private readonly object _gate = new();
    private readonly HashSet<string> _declinedFingerprints = new(StringComparer.Ordinal);
    private readonly SshAgentSigningObservation? _observation;
    private int _consumedThrough = -1;
    private SshAgentSigningDeclinedException? _lastDecline;
    private SshAgentRefusedException? _lastRefusal;

    /// <summary>Creates a ledger that also reports each decline to a parameter set's observation.</summary>
    /// <param name="observation">The observation that must outlive this connection attempt.</param>
    public SshAgentDeclineLedger(SshAgentSigningObservation? observation = null)
    {
        _observation = observation;
    }

    /// <summary>The highest attempt index that was declined, or -1 before any decline.</summary>
    public int ConsumedThrough
    {
        get
        {
            lock (_gate)
            {
                return _consumedThrough;
            }
        }
    }

    /// <summary>The most recent decline, or null when none was recorded.</summary>
    public SshAgentSigningDeclinedException? LastDecline
    {
        get
        {
            lock (_gate)
            {
                return _lastDecline;
            }
        }
    }

    /// <summary>The most recent refusal by the agent itself, or null when none was recorded.</summary>
    public SshAgentRefusedException? LastRefusal
    {
        get
        {
            lock (_gate)
            {
                return _lastRefusal;
            }
        }
    }

    /// <summary>
    /// Records a refusal by the agent itself: the attempts it spends are the same as a decline's,
    /// but it is not the user's decision, so the parameter set's observation is left alone.
    /// </summary>
    public void RecordRefusal(
        int attemptIndex,
        string fingerprint,
        SshAgentRefusedException refused)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(refused);

        lock (_gate)
        {
            _consumedThrough = Math.Max(_consumedThrough, attemptIndex);
            _declinedFingerprints.Add(fingerprint);
            _lastRefusal = refused;
        }
    }

    /// <summary>
    /// Records a decline: every attempt up to and including <paramref name="attemptIndex"/> is
    /// spent, and every other attempt of the same key too.
    /// </summary>
    public void RecordDecline(
        int attemptIndex,
        string fingerprint,
        SshAgentSigningDeclinedException declined)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(declined);

        lock (_gate)
        {
            _consumedThrough = Math.Max(_consumedThrough, attemptIndex);
            _declinedFingerprints.Add(fingerprint);
            _lastDecline = declined;
        }

        _observation?.RecordDeclined();
    }

    /// <summary>Whether an attempt must not be offered any more in this connection.</summary>
    public bool IsSpent(int attemptIndex, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);

        lock (_gate)
        {
            return attemptIndex <= _consumedThrough || _declinedFingerprints.Contains(fingerprint);
        }
    }
}
