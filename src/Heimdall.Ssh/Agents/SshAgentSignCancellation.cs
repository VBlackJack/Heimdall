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
/// The token of the connection attempt that is running, for the signature SSH.NET asks for during it:
/// the library's signing callback takes no token. It follows the asynchronous flow of the connect.
/// </summary>
internal static class SshAgentSignCancellation
{
    private static readonly AsyncLocal<CancellationToken> Ambient = new();

    /// <summary>The running attempt's token; none outside a connect.</summary>
    internal static CancellationToken Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }
}
