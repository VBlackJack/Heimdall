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

using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Services.Import;

/// <summary>
/// Puts the saved secrets of a replaced profile back on the profile that replaces it, for a file
/// that carries none (a JSON export strips them).
/// </summary>
/// <remarks>
/// <para>A secret was given for a destination and is not carried to another one. Each secret is
/// bound to what decides where it goes: a password to the protocol, the host, its own port, login
/// and transport, the RD Gateway and the SSH gateway route; the key passphrase to the key file;
/// the proxy password to the proxy; the Citrix launch command to the StoreFront and the
/// application.</para>
/// <para>Both profiles are compared as a connection would see them, folder defaults applied, so
/// the call comes after the gateway identifiers of the file have been reconciled.</para>
/// </remarks>
internal static class ReplacedProfileSecrets
{
    /// <summary>Carries the secrets of <paramref name="replaced"/> onto <paramref name="replacement"/>.</summary>
    /// <param name="replaced">The saved profile.</param>
    /// <param name="replacement">The profile that takes its place.</param>
    /// <param name="settings">The settings as they were before the import: folder defaults and
    /// the gateways this computer already had.</param>
    /// <returns>What was left behind because its destination changed.</returns>
    public static ReplacedSecretsOutcome CarryOver(
        ServerProfileDto replaced,
        ServerProfileDto replacement,
        AppSettings settings)
    {
        Dictionary<string, GroupDefaultsDto> groupDefaults = settings.GroupDefaults;
        ServerProfileDto before = Effective(replaced, groupDefaults);
        ServerProfileDto after = Effective(replacement, groupDefaults);

        // An identifier that named no gateway here led nowhere: the file that defines it has
        // just chosen the host, even though both profiles spell the same identifier.
        string? gatewayBefore = SshGatewayRoute.GatewayIdFor(before, groupDefaults);
        bool gatewayResolved = gatewayBefore is null
            || settings.SshGateways.Any(gateway =>
                string.Equals(gateway.Id, gatewayBefore, StringComparison.OrdinalIgnoreCase));

        bool sameRoute =
            string.Equals(before.ConnectionType, after.ConnectionType, StringComparison.OrdinalIgnoreCase)
            && RdpImportService.SameHost(before.RemoteServer, after.RemoteServer)
            && gatewayResolved
            && string.Equals(
                gatewayBefore,
                SshGatewayRoute.GatewayIdFor(after, groupDefaults),
                StringComparison.OrdinalIgnoreCase);
        bool sameKey = string.Equals(
            before.SshKeyPath ?? string.Empty,
            after.SshKeyPath ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
        bool sameSsh = sameRoute
            && SamePort(before.SshPort, after.SshPort, DefaultPorts.Ssh)
            && SameUnixAccount(before.SshUsername, after.SshUsername);

        int cleared = 0;

        replacement.RdpPasswordEncrypted = Carry(
            replaced.RdpPasswordEncrypted,
            replacement.RdpPasswordEncrypted,
            sameRoute
                && SamePort(before.RemotePort, after.RemotePort, DefaultPorts.Rdp)
                && RdpImportService.SameHost(before.RdpGateway, after.RdpGateway)
                && RdpImportService.SameAccount(before, after),
            ref cleared);

        string? sshPasswordFromFile = replacement.SshPasswordEncrypted;

        // A legacy profile with a key file stores the passphrase in the password field.
        replacement.SshPasswordEncrypted = Carry(
            replaced.SshPasswordEncrypted,
            replacement.SshPasswordEncrypted,
            sameSsh && (sameKey || !before.UsesLegacySshCredentialMapping),
            ref cleared);

        // A declared field, empty included, is what keeps a restored password from being read as a
        // legacy passphrase, and a null one is not written to disk: empty, never null, whenever
        // the replaced profile declared it. Not when the file brought that password itself in the
        // legacy form: there it is the passphrase of the key, and declaring the field would offer
        // it to the server as a login password.
        bool fileCarriesLegacyPassphrase = !string.IsNullOrEmpty(sshPasswordFromFile)
            && after.UsesLegacySshCredentialMapping;
        if (replaced.HasSshKeyPassphraseEncryptedField && !fileCarriesLegacyPassphrase)
        {
            replacement.SshKeyPassphraseEncrypted = Carry(
                replaced.SshKeyPassphraseEncrypted,
                replacement.SshKeyPassphraseEncrypted,
                sameKey,
                ref cleared) ?? string.Empty;
        }

        // The same holds for a login password kept from a profile that had no key file and
        // declared no field, once the replacement has a key, its own or its folder's.
        bool keptSshPassword = string.IsNullOrEmpty(sshPasswordFromFile)
            && !string.IsNullOrEmpty(replacement.SshPasswordEncrypted);
        if (keptSshPassword
            && !before.UsesLegacySshCredentialMapping
            && Effective(replacement, groupDefaults).UsesLegacySshCredentialMapping)
        {
            replacement.SshKeyPassphraseEncrypted = string.Empty;
        }

        replacement.SshProxyPasswordEncrypted = Carry(
            replaced.SshProxyPasswordEncrypted,
            replacement.SshProxyPasswordEncrypted,
            before.SshProxyType == after.SshProxyType
                && RdpImportService.SameHost(before.SshProxyHost, after.SshProxyHost)
                && before.SshProxyPort == after.SshProxyPort
                && SameUnixAccount(before.SshProxyUsername, after.SshProxyUsername),
            ref cleared);

        replacement.WinRmPasswordEncrypted = Carry(
            replaced.WinRmPasswordEncrypted,
            replacement.WinRmPasswordEncrypted,
            sameRoute
                && before.WinRmUseSsl == after.WinRmUseSsl
                && before.WinRmPort == after.WinRmPort
                && string.Equals(
                    before.WinRmUsername?.Trim() ?? string.Empty,
                    after.WinRmUsername?.Trim() ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase),
            ref cleared);

        replacement.FtpPasswordEncrypted = Carry(
            replaced.FtpPasswordEncrypted,
            replacement.FtpPasswordEncrypted,
            sameRoute
                && before.FtpUseSsl == after.FtpUseSsl
                && SamePort(before.FtpPort, after.FtpPort, DefaultPorts.Ftp)
                && SameUnixAccount(before.FtpUsername, after.FtpUsername),
            ref cleared);

        replacement.TelnetPasswordEncrypted = Carry(
            replaced.TelnetPasswordEncrypted,
            replacement.TelnetPasswordEncrypted,
            sameRoute
                && SamePort(before.TelnetPort, after.TelnetPort, DefaultPorts.Telnet)
                && SameUnixAccount(before.TelnetUsername, after.TelnetUsername),
            ref cleared);

        replacement.WebPasswordEncrypted = Carry(
            replaced.WebPasswordEncrypted,
            replacement.WebPasswordEncrypted,
            sameRoute
                && before.WebUseHttp == after.WebUseHttp
                && SamePort(before.WebPort, after.WebPort, DefaultPorts.HttpsStd)
                && SameUnixAccount(before.WebUsername, after.WebUsername),
            ref cleared);

        replacement.VncPassword = Carry(
            replaced.VncPassword,
            replacement.VncPassword,
            sameRoute && SamePort(before.VncPort, after.VncPort, DefaultPorts.Vnc),
            ref cleared);

        // Counted apart: it is no password, and no field of the session dialog can take it back.
        int citrixCommandsCleared = 0;
        replacement.CitrixLaunchCommandLine = Carry(
            replaced.CitrixLaunchCommandLine,
            replacement.CitrixLaunchCommandLine,
            sameRoute
                && string.Equals(before.CitrixStoreFrontUrl, after.CitrixStoreFrontUrl, StringComparison.OrdinalIgnoreCase)
                && string.Equals(before.CitrixAppName, after.CitrixAppName, StringComparison.Ordinal)
                && string.Equals(before.CitrixId, after.CitrixId, StringComparison.Ordinal),
            ref citrixCommandsCleared);

        // Not a secret, so never counted: the agent key chosen for this destination.
        if (sameSsh)
        {
            replacement.SshAgentKeyFingerprint ??= replaced.SshAgentKeyFingerprint;
        }

        return new ReplacedSecretsOutcome(cleared, citrixCommandsCleared);
    }

    private static ServerProfileDto Effective(
        ServerProfileDto profile,
        IReadOnlyDictionary<string, GroupDefaultsDto> groupDefaults)
    {
        ServerProfileDto effective = profile.CloneFaithfully();
        GroupDefaultsDto.ApplyInherited(effective, groupDefaults);
        return effective;
    }

    private static string? Carry(string? saved, string? fromFile, bool sameDestination, ref int cleared)
    {
        if (!string.IsNullOrEmpty(fromFile) || string.IsNullOrEmpty(saved))
        {
            return fromFile;
        }

        if (sameDestination)
        {
            return saved;
        }

        cleared++;
        return fromFile;
    }

    private static bool SamePort(int left, int right, int defaultPort) =>
        (left > 0 ? left : defaultPort) == (right > 0 ? right : defaultPort);

    // Account names are case-sensitive on the servers these protocols usually reach.
    private static bool SameUnixAccount(string? left, string? right) =>
        string.Equals(left?.Trim() ?? string.Empty, right?.Trim() ?? string.Empty, StringComparison.Ordinal);
}

/// <summary>What a Replace did not carry over because its destination changed.</summary>
/// <param name="PasswordsCleared">Saved passwords and passphrases.</param>
/// <param name="CitrixCommandsCleared">Saved Citrix launch commands.</param>
internal readonly record struct ReplacedSecretsOutcome(int PasswordsCleared, int CitrixCommandsCleared);
