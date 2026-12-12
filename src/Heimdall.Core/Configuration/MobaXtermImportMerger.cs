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
/// Outcome of merging imported profiles into the inventory.
/// </summary>
/// <param name="Added">The profiles appended because no profile had their identifier.</param>
/// <param name="Updated">How many existing profiles took the file's values.</param>
public sealed record MobaXtermImportMergeResult(IReadOnlyList<ServerProfileDto> Added, int Updated);

/// <summary>
/// Merges profiles read from a MobaXterm file into the inventory without wiping what the user set
/// on them since the last import.
/// </summary>
/// <remarks>
/// <para>MobaXterm identifiers are a hash of the file's folder and session name, so importing the
/// same file again finds the same profiles. Replacing them whole erased the saved passwords, the
/// key paths, the favourites, the sort order, the post-connect steps and the folder the user moved
/// them to.</para>
/// <para>The file owns the destination: name, host, ports, logins and route. The user owns
/// everything else, including connection modes and every field the importer never sets.</para>
/// <para>A saved password belongs to a host, a port, a login and a route (per-user credentials are
/// keyed on host, port and login), so it is cleared when any of them changed: it would otherwise be
/// sent to a destination it was never given for.</para>
/// <para>External credential lookup approval is also cleared when the destination or display name
/// changes, because external credential providers can look up secrets by host or name.</para>
/// <para>The user's post-connect steps are kept. When the file's command differs from them, the
/// profile loses its execution approval, so an edited file cannot have a new command run without
/// the connect-time prompt.</para>
/// </remarks>
public static class MobaXtermImportMerger
{
    private static readonly string SshConnectionType = ConnectionTypeCatalog.Canonicalize("SSH");
    private static readonly string TelnetConnectionType = ConnectionTypeCatalog.Canonicalize("TELNET");
    private static readonly string VncConnectionType = ConnectionTypeCatalog.Canonicalize("VNC");
    private static readonly string SftpConnectionType = ConnectionTypeCatalog.Canonicalize("SFTP");

    /// <summary>
    /// Merges <paramref name="incoming"/> into <paramref name="existing"/>, matching on the profile
    /// identifier (ignoring case, as the inventory does).
    /// </summary>
    /// <param name="existing">The inventory, updated in place.</param>
    /// <param name="incoming">The profiles read from the file, with their final identifiers.</param>
    public static MobaXtermImportMergeResult Merge(
        List<ServerProfileDto> existing,
        IReadOnlyList<ServerProfileDto> incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);

        List<ServerProfileDto> added = [];
        int updated = 0;

        foreach (ServerProfileDto candidate in incoming)
        {
            ServerProfileDto? target = existing.Find(profile =>
                string.Equals(profile.Id, candidate.Id, StringComparison.OrdinalIgnoreCase));

            if (target is null)
            {
                existing.Add(candidate);
                added.Add(candidate);
                continue;
            }

            MergeInto(target, candidate);
            updated++;
        }

        return new MobaXtermImportMergeResult(added, updated);
    }

    /// <summary>
    /// Copies the fields the file owns from <paramref name="incoming"/> onto <paramref name="target"/>
    /// and applies the credential and post-connect rules.
    /// </summary>
    /// <param name="target">The stored profile, updated in place.</param>
    /// <param name="incoming">The same session as read from the file.</param>
    public static void MergeInto(ServerProfileDto target, ServerProfileDto incoming)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(incoming);

        bool destinationChanged = DestinationDiffers(target, incoming);
        bool displayNameChanged = !string.Equals(target.DisplayName, incoming.DisplayName, StringComparison.Ordinal);
        bool commandChanged = incoming.PostConnectSteps.Count > 0
            && !SameCommands(target.PostConnectSteps, incoming.PostConnectSteps);

        target.DisplayName = incoming.DisplayName;
        target.RemoteServer = incoming.RemoteServer;
        target.RemotePort = incoming.RemotePort;
        target.ConnectionType = incoming.ConnectionType;
        target.UseDirectConnection = incoming.UseDirectConnection;
        target.SshGatewayId = incoming.SshGatewayId;
        target.RdpGateway = incoming.RdpGateway;
        target.SshUsername = incoming.SshUsername;
        target.RdpUsername = incoming.RdpUsername;
        target.TelnetPort = incoming.TelnetPort;
        target.VncPort = incoming.VncPort;

        // Through the setter only when the file carried the port: assigning it raises the
        // presence flag, which would otherwise make an inherited port look written on the profile.
        if (incoming.HasSshPortField)
        {
            target.SshPort = incoming.SshPort;
        }

        if (destinationChanged)
        {
            ClearSavedPasswords(target);
        }

        if (destinationChanged || displayNameChanged)
        {
            target.CredentialLookupConfirmed = false;
        }

        if (commandChanged)
        {
            target.ExecutionConfirmed = false;
        }
    }

    private static bool DestinationDiffers(ServerProfileDto stored, ServerProfileDto incoming) =>
        !string.Equals(stored.RemoteServer?.Trim(), incoming.RemoteServer?.Trim(), StringComparison.OrdinalIgnoreCase)
        || !string.Equals(stored.ConnectionType, incoming.ConnectionType, StringComparison.OrdinalIgnoreCase)
        || stored.RemotePort != incoming.RemotePort
        || ProtocolPortDiffers(stored, incoming)
        || !string.Equals(stored.SshUsername, incoming.SshUsername, StringComparison.Ordinal)
        || !string.Equals(stored.RdpUsername, incoming.RdpUsername, StringComparison.Ordinal)
        || stored.UseDirectConnection != incoming.UseDirectConnection
        || !string.Equals(stored.SshGatewayId, incoming.SshGatewayId, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(stored.RdpGateway, incoming.RdpGateway, StringComparison.OrdinalIgnoreCase);

    private static bool ProtocolPortDiffers(ServerProfileDto stored, ServerProfileDto incoming)
    {
        // SFTP reads SshPort too: the importer sets it for both, so both count.
        if (string.Equals(incoming.ConnectionType, SshConnectionType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(incoming.ConnectionType, SftpConnectionType, StringComparison.OrdinalIgnoreCase))
        {
            return incoming.HasSshPortField && stored.SshPort != incoming.SshPort;
        }

        if (string.Equals(incoming.ConnectionType, TelnetConnectionType, StringComparison.OrdinalIgnoreCase))
        {
            return stored.TelnetPort != incoming.TelnetPort;
        }

        if (string.Equals(incoming.ConnectionType, VncConnectionType, StringComparison.OrdinalIgnoreCase))
        {
            return stored.VncPort != incoming.VncPort;
        }

        return false;
    }

    private static void ClearSavedPasswords(ServerProfileDto profile)
    {
        profile.SshPasswordEncrypted = null;
        profile.RdpPasswordEncrypted = null;
        profile.TelnetPasswordEncrypted = null;
        profile.VncPassword = null;
    }

    private static bool SameCommands(IReadOnlyList<PostConnectStep>? stored, IReadOnlyList<PostConnectStep>? incoming)
    {
        IEnumerable<string> Inputs(IReadOnlyList<PostConnectStep>? steps) =>
            (steps ?? []).Select(step => step.Input ?? string.Empty);

        return Inputs(stored).SequenceEqual(Inputs(incoming), StringComparer.Ordinal);
    }
}
