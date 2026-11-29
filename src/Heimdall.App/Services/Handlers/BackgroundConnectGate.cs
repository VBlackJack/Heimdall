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
using Heimdall.Core.Configuration;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Marks a connection copy as one made by the application on its own (an automatic reconnect), so
/// the handlers it reaches answer sign-in, agent and host key questions with a refusal instead of
/// opening a dialog nobody asked for. Carried beside the profile rather than on it, so the profile
/// schema and the reconnect request keep their shape. Same pattern as
/// <see cref="SshStartupTrustGate"/>, except that a read does not consume the mark: several
/// handlers and the gateway tunnel read it during one attempt.
/// </summary>
internal static class BackgroundConnectGate
{
    private static readonly ConditionalWeakTable<ServerProfileDto, BackgroundPromptRecorder> Recorders = new();

    public static void Set(ServerProfileDto profile, BackgroundPromptRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(recorder);
        Recorders.AddOrUpdate(profile, recorder);
    }

    /// <summary>The recorder of a background connection, or null for one the user asked for.</summary>
    public static BackgroundPromptRecorder? Peek(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Recorders.TryGetValue(profile, out BackgroundPromptRecorder? recorder) ? recorder : null;
    }

    /// <summary>Forgets any mark, so a copy handed to a user-asked connection can never inherit one.</summary>
    public static void Clear(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Recorders.Remove(profile);
    }
}
