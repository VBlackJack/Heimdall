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

namespace Heimdall.Core.Configuration;

/// <summary>
/// Default connection settings for a server group/folder.
/// Servers in this group inherit these values when their own fields are null/empty.
/// Supports hierarchical resolution: "PROD/Linux" inherits from "PROD" if not overridden.
/// </summary>
public sealed class GroupDefaultsDto
{
    /// <summary>Default SSH gateway for servers in this group.</summary>
    public string? SshGatewayId { get; set; }

    /// <summary>Default SSH username for servers in this group.</summary>
    public string? SshUsername { get; set; }

    /// <summary>Default SSH key path for servers in this group.</summary>
    public string? SshKeyPath { get; set; }

    /// <summary>Default SSH port for servers in this group.</summary>
    public int? SshPort { get; set; }

    /// <summary>Default connection type (RDP, SSH, SFTP) for servers in this group.</summary>
    public string? ConnectionType { get; set; }

    /// <summary>Default environment tag (Production, Staging, Lab) for servers in this group.</summary>
    public string? Environment { get; set; }

    /// <summary>
    /// Colour of the folder's icon in the sessions tree, as a hex string from the badge palette.
    /// </summary>
    /// <remarks>
    /// A folder property rather than a server default: it is never resolved onto a server and
    /// never applied to a profile. Sub-folders inherit it until they set their own.
    /// </remarks>
    public string? Color { get; set; }

    /// <summary>
    /// The name the folder carries on the session tab strip instead of its own, so two folders
    /// that share a name can be told apart.
    /// </summary>
    /// <remarks>
    /// A folder property like <see cref="Color"/>: never resolved onto a server, never applied to
    /// a profile, and not inherited by sub-folders.
    /// </remarks>
    public string? TabGroupName { get; set; }

    /// <summary>
    /// Resolves inherited defaults for a server by walking up the group hierarchy.
    /// For group "PROD/Linux/Web", checks "PROD/Linux/Web" → "PROD/Linux" → "PROD".
    /// </summary>
    /// <param name="groupName">Full group path of the server.</param>
    /// <param name="allDefaults">All configured group defaults.</param>
    /// <returns>Merged defaults with the most specific values taking priority.</returns>
    public static GroupDefaultsDto Resolve(string? groupName, IReadOnlyDictionary<string, GroupDefaultsDto> allDefaults)
    {
        if (string.IsNullOrWhiteSpace(groupName) || allDefaults.Count == 0)
            return new GroupDefaultsDto();

        var result = new GroupDefaultsDto();
        var path = groupName;

        // Build the ancestor chain leaf-first: "PROD/Linux/Web" yields
        // [PROD/Linux/Web, PROD/Linux, PROD].
        var ancestors = new List<string>();
        while (!string.IsNullOrEmpty(path))
        {
            ancestors.Add(path);
            var lastSep = path.LastIndexOf('/');
            path = lastSep > 0 ? path[..lastSep] : null;
        }

        // Most-specific group wins: walk from the deepest group up to the root and
        // keep the first value found for each field (??=). The deepest group that
        // sets a field therefore wins over its ancestors, while a group that leaves a
        // field unset never blanks a value an ancestor provided.
        foreach (var ancestor in ancestors)
        {
            if (allDefaults.TryGetValue(ancestor, out var defaults))
            {
                result.SshGatewayId ??= defaults.SshGatewayId;
                result.SshUsername ??= defaults.SshUsername;
                result.SshKeyPath ??= defaults.SshKeyPath;
                result.SshPort ??= defaults.SshPort;
                result.ConnectionType ??= defaults.ConnectionType;
                result.Environment ??= defaults.Environment;
            }
        }

        return result;
    }

    /// <summary>
    /// Fills a profile's unset fields from the defaults its group inherits, if any apply.
    /// </summary>
    /// <remarks>
    /// Every connection passes through here before its handler runs, so the handlers, the tunnel
    /// service and the session views read the same effective profile whichever path opened it.
    /// </remarks>
    public static void ApplyInherited(ServerProfileDto server, IReadOnlyDictionary<string, GroupDefaultsDto> allDefaults)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(allDefaults);

        // A shared folder is named in a file other people edit; a local folder of the same name
        // would otherwise hand its gateway, login, key and port to every shared session under it.
        if (allDefaults.Count == 0 || string.IsNullOrWhiteSpace(server.Group) || SharedSessionIds.IsSharedProfile(server))
            return;

        Resolve(server.Group, allDefaults).ApplyTo(server);
    }

    /// <summary>
    /// Applies group defaults to a server DTO, filling in null/empty fields.
    /// The server's own values always take priority over inherited defaults.
    /// </summary>
    public void ApplyTo(ServerProfileDto server)
    {
        if (!SshGatewayRoute.IsAssigned(server.SshGatewayId))
            server.SshGatewayId = SshGatewayId;

        if (string.IsNullOrEmpty(server.SshUsername))
            server.SshUsername = SshUsername;

        if (string.IsNullOrEmpty(server.SshKeyPath))
            server.SshKeyPath = SshKeyPath;

        if (!server.HasSshPortField && SshPort.HasValue)
            server.ApplyInheritedSshPort(SshPort.Value);

        // ConnectionType is a non-nullable string defaulting to "RDP"; an explicitly
        // empty value is the "unset" sentinel. Inherit only when the server leaves it
        // empty, and never write a null/empty group default over it so the server's
        // own protocol stays authoritative.
        if (string.IsNullOrEmpty(server.ConnectionType) && !string.IsNullOrEmpty(ConnectionType))
            server.ConnectionType = ConnectionType;

        if (string.IsNullOrEmpty(server.Environment))
            server.Environment = Environment;
    }
}
