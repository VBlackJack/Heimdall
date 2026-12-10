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

using System.Net;
using System.Net.Sockets;

namespace Heimdall.App.Services;

/// <summary>
/// Thrown when a host name cannot be resolved to an address, so a tool can report that instead of
/// treating the target as silent.
/// </summary>
public sealed class HostResolutionException : Exception
{
    public HostResolutionException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Resolves a host once, up front, so a tool probes one fixed address.
/// </summary>
public static class HostResolver
{
    /// <summary>
    /// Returns the address of <paramref name="host"/>: the literal itself, or the first address the
    /// resolver returns, an IPv4 one being preferred.
    /// </summary>
    /// <exception cref="HostResolutionException">The name does not resolve to any address.</exception>
    public static async Task<IPAddress> ResolveFirstAsync(string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        if (IPAddress.TryParse(host, out var literal))
        {
            return literal;
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            return SelectAddress(addresses);
        }
        catch (SocketException ex)
        {
            throw new HostResolutionException("The host name could not be resolved.", ex);
        }
    }

    /// <summary>
    /// Picks the address to probe: the first IPv4 address when there is one, since the probes are
    /// IPv4 first, and the first address otherwise.
    /// </summary>
    /// <exception cref="HostResolutionException">The list is empty.</exception>
    public static IPAddress SelectAddress(IReadOnlyList<IPAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);

        foreach (var address in addresses)
        {
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                return address;
            }
        }

        if (addresses.Count == 0)
        {
            throw new HostResolutionException("The host name resolved to no address.");
        }

        return addresses[0];
    }
}
