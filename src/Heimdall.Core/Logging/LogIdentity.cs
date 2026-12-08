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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Configuration;

namespace Heimdall.Core.Logging;

/// <summary>
/// The one way a log line names a connection: the short id of its profile and of its gateway,
/// never the profile's display name, the host or the gateway host.
/// </summary>
/// <remarks>
/// <para>A display name is free text that can name a customer or a project, and a log is the file
/// people paste into an issue or send to support. The profile id is enough to find the profile in
/// the local configuration, so the diagnostic keeps its value without the identity.</para>
/// <para>A GUID id is shortened to its first <see cref="ShortIdLength"/> hex digits. Any other id
/// (an imported one keeps the text its file carried) is replaced by the first hex digits of its
/// SHA-256, prefixed with <see cref="HashedIdPrefix"/>, because its text could itself be a name. A
/// quick-connect id (<see cref="AdHocProfileIds"/>) is built from the typed host, so it is written
/// as <see cref="QuickConnect"/> only.</para>
/// </remarks>
public static class LogIdentity
{
    /// <summary>How many characters of an id a log line keeps.</summary>
    public const int ShortIdLength = 8;

    /// <summary>What a log line says for a connection that has no saved profile.</summary>
    public const string QuickConnect = "quick connect";

    /// <summary>What a log line says when a connection uses no gateway.</summary>
    public const string NoGateway = "no gateway";

    /// <summary>Marks a short id that is a hash of a non-GUID id rather than its prefix.</summary>
    public const string HashedIdPrefix = "#";

    /// <summary>
    /// <c>profile=1a2b3c4d</c> for a saved profile, or <see cref="QuickConnect"/> when there is
    /// none or the id is a quick-connect id.
    /// </summary>
    public static string Profile(string? profileId) =>
        string.IsNullOrWhiteSpace(profileId) || AdHocProfileIds.IsAdHoc(profileId)
            ? QuickConnect
            : "profile=" + ShortId(profileId);

    /// <summary>
    /// <c>gateway=1a2b3c4d</c> for a gateway, or <see cref="NoGateway"/> when there is none.
    /// </summary>
    public static string Gateway(string? gatewayId) =>
        string.IsNullOrWhiteSpace(gatewayId)
            ? NoGateway
            : "gateway=" + ShortId(gatewayId);

    /// <summary>
    /// The short form of an id: the first hex digits of a GUID, or a hash prefix for anything else.
    /// </summary>
    public static string ShortId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        string trimmed = id.Trim();
        if (Guid.TryParse(trimmed, out Guid guid))
        {
            return guid.ToString("N", CultureInfo.InvariantCulture)[..ShortIdLength];
        }

        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed));
        return HashedIdPrefix + Convert.ToHexStringLower(digest)[..ShortIdLength];
    }
}
