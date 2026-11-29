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

using Heimdall.App.Services.Handlers;
using Heimdall.Core.Models;

namespace Heimdall.App.Services;

/// <summary>
/// Decides whether the "confirm agent signing" setting reaches a given SSH profile. Only the built-in
/// SSH.NET client asks before the agent signs; Plink, PuTTY (Pageant), native OpenSSH and any
/// forwarded agent request sign without the prompt. This never refuses a connection: it only
/// tells the caller that the confirmation does not apply, so a warning can be shown.
/// </summary>
internal static class AgentConfirmCoverage
{
    private const string SshConnectionType = "SSH";
    private const string ExternalMode = "External";
    private const string OpenSshMode = "OpenSsh";

    /// <summary>
    /// The transport a profile is expected to use, before any connection is attempted. SSH.NET has
    /// no agent-forwarding channel, so an embedded profile that forwards the agent goes through Plink.
    /// </summary>
    internal static SshResolvedPath PredictPath(string? sshMode, bool agentForwarding)
    {
        if (string.Equals(sshMode, ExternalMode, StringComparison.OrdinalIgnoreCase))
        {
            return SshResolvedPath.ExternalPutty;
        }

        if (string.Equals(sshMode, OpenSshMode, StringComparison.OrdinalIgnoreCase))
        {
            return SshResolvedPath.NativeOpenSsh;
        }

        return agentForwarding ? SshResolvedPath.PlinkPipe : SshResolvedPath.Direct;
    }

    /// <summary>
    /// The transport a connection actually used, read from the session it returned: an embedded
    /// profile that ends on a terminal session ran through Plink (forced for agent forwarding, or
    /// the retry after the built-in client was refused).
    /// </summary>
    internal static SshResolvedPath ConnectedPath(string? sshMode, ISessionResult? session)
    {
        if (string.Equals(sshMode, ExternalMode, StringComparison.OrdinalIgnoreCase))
        {
            return SshResolvedPath.ExternalPutty;
        }

        if (string.Equals(sshMode, OpenSshMode, StringComparison.OrdinalIgnoreCase))
        {
            return SshResolvedPath.NativeOpenSsh;
        }

        return session is TerminalSessionResult ? SshResolvedPath.PlinkPipe : SshResolvedPath.Direct;
    }

    /// <summary>
    /// True when the confirmation is on, the profile is an SSH one, and the agent signs without
    /// the prompt: a transport other than the built-in client, or agent forwarding.
    /// </summary>
    internal static bool IsUncovered(
        bool confirmOn,
        string? connectionType,
        SshResolvedPath path,
        bool agentForwarding)
    {
        return confirmOn
            && string.Equals(connectionType, SshConnectionType, StringComparison.OrdinalIgnoreCase)
            && (path != SshResolvedPath.Direct || agentForwarding);
    }
}
