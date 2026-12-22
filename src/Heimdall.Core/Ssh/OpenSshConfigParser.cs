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
    /// <param name="cancellationToken">Stops a parse that is still running.</param>
    /// <returns>The parsed candidates and non-fatal diagnostics.</returns>
    public static OpenSshParseResult Parse(string contents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contents);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var diagnostics = new DiagnosticLog();
        var blocks = new List<HostBlockState>();
        var globalSections = new List<HostBlockState>();
        var nextOrder = 0;
        var seenAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Directives before the first Host or Match line apply to every host, as if written under "Host *".
        HostBlockState? currentGlobal = AddGlobalSection(globalSections, nextOrder++);
        HostBlockState? currentBlock = null;
        var isInsideMatchBlock = false;
        var patternRoutes = new PatternRoutes();
        PatternSection? currentPattern = null;

        var lines = contents.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lineNumber = index + 1;
            if (string.Equals(lines[index], IncludeScopeResetMarker, StringComparison.Ordinal))
            {
                AddCurrentBlock(currentBlock, blocks);
                currentBlock = null;
                currentPattern = null;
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
                    if (IsRouteDirective(directive) && !IsNoneValue(value))
                    {
                        diagnostics.Add(new OpenSshImportDiagnostic(
                            OpenSshDiagnosticLevel.Warning,
                            lineNumber,
                            OpenSshDiagnosticCode.MatchBlockRouteIgnored,
                            Truncate(directive)));
                    }

                    continue;
                }
            }

            if (directive.Equals("host", StringComparison.OrdinalIgnoreCase))
            {
                AddCurrentBlock(currentBlock, blocks);
                var hostTokens = SplitHostPatterns(value, valueWasQuoted);
                currentPattern = null;
                if (hostTokens.Count == 1 && hostTokens[0] == "*")
                {
                    currentBlock = null;
                    currentGlobal = AddGlobalSection(globalSections, nextOrder++);
                }
                else
                {
                    currentGlobal = null;
                    currentBlock = CreateHostBlock(hostTokens, lineNumber, diagnostics, seenAliases);
                    if (currentBlock is not null)
                    {
                        currentBlock.Order = nextOrder++;
                    }

                    currentPattern = patternRoutes.Open(
                        hostTokens,
                        currentBlock?.Aliases.Count ?? 0,
                        currentBlock?.Order ?? nextOrder++,
                        lineNumber);
                }
                continue;
            }

            if (directive.Equals("match", StringComparison.OrdinalIgnoreCase))
            {
                AddCurrentBlock(currentBlock, blocks);
                currentBlock = null;
                currentGlobal = null;
                currentPattern = null;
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
                    Truncate(value)));
                continue;
            }

            if (directive.Equals("remotecommand", StringComparison.OrdinalIgnoreCase))
            {
                value = ReadCommandValue(lines[index]);
            }

            if (MeasuredLength(directive, value) > MaxDirectiveValueLength && !HasOwnLengthLimit(directive))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.DirectiveValueTooLong,
                    Truncate(directive)));

                // Dropping a ProxyCommand would import the host direct and ticked: its start is kept.
                if (!directive.Equals("proxycommand", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                value = value[..MaxDirectiveValueLength];
            }

            // A pattern block is not imported, but the jump host it gives to a listed host must not be lost.
            if (currentPattern is not null && IsRouteDirective(directive))
            {
                currentPattern.Take(value);
            }

            var targetBlock = currentBlock ?? currentGlobal;
            if (targetBlock is null)
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Info,
                    lineNumber,
                    OpenSshDiagnosticCode.UnknownDirectiveIgnored,
                    Truncate(directive)));
                continue;
            }

            ApplyDirective(targetBlock, directive, value, valueWasQuoted, userProfile, lineNumber, diagnostics);
        }

        AddCurrentBlock(currentBlock, blocks);

        patternRoutes.DropSectionsWithoutJump();
        var candidates = BuildCandidates(blocks, globalSections, patternRoutes, diagnostics, cancellationToken);
        return new OpenSshParseResult(candidates, diagnostics.Items);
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
        IReadOnlyList<string> tokens,
        int lineNumber,
        ICollection<OpenSshImportDiagnostic> diagnostics,
        ISet<string> seenAliases)
    {
        var aliases = new List<string>();
        foreach (var alias in tokens)
        {
            if (string.IsNullOrWhiteSpace(alias))
            {
                continue;
            }

            if (alias.Length > MaxDirectiveValueLength)
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.DirectiveValueTooLong,
                    "Host"));
                continue;
            }

            if (IsWildcardAlias(alias))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.WildcardAliasIgnored,
                    Truncate(alias)));
                continue;
            }

            if (!seenAliases.Add(alias))
            {
                diagnostics.Add(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    lineNumber,
                    OpenSshDiagnosticCode.DuplicateAliasInFile,
                    Truncate(alias)));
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
                Truncate(value)));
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
                SshStartupCommandPolicy.TryNormalizeStartupCommand(UnescapePercent(value), out string normalizedCommand))
            {
                block.RemoteCommand = normalizedCommand;
            }

            return;
        }

        if (directive.Equals("setenv", StringComparison.OrdinalIgnoreCase))
        {
            // The outer quotes belong to the first and last assignment, not to the line.
            foreach (string token in SplitTokens(valueWasQuoted ? $"\"{value}\"" : value))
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

        // Heimdall always allocates a terminal, so asking for one changes nothing.
        if (directive.Equals("requesttty", StringComparison.OrdinalIgnoreCase)
            && value.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        diagnostics.Add(new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Info,
            lineNumber,
            OpenSshDiagnosticCode.UnknownDirectiveIgnored,
            Truncate(directive)));
    }

    /// <summary>
    /// Reads a RemoteCommand from its raw line. The value is shell text: a hash inside quotes is part
    /// of it, and quotes are only removed when a single pair wraps the whole command.
    /// </summary>
    private static string ReadCommandValue(string line)
    {
        var end = line.Length;
        var quote = '\0';
        for (var index = 0; index < line.Length; index++)
        {
            var current = line[index];
            if (current == '\\' && quote != '\'')
            {
                index++;
            }
            else if (quote != '\0')
            {
                quote = current == quote ? '\0' : quote;
            }
            else if (current is '"' or '\'')
            {
                quote = current;
            }
            else if (current == '#' && index > 0 && char.IsWhiteSpace(line[index - 1]))
            {
                end = index;
                break;
            }
        }

        if (!TrySplitDirective(line[..end].Trim(), out _, out var value, out var wasQuoted))
        {
            return string.Empty;
        }

        return wasQuoted && value.Contains('"', StringComparison.Ordinal) ? $"\"{value}\"" : value;
    }

    /// <summary>Turns <c>%%</c> into <c>%</c>; a real token is left as written.</summary>
    private static string UnescapePercent(string value)
    {
        return value.Replace("%%", "%", StringComparison.Ordinal);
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
        var aliases = new StringBuilder();
        for (var index = 0; index < block.Aliases.Count && aliases.Length <= MaxDiagnosticTextLength; index++)
        {
            aliases.Append(index == 0 ? string.Empty : ", ").Append(Truncate(block.Aliases[index]));
        }

        var alias = aliases.Length > 0 ? Truncate(aliases.ToString()) : "*";
        return $"{alias}: {Truncate(value)}";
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
            Truncate(value)));

        return expanded;
    }

    private static IReadOnlyList<OpenSshImportCandidate> BuildCandidates(
        IReadOnlyList<HostBlockState> blocks,
        IReadOnlyList<HostBlockState> globalSections,
        PatternRoutes patternRoutes,
        DiagnosticLog diagnostics,
        CancellationToken cancellationToken)
    {
        var candidates = new List<OpenSshImportCandidate>();
        var resolvedByBlock = new Dictionary<HostBlockState, HostBlockState>();
        var resolvedByAlias = new Dictionary<string, HostBlockState>(StringComparer.OrdinalIgnoreCase);
        var globals = new GlobalSections(globalSections);
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resolvedBlock = globals.Resolve(block, diagnostics);
            resolvedByBlock[block] = resolvedBlock;
            foreach (var blockAlias in block.Aliases)
            {
                resolvedByAlias.TryAdd(blockAlias, resolvedBlock);
            }
        }

        var globalOnly = globals.Resolve(null, diagnostics);
        var routes = new RouteTable(resolvedByAlias, cancellationToken);
        var hopCache = new HopCache(resolvedByAlias, globalOnly, patternRoutes);
        var processed = 0;

        foreach (var sourceBlock in blocks)
        {
            var block = resolvedByBlock[sourceBlock];
            foreach (var alias in block.Aliases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Skipped hosts count too: each one costs its route and its warnings.
                if (processed++ >= MaxImportedHosts)
                {
                    diagnostics.AddAlways(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        block.SourceLineNumber,
                        OpenSshDiagnosticCode.HostLimitReached,
                        MaxImportedHosts.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    ReportPatternLimit(patternRoutes, diagnostics);
                    return candidates;
                }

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
                var effectiveLocalForwards = globals.ForwardsOf(sourceBlock);
                var effectiveForwardX11 = block.ForwardX11 ?? false;
                var effectiveRemoteCommand = IsNoneValue(block.RemoteCommand) ? null : block.RemoteCommand;
                var effectiveEnvironmentVariables = block.EnvironmentVariables.ToList();

                var proxyJumpChain = BuildProxyJumpChain(
                    alias,
                    hostName,
                    block,
                    routes,
                    hopCache,
                    patternRoutes,
                    diagnostics,
                    out var routeNotUnderstood,
                    out var skipCandidate);
                if (skipCandidate)
                {
                    // Importing the host without its gateway would dial it directly and bypass the jump host.
                    diagnostics.Add(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                        OpenSshDiagnosticCode.HostNameTokenSubstitution,
                        Truncate(alias)));
                    continue;
                }

                if (block.LocalForwardTotal > MaxLocalForwardsPerHost)
                {
                    diagnostics.Add(new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Warning,
                        block.SourceLineNumber,
                        OpenSshDiagnosticCode.LocalForwardLimitReached,
                        Truncate(alias)));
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
                    RouteNotUnderstood = routeNotUnderstood
                        || PatternChangesRoute(patternRoutes, alias, block),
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
                        $"{Truncate(alias)}: {effectiveRemoteBind} -> 127.0.0.1:{effectiveRemoteLocal ?? effectiveRemoteBind}"));
                }
            }
        }

        ReportPatternLimit(patternRoutes, diagnostics);
        return candidates;
    }

    /// <summary>
    /// True when a pattern block gives <paramref name="alias"/> a jump host that is not the one its
    /// route already goes through.
    /// </summary>
    private static bool PatternChangesRoute(PatternRoutes patternRoutes, string alias, HostBlockState block)
    {
        var jump = patternRoutes.JumpFor(alias, block.ProxySlotOrder, out var certain);
        return jump is not null
            && !(certain && string.Equals(jump, block.ProxyJumpValue, StringComparison.Ordinal));
    }

    private static void ReportPatternLimit(PatternRoutes patternRoutes, DiagnosticLog diagnostics)
    {
        if (patternRoutes.LimitLineNumber is { } lineNumber)
        {
            diagnostics.AddAlways(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                lineNumber,
                OpenSshDiagnosticCode.PatternLimitReached));
        }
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
        DiagnosticLog diagnostics,
        out string hostName)
    {
        if (string.IsNullOrWhiteSpace(block.HostName))
        {
            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Info,
                block.SourceLineNumber,
                OpenSshDiagnosticCode.HostNameFallbackToAlias,
                Truncate(alias)));

            hostName = alias;
            return true;
        }

        if (TryExpandHostNameTokens(block.HostName, alias, out string expanded, out bool tooLong))
        {
            hostName = expanded;
            return true;
        }

        diagnostics.AddUnique(new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Warning,
            block.HostNameLineNumber ?? block.SourceLineNumber,
            tooLong ? OpenSshDiagnosticCode.HostNameTooLong : OpenSshDiagnosticCode.HostNameTokenSubstitution,
            Truncate(block.HostName)));

        hostName = string.Empty;
        return false;
    }

    private static bool IsNoneValue(string? value)
    {
        return value is not null && value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// HostName and ProxyJump are refused where they are used, so that the host is skipped or marked
    /// instead of silently losing them.
    /// </summary>
    private static bool HasOwnLengthLimit(string directive)
    {
        return directive.Equals("hostname", StringComparison.OrdinalIgnoreCase)
            || directive.Equals("proxyjump", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A RemoteCommand is as long as what it runs, its doubled percent signs counted once.</summary>
    private static int MeasuredLength(string directive, string value)
    {
        return directive.Equals("remotecommand", StringComparison.OrdinalIgnoreCase)
            ? UnescapePercent(value).Length
            : value.Length;
    }

    private static bool IsRouteDirective(string directive)
    {
        return directive.Equals("proxyjump", StringComparison.OrdinalIgnoreCase)
            || directive.Equals("proxycommand", StringComparison.OrdinalIgnoreCase);
    }

    private const string SshUriScheme = "ssh://";
    private const char TokenIntroducer = '%';
    private const char HostAliasToken = 'h';

    /// <summary>
    /// Expands the OpenSSH <c>HostName</c> tokens Heimdall can honour statically.
    /// Returns false when the value carries a token that needs runtime state, or when the result
    /// is longer than <see cref="MaxHostNameLength"/> (<paramref name="tooLong"/>).
    /// </summary>
    private static bool TryExpandHostNameTokens(string value, string alias, out string expanded, out bool tooLong)
    {
        tooLong = false;
        StringBuilder builder = new StringBuilder();
        for (int index = 0; index < value.Length; index++)
        {
            // Checked inside the loop: every %h repeats the alias, so the result can dwarf the file.
            if (builder.Length > MaxHostNameLength)
            {
                break;
            }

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

        tooLong = builder.Length > MaxHostNameLength;
        expanded = tooLong ? string.Empty : builder.ToString();
        return !tooLong;
    }

    private static IReadOnlyList<OpenSshProxyJumpHop> BuildProxyJumpChain(
        string alias,
        string hostName,
        HostBlockState block,
        RouteTable routes,
        HopCache hopCache,
        PatternRoutes patternRoutes,
        DiagnosticLog diagnostics,
        out bool routeNotUnderstood,
        out bool skipCandidate)
    {
        skipCandidate = false;
        routeNotUnderstood = false;

        // "none" takes the first-match slot but is no value: it disables the keyword.
        var hasProxyCommand = !string.IsNullOrWhiteSpace(block.ProxyCommandValue) && !IsNoneValue(block.ProxyCommandValue);
        if (string.IsNullOrWhiteSpace(block.ProxyJumpValue))
        {
            // A directive written with no value is not "none": what was meant is unknown.
            routeNotUnderstood = block.ProxyJumpValue is not null
                || (block.ProxyCommandValue is not null && !IsNoneValue(block.ProxyCommandValue));
            if (hasProxyCommand)
            {
                diagnostics.AddUnique(new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    block.ProxyCommandLineNumber ?? block.SourceLineNumber,
                    OpenSshDiagnosticCode.ProxyCommandUnsupported,
                    Truncate(block.ProxyCommandValue!)));
            }

            return [];
        }

        // Every exit below that keeps no hop leaves this set, "none" excepted.
        routeNotUnderstood = true;
        if (hasProxyCommand)
        {
            diagnostics.AddUnique(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpMixedWithProxyCommand,
                Truncate(block.ProxyJumpValue)));
            return [];
        }

        if (block.ProxyJumpValue.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            routeNotUnderstood = false;
            return [];
        }

        // Checked first: what follows is repeated for every alias of the block.
        if (block.ProxyJumpValue.Length > MaxProxyJumpValueLength)
        {
            ReportProxyJumpLimit(alias, block, diagnostics);
            return [];
        }

        if (block.ProxyJumpValue.Contains('%', StringComparison.Ordinal))
        {
            diagnostics.AddUnique(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpTokenSubstitution,
                Truncate(block.ProxyJumpValue)));
            return [];
        }

        if (!routes.TryGetHops(block, out var rawHops))
        {
            diagnostics.AddUnique(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpUnrecognizedSyntax,
                Truncate(block.ProxyJumpValue)));
            return [];
        }

        if (rawHops.Count > MaxProxyJumpHops)
        {
            ReportProxyJumpLimit(alias, block, diagnostics);
            return [];
        }

        if (routes.HasCycle(alias, hostName, rawHops))
        {
            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                block.ProxyJumpLineNumber ?? block.SourceLineNumber,
                OpenSshDiagnosticCode.ProxyJumpCycle,
                Truncate(alias)));
            return [];
        }

        var hops = new List<OpenSshProxyJumpHop>(rawHops.Count);
        var hopLineNumber = block.ProxyJumpLineNumber ?? block.SourceLineNumber;
        foreach (var raw in rawHops)
        {
            var settings = hopCache.Get(raw.Host);
            if (settings.HostName is null)
            {
                // A hop host name Heimdall cannot expand: the candidate is skipped, never imported direct.
                skipCandidate = true;
                return [];
            }

            hops.Add(CreateHop(raw, settings, hopLineNumber));
        }

        ReportFlattenedFirstHop(alias, rawHops[0], hopCache, hopLineNumber, diagnostics);

        routeNotUnderstood = false;
        return hops;
    }

    private static void ReportProxyJumpLimit(string alias, HostBlockState block, DiagnosticLog diagnostics)
    {
        diagnostics.Add(new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Warning,
            block.ProxyJumpLineNumber ?? block.SourceLineNumber,
            OpenSshDiagnosticCode.ProxyJumpLimitReached,
            Truncate(alias)));
    }

    /// <summary>
    /// Only the first hop is dialled by its own settings: further along a list, OpenSSH ignores a jump
    /// host's own route, as Heimdall does.
    /// </summary>
    private static void ReportFlattenedFirstHop(
        string alias,
        RawProxyJumpHop first,
        HopCache hopCache,
        int lineNumber,
        DiagnosticLog diagnostics)
    {
        var ownJump = hopCache.Get(first.Host).OwnJump;
        if (!string.IsNullOrWhiteSpace(ownJump) && !IsNoneValue(ownJump))
        {
            // Heimdall chains only the hops written on the target's own ProxyJump: say so instead of
            // importing a route that silently drops the jump host's own gateway.
            diagnostics.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                lineNumber,
                OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened,
                $"{Truncate(alias)} -> {Truncate(first.Host)} -> {Truncate(ownJump)}"));
        }
    }

    /// <summary>
    /// Builds one hop. Precedence for port and user: the value written in the ProxyJump list, then the
    /// hop's first-match settings (its own Host block and the global sections), then port 22.
    /// </summary>
    private static OpenSshProxyJumpHop CreateHop(RawProxyJumpHop raw, HopSettings settings, int lineNumber)
    {
        return new OpenSshProxyJumpHop
        {
            Host = raw.Host,
            HostName = settings.HostName!,
            Port = raw.Port ?? settings.Block.ObtainedPort ?? HostBlockState.DefaultPort,
            User = string.IsNullOrWhiteSpace(raw.User) ? settings.Block.User : raw.User,
            IdentityFile = settings.Block.IdentityFile,
            SourceLineNumber = lineNumber
        };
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

        if (value.StartsWith(SshUriScheme, StringComparison.Ordinal))
        {
            value = value[SshUriScheme.Length..];
            if (value.EndsWith('/'))
            {
                value = value[..^1];
            }

            // ";name=value" parameters are part of the URI grammar, not of the user name.
            if (value.Contains(';', StringComparison.Ordinal))
            {
                return false;
            }
        }

        // No user or host name holds a slash: this is a path, or a scheme OpenSSH does not take here.
        if (value.Contains('/', StringComparison.Ordinal))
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

        if (!TrySplitHostAndPort(hostPort, out string host, out int? port))
        {
            return false;
        }

        hop = new RawProxyJumpHop(host, user, port);
        return true;
    }

    /// <summary>Splits <c>host[:port]</c>; an IPv6 address must be written between brackets.</summary>
    private static bool TrySplitHostAndPort(string value, out string host, out int? port)
    {
        port = null;
        string portText;
        if (value.StartsWith('['))
        {
            var closing = value.IndexOf(']', StringComparison.Ordinal);
            host = closing > 0 ? value[1..closing] : string.Empty;
            if (!System.Net.IPAddress.TryParse(host, out var address)
                || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                return false;
            }

            var rest = value[(closing + 1)..];
            if (rest.Length == 0)
            {
                return true;
            }

            if (rest[0] != ':')
            {
                return false;
            }

            portText = rest[1..];
        }
        else
        {
            var colonIndex = value.IndexOf(':', StringComparison.Ordinal);
            host = colonIndex < 0 ? value : value[..colonIndex];
            if (string.IsNullOrWhiteSpace(host) || host.IndexOfAny(['[', ']']) >= 0)
            {
                return false;
            }

            if (colonIndex < 0)
            {
                return true;
            }

            portText = value[(colonIndex + 1)..];
        }

        if (!int.TryParse(portText, out var parsedPort) || parsedPort is < 1 or > 65535)
        {
            return false;
        }

        port = parsedPort;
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

            // As in OpenSSH, a hash starts a comment only where a word starts: "k#1" is a file name.
            if (current == '#' && !inQuotes && (i == 0 || char.IsWhiteSpace(line[i - 1])))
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

    /// <summary>The names and patterns of a Host line, each quoted or not on its own.</summary>
    private static IReadOnlyList<string> SplitHostPatterns(string value, bool valueWasQuoted)
    {
        // The outer quotes belong to the first and last pattern, not to the line.
        var written = valueWasQuoted ? $"\"{value}\"" : value;

        // A quote left open makes ssh refuse the file; the line is then read as far as it goes.
        return OpenSshWords.TrySplit(written, out var words) ? words : SplitTokens(written);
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

        /// <summary>On a merged block, the position of the section that set ProxyJump or ProxyCommand.</summary>
        public int? ProxySlotOrder { get; set; }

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

        /// <summary>On a merged block, the number of LocalForward lines before the limit applies.</summary>
        public int LocalForwardTotal { get; set; }

        public bool? ForwardX11 { get; set; }

        public string? RemoteCommand { get; set; }

        public List<string> EnvironmentVariables { get; } = [];
    }
}
