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

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Heimdall.Core.Ssh;

/// <summary>
/// Canonical form of a host name for host key lookups. Stored keys are never rewritten: a lookup
/// canonicalizes both the presented host and each stored key's host part on the fly, so
/// <c>WEB01.corp</c>, <c>web01.corp.</c> and <c>web01.corp</c> are one host, as are the spellings
/// of one IPv6 address. Pure and allocation-light; it never touches the network.
/// </summary>
public static class HostKeyHostName
{
    private const string HashedTokenPrefix = "|1|";
    private const string MappedPrefix = "::ffff:";
    private const int StoredKeyCacheLimit = 4096;
    private const int IPv4OctetCount = 4;
    private static int _storedKeyCacheCount;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> StoredKeyCache = new(StringComparer.Ordinal);
    private const int IPv4MaxOctetLength = 3;
    private const int IPv4MaxOctetValue = 255;

    /// <summary>
    /// Canonical spelling of <paramref name="host"/>. A hashed known_hosts token is returned
    /// verbatim. An IPv6 literal (with or without brackets) is formatted as RFC 5952 text, an
    /// IPv4-mapped address folds to its dotted IPv4 form and a zone id is kept verbatim. A strict
    /// dotted IPv4 address is kept as written. Any other text is an opaque name: ASCII letters
    /// are lowercased (nothing else, no IDN or normalization form) and exactly one trailing dot
    /// is dropped unless the name ends with two dots.
    /// </summary>
    public static string Canonicalize(string host)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (IsHashedToken(host))
        {
            return host;
        }

        string trimmed = host.Trim(' ', '\t', '\r', '\n');
        if (trimmed.Length > 2
            && trimmed[0] == '['
            && trimmed[^1] == ']'
            && TryCanonicalizeIPv6(trimmed[1..^1], out string wrapped))
        {
            return wrapped;
        }

        if (TryCanonicalizeIPv6(trimmed, out string ipv6))
        {
            return ipv6;
        }

        if (IsStrictIPv4(trimmed))
        {
            return trimmed;
        }

        return CanonicalizeName(trimmed);
    }

    /// <summary>The trust-store key of the canonical spelling of <paramref name="host"/>.</summary>
    public static string CanonicalKey(string host, int port)
        => HostKeyFormats.MakeKey(Canonicalize(host), port);

    /// <summary>
    /// The canonical form of a stored <c>host:port</c> key. A key that cannot be parsed and a
    /// hashed known_hosts key (its token cannot be rebuilt from a name) are returned verbatim.
    /// </summary>
    public static string CanonicalKeyOfStored(string hostPortKey)
    {
        ArgumentNullException.ThrowIfNull(hostPortKey);

        // Stored keys are immutable strings and a lookup canonicalizes every stored key: the
        // result is memoized in a bounded cache (cleared when it is full).
        if (StoredKeyCache.TryGetValue(hostPortKey, out string? cached))
        {
            return cached;
        }

        string canonical = ComputeCanonicalKeyOfStored(hostPortKey);
        if (StoredKeyCache.TryAdd(hostPortKey, canonical)
            && Interlocked.Increment(ref _storedKeyCacheCount) > StoredKeyCacheLimit)
        {
            StoredKeyCache.Clear();
            Interlocked.Exchange(ref _storedKeyCacheCount, 0);
        }

        return canonical;
    }

    private static string ComputeCanonicalKeyOfStored(string hostPortKey)
    {
        if (HostKeyFormats.TryParseKey(hostPortKey, out string host, out int port))
        {
            return IsHashedToken(host) ? hostPortKey : CanonicalKey(host, port);
        }

        // A pin stored under a bracketed host name ("[2001:db8::1]") has the key
        // "[[2001:db8::1]]:22", which the plain parser rejects.
        if (hostPortKey.StartsWith("[[", StringComparison.Ordinal))
        {
            int closing = hostPortKey.LastIndexOf("]:", StringComparison.Ordinal);
            if (closing > 1
                && int.TryParse(hostPortKey[(closing + 2)..], out int bracketedPort)
                && bracketedPort is >= 1 and <= 65535)
            {
                return CanonicalKey(hostPortKey[1..closing], bracketedPort);
            }
        }

        return hostPortKey;
    }

    /// <summary>
    /// Every spelling under which a stored hashed token or a revocation pattern may have been
    /// written for <paramref name="host"/>: the host as given, its ASCII-lowercased form (OpenSSH
    /// hashes the lowercased name), the canonical form, the canonical DNS name with its trailing
    /// dot, and the IPv4-mapped IPv6 form of a dotted IPv4 address. Distinct, in that order.
    /// </summary>
    public static IReadOnlyList<string> MatchSpellings(string host)
    {
        ArgumentNullException.ThrowIfNull(host);

        var spellings = new List<string> { host };
        if (IsHashedToken(host))
        {
            return spellings;
        }

        void AddDistinct(string candidate)
        {
            if (candidate.Length > 0 && !spellings.Contains(candidate, StringComparer.Ordinal))
            {
                spellings.Add(candidate);
            }
        }

        AddDistinct(AsciiLower(host));
        string canonical = Canonicalize(host);
        AddDistinct(canonical);
        if (!canonical.Contains(':', StringComparison.Ordinal))
        {
            AddDistinct(canonical + ".");
        }

        if (IsStrictIPv4(canonical))
        {
            AddDistinct(MappedPrefix + canonical);
        }

        return spellings;
    }

    /// <summary>
    /// Canonicalizes every plain host token of a comma-separated OpenSSH host pattern list
    /// (negation marks, wildcards, hashed tokens and ports are preserved), so a revocation
    /// written under one spelling can be compared with a connection under another.
    /// </summary>
    public static string CanonicalizePatternList(string patternList)
    {
        ArgumentNullException.ThrowIfNull(patternList);

        var tokens = new List<string>();
        foreach (string rawToken in patternList.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string token = rawToken.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            bool negated = token[0] == '!';
            string pattern = negated ? token[1..] : token;
            tokens.Add((negated ? "!" : string.Empty) + CanonicalizePattern(pattern));
        }

        return string.Join(',', tokens);
    }

    private static string CanonicalizePattern(string pattern)
    {
        if (pattern.Length == 0
            || IsHashedToken(pattern)
            || pattern.Contains('*', StringComparison.Ordinal)
            || pattern.Contains('?', StringComparison.Ordinal))
        {
            return pattern;
        }

        if (pattern[0] == '[')
        {
            int closing = pattern.IndexOf(']', StringComparison.Ordinal);
            return closing > 1
                ? "[" + Canonicalize(pattern[1..closing]) + pattern[closing..]
                : pattern;
        }

        return Canonicalize(pattern);
    }

    private static bool IsHashedToken(string host)
        => host.StartsWith(HashedTokenPrefix, StringComparison.Ordinal);

    private static bool TryCanonicalizeIPv6(string text, out string canonical)
    {
        canonical = string.Empty;

        int zoneStart = text.IndexOf('%', StringComparison.Ordinal);
        string address = zoneStart >= 0 ? text[..zoneStart] : text;
        string zone = zoneStart >= 0 ? text[zoneStart..] : string.Empty;
        if (zone.Length == 1 || address.IndexOf(':', StringComparison.Ordinal) < 0)
        {
            return false;
        }

        foreach (char c in address)
        {
            if (!Uri.IsHexDigit(c) && c != ':' && c != '.')
            {
                return false;
            }
        }

        if (!IPAddress.TryParse(address, out IPAddress? parsed)
            || parsed.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        canonical = zone.Length == 0 && parsed.IsIPv4MappedToIPv6
            ? parsed.MapToIPv4().ToString()
            : parsed.ToString() + zone;
        return true;
    }

    private static bool IsStrictIPv4(string text)
    {
        string[] octets = text.Split('.');
        if (octets.Length != IPv4OctetCount)
        {
            return false;
        }

        foreach (string octet in octets)
        {
            if (octet.Length is 0 or > IPv4MaxOctetLength
                || (octet.Length > 1 && octet[0] == '0'))
            {
                return false;
            }

            int value = 0;
            foreach (char c in octet)
            {
                if (c is < '0' or > '9')
                {
                    return false;
                }

                value = (value * 10) + (c - '0');
            }

            if (value > IPv4MaxOctetValue)
            {
                return false;
            }
        }

        return true;
    }

    private static string CanonicalizeName(string name)
    {
        string lowered = AsciiLower(name);
        return lowered.Length > 1
            && lowered[^1] == '.'
            && !lowered.EndsWith("..", StringComparison.Ordinal)
                ? lowered[..^1]
                : lowered;
    }

    private static string AsciiLower(string text)
    {
        StringBuilder? builder = null;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= 'A' and <= 'Z')
            {
                builder ??= new StringBuilder(text);
                builder[i] = (char)(c + ('a' - 'A'));
            }
        }

        return builder is null ? text : builder.ToString();
    }
}
