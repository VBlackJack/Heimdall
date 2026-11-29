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

using Heimdall.Core.Models;

namespace Heimdall.Core.Configuration;

/// <summary>
/// Evaluates whether a profile carries local-execution payload that must be explicitly trusted.
/// </summary>
public static class ProfileExecutionTrust
{
    /// <summary>
    /// Returns true when a LOCAL profile carries a custom local shell executable, arguments,
    /// working directory, or a request to run elevated, a WEB profile names a program to open
    /// its address with, or a CITRIX profile names an ICA file to open.
    /// </summary>
    /// <remarks>
    /// The working directory and the elevation mode were outside this payload, so an imported
    /// profile could set both without the confirmation prompt ever appearing. Elevation still
    /// raises a UAC prompt of its own, but a consent dialog that arrives unannounced is the
    /// thing this gate exists to prevent.
    ///
    /// A web profile set to open externally starts the program it names, with arguments it
    /// carries: the same payload as a local shell, and an imported one must be confirmed before
    /// it runs. Without a program the address goes to the default browser, which runs nothing
    /// the profile chose, and the arguments are not used.
    ///
    /// A Citrix profile with an ICA file path hands that file to the shell, which opens it with
    /// whatever program its type is associated with. The launcher refuses anything but an
    /// <c>.ica</c> file on a local path, and an imported one is still confirmed first: the file
    /// was chosen by whoever wrote the import.
    /// </remarks>
    public static bool CarriesLocalExecutionPayload(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (string.Equals(profile.ConnectionType, "WEB", StringComparison.OrdinalIgnoreCase))
        {
            return profile.WebOpenExternally
                && !string.IsNullOrWhiteSpace(profile.WebExternalProgram);
        }

        if (string.Equals(profile.ConnectionType, "CITRIX", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(profile.CitrixIcaFilePath);
        }

        return string.Equals(profile.ConnectionType, "LOCAL", StringComparison.OrdinalIgnoreCase)
            && (!string.IsNullOrWhiteSpace(profile.LocalShellExecutable)
                || !string.IsNullOrWhiteSpace(profile.LocalShellArguments)
                || !string.IsNullOrWhiteSpace(profile.LocalShellWorkingDirectory)
                || profile.EffectiveElevationMode != ElevationMode.None);
    }

    /// <summary>
    /// Returns true when a profile carries local-execution payload that has not been confirmed.
    /// </summary>
    public static bool RequiresExecutionConfirmation(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return CarriesLocalExecutionPayload(profile) && !profile.ExecutionConfirmed;
    }

    /// <summary>
    /// Returns true when a profile carries at least one enabled post-connect command.
    /// </summary>
    public static bool CarriesPostConnectPayload(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (string.Equals(profile.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            && (!string.IsNullOrWhiteSpace(profile.SshStartupCommand)
                || profile.SshEnvironmentVariables is { Count: > 0 }))
        {
            return true;
        }

        if (profile.PostConnectSteps is null)
        {
            return false;
        }

        foreach (PostConnectStep? step in profile.PostConnectSteps)
        {
            if (step is not null
                && step.Enabled
                && (!string.IsNullOrWhiteSpace(step.Input)
                    || !string.IsNullOrWhiteSpace(step.CommandLibraryId)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Counts all post-connect payloads (startup command, SetEnv variables, and enabled steps).
    /// </summary>
    public static int CountPostConnectPayloads(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        int count = 0;
        if (string.Equals(profile.ConnectionType, "SSH", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(profile.SshStartupCommand))
            {
                count++;
            }

            if (profile.SshEnvironmentVariables is { Count: > 0 })
            {
                foreach (string? env in profile.SshEnvironmentVariables)
                {
                    if (!string.IsNullOrWhiteSpace(env))
                    {
                        count++;
                    }
                }
            }
        }

        if (profile.PostConnectSteps is not null)
        {
            foreach (PostConnectStep? step in profile.PostConnectSteps)
            {
                if (step is not null
                    && step.Enabled
                    && (!string.IsNullOrWhiteSpace(step.Input)
                        || !string.IsNullOrWhiteSpace(step.CommandLibraryId)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Returns true when a profile carries post-connect payload that has not been confirmed.
    /// </summary>
    public static bool RequiresPostConnectConfirmation(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return CarriesPostConnectPayload(profile) && !profile.ExecutionConfirmed;
    }

    /// <summary>
    /// Returns true when a profile asks the server to open a listener that reaches back into this
    /// machine (a remote forward, <c>ssh -R</c>), whatever the protocol.
    /// </summary>
    /// <remarks>
    /// A remote forward lets the far end connect to a port on this computer, so a profile that
    /// came from a file must not open one before the user has allowed it. The bind port is the
    /// switch: the local target port is only read when the bind port is set.
    /// </remarks>
    public static bool CarriesRemoteForwardPayload(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return profile.RemoteBindPort is >= MinPort and <= MaxPort;
    }

    /// <summary>
    /// Returns true when a profile carries a remote forward that has not been confirmed. A shared
    /// profile is always asked, because its trust is never recorded on the profile itself.
    /// </summary>
    public static bool RequiresRemoteForwardConfirmation(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return CarriesRemoteForwardPayload(profile)
            && (!profile.ExecutionConfirmed || SharedSessionIds.IsSharedProfile(profile));
    }

    /// <summary>
    /// Returns the profile to hand to a code path that opens the forward itself and cannot ask:
    /// the profile as it is when its forward is confirmed or absent, otherwise a copy with the
    /// forward cleared. The profile that was passed is never changed.
    /// </summary>
    public static ServerProfileDto WithoutUnconfirmedRemoteForward(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (!RequiresRemoteForwardConfirmation(profile))
        {
            return profile;
        }

        ServerProfileDto copy = profile.CloneFaithfully();
        copy.RemoteBindPort = 0;
        copy.RemoteLocalPort = 0;
        return copy;
    }

    private const int MinPort = 1;

    private const int MaxPort = 65535;
}
