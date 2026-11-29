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

namespace Heimdall.Core.Ssh;

/// <summary>
/// Parses a limited ssh_config subset into importable candidates and diagnostics.
/// </summary>
public static partial class OpenSshConfigParser
{
    /// <summary>
    /// Parses OpenSSH config content into structured import candidates.
    /// </summary>
    /// <param name="contents">Raw ssh_config text content.</param>
    /// <returns>The parsed candidates and non-fatal diagnostics.</returns>
    public static OpenSshParseResult Parse(string contents)
    {
        ArgumentNullException.ThrowIfNull(contents);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var diagnostics = new List<OpenSshImportDiagnostic>();
        var blocks = new List<HostBlockState>();
        var globalSections = new List<HostBlockState>();
        var nextOrder = 0;
        var seenAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Directives before the first Host or Match line apply to every host, as if written under "Host *".
        HostBlockState? currentGlobal = AddGlobalSection(globalSections, nextOrder++);
        HostBlockState? currentBlock = null;
        var isInsideMatchBlock = false;

        var lines = contents.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var lineNumber = index + 1;
            if (string.Equals(lines[index], IncludeScopeResetMarker, StringComparison.Ordinal))
            {
                AddCurrentBlock(currentBlock, blocks);
                currentBlock = null;
                isInsideMatchBlock = false;
                currentGlobal = AddGlobalSection(globalSections, nextOrder++);
                continue;
            }

            var trimmedLine = StripComments(lines[index]).Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine))
            {
                continue;
            }

            if (!TrySplitDirective(trimmedLine, out var directive, out var value, out var valueWasQuoted))
            {
                continue;
            }

            if (isInsideMatchBlock)
            {
                if (directive.Equals("host", StringComparison.OrdinalIgnoreCase))
                {
                    isInsideMatchBlock = false;
                }
                else if (directive.Equals("match", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        lineNumber,
                        OpenSshDiagnosticCode.MatchBlockIgnored));
                    continue;
                }
                else
                {
                    continue;
                }
            }

            if (directive.Equals("host", StringComparison.OrdinalIgnoreCase))
            {
                AddCurrentBlock(currentBlock, blocks);
                var hostTokens = SplitTokens(value);
                if (hostTokens.Count == 1 && hostTokens[0] == "*")
                {
                    currentBlock = null;
                    currentGlobal = AddGlobalSection(globalSections, nextOrder++);
                }
                else
                {
                    currentGlobal = null;
                    currentBlock = CreateHostBlock(value, lineNumber, diagnostics, seenAliases);
                    if (currentBlock is not null)
                    {
                        currentBlock.Order = nextOrder++;
                    }
                }
                continue;
            }

            if (directive.Equals("match", StringComparison.OrdinalIgnoreCase))
            {
                AddCurrentBlock(currentBlock, blocks);
                currentBlock = null;
                currentGlobal = null;
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.MatchBlockIgnored));
                isInsideMatchBlock = true;
                continue;
            }

            if (directive.Equals("include", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.IncludeDirectiveIgnored,
                    value));
                continue;
            }

            var targetBlock = currentBlock ?? currentGlobal;
            if (targetBlock is null)
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Info,
                    lineNumber,
                    OpenSshDiagnosticCode.UnknownDirectiveIgnored,
                    directive));
                continue;
            }

            ApplyDirective(targetBlock, directive, value, valueWasQuoted, userProfile, lineNumber, diagnostics);
        }

        AddCurrentBlock(currentBlock, blocks);

        return new OpenSshParseResult(BuildCandidates(blocks, globalSections, diagnostics), diagnostics);
    }

    /// <summary>
    /// Opens a section that applies to every host (the lines before the first Host, a <c>Host *</c> block
    /// or the lines after an Include). Its position in the file decides its rank among the matching blocks.
    /// </summary>
    private static HostBlockState AddGlobalSection(ICollection<HostBlockState> globalSections, int order)
    {
        var section = new HostBlockState(0, []) { Order = order };
        globalSections.Add(section);
        return section;
    }

    private static void AddCurrentBlock(HostBlockState? block, ICollection<HostBlockState> blocks)
    {
        if (block is not null)
        {
            blocks.Add(block);
        }
    }

    private static HostBlockState? CreateHostBlock(
        string value,
        int lineNumber,
        ICollection<OpenSshImportDiagnostic> diagnostics,
        ISet<string> seenAliases)
    {
        var aliases = new List<string>();
        foreach (var alias in SplitTokens(value))
        {
            if (string.IsNullOrWhiteSpace(alias))
            {
                continue;
            }

            if (IsWildcardAlias(alias))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.WildcardAliasIgnored,
                    alias));
                continue;
            }

            if (!seenAliases.Add(alias))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.DuplicateAliasInFile,
                    alias));
                continue;
            }

            aliases.Add(alias);
        }

        return aliases.Count == 0
            ? null
            : new HostBlockState(lineNumber, aliases);
    }

    /// <summary>
    /// Applies one directive to the current Host block. OpenSSH keeps the first value
    /// obtained for a directive, so a repeated directive inside one block is ignored.
    /// </summary>
    private static void ApplyDirective(
        HostBlockState block,
        string directive,
        string value,
        bool valueWasQuoted,
        string userProfile,
        int lineNumber,
        ICollection<OpenSshImportDiagnostic> diagnostics)
    {
        if (directive.Equals("hostname", StringComparison.OrdinalIgnoreCase))
        {
            if (block.HostName is null)
            {
                block.HostName = value;
                block.HostNameLineNumber = lineNumber;
            }

            return;
        }

        if (directive.Equals("port", StringComparison.OrdinalIgnoreCase))
        {
            if (block.ObtainedPort is not null)
            {
                return;
            }

            if (int.TryParse(value, out var port) && port is >= 1 and <= 65535)
            {
                block.ObtainedPort = port;
                return;
            }

            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                lineNumber,
                OpenSshDiagnosticCode.InvalidPort,
                value));
            block.ObtainedPort = HostBlockState.DefaultPort;
            return;
        }

        if (directive.Equals("user", StringComparison.OrdinalIgnoreCase))
        {
            block.User ??= value;
            return;
        }

        if (directive.Equals("identityfile", StringComparison.OrdinalIgnoreCase))
        {
            if (block.IdentityFile is null)
            {
                block.IdentityFile = ExpandIdentityFile(value, userProfile, lineNumber, diagnostics);
                ReportUnexpandedKeyPathToken(block, value, lineNumber, diagnostics);
            }

            return;
        }

        if (directive.Equals("certificatefile", StringComparison.OrdinalIgnoreCase))
        {
            if (block.CertificateFile is null)
            {
                block.CertificateFile = ExpandIdentityFile(value, userProfile, lineNumber, diagnostics);
                ReportUnexpandedKeyPathToken(block, value, lineNumber, diagnostics);
            }

            return;
        }

        if (directive.Equals("proxyjump", StringComparison.OrdinalIgnoreCase))
        {
            if (block.ProxyJumpValue is null)
            {
                block.ProxyJumpValue = value;
                block.ProxyJumpLineNumber = lineNumber;
                block.ProxyJumpWasQuoted = valueWasQuoted;
            }

            return;
        }

        if (directive.Equals("proxycommand", StringComparison.OrdinalIgnoreCase))
        {
            if (block.ProxyCommandValue is null)
            {
                block.ProxyCommandValue = value;
                block.ProxyCommandLineNumber = lineNumber;
            }

            return;
        }

        if (directive.Equals("forwardagent", StringComparison.OrdinalIgnoreCase))
        {
            if (block.ForwardAgent is null && TryParseYesNo(value, out var enabled))
            {
                block.ForwardAgent = enabled;
            }

            return;
        }

        if (directive.Equals("compression", StringComparison.OrdinalIgnoreCase))
        {
            if (block.Compression is null && TryParseYesNo(value, out var enabled))
            {
                block.Compression = enabled;
            }

            return;
        }

        if (directive.Equals("dynamicforward", StringComparison.OrdinalIgnoreCase))
        {
            if (block.DynamicForwardPort is not null)
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Info,
                    lineNumber,
                    OpenSshDiagnosticCode.DynamicForwardExtraIgnored,
                    DescribeBlockValue(block, value)));
                return;
            }

            if (!TryParseBindPort(value, out var socksPort))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.DynamicForwardNotImported,
                    DescribeBlockValue(block, value)));
                return;
            }

            block.DynamicForwardPort = socksPort;
            if (HasNonLoopbackBindAddress(value))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.DynamicForwardBindAddressIgnored,
                    DescribeBlockValue(block, value)));
            }

            block.DynamicForwardLineNumber = lineNumber;
            block.DynamicForwardValue = value;
            return;
        }

        if (directive.Equals("remoteforward", StringComparison.OrdinalIgnoreCase))
        {
            if (block.RemoteForwardBindPort is not null)
            {
                // Heimdall keeps one remote forward per host: say so instead of dropping the line silently.
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Info,
                    lineNumber,
                    OpenSshDiagnosticCode.RemoteForwardExtraIgnored,
                    DescribeBlockValue(block, value)));
                return;
            }

            if (TryParseRemoteForward(value, out var bindPort, out var localPort))
            {
                block.RemoteForwardBindPort = bindPort;
                block.RemoteForwardLocalPort = localPort;
                block.RemoteForwardLineNumber = lineNumber;
                block.RemoteForwardValue = value;
            }
            else
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.RemoteForwardNotImported,
                    DescribeBlockValue(block, value)));
            }

            return;
        }

        if (directive.Equals("localforward", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                block.LocalForwards.Add(value);
                if (!SshLocalForwardSpec.TryParse(value, out _))
                {
                    diagnostics.Add(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        lineNumber,
                        OpenSshDiagnosticCode.LocalForwardNotImported,
                        DescribeBlockValue(block, value)));
                }
            }

            return;
        }

        if (directive.Equals("forwardx11", StringComparison.OrdinalIgnoreCase))
        {
            if (block.ForwardX11 is null && TryParseYesNo(value, out var parsedForwardX11))
            {
                block.ForwardX11 = parsedForwardX11;
            }

            return;
        }

        if (directive.Equals("remotecommand", StringComparison.OrdinalIgnoreCase))
        {
            if (block.RemoteCommand is null &&
                SshStartupCommandPolicy.TryNormalizeStartupCommand(value, out string normalizedCommand))
            {
                block.RemoteCommand = normalizedCommand;
            }

            return;
        }

        if (directive.Equals("setenv", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string token in SplitTokens(value))
            {
                if (block.EnvironmentVariables.Count >= SshStartupCommandPolicy.MaxEnvironmentVariables)
                {
                    break;
                }

                if (SshStartupCommandPolicy.TryParseEnvAssignment(token, out string envName, out string envVal))
                {
                    string prefix = envName + "=";
                    if (!block.EnvironmentVariables.Any(existing =>
                            existing.StartsWith(prefix, StringComparison.Ordinal)))
                    {
                        block.EnvironmentVariables.Add($"{envName}={envVal}");
                    }
                }
            }

            return;
        }

        diagnostics.Add(new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Info,
            lineNumber,
            OpenSshDiagnosticCode.UnknownDirectiveIgnored,
            directive));
    }

    private static bool TryParseYesNo(string value, out bool result)
    {
        if (value.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }

        if (value.Equals("no", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }

    private static bool TryParseBindPort(string value, out int port)
    {
        port = 0;
        var tokens = SplitTokens(value);
        if (tokens.Count == 0)
        {
            return false;
        }

        return TryParseTrailingPort(tokens[0], out port);
    }

    private static string DescribeBlockValue(HostBlockState block, string value)
    {
        var alias = block.Aliases.Count > 0 ? string.Join(", ", block.Aliases) : "*";
        return $"{alias}: {value}";
    }

    /// <summary>
    /// True when the first token of a <c>DynamicForward</c> value names a bind address that is not
    /// loopback. Heimdall always listens on loopback, so such an address is dropped on import.
    /// </summary>
    private static bool HasNonLoopbackBindAddress(string value)
    {
        var tokens = SplitTokens(value);
        if (tokens.Count == 0)
        {
            return false;
        }

        var colonIndex = tokens[0].LastIndexOf(':');
        if (colonIndex < 0)
        {
            return false;
        }

        // An empty address ("DynamicForward :1080") listens on every interface.
        var host = tokens[0][..colonIndex];
        if (host.Length == 0)
        {
            return true;
        }

        if (host.Length >= 2 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        return !IsLoopbackHost(host);
    }

    private static bool IsLoopbackHost(string host)
    {
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address));
    }

    /// <summary>
    /// Reports an <c>IdentityFile</c> or <c>CertificateFile</c> value that still carries an OpenSSH
    /// token (anything introduced by a percent sign other than the literal <c>%%</c>) after import.
    /// </summary>
    private static void ReportUnexpandedKeyPathToken(
        HostBlockState block,
        string value,
        int lineNumber,
        ICollection<OpenSshImportDiagnostic> diagnostics)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != TokenIntroducer)
            {
                continue;
            }

            if (index + 1 < value.Length && value[index + 1] == TokenIntroducer)
            {
                index++;
                continue;
            }

            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                lineNumber,
                OpenSshDiagnosticCode.IdentityFileTokenNotExpanded,
                DescribeBlockValue(block, value)));
            return;
        }
    }

    /// <summary>
    /// Parses a <c>RemoteForward</c> value. Heimdall's remote forward has no target host (the
    /// target is always a local loopback port), so a forward is accepted only when the listener
    /// is a port (with an optional bind address) and the target is a loopback host with a port,
    /// or a bare port. Anything else (another host, a unix socket, a one-argument dynamic
    /// forward, a target without a valid port) is refused so it is never retargeted silently.
    /// </summary>
    private static bool TryParseRemoteForward(string value, out int bindPort, out int localPort)
    {
        bindPort = 0;
        localPort = 0;
        var tokens = SplitTokens(value);
        if (tokens.Count < 2)
        {
            return false;
        }

        var listener = tokens[0];
        var target = tokens[1];
        if (listener.Contains('/', StringComparison.Ordinal) || target.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryParseTrailingPort(listener, out bindPort))
        {
            return false;
        }

        return TryParseLoopbackTargetPort(target, out localPort);
    }

    private static bool TryParseLoopbackTargetPort(string target, out int port)
    {
        port = 0;
        var colonIndex = target.LastIndexOf(':');
        if (colonIndex < 0)
        {
            return TryParseTrailingPort(target, out port);
        }

        var host = target[..colonIndex];
        if (host.Length >= 2 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        return IsLoopbackHost(host) && TryParseTrailingPort(target, out port);
    }

    private static bool TryParseTrailingPort(string spec, out int port)
    {
        port = 0;
        if (string.IsNullOrWhiteSpace(spec))
        {
            return false;
        }

        var colonIndex = spec.LastIndexOf(':');
        var portText = colonIndex >= 0 ? spec[(colonIndex + 1)..] : spec;
        return int.TryParse(portText, out port) && port is >= 1 and <= 65535;
    }

    private static string ExpandIdentityFile(
        string value,
        string userProfile,
        int lineNumber,
        ICollection<OpenSshImportDiagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(userProfile) || !value.StartsWith('~'))
        {
            return value;
        }

        if (value.Length > 1 && value[1] is not '/' and not '\\')
        {
            return value;
        }

        var trimmed = value.Length == 1
            ? string.Empty
            : value[1..].TrimStart('/', '\\');
        var expanded = string.IsNullOrEmpty(trimmed)
            ? userProfile
            : Path.Combine(userProfile, trimmed.Replace('/', Path.DirectorySeparatorChar));

        diagnostics.Add(new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Info,
            lineNumber,
            OpenSshDiagnosticCode.IdentityFileTildeExpanded,
            value));

        return expanded;
    }

    private static IReadOnlyList<OpenSshImportCandidate> BuildCandidates(
        IReadOnlyList<HostBlockState> blocks,
        IReadOnlyList<HostBlockState> globalSections,
        ICollection<OpenSshImportDiagnostic> diagnostics)
    {
        var candidates = new List<OpenSshImportCandidate>();
        var resolvedByBlock = new Dictionary<HostBlockState, HostBlockState>();
        var resolvedByAlias = new Dictionary<string, HostBlockState>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in blocks)
        {
            var resolvedBlock = ResolveFirstMatch(block, globalSections, diagnostics);
            resolvedByBlock[block] = resolvedBlock;
            foreach (var blockAlias in block.Aliases)
            {
                resolvedByAlias.TryAdd(blockAlias, resolvedBlock);
            }
        }

        var globalOnly = ResolveFirstMatch(null, globalSections, diagnostics);

        foreach (var sourceBlock in blocks)
        {
            var block = resolvedByBlock[sourceBlock];
            foreach (var alias in block.Aliases)
            {
                if (!TryResolveHostName(alias, block, diagnostics, out string hostName))
                {
                    continue;
                }

                var effectivePort = block.ObtainedPort ?? HostBlockState.DefaultPort;
                var effectiveUser = block.User;
                var effectiveIdentityFile = block.IdentityFile;
                var effectiveCertificateFile = block.CertificateFile;
                var effectiveForwardAgent = block.ForwardAgent ?? false;
                var effectiveCompression = block.Compression ?? false;
                var effectiveDynamicForward = block.DynamicForwardPort;
                var effectiveRemoteBind = block.RemoteForwardBindPort;
                var effectiveRemoteLocal = block.RemoteForwardLocalPort;
                var effectiveLocalForwards = block.LocalForwards.ToList();
                var effectiveForwardX11 = block.ForwardX11 ?? false;
                var effectiveRemoteCommand = IsNoneValue(block.RemoteCommand) ? null : block.RemoteCommand;
                var effectiveEnvironmentVariables = block.EnvironmentVariables.ToList();

                var proxyJumpChain = BuildProxyJumpChain(
                    alias,
                    hostName,
                    block,
                    resolvedByAlias,
                    globalOnly,
                    diagnostics,
                    out var skipCandidate);
                if (skipCandidate)
                {
                    // Importing the host without its gateway would dial it directly and bypass the jump host.
                    diagnostics.Add(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                        OpenSshDiagnosticCode.HostNameTokenSubstitution,
                        alias));
                    continue;
                }

                candidates.Add(new OpenSshImportCandidate
                {
                    Alias = alias,
                    HostName = hostName,
                    Port = effectivePort,
                    User = effectiveUser,
                    IdentityFile = effectiveIdentityFile,
                    CertificateFile = effectiveCertificateFile,
                    SourceLineNumber = block.SourceLineNumber,
                    ProxyJumpChain = proxyJumpChain,
                    ForwardAgent = effectiveForwardAgent,
                    Compression = effectiveCompression,
                    DynamicForwardPort = effectiveDynamicForward,
                    RemoteForwardBindPort = effectiveRemoteBind,
                    RemoteForwardLocalPort = effectiveRemoteLocal,
                    LocalForwards = effectiveLocalForwards,
                    ForwardX11 = effectiveForwardX11,
                    RemoteCommand = effectiveRemoteCommand,
                    EnvironmentVariables = effectiveEnvironmentVariables
                });

                if (effectiveRemoteBind is not null)
                {
                    // The forward is kept, but the first connection asks before it opens: list it here
                    // so the import does not look like it enabled a listener silently.
                    diagnostics.Add(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        block.RemoteForwardLineNumber ?? block.SourceLineNumber,
                        OpenSshDiagnosticCode.RemoteForwardNeedsConsent,
                        $"{alias}: {effectiveRemoteBind} -> 127.0.0.1:{effectiveRemoteLocal ?? effectiveRemoteBind}"));
                }
            }
        }

        return candidates;
    }

    /// <summary>
    /// Merges the sections that apply to one host the way OpenSSH does: the host's own block plus every
    /// global section, in file order. For a single-value keyword the first value obtained wins, so a
    /// <c>Host *</c> block written before the specific block overrides it. <c>LocalForward</c> accumulates
    /// across sections; <c>SetEnv</c> comes from the first section that carries any. A null block resolves
    /// the global sections alone (a jump host with no Host block of its own).
    /// </summary>
    private static HostBlockState ResolveFirstMatch(
        HostBlockState? block,
        IReadOnlyList<HostBlockState> globalSections,
        ICollection<OpenSshImportDiagnostic> diagnostics)
    {
        var ordered = new List<HostBlockState>(globalSections.Count + 1);
        if (block is not null)
        {
            ordered.Add(block);
        }

        ordered.AddRange(globalSections);
        ordered = ordered.OrderBy(section => section.Order).ToList();

        var merged = new HostBlockState(block?.SourceLineNumber ?? 0, block?.Aliases ?? []);
        foreach (var section in ordered)
        {
            if (merged.HostName is null && section.HostName is not null)
            {
                merged.HostName = section.HostName;
                merged.HostNameLineNumber = section.HostNameLineNumber;
            }

            merged.ObtainedPort ??= section.ObtainedPort;
            merged.User ??= section.User;
            merged.IdentityFile ??= section.IdentityFile;
            merged.CertificateFile ??= section.CertificateFile;
            merged.ForwardAgent ??= section.ForwardAgent;
            merged.Compression ??= section.Compression;
            merged.ForwardX11 ??= section.ForwardX11;
            merged.RemoteCommand ??= section.RemoteCommand;

            // ProxyJump and ProxyCommand share one slot: the first section that sets either one fills both
            // (a section that sets both keeps them, so the same-block mix is still reported).
            if (merged.ProxyJumpValue is null
                && merged.ProxyCommandValue is null
                && (section.ProxyJumpValue is not null || section.ProxyCommandValue is not null))
            {
                merged.ProxyJumpValue = section.ProxyJumpValue;
                merged.ProxyJumpLineNumber = section.ProxyJumpLineNumber;
                merged.ProxyJumpWasQuoted = section.ProxyJumpWasQuoted;
                merged.ProxyCommandValue = section.ProxyCommandValue;
                merged.ProxyCommandLineNumber = section.ProxyCommandLineNumber;
            }

            if (section.DynamicForwardPort is not null)
            {
                if (merged.DynamicForwardPort is null)
                {
                    merged.DynamicForwardPort = section.DynamicForwardPort;
                }
                else
                {
                    AddUnique(diagnostics, new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Info,
                        section.DynamicForwardLineNumber ?? section.SourceLineNumber,
                        OpenSshDiagnosticCode.DynamicForwardExtraIgnored,
                        DescribeBlockValue(section, section.DynamicForwardValue ?? string.Empty)));
                }
            }

            if (section.RemoteForwardBindPort is not null)
            {
                if (merged.RemoteForwardBindPort is null)
                {
                    merged.RemoteForwardBindPort = section.RemoteForwardBindPort;
                    merged.RemoteForwardLocalPort = section.RemoteForwardLocalPort;
                    merged.RemoteForwardLineNumber = section.RemoteForwardLineNumber;
                    merged.RemoteForwardValue = section.RemoteForwardValue;
                }
                else
                {
                    AddUnique(diagnostics, new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Info,
                        section.RemoteForwardLineNumber ?? section.SourceLineNumber,
                        OpenSshDiagnosticCode.RemoteForwardExtraIgnored,
                        DescribeBlockValue(section, section.RemoteForwardValue ?? string.Empty)));
                }
            }

            merged.LocalForwards.AddRange(section.LocalForwards);
            if (merged.EnvironmentVariables.Count == 0)
            {
                merged.EnvironmentVariables.AddRange(section.EnvironmentVariables);
            }
        }

        return merged;
    }

    /// <summary>
    /// Resolves the host name of a candidate. OpenSSH expands <c>%h</c> in
    /// <c>HostName</c> to the host alias and <c>%%</c> to a literal percent sign; any
    /// other token depends on runtime state Heimdall does not have, so the candidate
    /// is reported and skipped rather than imported with a host that cannot resolve.
    /// </summary>
    private static bool TryResolveHostName(
        string alias,
        HostBlockState block,
        ICollection<OpenSshImportDiagnostic> diagnostics,
        out string hostName)
    {
        if (string.IsNullOrWhiteSpace(block.HostName))
        {
            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Info,
                block.SourceLineNumber,
                OpenSshDiagnosticCode.HostNameFallbackToAlias,
                alias));

            hostName = alias;
            return true;
        }

        if (TryExpandHostNameTokens(block.HostName, alias, out string expanded))
        {
            hostName = expanded;
            return true;
        }

        AddUnique(diagnostics, new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Warning,
            block.HostNameLineNumber ?? block.SourceLineNumber,
            OpenSshDiagnosticCode.HostNameTokenSubstitution,
            block.HostName));

        hostName = string.Empty;
        return false;
    }

    /// <summary>
    /// Adds a diagnostic unless an identical one is already present. The same unusable HostName is
    /// reached once as a candidate and once for every chain that jumps through it.
    /// </summary>
    private static void AddUnique(ICollection<OpenSshImportDiagnostic> diagnostics, OpenSshImportDiagnostic diagnostic)
    {
        if (!diagnostics.Contains(diagnostic))
        {
            diagnostics.Add(diagnostic);
        }
    }

    private static bool IsNoneValue(string? value)
    {
        return value is not null && value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private const char TokenIntroducer = '%';
    private const char HostAliasToken = 'h';

    /// <summary>
    /// Expands the OpenSSH <c>HostName</c> tokens Heimdall can honour statically.
    /// Returns false when the value carries a token that needs runtime state.
    /// </summary>
    private static bool TryExpandHostNameTokens(string value, string alias, out string expanded)
    {
        StringBuilder builder = new StringBuilder(value.Length + alias.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            if (current != TokenIntroducer)
            {
                builder.Append(current);
                continue;
            }

            if (index + 1 >= value.Length)
            {
                expanded = string.Empty;
                return false;
            }

            char token = value[index + 1];
            index++;
            if (token == TokenIntroducer)
            {
                builder.Append(TokenIntroducer);
            }
            else if (token == HostAliasToken)
            {
                builder.Append(alias);
            }
            else
            {
                expanded = string.Empty;
                return false;
            }
        }

        expanded = builder.ToString();
        return true;
    }

    private static IReadOnlyList<OpenSshProxyJumpHop> BuildProxyJumpChain(
        string alias,
        string hostName,
        HostBlockState block,
        IReadOnlyDictionary<string, HostBlockState> blockByAlias,
        HostBlockState globalOnly,
        ICollection<OpenSshImportDiagnostic> diagnostics,
        out bool skipCandidate)
    {
        skipCandidate = false;

        // "none" takes the first-match slot but is no value: it disables the keyword.
        var hasProxyCommand = !string.IsNullOrWhiteSpace(block.ProxyCommandValue) && !IsNoneValue(block.ProxyCommandValue);
        if (string.IsNullOrWhiteSpace(block.ProxyJumpValue))
        {
            if (hasProxyCommand)
            {
                AddUnique(diagnostics, new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    block.ProxyCommandLineNumber ?? block.SourceLineNumber,
                    OpenSshDiagnosticCode.ProxyCommandUnsupported,
                    block.ProxyCommandValue));
            }

            return [];
        }

        if (hasProxyCommand)
        {
            AddUnique(diagnostics, new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpMixedWithProxyCommand,
                block.ProxyJumpValue));
            return [];
        }

        if (block.ProxyJumpValue.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (block.ProxyJumpValue.Contains('%', StringComparison.Ordinal))
        {
            AddUnique(diagnostics, new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpTokenSubstitution,
                block.ProxyJumpValue));
            return [];
        }

        if (!TryParseProxyJump(block.ProxyJumpValue, block.ProxyJumpWasQuoted, out var rawHops))
        {
            AddUnique(diagnostics, new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpUnrecognizedSyntax,
                block.ProxyJumpValue));
            return [];
        }

        if (HasProxyJumpCycle(alias, hostName, rawHops, blockByAlias))
        {
            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpCycle,
                alias));
            return [];
        }

        var hops = new List<OpenSshProxyJumpHop>(rawHops.Count);
        var hopLineNumber = block.ProxyJumpLineNumber ?? block.SourceLineNumber;
        foreach (var raw in rawHops)
        {
            if (!TryResolveHop(raw, blockByAlias, globalOnly, hopLineNumber, out var hop))
            {
                // A hop host name Heimdall cannot expand: the candidate is skipped, never imported direct.
                skipCandidate = true;
                return [];
            }

            var hopJump = (blockByAlias.TryGetValue(raw.Host, out var hopSettings) ? hopSettings : globalOnly).ProxyJumpValue;
            if (!string.IsNullOrWhiteSpace(hopJump) && !hopJump.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                // Heimdall chains only the hops written on the target's own ProxyJump: say so instead of
                // importing a route that silently drops the jump host's own gateway.
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    hopLineNumber,
                    OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened,
                    $"{alias} -> {raw.Host} -> {hopJump}"));
            }

            hops.Add(hop);
        }

        return hops;
    }

    /// <summary>
    /// Resolves one jump host. Precedence for port and user: the value written in the ProxyJump
    /// list, then the hop's first-match settings (its own Host block and the global sections), then port 22.
    /// </summary>
    private static bool TryResolveHop(
        RawProxyJumpHop raw,
        IReadOnlyDictionary<string, HostBlockState> blockByAlias,
        HostBlockState globalOnly,
        int lineNumber,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out OpenSshProxyJumpHop? hop)
    {
        if (!blockByAlias.TryGetValue(raw.Host, out var hopBlock))
        {
            hopBlock = globalOnly;
        }

        string hopHostName = raw.Host;
        if (!string.IsNullOrWhiteSpace(hopBlock.HostName))
        {
            if (!TryExpandHostNameTokens(hopBlock.HostName, raw.Host, out string expandedHopHostName))
            {
                hop = null;
                return false;
            }

            hopHostName = expandedHopHostName;
        }

        hop = new OpenSshProxyJumpHop
        {
            Host = raw.Host,
            HostName = hopHostName,
            Port = raw.Port ?? hopBlock.ObtainedPort ?? HostBlockState.DefaultPort,
            User = string.IsNullOrWhiteSpace(raw.User) ? hopBlock.User : raw.User,
            IdentityFile = hopBlock.IdentityFile,
            SourceLineNumber = lineNumber
        };
        return true;
    }

    private static bool HasProxyJumpCycle(
        string alias,
        string hostName,
        IReadOnlyList<RawProxyJumpHop> rawHops,
        IReadOnlyDictionary<string, HostBlockState> blockByAlias)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            alias,
            hostName
        };

        foreach (var hop in rawHops)
        {
            if (!seen.Add(hop.Host))
            {
                return true;
            }

            if (blockByAlias.TryGetValue(hop.Host, out var hopBlock))
            {
                if (!string.IsNullOrWhiteSpace(hopBlock.HostName) && !seen.Add(hopBlock.HostName))
                {
                    return true;
                }

                if (HasTransitiveProxyJumpCycle(alias, hopBlock, blockByAlias, []))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasTransitiveProxyJumpCycle(
        string rootAlias,
        HostBlockState block,
        IReadOnlyDictionary<string, HostBlockState> blockByAlias,
        HashSet<HostBlockState> visited)
    {
        if (!visited.Add(block) || string.IsNullOrWhiteSpace(block.ProxyJumpValue))
        {
            return false;
        }

        if (block.ProxyJumpValue.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            !TryParseProxyJump(block.ProxyJumpValue, block.ProxyJumpWasQuoted, out var rawHops))
        {
            return false;
        }

        foreach (var hop in rawHops)
        {
            if (hop.Host.Equals(rootAlias, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (blockByAlias.TryGetValue(hop.Host, out var hopBlock) &&
                HasTransitiveProxyJumpCycle(rootAlias, hopBlock, blockByAlias, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParseProxyJump(
        string value,
        bool valueWasQuoted,
        out IReadOnlyList<RawProxyJumpHop> hops)
    {
        hops = [];

        if (valueWasQuoted ||
            string.IsNullOrWhiteSpace(value) ||
            value.Any(char.IsWhiteSpace) ||
            value.IndexOfAny(['"', '\'', '\\']) >= 0)
        {
            return false;
        }

        var parsed = new List<RawProxyJumpHop>();
        foreach (var part in value.Split(','))
        {
            if (!TryParseProxyJumpHop(part, out var hop))
            {
                return false;
            }

            parsed.Add(hop);
        }

        hops = parsed;
        return parsed.Count > 0;
    }

    private static bool TryParseProxyJumpHop(string value, out RawProxyJumpHop hop)
    {
        hop = default;
        if (string.IsNullOrWhiteSpace(value) ||
            value.Any(char.IsWhiteSpace) ||
            value.Contains('%', StringComparison.Ordinal) ||
            value.IndexOfAny(['"', '\'', '\\']) >= 0)
        {
            return false;
        }

        string? user = null;
        var hostPort = value;
        var atIndex = value.IndexOf('@', StringComparison.Ordinal);
        if (atIndex >= 0)
        {
            if (atIndex == 0 || atIndex == value.Length - 1 || value.IndexOf('@', atIndex + 1) >= 0)
            {
                return false;
            }

            user = value[..atIndex];
            hostPort = value[(atIndex + 1)..];
        }

        string host;
        int? port = null;
        var colonIndex = hostPort.LastIndexOf(':');
        if (colonIndex >= 0)
        {
            if (colonIndex == 0 ||
                colonIndex == hostPort.Length - 1 ||
                hostPort.IndexOf(':') != colonIndex ||
                !int.TryParse(hostPort[(colonIndex + 1)..], out var parsedPort) ||
                parsedPort is < 1 or > 65535)
            {
                return false;
            }

            host = hostPort[..colonIndex];
            port = parsedPort;
        }
        else
        {
            host = hostPort;
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        hop = new RawProxyJumpHop(host, user, port);
        return true;
    }

    private static string StripComments(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(line.Length);
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var current = line[i];
            if (current == '"')
            {
                inQuotes = !inQuotes;
                builder.Append(current);
                continue;
            }

            if (current == '#' && !inQuotes)
            {
                break;
            }

            builder.Append(current);
        }

        return builder.ToString();
    }

    private static bool TrySplitDirective(
        string line,
        out string directive,
        out string value,
        out bool valueWasQuoted)
    {
        directive = string.Empty;
        value = string.Empty;
        valueWasQuoted = false;

        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        // ssh_config(5): a keyword is followed by whitespace, an optional single '=' and more
        // whitespace, so the keyword ends at the first space, tab or '='.
        var keywordEnd = line.IndexOfAny([' ', '\t', '=']);
        if (keywordEnd < 0)
        {
            directive = line.Trim();
            return !string.IsNullOrWhiteSpace(directive);
        }

        directive = line[..keywordEnd].Trim();
        var valueStart = keywordEnd;
        while (valueStart < line.Length && line[valueStart] is ' ' or '\t')
        {
            valueStart++;
        }

        if (valueStart < line.Length && line[valueStart] == '=')
        {
            valueStart++;
        }

        var rawValue = line[valueStart..].Trim();
        valueWasQuoted = IsOuterQuoted(rawValue);
        value = valueWasQuoted ? rawValue[1..^1] : rawValue;
        return !string.IsNullOrWhiteSpace(directive);
    }

    private static bool IsOuterQuoted(string value)
    {
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"';
    }

    private static IReadOnlyList<string> SplitTokens(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var tokens = new List<string>();
        var builder = new StringBuilder();
        var inQuotes = false;

        foreach (var current in value)
        {
            if (current == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(current) && !inQuotes)
            {
                if (builder.Length > 0)
                {
                    tokens.Add(builder.ToString());
                    builder.Clear();
                }

                continue;
            }

            builder.Append(current);
        }

        if (builder.Length > 0)
        {
            tokens.Add(builder.ToString());
        }

        return tokens;
    }

    private static bool IsWildcardAlias(string alias)
    {
        return alias.StartsWith('!') || alias.Contains('*') || alias.Contains('?');
    }

    private readonly record struct RawProxyJumpHop(string Host, string? User, int? Port);

    private sealed class HostBlockState(int sourceLineNumber, IReadOnlyList<string> aliases)
    {
        public int SourceLineNumber { get; } = sourceLineNumber;

        /// <summary>Position of the section in the file, used to rank it against the others.</summary>
        public int Order { get; set; }

        public IReadOnlyList<string> Aliases { get; } = aliases;

        public string? HostName { get; set; }

        public int? HostNameLineNumber { get; set; }

        /// <summary>Port used when the block carries no valid Port directive.</summary>
        public const int DefaultPort = 22;

        /// <summary>The first Port value obtained in the block, or null when none was seen.</summary>
        public int? ObtainedPort { get; set; }

        public int Port => ObtainedPort ?? DefaultPort;

        public string? User { get; set; }

        public string? IdentityFile { get; set; }

        public string? CertificateFile { get; set; }

        public string? ProxyJumpValue { get; set; }

        public int? ProxyJumpLineNumber { get; set; }

        public bool ProxyJumpWasQuoted { get; set; }

        public string? ProxyCommandValue { get; set; }

        public int? ProxyCommandLineNumber { get; set; }

        public bool? ForwardAgent { get; set; }

        public bool? Compression { get; set; }

        public int? DynamicForwardPort { get; set; }

        public int? RemoteForwardBindPort { get; set; }

        public int? RemoteForwardLocalPort { get; set; }

        public int? RemoteForwardLineNumber { get; set; }

        public string? RemoteForwardValue { get; set; }

        public int? DynamicForwardLineNumber { get; set; }

        public string? DynamicForwardValue { get; set; }

        public List<string> LocalForwards { get; } = [];

        public bool? ForwardX11 { get; set; }

        public string? RemoteCommand { get; set; }

        public List<string> EnvironmentVariables { get; } = [];
    }
}
