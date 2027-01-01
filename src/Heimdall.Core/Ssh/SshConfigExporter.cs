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

using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.Core.Ssh;

/// <summary>
/// Input model for exporting a single OpenSSH <c>Host</c> configuration block.
/// </summary>
public sealed record SshConfigHostEntry(
    string Alias,
    string HostName,
    string? User = null,
    int Port = DefaultPorts.Ssh,
    string? IdentityFile = null,
    string? ProxyJump = null,
    bool ForwardAgent = false,
    bool Compression = false,
    bool ForwardX11 = false,
    int DynamicForwardPort = 0,
    int RemoteBindPort = 0,
    int RemoteLocalPort = 0,
    int ServerAliveInterval = 0,
    IReadOnlyList<string>? LocalForwards = null,
    string? CertificateFile = null,
    IReadOnlyList<string>? EnvironmentVariables = null,
    string? StartupCommand = null);

/// <summary>
/// The text of the warnings written above a host the file cannot describe faithfully; <c>{0}</c> is
/// the host alias and, for a variable, <c>{1}</c> is its name. The defaults serve a caller that has
/// no localizer.
/// </summary>
public sealed record SshConfigExportWarnings(
    string MissingGateway = "{0}: the SSH gateway this host goes through no longer exists; ssh would connect without it.",
    string OutboundProxy = "{0}: the outbound proxy of this host cannot be written here; ssh would connect without it.",
    string SkippedVariable = "{0}: {1}",
    string SkippedCommand = "{0}");

/// <summary>
/// Pure OpenSSH <c>~/.ssh/config</c> exporter for single hosts and full Heimdall inventories.
/// Never exports secrets (passwords or key passphrases).
/// </summary>
public static class SshConfigExporter
{
    private const string ConfigIndent = "    ";
    private const string LoopbackHost = "127.0.0.1";
    private const string SshConnectionType = "SSH";
    private const string WarningPrefix = "# WARNING: ";
    private const string UnnamedVariable = "?";

    // They separate jump hosts, users and ports in a ProxyJump, or ssh reads them as tokens.
    private const string AliasSeparators = "@,:/[];%";

    // As an alias it would turn the ProxyJump naming it into no jump at all.
    private const string ReservedAlias = "none";

    /// <summary>
    /// Exports a single OpenSSH <c>Host</c> block, omitting default values and neutralizing
    /// control characters to prevent directive injection.
    /// </summary>
    public static string ExportSingleHost(SshConfigHostEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var alias = SanitizeAlias(entry.Alias, entry.HostName);
        var hostName = SanitizeToken(entry.HostName);
        if (string.IsNullOrWhiteSpace(hostName))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append("Host ").AppendLine(alias);
        sb.Append(ConfigIndent).Append("HostName ").AppendLine(FormatDirectiveValue(hostName));

        var user = SanitizeToken(entry.User);
        if (!string.IsNullOrWhiteSpace(user))
        {
            sb.Append(ConfigIndent).Append("User ").AppendLine(FormatDirectiveValue(user));
        }

        if (entry.Port is > 0 and <= 65535 && entry.Port != DefaultPorts.Ssh)
        {
            sb.Append(ConfigIndent).Append("Port ").AppendLine(entry.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var identityFile = SanitizePathValue(entry.IdentityFile);
        if (!string.IsNullOrWhiteSpace(identityFile))
        {
            sb.Append(ConfigIndent).Append("IdentityFile ").AppendLine(FormatDirectiveValue(identityFile));
        }

        var certificateFile = SanitizePathValue(entry.CertificateFile);
        if (!string.IsNullOrWhiteSpace(certificateFile))
        {
            sb.Append(ConfigIndent).Append("CertificateFile ").AppendLine(FormatDirectiveValue(certificateFile));
        }

        var proxyJump = SanitizeToken(entry.ProxyJump);
        if (!string.IsNullOrWhiteSpace(proxyJump))
        {
            sb.Append(ConfigIndent).Append("ProxyJump ").AppendLine(proxyJump);
        }

        if (entry.ForwardAgent)
        {
            sb.Append(ConfigIndent).AppendLine("ForwardAgent yes");
        }

        if (entry.Compression)
        {
            sb.Append(ConfigIndent).AppendLine("Compression yes");
        }

        if (entry.ForwardX11)
        {
            sb.Append(ConfigIndent).AppendLine("ForwardX11 yes");
        }

        if (entry.DynamicForwardPort is >= 1 and <= 65535)
        {
            sb.Append(ConfigIndent)
                .Append("DynamicForward ")
                .Append(LoopbackHost)
                .Append(':')
                .AppendLine(entry.DynamicForwardPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (entry.RemoteBindPort is >= 1 and <= 65535)
        {
            var localTargetPort = entry.RemoteLocalPort is >= 1 and <= 65535
                ? entry.RemoteLocalPort
                : entry.RemoteBindPort;
            sb.Append(ConfigIndent)
                .Append("RemoteForward ")
                .Append(entry.RemoteBindPort.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(' ')
                .Append(LoopbackHost)
                .Append(':')
                .AppendLine(localTargetPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (entry.LocalForwards is { Count: > 0 })
        {
            foreach (var rawForward in entry.LocalForwards)
            {
                if (SshLocalForwardSpec.TryParse(rawForward, out var parsed) && parsed is not null)
                {
                    sb.Append(ConfigIndent)
                        .Append("LocalForward ")
                        .AppendLine(parsed.ToOpenSshDirectiveValue());
                }
            }
        }

        if (entry.ServerAliveInterval > 0)
        {
            sb.Append(ConfigIndent)
                .Append("ServerAliveInterval ")
                .AppendLine(entry.ServerAliveInterval.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (entry.EnvironmentVariables is { Count: > 0 })
        {
            foreach (var rawEnv in entry.EnvironmentVariables)
            {
                if (TryFormatEnvironmentPair(rawEnv, out string pair))
                {
                    sb.Append(ConfigIndent).Append("SetEnv ").AppendLine(pair);
                }
            }
        }

        if (SshStartupCommandPolicy.TryNormalizeStartupCommand(entry.StartupCommand, out string startupCmd)
            && CanSshRead(startupCmd))
        {
            // RemoteCommand expands % tokens, and OpenSSH refuses the whole host on an unknown one.
            sb.Append(ConfigIndent)
                .Append("RemoteCommand ")
                .AppendLine(startupCmd.Replace("%", "%%", StringComparison.Ordinal));

            // A command runs without a terminal unless one is asked for.
            sb.Append(ConfigIndent).AppendLine("RequestTTY yes");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Exports all SSH gateways and SSH server profiles from a Heimdall inventory as a single
    /// OpenSSH configuration document. Gateway parent chains and server gateway assignments
    /// are resolved to <c>ProxyJump</c> references, and each server is written as it connects: with
    /// what it inherits from <paramref name="groupDefaults"/>. The profiles are not modified.
    /// </summary>
    public static string ExportInventory(
        IEnumerable<ServerProfileDto> servers,
        IEnumerable<SshGatewayDto> gateways,
        int defaultServerAliveInterval = 60,
        IReadOnlyDictionary<string, GroupDefaultsDto>? groupDefaults = null,
        SshConfigExportWarnings? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(gateways);

        var gatewayList = gateways
            .Where(g => !string.IsNullOrWhiteSpace(g.Host))
            .ToList();
        warnings ??= new SshConfigExportWarnings();
        var sshServers = servers
            .Select(s => ResolveEffective(s, groupDefaults))
            .Where(s => string.Equals(s.ConnectionType, SshConnectionType, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(s.RemoteServer))
            .ToList();

        if (gatewayList.Count == 0 && sshServers.Count == 0)
        {
            return string.Empty;
        }

        var usedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ReservedAlias };
        var gatewayAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var gw in gatewayList)
        {
            var rawAlias = string.IsNullOrWhiteSpace(gw.Name) ? gw.Host : gw.Name;
            var alias = ReserveUniqueAlias(SanitizeAlias(rawAlias, gw.Host), usedAliases);
            if (!string.IsNullOrWhiteSpace(gw.Id))
            {
                gatewayAliases[gw.Id] = alias;
            }
        }

        var blocks = new List<string>(gatewayList.Count + sshServers.Count);

        foreach (var gw in gatewayList)
        {
            var alias = !string.IsNullOrWhiteSpace(gw.Id) && gatewayAliases.TryGetValue(gw.Id, out var mapped)
                ? mapped
                : SanitizeAlias(string.IsNullOrWhiteSpace(gw.Name) ? gw.Host : gw.Name, gw.Host);

            string? parentAlias = null;
            if (!string.IsNullOrWhiteSpace(gw.ParentGatewayId)
                && !string.Equals(gw.ParentGatewayId, gw.Id, StringComparison.OrdinalIgnoreCase)
                && gatewayAliases.TryGetValue(gw.ParentGatewayId, out var resolvedParent))
            {
                parentAlias = resolvedParent;
            }

            var gatewayWarnings = new List<string>();
            if (SshGatewayRoute.IsAssigned(gw.ParentGatewayId) && parentAlias is null)
            {
                gatewayWarnings.Add(FormatWarning(warnings.MissingGateway, alias));
            }

            // Only the first hop of a chain dials out: behind a parent the proxy is not used.
            if (parentAlias is null && gw.SshProxyType != SshProxyType.None)
            {
                gatewayWarnings.Add(FormatWarning(warnings.OutboundProxy, alias));
            }

            var block = ExportSingleHost(new SshConfigHostEntry(
                Alias: alias,
                HostName: gw.Host,
                User: gw.User,
                Port: gw.Port,
                IdentityFile: gw.KeyPath,
                ProxyJump: parentAlias,
                ServerAliveInterval: defaultServerAliveInterval,
                CertificateFile: gw.SshCertificatePath));

            if (!string.IsNullOrWhiteSpace(block))
            {
                blocks.Add(PrependWarnings(block, gatewayWarnings));
            }
        }

        foreach (var server in sshServers)
        {
            var rawAlias = string.IsNullOrWhiteSpace(server.DisplayName) ? server.RemoteServer : server.DisplayName;
            var alias = ReserveUniqueAlias(SanitizeAlias(rawAlias, server.RemoteServer), usedAliases);

            string? proxyJump = null;
            var serverWarnings = new List<string>();
            var gatewayId = SshGatewayRoute.GatewayIdFor(server, groupDefaults);
            if (gatewayId is null)
            {
                if (server.SshProxyType != SshProxyType.None)
                {
                    serverWarnings.Add(FormatWarning(warnings.OutboundProxy, alias));
                }
            }
            else if (gatewayAliases.TryGetValue(gatewayId, out var resolvedGateway))
            {
                proxyJump = resolvedGateway;
            }
            else
            {
                serverWarnings.Add(FormatWarning(warnings.MissingGateway, alias));
            }

            foreach (var rawEnv in server.SshEnvironmentVariables ?? [])
            {
                if (!string.IsNullOrWhiteSpace(rawEnv) && !TryFormatEnvironmentPair(rawEnv, out _))
                {
                    serverWarnings.Add(FormatWarning(warnings.SkippedVariable, alias, VariableName(rawEnv)));
                }
            }

            if (SshStartupCommandPolicy.TryNormalizeStartupCommand(server.SshStartupCommand, out string command)
                && !CanSshRead(command))
            {
                serverWarnings.Add(FormatWarning(warnings.SkippedCommand, alias));
            }

            var block = ExportSingleHost(new SshConfigHostEntry(
                Alias: alias,
                HostName: server.RemoteServer,
                User: server.SshUsername,
                Port: server.SshPort,
                IdentityFile: server.SshKeyPath,
                ProxyJump: proxyJump,
                ForwardAgent: server.SshAgentForwarding,
                Compression: server.SshCompression,
                ForwardX11: server.SshX11Forwarding,
                DynamicForwardPort: server.SocksProxyPort,
                RemoteBindPort: server.RemoteBindPort,
                RemoteLocalPort: server.RemoteLocalPort,
                ServerAliveInterval: defaultServerAliveInterval,
                LocalForwards: server.SshLocalForwards,
                CertificateFile: server.SshCertificatePath,
                EnvironmentVariables: server.SshEnvironmentVariables,
                StartupCommand: server.SshStartupCommand));

            if (!string.IsNullOrWhiteSpace(block))
            {
                blocks.Add(PrependWarnings(block, serverWarnings));
            }
        }

        return string.Join(Environment.NewLine + Environment.NewLine, blocks);
    }

    private static ServerProfileDto ResolveEffective(
        ServerProfileDto profile,
        IReadOnlyDictionary<string, GroupDefaultsDto>? groupDefaults)
    {
        if (groupDefaults is null)
        {
            return profile;
        }

        var copy = profile.CloneFaithfully();
        GroupDefaultsDto.ApplyInherited(copy, groupDefaults);
        return copy;
    }

    private static string FormatWarning(string template, params object[] values)
        => string.Format(System.Globalization.CultureInfo.CurrentCulture, template, values);

    /// <summary>The name of an assignment, never its value: a warning is no place for a secret.</summary>
    private static string VariableName(string assignment)
    {
        var equals = assignment.IndexOf('=', StringComparison.Ordinal);
        return equals > 0 && SshStartupCommandPolicy.TryParseEnvAssignment(assignment[..(equals + 1)], out string name, out _)
            ? name
            : UnnamedVariable;
    }

    /// <summary>
    /// OpenSSH splits every line into words before reading its keyword, a RemoteCommand included: one
    /// quote left open there makes it refuse the whole file.
    /// </summary>
    private static bool CanSshRead(string command) => OpenSshWords.TrySplit(command, out _);

    /// <summary>
    /// Writes one assignment as SetEnv takes it, or refuses it. OpenSSH reads <c>\"</c> and <c>\\</c>
    /// inside quotes, but this export escapes neither: a value holding a double quote is left out, and
    /// so is one whose final backslash would take the closing quote with it.
    /// </summary>
    private static bool TryFormatEnvironmentPair(string? assignment, out string formatted)
    {
        formatted = string.Empty;
        if (!SshStartupCommandPolicy.TryParseEnvAssignment(assignment, out string name, out string value)
            || value.Contains('"', StringComparison.Ordinal))
        {
            return false;
        }

        var pair = $"{name}={value}";

        // An apostrophe opens a quoted span in OpenSSH, so it needs the quotes a space needs.
        var quoted = pair.Any(ch => char.IsWhiteSpace(ch) || ch == '\'');
        if (quoted && pair.EndsWith('\\'))
        {
            return false;
        }

        formatted = quoted ? $"\"{pair}\"" : pair;
        return true;
    }

    private static string PrependWarnings(string block, IReadOnlyList<string> texts)
    {
        var sb = new StringBuilder();
        foreach (var text in texts)
        {
            // A comment ends at the line break: what follows one would be read as a directive.
            sb.Append(WarningPrefix).AppendLine(new string(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()));
        }

        return sb.Append(block).ToString();
    }

    private static string ReserveUniqueAlias(string baseAlias, HashSet<string> usedAliases)
    {
        if (usedAliases.Add(baseAlias))
        {
            return baseAlias;
        }

        for (var suffix = 2; suffix < 10_000; suffix++)
        {
            var candidate = $"{baseAlias}-{suffix}";
            if (usedAliases.Add(candidate))
            {
                return candidate;
            }
        }

        var fallback = $"{baseAlias}-{Guid.NewGuid():N}";
        usedAliases.Add(fallback);
        return fallback;
    }

    private static string SanitizeAlias(string? alias, string fallbackHost)
    {
        var source = string.IsNullOrWhiteSpace(alias) ? fallbackHost : alias;
        var sb = new StringBuilder(source.Length);
        var lastWasSeparator = false;

        foreach (var ch in source.Trim())
        {
            if (ch is '\r' or '\n')
            {
                break;
            }

            if (char.IsControl(ch) || ch is '*' or '?' or '!' or '"' or '\'' or '#')
            {
                continue;
            }

            if (char.IsWhiteSpace(ch) || AliasSeparators.Contains(ch))
            {
                if (!lastWasSeparator && sb.Length > 0)
                {
                    sb.Append('-');
                    lastWasSeparator = true;
                }

                continue;
            }

            sb.Append(ch);
            lastWasSeparator = false;
        }

        var cleaned = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "host" : cleaned;
    }

    private static string SanitizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            if (ch is '\r' or '\n')
            {
                break;
            }

            if (!char.IsControl(ch) && ch is not '#' and not '"' && !char.IsWhiteSpace(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string SanitizePathValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            if (ch is '\r' or '\n')
            {
                break;
            }

            if (!char.IsControl(ch) && ch != '"')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Trim();
    }

    private static string FormatDirectiveValue(string value)
    {
        // An apostrophe opens a quoted span in OpenSSH, so it needs the quotes a space needs.
        var quoted = value.Any(ch => char.IsWhiteSpace(ch) || ch == '\'');

        // ssh reads a backslash before a backslash or a quote as an escape, quoted or not, so
        // those are doubled; so is a last one before the closing quote, which would take it.
        var escaped = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            escaped.Append(value[index]);
            if (value[index] == '\\'
                && (index + 1 < value.Length ? value[index + 1] is '\\' or '"' or '\'' : quoted))
            {
                escaped.Append('\\');
            }
        }

        return quoted ? $"\"{escaped}\"" : escaped.ToString();
    }
}
