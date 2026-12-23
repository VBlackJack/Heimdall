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

using System.IO;
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>What kind of saved entry still authenticates with the key being replaced.</summary>
internal enum SshKeyOtherUserKind
{
    Profile,
    Gateway
}

/// <summary>One saved profile or gateway that authenticates to the same account with the old key.</summary>
/// <param name="Kind">Profile or gateway.</param>
/// <param name="Id">The identifier the save step addresses.</param>
/// <param name="DisplayName">The name the user knows it by.</param>
/// <param name="Endpoint">The <c>user@host:port</c> it connects to; never a key path.</param>
/// <param name="IsShared">Read-only entry from a shared source, which this application cannot save.</param>
internal sealed record SshKeyOtherUser(
    SshKeyOtherUserKind Kind,
    string Id,
    string DisplayName,
    string Endpoint,
    bool IsShared);

/// <summary>The other users of the old key found on the rotated server.</summary>
/// <param name="Items">The saved entries that use the old key.</param>
/// <param name="TargetUnidentified">
/// The rotated profile names no host or no account, so nobody can tell who else uses the old key.
/// </param>
internal sealed record SshKeyOtherUsers(IReadOnlyList<SshKeyOtherUser> Items, bool TargetUnidentified = false)
{
    /// <summary>Nobody else uses the old key.</summary>
    public static SshKeyOtherUsers None { get; } = new([]);

    /// <summary>The target has no host or account: the check cannot run, so the old key must stay.</summary>
    public static SshKeyOtherUsers Unidentified { get; } = new([], TargetUnidentified: true);

    public bool Any => Items.Count > 0;

    /// <summary>
    /// Whether every user can be moved to the new key. A shared entry cannot be saved, so removing
    /// the old key would lock it out: the only safe answer then is to keep the old key.
    /// </summary>
    public bool CanUpdate => Items.Count > 0 && Items.All(item => !item.IsShared);

    public IReadOnlyList<string> ProfileIds => IdsOf(SshKeyOtherUserKind.Profile);

    public IReadOnlyList<string> GatewayIds => IdsOf(SshKeyOtherUserKind.Gateway);

    private IReadOnlyList<string> IdsOf(SshKeyOtherUserKind kind) =>
        [.. Items.Where(item => item.Kind == kind && !item.IsShared).Select(item => item.Id)];
}

/// <summary>
/// Finds the saved profiles and gateways that a removal of the old key from the rotated server's
/// authorized_keys would lock out.
/// </summary>
/// <remarks>
/// An entry is affected only when it reaches the same server and account (logical host, effective
/// port, user name) AND authenticates with the old key. Values are compared as the connection
/// would see them: a profile inherits its group defaults first.
/// </remarks>
internal static class SshKeyRotationOtherUsersMatcher
{
    private const int MaxPublicKeyFileBytes = 64 * 1024;

    /// <summary>Whether the key of <paramref name="effective"/> is not one the profile names itself.</summary>
    public static bool IsKeyInherited(string? ownKeyPath, ServerProfileDto effective) =>
        string.IsNullOrWhiteSpace(ownKeyPath) && !string.IsNullOrWhiteSpace(effective.SshKeyPath);

    /// <summary>Every local and shared profile and gateway that uses the old key on the target's server.</summary>
    public static SshKeyOtherUsers Find(
        ServerProfileDto target,
        string? oldKeyPath,
        string? oldPublicKeyLine,
        IEnumerable<ServerProfileDto> localProfiles,
        IEnumerable<ServerProfileDto> sharedProfiles,
        IEnumerable<SshGatewayDto> localGateways,
        IEnumerable<SshGatewayDto> sharedGateways,
        IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(groupDefaults);

        ServerProfileDto effectiveTarget = Effective(target, groupDefaults);
        if (NormalizeHost(effectiveTarget.RemoteServer) is null || NormalizeUser(effectiveTarget.SshUsername) is null)
        {
            return SshKeyOtherUsers.Unidentified;
        }

        var items = new List<SshKeyOtherUser>();
        items.AddRange(FindProfiles(target, oldKeyPath, oldPublicKeyLine, localProfiles, groupDefaults, isShared: false));
        items.AddRange(FindProfiles(target, oldKeyPath, oldPublicKeyLine, sharedProfiles, groupDefaults, isShared: true));
        items.AddRange(FindGateways(target, oldKeyPath, oldPublicKeyLine, localGateways, groupDefaults, isShared: false));
        items.AddRange(FindGateways(target, oldKeyPath, oldPublicKeyLine, sharedGateways, groupDefaults, isShared: true));
        return items.Count == 0 ? SshKeyOtherUsers.None : new SshKeyOtherUsers(items);
    }

    /// <summary>The profiles of <paramref name="candidates"/> that use the old key on the target's server.</summary>
    public static IReadOnlyList<SshKeyOtherUser> FindProfiles(
        ServerProfileDto target,
        string? oldKeyPath,
        string? oldPublicKeyLine,
        IEnumerable<ServerProfileDto> candidates,
        IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults,
        bool isShared)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(groupDefaults);

        ServerProfileDto effectiveTarget = Effective(target, groupDefaults);
        string? targetHost = NormalizeHost(effectiveTarget.RemoteServer);
        int targetPort = EffectivePort(effectiveTarget.SshPort);
        string? targetUser = NormalizeUser(effectiveTarget.SshUsername);
        if (targetHost is null || targetUser is null)
        {
            return [];
        }

        OldKeyIdentity oldKey = OldKeyIdentity.From(oldKeyPath, oldPublicKeyLine);
        var found = new List<SshKeyOtherUser>();
        foreach (ServerProfileDto candidate in candidates)
        {
            if (string.Equals(candidate.Id, target.Id, StringComparison.Ordinal))
            {
                continue;
            }

            ServerProfileDto effective = Effective(candidate, groupDefaults);
            int port = EffectivePort(effective.SshPort);
            string? host = NormalizeHost(effective.RemoteServer);
            string? user = NormalizeUser(effective.SshUsername);
            if (host is null
                || user is null
                || !string.Equals(host, targetHost, StringComparison.OrdinalIgnoreCase)
                || port != targetPort
                || !string.Equals(user, targetUser, StringComparison.Ordinal))
            {
                continue;
            }

            if (oldKey.IsUsedBy(effective.SshKeyPath, effective.SshAgentKeyFingerprint))
            {
                found.Add(new SshKeyOtherUser(
                    SshKeyOtherUserKind.Profile,
                    candidate.Id,
                    candidate.DisplayName,
                    $"{user}@{host}:{port}",
                    isShared));
            }
        }

        return found;
    }

    /// <summary>The gateways of <paramref name="candidates"/> that are the target's server and use the old key.</summary>
    public static IReadOnlyList<SshKeyOtherUser> FindGateways(
        ServerProfileDto target,
        string? oldKeyPath,
        string? oldPublicKeyLine,
        IEnumerable<SshGatewayDto> candidates,
        IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults,
        bool isShared)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(groupDefaults);

        ServerProfileDto effectiveTarget = Effective(target, groupDefaults);
        string? targetHost = NormalizeHost(effectiveTarget.RemoteServer);
        int targetPort = EffectivePort(effectiveTarget.SshPort);
        string? targetUser = NormalizeUser(effectiveTarget.SshUsername);
        if (targetHost is null || targetUser is null)
        {
            return [];
        }

        OldKeyIdentity oldKey = OldKeyIdentity.From(oldKeyPath, oldPublicKeyLine);
        var found = new List<SshKeyOtherUser>();
        foreach (SshGatewayDto gateway in candidates)
        {
            string? host = NormalizeHost(gateway.Host);
            string? user = NormalizeUser(gateway.User);
            int port = EffectivePort(gateway.Port);
            if (host is null
                || user is null
                || !string.Equals(host, targetHost, StringComparison.OrdinalIgnoreCase)
                || port != targetPort
                || !string.Equals(user, targetUser, StringComparison.Ordinal))
            {
                continue;
            }

            if (oldKey.IsUsedBy(gateway.KeyPath, gateway.SshAgentKeyFingerprint))
            {
                found.Add(new SshKeyOtherUser(
                    SshKeyOtherUserKind.Gateway,
                    gateway.Id,
                    gateway.Name,
                    $"{user}@{host}:{port}",
                    isShared));
            }
        }

        return found;
    }

    /// <summary>Reads the OpenSSH public key line next to <paramref name="privateKeyPath"/>, validated; null when absent or unusable.</summary>
    public static string? TryReadPublicKeyLine(string? privateKeyPath)
    {
        if (string.IsNullOrWhiteSpace(privateKeyPath))
        {
            return null;
        }

        string pubPath = privateKeyPath.EndsWith(".pub", StringComparison.OrdinalIgnoreCase)
            ? privateKeyPath
            : privateKeyPath + ".pub";
        try
        {
            if (!File.Exists(pubPath))
            {
                return null;
            }

            var info = new FileInfo(pubPath);
            if (info.Length > MaxPublicKeyFileBytes)
            {
                return null;
            }

            string line = File.ReadAllText(pubPath, Encoding.UTF8).Trim();
            return SshPublicKeyDeployer.TryValidatePublicKeyLine(line, out string normalized)
                ? normalized
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static void ApplyNewKey(ServerProfileDto profile, string newKeyPath, string? encryptedPassphrase)
    {
        profile.SshKeyPath = newKeyPath;
        profile.SshKeyPassphraseEncrypted = encryptedPassphrase;
        profile.SshCertificatePath = null;
        profile.SshAgentKeyFingerprint = null;
    }

    internal static void ApplyNewKey(SshGatewayDto gateway, string newKeyPath, string? encryptedPassphrase)
    {
        gateway.KeyPath = newKeyPath;
        gateway.SshKeyPassphraseEncrypted = encryptedPassphrase;
        gateway.SshCertificatePath = null;
        gateway.SshAgentKeyFingerprint = null;
    }

    /// <summary>
    /// The profile as a connection would see it, with what it inherits from its folder. The copy is for reading
    /// only: saving it would turn inherited values into the profile's own.
    /// </summary>
    internal static ServerProfileDto Effective(
        ServerProfileDto profile,
        IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults)
    {
        ServerProfileDto copy = profile.CloneFaithfully();
        GroupDefaultsDto.ApplyInherited(copy, groupDefaults);
        return copy;
    }

    private static int EffectivePort(int port) => port > 0 ? port : DefaultPorts.Ssh;

    private static string? NormalizeHost(string? host)
    {
        string trimmed = (host ?? string.Empty).Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? NormalizeUser(string? user)
    {
        string trimmed = (user ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? FullPathOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? IdentityOf(string? publicKeyLine)
    {
        if (string.IsNullOrWhiteSpace(publicKeyLine)
            || !SshPublicKeyDeployer.TryValidatePublicKeyLine(publicKeyLine, out string normalized))
        {
            return null;
        }

        string[] parts = normalized.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0]} {parts[1]}" : null;
    }

    /// <summary>The old key as the three things a saved entry can name it by.</summary>
    private sealed record OldKeyIdentity(string? FullPath, string? Identity, string? Fingerprint)
    {
        public static OldKeyIdentity From(string? oldKeyPath, string? oldPublicKeyLine)
        {
            string? identity = IdentityOf(oldPublicKeyLine);
            string? fingerprint = null;
            if (identity is not null)
            {
                try
                {
                    fingerprint = SshAgentKeyFingerprints.Compute(
                        Convert.FromBase64String(identity.Split(' ')[1]));
                }
                catch (FormatException)
                {
                    fingerprint = null;
                }
            }

            return new OldKeyIdentity(FullPathOrNull(oldKeyPath), identity, fingerprint);
        }

        public bool IsUsedBy(string? keyPath, string? pinnedFingerprint)
        {
            if (Fingerprint is not null
                && !string.IsNullOrWhiteSpace(pinnedFingerprint)
                && string.Equals(pinnedFingerprint.Trim(), Fingerprint, StringComparison.Ordinal))
            {
                return true;
            }

            string? candidatePath = FullPathOrNull(keyPath);
            if (candidatePath is null)
            {
                return false;
            }

            if (FullPath is not null
                && string.Equals(candidatePath, FullPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (Identity is null)
            {
                return false;
            }

            string? candidateIdentity = IdentityOf(TryReadPublicKeyLine(candidatePath));
            return candidateIdentity is not null
                && string.Equals(candidateIdentity, Identity, StringComparison.Ordinal);
        }
    }
}

/// <summary>
/// The writes of a rotation, as pure functions over the stored data: they run inside the
/// configuration lock, so they look for the old key's users again and move only those the user
/// confirmed. A user that appeared since the question is flagged, never moved.
/// </summary>
internal static class SshKeyRotationSaves
{
    /// <summary>Points the target and the confirmed other profiles to the new key.</summary>
    public static ProfileSaveResult MoveConfirmedProfiles(
        IList<ServerProfileDto> inventory,
        string targetId,
        string? oldKeyPath,
        string? oldPublicKeyLine,
        IReadOnlySet<string> confirmed,
        bool removalPlanned,
        IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults,
        string newKeyPath,
        string? encryptedPassphrase)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentNullException.ThrowIfNull(groupDefaults);

        ServerProfileDto? profile = inventory.FirstOrDefault(s =>
            string.Equals(s.Id, targetId, StringComparison.Ordinal));
        if (profile is null)
        {
            return new ProfileSaveResult(false, 0, false);
        }

        IReadOnlyList<SshKeyOtherUser> stillUsing = confirmed.Count > 0 || removalPlanned
            ? SshKeyRotationOtherUsersMatcher.FindProfiles(
                profile,
                oldKeyPath,
                oldPublicKeyLine,
                inventory,
                groupDefaults,
                isShared: false)
            : [];

        SshKeyRotationOtherUsersMatcher.ApplyNewKey(profile, newKeyPath, encryptedPassphrase);
        var movedIds = new List<string>();
        bool unconfirmed = false;
        foreach (SshKeyOtherUser user in stillUsing)
        {
            if (!confirmed.Contains(user.Id))
            {
                unconfirmed = true;
                continue;
            }

            ServerProfileDto? other = inventory.FirstOrDefault(s =>
                string.Equals(s.Id, user.Id, StringComparison.Ordinal));
            if (other is not null)
            {
                SshKeyRotationOtherUsersMatcher.ApplyNewKey(other, newKeyPath, encryptedPassphrase);
                movedIds.Add(other.Id);
            }
        }

        return new ProfileSaveResult(true, movedIds.Count, unconfirmed, movedIds);
    }

    /// <summary>Points the confirmed gateways to the new key.</summary>
    public static GatewaySaveResult MoveConfirmedGateways(
        AppSettings settings,
        ServerProfileDto target,
        string? oldKeyPath,
        string? oldPublicKeyLine,
        IReadOnlySet<string> confirmed,
        string newKeyPath,
        string? encryptedPassphrase)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(confirmed);

        IReadOnlyList<SshKeyOtherUser> stillUsing = SshKeyRotationOtherUsersMatcher.FindGateways(
            target,
            oldKeyPath,
            oldPublicKeyLine,
            settings.SshGateways,
            settings.GroupDefaults,
            isShared: false);
        int moved = 0;
        bool unconfirmed = false;
        foreach (SshKeyOtherUser user in stillUsing)
        {
            if (!confirmed.Contains(user.Id))
            {
                unconfirmed = true;
                continue;
            }

            SshGatewayDto? gateway = settings.SshGateways.FirstOrDefault(g =>
                string.Equals(g.Id, user.Id, StringComparison.Ordinal));
            if (gateway is not null)
            {
                SshKeyRotationOtherUsersMatcher.ApplyNewKey(gateway, newKeyPath, encryptedPassphrase);
                moved++;
            }
        }

        return new GatewaySaveResult(true, moved, unconfirmed);
    }
}
