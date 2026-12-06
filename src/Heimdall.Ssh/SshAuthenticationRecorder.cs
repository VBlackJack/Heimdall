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

using Renci.SshNet;

namespace Heimdall.Ssh;

/// <summary>
/// What one connection's authentication methods have done so far: which of the profile's own
/// methods were invoked, and the sign-in methods the server last said it would still accept.
/// </summary>
/// <remarks>
/// The methods of one connection share one recorder, so the agent method can tell whether the
/// server would still take a public key at all (no confirmation prompt is shown for a key the
/// server will refuse to look at) and whether another method of the profile is still waiting
/// to run after a declined key. The last writer wins: the latest server answer is the one
/// that matters. A connection with no recorded list is never skipped.
/// </remarks>
internal sealed class SshAuthenticationRecorder
{
    private const string PublicKeyMethodName = "publickey";

    private readonly object _gate = new();
    private readonly List<AuthenticationMethod> _tracked = [];
    private readonly HashSet<AuthenticationMethod> _invoked = [];
    private string[]? _allowed;

    /// <summary>Starts following a method of the profile, other than the agent's.</summary>
    public void Track(AuthenticationMethod method)
    {
        ArgumentNullException.ThrowIfNull(method);

        lock (_gate)
        {
            _tracked.Add(method);
        }
    }

    /// <summary>Records that a tracked method is about to run.</summary>
    public void MarkInvoked(AuthenticationMethod method)
    {
        ArgumentNullException.ThrowIfNull(method);

        lock (_gate)
        {
            _invoked.Add(method);
        }
    }

    /// <summary>
    /// Records the methods the server said can continue. A missing or empty answer records
    /// nothing, so an earlier real answer is kept.
    /// </summary>
    public void RecordAllowed(string[]? allowed)
    {
        if (allowed is null || allowed.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _allowed = [.. allowed];
        }
    }

    /// <summary>
    /// Whether a public key may still be offered: false only when the server's latest answer
    /// does not list it.
    /// </summary>
    public bool PublicKeyAllowed
    {
        get
        {
            lock (_gate)
            {
                return _allowed is null || IsListed(_allowed, PublicKeyMethodName);
            }
        }
    }

    /// <summary>
    /// Whether a method of the profile has not run yet in this connection and the server's
    /// latest answer, when there is one, still lists it.
    /// </summary>
    public bool HasUntriedMethod
    {
        get
        {
            lock (_gate)
            {
                foreach (AuthenticationMethod method in _tracked)
                {
                    if (!_invoked.Contains(method)
                        && (_allowed is null || IsListed(_allowed, method.Name)))
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    private static bool IsListed(string[] allowed, string methodName) =>
        Array.Exists(allowed, name => string.Equals(name, methodName, StringComparison.Ordinal));
}
