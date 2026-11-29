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
using System.Text.RegularExpressions;

namespace Heimdall.Ssh;

/// <summary>Where the list of inspected <c>authorized_keys</c> files came from.</summary>
public enum AuthorizedKeysFileSource
{
    /// <summary>The effective configuration could not be read: the default files are inspected.</summary>
    Default,

    /// <summary>The list comes from the server's effective <c>AuthorizedKeysFile</c> setting.</summary>
    Effective,

    /// <summary>The server's setting points outside the user's home: the default files are inspected instead.</summary>
    EffectiveUnsupported,

    /// <summary>The server's setting is <c>none</c>: no file is read by sshd.</summary>
    Disabled
}

/// <summary>The files (relative to the remote home directory) a scan, an add or a revoke works on.</summary>
/// <param name="RelativePaths">Paths relative to the remote home, for example <c>.ssh/authorized_keys</c>. The first one receives new keys.</param>
/// <param name="Source">Where the list came from.</param>
public sealed record AuthorizedKeysFileSet(IReadOnlyList<string> RelativePaths, AuthorizedKeysFileSource Source)
{
    private readonly IReadOnlyList<string>? _displayPaths;

    /// <summary>
    /// The same paths as they may be shown or exported: a <c>%u</c> of the server's setting stays unexpanded, so the
    /// remote user name never appears. Defaults to <see cref="RelativePaths"/>.
    /// </summary>
    public IReadOnlyList<string> DisplayPaths
    {
        get => _displayPaths ?? RelativePaths;
        init => _displayPaths = value;
    }

    /// <summary>The files inspected when the effective configuration cannot be used.</summary>
    public static AuthorizedKeysFileSet Default { get; } = new(
        [AuthorizedKeysFileResolver.DefaultPrimaryPath, AuthorizedKeysFileResolver.DefaultSecondaryPath],
        AuthorizedKeysFileSource.Default);

    /// <summary>The file new keys are written to, or <see langword="null"/> when sshd reads no file.</summary>
    public string? PrimaryPath => RelativePaths.Count > 0 ? RelativePaths[0] : null;
}

/// <summary>
/// Resolves which <c>authorized_keys</c> files the remote sshd really reads for the connecting user, and parses the
/// answer. Everything the remote side receives is fixed text: nothing is interpolated from the application.
/// </summary>
public static class AuthorizedKeysFileResolver
{
    /// <summary>The default file new keys go to when nothing else is known.</summary>
    public const string DefaultPrimaryPath = ".ssh/authorized_keys";

    /// <summary>The legacy secondary file OpenSSH also reads by default on older releases.</summary>
    public const string DefaultSecondaryPath = ".ssh/authorized_keys2";

    internal const string ContextMarker = "HEIMDALL_AK_CTX";

    /// <summary>Largest number of file patterns honoured from the <c>AuthorizedKeysFile</c> setting.</summary>
    internal const int MaxFilePatterns = 4;

    private static readonly Regex SafeRelativePath = new(
        "^[A-Za-z0-9._@+-]+(/[A-Za-z0-9._@+-]+)*\\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// The resolver script. It never uses sudo: it asks the plain sshd binary for its effective settings with all three
    /// connection keys taken from the session, and prints the connection context first.
    /// </summary>
    internal const string ResolveScript =
        "p=; for c in /usr/sbin/sshd /usr/local/sbin/sshd /sbin/sshd; do [ -x \"$c\" ] && { p=$c; break; }; done; " +
        "u=$(id -un); i=$(id -u); set -- $SSH_CONNECTION; " +
        "printf 'HEIMDALL_AK_CTX\\t%s\\t%s\\t%s\\t%s\\n' \"$HOME\" \"$u\" \"$i\" \"$4\"; " +
        "case \"$u$1\" in ''|*[!A-Za-z0-9._@:-]*) exit 0;; esac; " +
        "[ -n \"$p\" ] || exit 0; " +
        "t=; command -v timeout >/dev/null 2>&1 && t=\"timeout 10\"; " +
        "$t \"$p\" -T -C \"user=$u,host=$1,addr=$1\" </dev/null 2>/dev/null | grep -iE '^(authorizedkeysfile|port) '";

    /// <summary>The command to run over SSH: the script is sent base64-encoded so the remote login shell does not matter.</summary>
    internal static string ResolveCommand { get; } =
        $"printf '%s' '{Convert.ToBase64String(Encoding.UTF8.GetBytes(ResolveScript))}' | base64 -d | sh";

    /// <summary>Returns <see langword="true"/> when <paramref name="relativePath"/> is a plain path below the remote home.</summary>
    public static bool IsSafeRelativePath(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || !SafeRelativePath.IsMatch(relativePath))
        {
            return false;
        }

        foreach (string segment in relativePath.Split('/'))
        {
            if (segment is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Turns the output of <see cref="ResolveCommand"/> into the file set to inspect. Any answer that is not clearly
    /// usable falls back to the default files.
    /// </summary>
    public static AuthorizedKeysFileSet Parse(string? resolverOutput)
    {
        if (string.IsNullOrWhiteSpace(resolverOutput))
        {
            return AuthorizedKeysFileSet.Default;
        }

        string? home = null;
        string? user = null;
        string? uid = null;
        string? serverPort = null;
        string? settingValue = null;
        var ports = new HashSet<string>(StringComparer.Ordinal);

        foreach (string rawLine in resolverOutput.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.TrimEnd();
            if (line.StartsWith(ContextMarker + "\t", StringComparison.Ordinal))
            {
                string[] fields = line.Split('\t');
                if (fields.Length >= 5 && home is null)
                {
                    home = fields[1];
                    user = fields[2];
                    uid = fields[3];
                    serverPort = fields[4];
                }

                continue;
            }

            if (settingValue is null
                && line.StartsWith("authorizedkeysfile ", StringComparison.OrdinalIgnoreCase))
            {
                settingValue = line["authorizedkeysfile ".Length..].Trim();
                continue;
            }

            if (line.StartsWith("port ", StringComparison.OrdinalIgnoreCase))
            {
                ports.Add(line["port ".Length..].Trim());
            }
        }

        if (home is null || user is null || uid is null || string.IsNullOrEmpty(serverPort)
            || settingValue is null || settingValue.Length == 0)
        {
            return AuthorizedKeysFileSet.Default;
        }

        // The answer must describe the sshd instance that served this very session.
        if (!ports.Contains(serverPort))
        {
            return AuthorizedKeysFileSet.Default;
        }

        string homeDir = home.TrimEnd('/');
        if (homeDir.Length == 0 || !homeDir.StartsWith('/') || homeDir.Any(static c => char.IsControl(c)))
        {
            return AuthorizedKeysFileSet.Default;
        }

        if (string.Equals(settingValue, "none", StringComparison.OrdinalIgnoreCase))
        {
            return new AuthorizedKeysFileSet([], AuthorizedKeysFileSource.Disabled);
        }

        if (settingValue.Contains('"') || settingValue.Contains('\''))
        {
            return AuthorizedKeysFileSet.Default;
        }

        string[] tokens = settingValue.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens.Length > MaxFilePatterns)
        {
            return AuthorizedKeysFileSet.Default;
        }

        var paths = new List<string>();
        var displays = new List<string>();
        foreach (string token in tokens)
        {
            if (!TryExpand(token, homeDir, user, uid, keepUserToken: false, out string expanded)
                || !TryExpand(token, homeDir, user, uid, keepUserToken: true, out string displayExpanded))
            {
                return AuthorizedKeysFileSet.Default;
            }

            string relative;
            if (expanded.StartsWith('/'))
            {
                if (!expanded.StartsWith(homeDir + "/", StringComparison.Ordinal))
                {
                    return new AuthorizedKeysFileSet(
                        AuthorizedKeysFileSet.Default.RelativePaths,
                        AuthorizedKeysFileSource.EffectiveUnsupported);
                }

                relative = expanded[(homeDir.Length + 1)..];
            }
            else
            {
                relative = expanded;
            }

            if (!IsSafeRelativePath(relative))
            {
                return AuthorizedKeysFileSet.Default;
            }

            string displayRelative = displayExpanded.StartsWith(homeDir + "/", StringComparison.Ordinal)
                ? displayExpanded[(homeDir.Length + 1)..]
                : displayExpanded;
            if (!paths.Contains(relative, StringComparer.Ordinal))
            {
                paths.Add(relative);
                displays.Add(displayRelative);
            }
        }

        return new AuthorizedKeysFileSet(paths, AuthorizedKeysFileSource.Effective) { DisplayPaths = displays };
    }

    /// <summary>Formats the inspected files the way the user sees them (<c>~/path</c>).</summary>
    public static string FormatDisplayPath(string relativePath) => "~/" + relativePath;

    private static bool TryExpand(string token, string home, string user, string uid, bool keepUserToken, out string expanded)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (c != '%')
            {
                sb.Append(c);
                continue;
            }

            if (++i >= token.Length)
            {
                expanded = string.Empty;
                return false;
            }

            switch (token[i])
            {
                case '%':
                    sb.Append('%');
                    break;
                case 'h':
                    sb.Append(home);
                    break;
                case 'u':
                    sb.Append(keepUserToken ? "%u" : user);
                    break;
                case 'U':
                    sb.Append(uid);
                    break;
                default:
                    expanded = string.Empty;
                    return false;
            }
        }

        expanded = sb.ToString();
        return true;
    }
}
