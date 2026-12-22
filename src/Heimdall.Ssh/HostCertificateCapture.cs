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

using System.Runtime.CompilerServices;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace Heimdall.Ssh;

/// <summary>
/// Keeps the raw host certificate of a handshake. SSH.NET reports the certified plain key and a
/// parsed certificate, neither of which can be verified against its authority: the signed bytes
/// only pass through the host key algorithm factories of the connection.
/// </summary>
internal static class HostCertificateCapture
{
    private static readonly ConditionalWeakTable<Certificate, byte[]> Blobs = new();
    private static readonly ConditionalWeakTable<ConnectionInfo, object> Instrumented = new();

    /// <summary>Instruments the certificate algorithms of a connection, before it connects.</summary>
    public static void Attach(ConnectionInfo connectionInfo)
    {
        ArgumentNullException.ThrowIfNull(connectionInfo);
        lock (Instrumented)
        {
            if (Instrumented.TryGetValue(connectionInfo, out _))
            {
                return;
            }

            foreach (string name in connectionInfo.HostKeyAlgorithms.Keys.ToList())
            {
                Func<byte[], KeyHostAlgorithm> create = connectionInfo.HostKeyAlgorithms[name];
                connectionInfo.HostKeyAlgorithms[name] = data =>
                {
                    KeyHostAlgorithm algorithm = create(data);
                    if (algorithm is CertificateHostAlgorithm certified)
                    {
                        Blobs.AddOrUpdate(certified.Certificate, data.ToArray());
                    }

                    return algorithm;
                };
            }

            Instrumented.Add(connectionInfo, connectionInfo);
        }
    }

    /// <summary>
    /// The raw certificate behind a received host key: null when the server presented a plain key,
    /// empty when it presented a certificate that was not captured, which no rule can accept.
    /// </summary>
    public static byte[]? BlobOf(HostKeyEventArgs received)
    {
        ArgumentNullException.ThrowIfNull(received);
        if (received.Certificate is null)
        {
            return null;
        }

        return Blobs.TryGetValue(received.Certificate, out byte[]? blob) ? blob : [];
    }
}
