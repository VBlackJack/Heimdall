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

using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Heimdall.Core.Ssh;

public static partial class OpenSshConfigParser
{
    /// <summary>Hosts listed from one file, far above a hand-kept config.</summary>
    internal const int MaxImportedHosts = 10_000;

    /// <summary>Jump hosts written on one ProxyJump.</summary>
    internal const int MaxProxyJumpHops = 32;

    /// <summary>Length of one ProxyJump value.</summary>
    internal const int MaxProxyJumpValueLength = 4096;

    /// <summary>LocalForward lines carried by one host, its global sections included.</summary>
    internal const int MaxLocalForwardsPerHost = 256;

    /// <summary>Length of a HostName once its tokens are expanded.</summary>
    internal const int MaxHostNameLength = 255;

    /// <summary>
    /// Length of any other directive value, and of one host name on a Host line. A value inherited by
    /// every host is repeated that many times in what is shown.
    /// </summary>
    internal const int MaxDirectiveValueLength = 1024;

    /// <summary>Diagnostics listed for one file. Those of the Info level stop at half of it.</summary>
    internal const int MaxDiagnostics = 1_000;

    /// <summary>Length kept of a file value quoted in a diagnostic, which can be repeated per host.</summary>
    internal const int MaxDiagnosticTextLength = 256;

    /// <summary>Host patterns that carry a jump host, over the whole file.</summary>
    internal const int MaxRoutePatterns = 256;

    /// <summary>Length of a pattern, or of an alias, that is still matched against the other.</summary>
    internal const int MaxMatchedNameLength = 256;

    /// <summary>Comparison steps spent matching Host patterns, over one whole parse.</summary>
    internal const long PatternWorkBudget = 50_000_000;

    private const string TruncationMark = "...";

    private static string Truncate(string value)
    {
        return value.Length <= MaxDiagnosticTextLength
            ? value
            : value[..MaxDiagnosticTextLength] + TruncationMark;
    }

    /// <summary>The diagnostics of one parse, in order, with a constant-time duplicate test.</summary>
    private sealed class DiagnosticLog : ICollection<OpenSshImportDiagnostic>
    {
        private readonly List<OpenSshImportDiagnostic> _items = [];
        private readonly HashSet<OpenSshImportDiagnostic> _seen = [];
        private OpenSshImportDiagnostic? _leftOut;

        /// <summary>The diagnostics kept, and a last line when some were left out.</summary>
        public IReadOnlyList<OpenSshImportDiagnostic> Items => _leftOut is null ? _items : [.. _items, _leftOut];

        public int Count => _items.Count;

        public bool IsReadOnly => false;

        public void Add(OpenSshImportDiagnostic item)
        {
            // Infos stop first, so that a flood of them leaves room for the warnings.
            var room = item.Level == OpenSshDiagnosticLevel.Warning ? MaxDiagnostics : MaxDiagnostics / 2;
            if (_items.Count >= room)
            {
                _leftOut ??= new OpenSshImportDiagnostic(
                    OpenSshDiagnosticLevel.Warning,
                    item.LineNumber,
                    OpenSshDiagnosticCode.DiagnosticLimitReached);
                return;
            }

            AddAlways(item);
        }

        /// <summary>For the warnings saying that a limit of the whole file was reached, one of each.</summary>
        public void AddAlways(OpenSshImportDiagnostic item)
        {
            _items.Add(item);
            _seen.Add(item);
        }

        /// <summary>
        /// Adds a diagnostic unless an identical one is already present. The same unusable HostName is
        /// reached once as a candidate and once for every chain that jumps through it.
        /// </summary>
        public void AddUnique(OpenSshImportDiagnostic item)
        {
            if (!_seen.Contains(item))
            {
                Add(item);
            }
        }

        public void Clear()
        {
            _items.Clear();
            _seen.Clear();
            _leftOut = null;
        }

        public bool Contains(OpenSshImportDiagnostic item) => _seen.Contains(item);

        public void CopyTo(OpenSshImportDiagnostic[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

        public bool Remove(OpenSshImportDiagnostic item) => throw new NotSupportedException();

        public IEnumerator<OpenSshImportDiagnostic> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// Merges the sections that apply to one host the way OpenSSH does: the host's own block plus every
    /// global section, in file order. For a single-value keyword the first value obtained wins, so a
    /// <c>Host *</c> block written before the specific block overrides it. <c>LocalForward</c> accumulates
    /// across sections; <c>SetEnv</c> comes from the first section that carries any.
    /// </summary>
    /// <remarks>
    /// The global sections are merged once, from the start up to each position and from each position to
    /// the end: a file made of thousands of <c>Host *</c> blocks would otherwise be walked for every host.
    /// </remarks>
    private sealed class GlobalSections
    {
        private readonly IReadOnlyList<HostBlockState> _sections;
        private readonly int[] _orders;
        private readonly HostBlockState[] _before;
        private readonly HostBlockState[] _after;
        private readonly int[] _forwardsBefore;
        private readonly List<string> _forwards = [];
        private readonly int _firstDynamic = -1;
        private readonly int _firstRemote = -1;
        private bool _extrasReported;

        public GlobalSections(IReadOnlyList<HostBlockState> sections)
        {
            _sections = sections;
            var count = sections.Count;
            _orders = new int[count];
            _before = new HostBlockState[count + 1];
            _after = new HostBlockState[count + 1];
            _forwardsBefore = new int[count + 1];

            _before[0] = new HostBlockState(0, []);
            for (var index = 0; index < count; index++)
            {
                var section = sections[index];
                _orders[index] = section.Order;
                _before[index + 1] = new HostBlockState(0, []);
                Fill(_before[index + 1], _before[index]);
                Fill(_before[index + 1], section);
                _forwards.AddRange(section.LocalForwards);
                _forwardsBefore[index + 1] = _forwards.Count;

                if (_firstDynamic < 0 && section.DynamicForwardPort is not null)
                {
                    _firstDynamic = index;
                }

                if (_firstRemote < 0 && section.RemoteForwardBindPort is not null)
                {
                    _firstRemote = index;
                }
            }

            _after[count] = new HostBlockState(0, []);
            for (var index = count - 1; index >= 0; index--)
            {
                _after[index] = new HostBlockState(0, []);
                Fill(_after[index], sections[index]);
                Fill(_after[index], _after[index + 1]);
            }
        }

        /// <summary>A null block resolves the global sections alone (a jump host with no Host block).</summary>
        /// <remarks>The LocalForward lines are left to <see cref="ForwardsOf"/>.</remarks>
        public HostBlockState Resolve(HostBlockState? block, DiagnosticLog diagnostics)
        {
            var position = 0;
            if (block is not null)
            {
                var found = Array.BinarySearch(_orders, block.Order);
                position = found >= 0 ? found : ~found;
            }

            var merged = new HostBlockState(block?.SourceLineNumber ?? 0, block?.Aliases ?? []);
            Fill(merged, _before[position]);
            if (block is not null)
            {
                Fill(merged, block);
            }

            Fill(merged, _after[position]);
            merged.LocalForwardTotal = _forwards.Count + (block?.LocalForwards.Count ?? 0);
            ReportExtraForwards(block, position, diagnostics);
            return merged;
        }

        /// <summary>
        /// The LocalForward lines of one host, its own block at its place among the global sections.
        /// Built only for a host that is listed: a file can hold far more blocks than that.
        /// </summary>
        public List<string> ForwardsOf(HostBlockState block)
        {
            var found = Array.BinarySearch(_orders, block.Order);
            var split = _forwardsBefore[found >= 0 ? found : ~found];
            var own = block.LocalForwards;
            var forwards = new List<string>();
            AddUpToLimit(forwards, _forwards, 0, split);
            AddUpToLimit(forwards, own, 0, own.Count);
            AddUpToLimit(forwards, _forwards, split, _forwards.Count);
            return forwards;
        }

        private static void AddUpToLimit(List<string> target, List<string> source, int start, int end)
        {
            for (var index = start; index < end && target.Count < MaxLocalForwardsPerHost; index++)
            {
                target.Add(source[index]);
            }
        }

        private static void Fill(HostBlockState merged, HostBlockState section)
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
                merged.ProxySlotOrder = section.ProxySlotOrder ?? section.Order;
            }

            merged.DynamicForwardPort ??= section.DynamicForwardPort;
            if (merged.RemoteForwardBindPort is null && section.RemoteForwardBindPort is not null)
            {
                merged.RemoteForwardBindPort = section.RemoteForwardBindPort;
                merged.RemoteForwardLocalPort = section.RemoteForwardLocalPort;
                merged.RemoteForwardLineNumber = section.RemoteForwardLineNumber;
                merged.RemoteForwardValue = section.RemoteForwardValue;
            }

            if (merged.EnvironmentVariables.Count == 0)
            {
                merged.EnvironmentVariables.AddRange(section.EnvironmentVariables);
            }
        }

        /// <summary>
        /// Reports every DynamicForward and RemoteForward that loses to an earlier one. The first host
        /// reports all the losing global sections; a later host can only add its own block, or the first
        /// global forward when its block comes before it.
        /// </summary>
        private void ReportExtraForwards(HostBlockState? block, int position, DiagnosticLog diagnostics)
        {
            var extras = new List<(int Order, bool IsRemote, HostBlockState Section)>();
            if (!_extrasReported)
            {
                _extrasReported = true;
                for (var index = 0; index < _sections.Count; index++)
                {
                    var section = _sections[index];
                    if (section.DynamicForwardPort is not null && index != _firstDynamic)
                    {
                        extras.Add((section.Order, false, section));
                    }

                    if (section.RemoteForwardBindPort is not null && index != _firstRemote)
                    {
                        extras.Add((section.Order, true, section));
                    }
                }
            }

            if (block?.DynamicForwardPort is not null && _firstDynamic >= 0)
            {
                var loser = _firstDynamic < position ? block : _sections[_firstDynamic];
                extras.Add((loser.Order, false, loser));
            }

            if (block?.RemoteForwardBindPort is not null && _firstRemote >= 0)
            {
                var loser = _firstRemote < position ? block : _sections[_firstRemote];
                extras.Add((loser.Order, true, loser));
            }

            foreach (var (_, isRemote, section) in extras.OrderBy(e => e.Order).ThenBy(e => e.IsRemote))
            {
                diagnostics.AddUnique(isRemote
                    ? new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Info,
                        section.RemoteForwardLineNumber ?? section.SourceLineNumber,
                        OpenSshDiagnosticCode.RemoteForwardExtraIgnored,
                        DescribeBlockValue(section, section.RemoteForwardValue ?? string.Empty))
                    : new OpenSshImportDiagnostic(
                        OpenSshDiagnosticLevel.Info,
                        section.DynamicForwardLineNumber ?? section.SourceLineNumber,
                        OpenSshDiagnosticCode.DynamicForwardExtraIgnored,
                        DescribeBlockValue(section, section.DynamicForwardValue ?? string.Empty)));
            }
        }
    }

    /// <summary>
    /// A Host line that applies to names its block is not listed for (a pattern, or a host listed
    /// earlier), and the jump host it gives to the names it matches.
    /// </summary>
    private sealed class PatternSection
    {
        // Names written out cost one lookup each: only the patterns are matched and counted, so a
        // line grouping hundreds of hosts is an ordinary line.
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _excludedNames = new(StringComparer.Ordinal);
        private readonly List<string> _patterns = [];
        private readonly List<string> _excludedPatterns = [];

        public PatternSection(int order, int lineNumber, IReadOnlyList<string> tokens)
        {
            Order = order;
            LineNumber = lineNumber;
            foreach (var token in tokens)
            {
                var excluded = token.StartsWith('!');
                var text = excluded ? token[1..] : token;
                if (text.Contains('*') || text.Contains('?'))
                {
                    (excluded ? _excludedPatterns : _patterns).Add(text);
                    HasLongPattern |= text.Length > MaxMatchedNameLength;
                }
                else
                {
                    (excluded ? _excludedNames : _names).Add(text);
                }
            }
        }

        public int Order { get; }

        public int LineNumber { get; }

        public int PatternCount => _patterns.Count + _excludedPatterns.Count;

        public bool HasLongPattern { get; }

        /// <summary>The first ProxyJump or ProxyCommand value of the block, "none" included.</summary>
        public string? Jump { get; private set; }

        public void Take(string value) => Jump ??= value;

        /// <summary>A spent <paramref name="work"/> budget makes the answer meaningless.</summary>
        public bool Matches(string alias, ref long work)
        {
            if (_excludedNames.Contains(alias))
            {
                return false;
            }

            foreach (var pattern in _excludedPatterns)
            {
                if (Glob(pattern, alias, ignoreCase: false, ref work))
                {
                    return false;
                }
            }

            if (_names.Contains(alias))
            {
                return true;
            }

            foreach (var pattern in _patterns)
            {
                if (Glob(pattern, alias, ignoreCase: true, ref work))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The <c>*</c> and <c>?</c> matching of ssh_config(5), without recursion.</summary>
        private static bool Glob(
            ReadOnlySpan<char> pattern,
            ReadOnlySpan<char> name,
            bool ignoreCase,
            ref long work)
        {
            int p = 0, n = 0, star = -1, resume = 0;
            while (n < name.Length)
            {
                if (--work <= 0)
                {
                    return false;
                }

                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    resume = n;
                }
                else if (p < pattern.Length
                    && (pattern[p] == '?'
                        || pattern[p] == name[n]
                        || (ignoreCase && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))))
                {
                    p++;
                    n++;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    n = ++resume;
                }
                else
                {
                    return false;
                }
            }

            while (p < pattern.Length && pattern[p] == '*')
            {
                p++;
            }

            return p == pattern.Length;
        }
    }

    /// <summary>Those Host lines, in file order.</summary>
    private sealed class PatternRoutes
    {
        private readonly List<PatternSection> _sections = [];
        private long _work = PatternWorkBudget;

        /// <summary>
        /// Returns the section to fill for a Host line, or null when every name it applies to got a
        /// block of its own (<paramref name="ownAliases"/> of them).
        /// </summary>
        public PatternSection? Open(IReadOnlyList<string> tokens, int ownAliases, int order, int lineNumber)
        {
            if (tokens.Count(token => !token.StartsWith('!')) <= ownAliases)
            {
                return null;
            }

            var section = new PatternSection(order, lineNumber, tokens);
            _sections.Add(section);
            return section;
        }

        /// <summary>
        /// Called once the file is read: <see cref="JumpFor"/> runs for every host, and a file can hold
        /// any number of pattern blocks that set no jump host.
        /// </summary>
        public void DropSectionsWithoutJump() => _sections.RemoveAll(section => section.Jump is null);

        /// <summary>The line of the first section a limit kept from being matched, or null.</summary>
        public int? LimitLineNumber { get; private set; }

        /// <summary>
        /// The jump host a pattern block gives to <paramref name="alias"/> before the section found at
        /// <paramref name="slotOrder"/> sets one, or null. Past the matching limits the answer is a
        /// jump host that is not <paramref name="certain"/>, so that the user is warned rather than the
        /// route lost.
        /// </summary>
        public string? JumpFor(string alias, int? slotOrder, out bool certain)
        {
            certain = true;
            var patterns = 0;
            foreach (var section in _sections)
            {
                if (section.Order >= (slotOrder ?? int.MaxValue))
                {
                    break;
                }

                patterns += section.PatternCount;
                var matched = false;
                var tooLarge = --_work <= 0
                    || patterns > MaxRoutePatterns
                    || alias.Length > MaxMatchedNameLength
                    || section.HasLongPattern;
                if (!tooLarge)
                {
                    matched = section.Matches(alias, ref _work);
                    tooLarge = _work <= 0;
                }

                if (tooLarge)
                {
                    certain = false;
                    LimitLineNumber ??= section.LineNumber;
                    return section.Jump;
                }

                if (matched)
                {
                    // The first match wins, so "none" ends the search.
                    return IsNoneValue(section.Jump) ? null : section.Jump;
                }
            }

            return null;
        }
    }

    /// <summary>What a name used as a jump host stands for, whatever host jumps through it.</summary>
    private sealed record HopSettings(string? HostName, HostBlockState Block, string? OwnJump);

    /// <summary>
    /// Resolves each jump host once per name: thousands of hosts usually go through the same ones.
    /// </summary>
    private sealed class HopCache(
        IReadOnlyDictionary<string, HostBlockState> blockByAlias,
        HostBlockState globalOnly,
        PatternRoutes patternRoutes)
    {
        // Ordinal: the written case reaches the host name, and negated patterns are case-sensitive.
        private readonly Dictionary<string, HopSettings> _settings = new(StringComparer.Ordinal);

        /// <summary>A null <see cref="HopSettings.HostName"/> means the name cannot be expanded.</summary>
        public HopSettings Get(string name)
        {
            if (!_settings.TryGetValue(name, out var settings))
            {
                var block = blockByAlias.TryGetValue(name, out var found) ? found : globalOnly;
                var hostName = name;
                if (!string.IsNullOrWhiteSpace(block.HostName))
                {
                    hostName = TryExpandHostNameTokens(block.HostName, name, out var expanded, out _) ? expanded : null;
                }

                // A ProxyCommand is a route of the jump host's own too, and it is dropped the same way.
                var ownJump = patternRoutes.JumpFor(name, block.ProxySlotOrder, out _)
                    ?? block.ProxyJumpValue
                    ?? block.ProxyCommandValue;
                settings = new HopSettings(hostName, block, ownJump);
                _settings[name] = settings;
            }

            return settings;
        }
    }

    /// <summary>
    /// The jump routes of a file: each distinct ProxyJump is parsed once, and the loops of the whole file are
    /// found once, so a long chain costs neither stack depth nor one walk per host.
    /// </summary>
    private sealed class RouteTable
    {
        // Keyed by the value: every host inheriting a ProxyJump has a resolved block of its own.
        private readonly Dictionary<(string Value, bool Quoted), IReadOnlyList<RawProxyJumpHop>?> _hops = [];
        private readonly Dictionary<string, int> _nameNodes = new(StringComparer.OrdinalIgnoreCase);
        private readonly int[] _component;

        public RouteTable(IReadOnlyDictionary<string, HostBlockState> blockByAlias, CancellationToken cancellationToken)
        {
            BlockByAlias = blockByAlias;

            // The graph has one node per alias and one per block: alias -> its block -> the aliases the
            // block jumps through. A block shared by many aliases then holds its hop list only once.
            var edges = new List<List<int>>();
            var blockNodes = new Dictionary<HostBlockState, int>();
            foreach (var alias in blockByAlias.Keys)
            {
                _nameNodes[alias] = edges.Count;
                edges.Add([]);
            }

            foreach (var (alias, block) in blockByAlias)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!blockNodes.TryGetValue(block, out var node))
                {
                    node = edges.Count;
                    blockNodes[block] = node;
                    var next = new List<int>();
                    edges.Add(next);
                    // A route past the hop limit is never followed, so it adds no edge.
                    if (TryGetHops(block, out var hops) && hops.Count <= MaxProxyJumpHops)
                    {
                        foreach (var hop in hops)
                        {
                            if (_nameNodes.TryGetValue(hop.Host, out var target))
                            {
                                next.Add(target);
                            }
                        }
                    }
                }

                edges[_nameNodes[alias]].Add(node);
            }

            _component = StronglyConnectedComponents(edges, cancellationToken);
        }

        public IReadOnlyDictionary<string, HostBlockState> BlockByAlias { get; }

        public bool TryGetHops(HostBlockState block, [NotNullWhen(true)] out IReadOnlyList<RawProxyJumpHop>? hops)
        {
            var value = block.ProxyJumpValue;
            if (string.IsNullOrWhiteSpace(value)
                || value.Length > MaxProxyJumpValueLength
                || value.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                hops = null;
                return false;
            }

            var key = (value, block.ProxyJumpWasQuoted);
            if (!_hops.TryGetValue(key, out hops))
            {
                hops = TryParseProxyJump(value, block.ProxyJumpWasQuoted, out var parsed) ? parsed : null;
                _hops[key] = hops;
            }

            return hops is not null;
        }

        public bool HasCycle(string alias, string hostName, IReadOnlyList<RawProxyJumpHop> rawHops)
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

                if (BlockByAlias.TryGetValue(hop.Host, out var hopBlock))
                {
                    // An oversized name is refused when the hop is resolved; hashing it per host is not free.
                    if (!string.IsNullOrWhiteSpace(hopBlock.HostName)
                        && hopBlock.HostName.Length <= MaxHostNameLength
                        && !seen.Add(hopBlock.HostName))
                    {
                        return true;
                    }

                    // The host already jumps to this hop, so the hop leads back to the host
                    // exactly when both sit in the same loop.
                    if (_component[_nameNodes[hop.Host]] == _component[_nameNodes[alias]])
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Tarjan's algorithm with an explicit stack: the depth is set by the file.</summary>
        private static int[] StronglyConnectedComponents(List<List<int>> edges, CancellationToken cancellationToken)
        {
            var count = edges.Count;
            var index = new int[count];
            var low = new int[count];
            var component = new int[count];
            var onStack = new bool[count];
            var stack = new Stack<int>();
            var frames = new Stack<(int Node, int Edge)>();
            var nextIndex = 1;
            var components = 0;

            for (var root = 0; root < count; root++)
            {
                if (index[root] != 0)
                {
                    continue;
                }

                frames.Push((root, 0));
                while (frames.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (node, edge) = frames.Pop();
                    if (edge == 0)
                    {
                        index[node] = low[node] = nextIndex++;
                        stack.Push(node);
                        onStack[node] = true;
                    }

                    if (edge < edges[node].Count)
                    {
                        frames.Push((node, edge + 1));
                        var target = edges[node][edge];
                        if (index[target] == 0)
                        {
                            frames.Push((target, 0));
                        }
                        else if (onStack[target])
                        {
                            low[node] = Math.Min(low[node], index[target]);
                        }

                        continue;
                    }

                    if (low[node] == index[node])
                    {
                        int member;
                        do
                        {
                            member = stack.Pop();
                            onStack[member] = false;
                            component[member] = components;
                        }
                        while (member != node);

                        components++;
                    }

                    if (frames.Count > 0)
                    {
                        var parent = frames.Peek().Node;
                        low[parent] = Math.Min(low[parent], low[node]);
                    }
                }
            }

            return component;
        }
    }
}
