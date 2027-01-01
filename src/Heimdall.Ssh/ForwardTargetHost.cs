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

namespace Heimdall.Ssh;

/// <summary>The host of a forwarded connection, in the form an SSH server resolves.</summary>
public static class ForwardTargetHost
{
    /// <summary>
    /// Removes the brackets around an IPv6 literal. The direct-tcpip request takes the bare
    /// address; any other text is returned as it is.
    /// </summary>
    public static string Unbracket(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.Length > 2
            && host[0] == '['
            && host[^1] == ']'
            && IPAddress.TryParse(host.AsSpan(1, host.Length - 2), out IPAddress? address)
            && address.AddressFamily == AddressFamily.InterNetworkV6
                ? host[1..^1]
                : host;
    }
}
