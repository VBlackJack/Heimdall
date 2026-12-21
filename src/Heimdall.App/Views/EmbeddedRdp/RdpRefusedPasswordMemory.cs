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

namespace Heimdall.App.Views.EmbeddedRdp;

/// <summary>
/// Remembers, for the life of the process, the saved passwords a server has just refused, so the
/// next connection of that profile does not send the same one again. It outlives the view because
/// a reconnect builds a new one.
/// </summary>
/// <remarks>Only the protected form is kept: no clear text is held between connections.</remarks>
internal sealed class RdpRefusedPasswordMemory
{
    public static RdpRefusedPasswordMemory Shared { get; } = new();

    private readonly ConcurrentDictionary<string, string> _refused = new(StringComparer.Ordinal);

    public void Remember(string profileId, string? protectedPassword)
    {
        if (!string.IsNullOrEmpty(protectedPassword))
        {
            _refused[profileId] = protectedPassword;
        }
    }

    /// <summary>
    /// Whether the password the profile holds now is the refused one. The refusal is forgotten
    /// either way, so it is withheld once only.
    /// </summary>
    public bool TakeRefusal(string profileId, string? protectedPassword, Func<string?, string?> unprotect)
    {
        ArgumentNullException.ThrowIfNull(unprotect);

        if (!_refused.TryRemove(profileId, out string? refused) || string.IsNullOrEmpty(protectedPassword))
        {
            return false;
        }

        // Sealing is not deterministic, so two different strings can hold the same password.
        return string.Equals(refused, protectedPassword, StringComparison.Ordinal)
            || string.Equals(unprotect(refused), unprotect(protectedPassword), StringComparison.Ordinal);
    }
}
