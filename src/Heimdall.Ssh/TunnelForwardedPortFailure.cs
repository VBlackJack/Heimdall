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

namespace Heimdall.Ssh;

/// <summary>
/// Describes a failure raised by an SSH local-forwarded port - typically the
/// gateway being unable to reach the forward's remote target. Surfaced so the
/// connecting layer can explain a tunneled-session drop instead of reporting a
/// generic socket-closed error.
/// </summary>
/// <param name="LocalPort">Local loopback port the forward is bound to.</param>
/// <param name="RemoteHost">Target host the gateway forwards to.</param>
/// <param name="RemotePort">Target port the gateway forwards to.</param>
/// <param name="OccurredAtUtc">When the failure was observed.</param>
public sealed record TunnelForwardedPortFailure(
    int LocalPort,
    string RemoteHost,
    int RemotePort,
    DateTimeOffset OccurredAtUtc)
{
    /// <summary>
    /// True when the tunnel itself was lost, rather than the gateway failing to reach the target.
    /// </summary>
    public bool TunnelLost { get; init; }
}
