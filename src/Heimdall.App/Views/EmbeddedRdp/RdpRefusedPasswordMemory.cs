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

using System.Collections.Concurrent;
using Heimdall.Core.Configuration;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.Views.EmbeddedRdp;

/// <summary>A saved password, in its protected form, and what it was sent to.</summary>
internal sealed record RdpSentPassword(
    string ProtectedPassword,
    string? Host,
    string? UserName,
    string? Domain,
    string? Gateway)
{
    public static RdpSentPassword? From(ServerProfileDto server)
    {
        ArgumentNullException.ThrowIfNull(server);

        return string.IsNullOrEmpty(server.RdpPasswordEncrypted)
            ? null
            : new RdpSentPassword(
                server.RdpPasswordEncrypted,
                server.RemoteServer,
                server.RdpUsername,
                server.RdpDomain,
                server.RdpGateway);
    }

    public bool HasSameTarget(RdpSentPassword other)
    {
        ArgumentNullException.ThrowIfNull(other);

        // Case does not tell two hosts or two accounts apart.
        return Same(Host, other.Host)
            && Same(UserName, other.UserName)
            && Same(Domain, other.Domain)
            && Same(Gateway, other.Gateway);
    }

    private static bool Same(string? left, string? right)
        => string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    // A record prints its members by default, and none of these may reach a log.
    public override string ToString() => nameof(RdpSentPassword);
}

/// <summary>
/// Remembers, for the life of the process, the saved passwords a server has just refused, so the
/// next connection of that profile does not send the same one again. It outlives the view because
/// a reconnect builds a new one.
/// </summary>
/// <remarks>Held in memory only, and never logged. No clear text is held between connections.</remarks>
internal sealed class RdpRefusedPasswordMemory
{
    public static RdpRefusedPasswordMemory Shared { get; } = new();

    private readonly ConcurrentDictionary<string, RdpSentPassword> _refused = new(StringComparer.Ordinal);

    public void Remember(string profileId, RdpSentPassword? sent)
    {
        if (sent is not null)
        {
            _refused[profileId] = sent;
        }
    }

    /// <summary>
    /// Whether the password the profile holds now is the refused one, for the same host, account
    /// and gateway: a refusal does not say which of them was wrong, so correcting any of them
    /// gives the password another chance. The refusal is forgotten either way, so it is withheld
    /// once only.
    /// </summary>
    public bool TakeRefusal(string profileId, RdpSentPassword? current, Func<string?, string?> unprotect)
    {
        ArgumentNullException.ThrowIfNull(unprotect);

        if (!_refused.TryRemove(profileId, out RdpSentPassword? refused)
            || current is null
            || !refused.HasSameTarget(current))
        {
            return false;
        }

        // Sealing is not deterministic, so two different strings can hold the same password.
        if (string.Equals(refused.ProtectedPassword, current.ProtectedPassword, StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            return string.Equals(
                unprotect(refused.ProtectedPassword),
                unprotect(current.ProtectedPassword),
                StringComparison.Ordinal);
        }
        catch (VaultLockedException)
        {
            // The two cannot be compared, and a connection must not fail over this memory.
            return false;
        }
    }
}
