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
using Heimdall.Core.Codecs;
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

    /// <summary>What a log line says for a tab that is a tool, not a connection.</summary>
    public const string ToolTab = "tool tab";

    /// <summary>What a log line says when it has no session key to name.</summary>
    public const string NoSession = "no session";

    /// <summary>What a log line says when it has no scope to name.</summary>
    public const string NoScope = "no scope";

    /// <summary>What a log line says when it has no identifier to name.</summary>
    public const string NoId = "no id";

    /// <summary>What a log line says when it has no shared-session source to name.</summary>
    public const string NoSource = "no source";

    /// <summary>What a log line says for a scheduled task that carries no id.</summary>
    public const string NoTask = "task without id";

    /// <summary>What a log line says for a macro that carries no id.</summary>
    public const string NoMacro = "macro without id";

    /// <summary>The prefix of the key a tool tab runs under.</summary>
    private const string ToolTabKeyPrefix = "tool-";

    /// <summary>The prefix of the key a companion SFTP pane runs under.</summary>
    private const string CompanionKeyPrefix = "sftp-";

    /// <summary>How many hex digits end a companion key (a GUID in N format).</summary>
    private const int CompanionTokenLength = 32;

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
    /// A session key. Only the shapes this application mints are decoded: <c>guid_8hex</c> is the
    /// profile as <see cref="Profile"/> writes it, then <c>session=</c> and the discriminator, so
    /// the lines of one tab can be matched with each other; a companion SFTP key
    /// (<c>sftp-{ssh key}-{32 hex}</c>) is the line of its SSH tab followed by <c>sftp=</c> and the
    /// first digits of its own token. Any other key is opaque: an imported profile keeps the id its
    /// file carried (<c>prod_20260131</c> looks like a minted key and is not one), so the whole key
    /// is written as <c>session=</c> and its short form, never decoded. A tool tab is
    /// <see cref="ToolTab"/>, never a profile or a quick connect; a blank key is
    /// <see cref="NoSession"/>. When the value is known to be an inventory id, use
    /// <see cref="Profile"/>.
    /// </summary>
    public static string Session(string? sessionKey)
    {
        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            return NoSession;
        }

        string key = sessionKey.Trim();
        if (key.StartsWith(ToolTabKeyPrefix, StringComparison.Ordinal))
        {
            return ToolTab;
        }

        if (TryCompanionKey(key, out string sshKey, out string token))
        {
            return Session(sshKey) + " sftp=" + token[..ShortIdLength];
        }

        bool minted = SessionIdCodec.TryGetInventoryId(key, out string inventoryId);
        if (minted && (AdHocProfileIds.IsAdHoc(inventoryId) || Guid.TryParse(inventoryId, out _)))
        {
            return Profile(inventoryId) + " session=" + key[(inventoryId.Length + 1)..];
        }

        return Guid.TryParse(key, out _) || AdHocProfileIds.IsAdHoc(key)
            ? Profile(key)
            : "session=" + ShortId(key);
    }

    /// <summary>
    /// <c>scope=1a2b3c4d</c> for an opaque scope identifier (a prompt scope is a random GUID, not a
    /// profile), or <see cref="NoScope"/> when there is none.
    /// </summary>
    public static string Scope(string? scopeId) =>
        string.IsNullOrWhiteSpace(scopeId)
            ? NoScope
            : "scope=" + ShortId(scopeId);

    /// <summary>
    /// <c>id=1a2b3c4d</c> for an identifier that is not known to be a profile, or
    /// <see cref="NoId"/> when there is none.
    /// </summary>
    public static string Identifier(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? NoId
            : "id=" + ShortId(id);

    private static bool TryCompanionKey(string key, out string sshKey, out string token)
    {
        sshKey = string.Empty;
        token = string.Empty;
        if (!key.StartsWith(CompanionKeyPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        int separator = key.LastIndexOf('-');
        if (separator <= CompanionKeyPrefix.Length || key.Length - separator - 1 != CompanionTokenLength)
        {
            return false;
        }

        string candidate = key[(separator + 1)..];
        if (!candidate.All(Uri.IsHexDigit))
        {
            return false;
        }

        token = candidate;
        sshKey = key[CompanionKeyPrefix.Length..separator];
        return true;
    }

    /// <summary>
    /// <c>task=1a2b3c4d</c> for a scheduled task, followed by the profile it targets when it
    /// names one. A task with no profile id is a task, not a quick connect, so nothing is said of
    /// a profile for it.
    /// </summary>
    public static string ScheduledTask(string? taskId, string? profileId = null)
    {
        string task = string.IsNullOrWhiteSpace(taskId) ? NoTask : "task=" + ShortId(taskId);
        return string.IsNullOrWhiteSpace(profileId) ? task : task + " " + Profile(profileId);
    }

    /// <summary>
    /// <c>macro=1a2b3c4d</c> for a macro. A macro's name and its file name are free text of the
    /// user, so a log line names it by the short form of its id only.
    /// </summary>
    public static string Macro(string? macroId) =>
        string.IsNullOrWhiteSpace(macroId)
            ? NoMacro
            : "macro=" + ShortId(macroId);

    /// <summary>
    /// <c>source=1a2b3c4d</c> for a shared-session source, or <see cref="NoSource"/> when there
    /// is none. One short form for every line of one source.
    /// </summary>
    public static string Source(string? sourceId) =>
        string.IsNullOrWhiteSpace(sourceId)
            ? NoSource
            : "source=" + ShortId(sourceId);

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
