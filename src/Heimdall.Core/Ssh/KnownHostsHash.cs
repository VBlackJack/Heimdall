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

using System.Security.Cryptography;
using System.Text;

namespace Heimdall.Core.Ssh;

public static class KnownHostsHash
{
    private const string HashedTokenPrefix = "|1|";

    /// <summary>
    /// Whether a host token is a hashed known_hosts entry (<c>|1|salt|hash</c>)
    /// rather than a plain host name.
    /// </summary>
    public static bool IsHashedToken(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.StartsWith(HashedTokenPrefix, StringComparison.Ordinal);
    }

    public static bool TryMatches(string hashedHost, string plainHost)
    {
        ArgumentNullException.ThrowIfNull(hashedHost);
        ArgumentNullException.ThrowIfNull(plainHost);

        return TryParse(hashedHost, out var salt, out var expectedHash)
            && CryptographicOperations.FixedTimeEquals(
                ComputeHash(salt, plainHost),
                expectedHash);
    }

    /// <summary>
    /// The texts a hashed known_hosts token of <paramref name="host"/>:<paramref name="port"/> may
    /// have been computed from, one per spelling of the host name: OpenSSH hashes the lowercased
    /// name (bare for port 22, <c>[name]:port</c> otherwise).
    /// </summary>
    public static IReadOnlyList<string> HashedTexts(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);

        var texts = new List<string>();
        foreach (string spelling in HostKeyHostName.MatchSpellings(host))
        {
            texts.Add(port == 22 ? spelling : $"[{spelling}]:{port}");
        }

        return texts;
    }

    /// <summary>
    /// Whether <paramref name="hashedToken"/> is the hash of <paramref name="host"/>:<paramref name="port"/>
    /// under any spelling of the host name. The token is decoded once.
    /// </summary>
    public static bool MatchesHost(string hashedToken, string host, int port)
        => MatchesAny(hashedToken, HashedTexts(host, port));

    /// <summary>Whether <paramref name="hashedToken"/> is the hash of any of <paramref name="plainTexts"/>. The token is decoded once.</summary>
    public static bool MatchesAny(string hashedToken, IReadOnlyList<string> plainTexts)
    {
        ArgumentNullException.ThrowIfNull(hashedToken);
        ArgumentNullException.ThrowIfNull(plainTexts);

        if (!TryParse(hashedToken, out var salt, out var expectedHash))
        {
            return false;
        }

        foreach (string text in plainTexts)
        {
            if (CryptographicOperations.FixedTimeEquals(ComputeHash(salt, text), expectedHash))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryParse(string hashedHost, out byte[] salt, out byte[] hash)
    {
        salt = [];
        hash = [];

        var parts = hashedHost.Split('|');
        if (parts.Length != 4 || parts[0].Length != 0 || parts[1] != "1")
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
            return salt.Length > 0 && hash.Length == 20;
        }
        catch (FormatException)
        {
            salt = [];
            hash = [];
            return false;
        }
    }

    private static byte[] ComputeHash(byte[] salt, string plainHost)
        => HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(plainHost));
}
