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
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Renci.SshNet;

namespace Heimdall.Ssh;

/// <summary>Structured error categories returned by <see cref="SshAuthorizedKeysService"/>.</summary>
public enum SshAuthorizedKeysErrorCode
{
    None,
    InvalidPublicKey,
    InvalidOptions,
    SymlinkRefused,
    LastKeyProtected,
    RemoteCommandFailed,
    ConnectionFailed,
    KeyNotFound,
    NoAwk,
    InvalidTarget,
    NoRemoteResult,
    FilesDisabled,
    InvalidTargetControlCharacter
}

/// <summary>One parsed key line from a remote <c>~/.ssh/authorized_keys</c> file.</summary>
public sealed record AuthorizedKeyEntry(
    int LineNumber,
    string Options,
    string KeyType,
    string KeyBase64,
    string Fingerprint,
    string Comment,
    string RawLine)
{
    /// <summary>The file (relative to the remote home) the line was read from.</summary>
    public string SourceFile { get; init; } = AuthorizedKeysFileResolver.DefaultPrimaryPath;

    /// <summary>A short localized remark shown next to the file name (for example when sshd may ignore the file).</summary>
    public string? FileNote { get; init; }

    /// <summary>
    /// The file path as it may be shown or exported: a <c>%u</c> in the server's setting stays unexpanded so the remote
    /// user name never appears in a screen or a report. <see langword="null"/> means the same as <see cref="SourceFile"/>.
    /// </summary>
    public string? SourceFileDisplay { get; init; }

    /// <summary>The file path to show, for example <c>~/.ssh/authorized_keys</c>, without any remark.</summary>
    public string DisplayFilePath => AuthorizedKeysFileResolver.FormatDisplayPath(SourceFileDisplay ?? SourceFile);

    /// <summary>The file as shown to the user, for example <c>~/.ssh/authorized_keys</c>.</summary>
    public string DisplayFile => string.IsNullOrEmpty(FileNote)
        ? DisplayFilePath
        : $"{DisplayFilePath} ({FileNote})";
}

/// <summary>Outcome of listing keys from a remote <c>~/.ssh/authorized_keys</c>.</summary>
public sealed record SshAuthorizedKeysListResult(
    bool Success,
    IReadOnlyList<AuthorizedKeyEntry> Entries,
    string? ErrorMessage = null,
    SshAuthorizedKeysErrorCode ErrorCode = SshAuthorizedKeysErrorCode.None)
{
    /// <summary>The classified failure behind a <see cref="SshAuthorizedKeysErrorCode.ConnectionFailed"/>, when one was caught.</summary>
    public SshFailureInfo? Failure { get; init; }

    /// <summary>Files (relative to the remote home) that were inspected; the default file when nothing else is known.</summary>
    public IReadOnlyList<string> InspectedFiles { get; init; } = [AuthorizedKeysFileResolver.DefaultPrimaryPath];

    /// <summary>Where the inspected file list came from.</summary>
    public AuthorizedKeysFileSource FilesSource { get; init; } = AuthorizedKeysFileSource.Default;

    /// <summary>Files that exist but were not read (a symbolic link is never followed).</summary>
    public IReadOnlyList<string> NotInspected { get; init; } = [];
}

/// <summary>Outcome of adding or removing a key in a remote <c>~/.ssh/authorized_keys</c>.</summary>
public sealed record SshAuthorizedKeysMutationResult(
    bool Success,
    bool AlreadyPresent = false,
    string? ErrorMessage = null,
    SshAuthorizedKeysErrorCode ErrorCode = SshAuthorizedKeysErrorCode.None,
    int? ExitStatus = null)
{
    /// <summary>The classified failure behind a <see cref="SshAuthorizedKeysErrorCode.ConnectionFailed"/>, when one was caught.</summary>
    public SshFailureInfo? Failure { get; init; }

    /// <summary>The first authorized_keys file could not be inspected, so nothing was written or removed.</summary>
    public bool PrimaryFileNotInspected { get; init; }

    /// <summary>The key is already there with other options than the requested ones; nothing was written.</summary>
    public bool PresentWithOtherOptions { get; init; }

    /// <summary>Files (relative to the remote home) a line was removed from.</summary>
    public IReadOnlyList<string> RemovedFrom { get; init; } = [];

    /// <summary>Files (display form) that could not be read, so they may still hold a copy of the key.</summary>
    public IReadOnlyList<string> NotInspected { get; init; } = [];

    /// <summary>For a partial replacement: the file (display form) the new line was written to.</summary>
    public string? WrittenToDisplay { get; init; }

    /// <summary>For a partial replacement: the file (display form) where the old line was kept.</summary>
    public string? KeptInDisplay { get; init; }
}

/// <summary>
/// Pure parser and safe remote CRUD manager for OpenSSH <c>~/.ssh/authorized_keys</c>.
/// Enforces Base64 transport (no shell metacharacter interpolation), symlink refusal (<c>-L</c>),
/// atomic <c>mktemp</c> + <c>mv -f</c> replacement, and a non-empty lockout guard.
/// </summary>
public static class SshAuthorizedKeysService
{
    internal const string SymlinkRefusedMarker = "HEIMDALL_AK_SYMLINK";
    internal const string NoAwkMarker = AuthorizedKeysRemovalScript.NoAwkMarker;
    internal const string KeyNotFoundMarker = AuthorizedKeysRemovalScript.KeyNotFoundMarker;
    internal const string LastKeyRefusedMarker = "HEIMDALL_AK_LAST_KEY";
    internal const string KeyAddedMarker = "HEIMDALL_AK_ADDED";
    internal const string KeyExistsMarker = "HEIMDALL_AK_EXISTS";
    internal const string KeyRemovedMarker = "HEIMDALL_AK_REMOVED";
    internal const string KeyReplacedMarker = "HEIMDALL_AK_REPLACED";
    internal const string FileSectionMarker = "HEIMDALL_AK_FILE";
    internal const int MaxOptionsLength = 512;
    private const int MaxRemoteReadBytes = 512 * 1024;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    private static readonly HashSet<string> SupportedKeyTypes = new(StringComparer.Ordinal)
    {
        "ssh-ed25519",
        "ssh-rsa",
        "ssh-dss",
        "ecdsa-sha2-nistp256",
        "ecdsa-sha2-nistp384",
        "ecdsa-sha2-nistp521",
        "sk-ssh-ed25519@openssh.com",
        "sk-ecdsa-sha2-nistp256@openssh.com"
    };

    /// <summary>
    /// Parses OpenSSH <c>authorized_keys</c> text into structured entries, preserving optional
    /// leading restrictions (including quoted values such as <c>from="10.0.0.0/8"</c> and
    /// <c>command="/usr/bin/rrsync /srv"</c>) and computing SHA-256 fingerprints.
    /// </summary>
    public static IReadOnlyList<AuthorizedKeyEntry> ParseLines(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var entries = new List<AuthorizedKeyEntry>();
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i].Trim();
            if (raw.Length == 0 || raw.StartsWith('#'))
            {
                continue;
            }

            if (TryParseSingleLine(raw, i + 1, out var entry) && entry is not null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>Validates optional OpenSSH <c>authorized_keys</c> key options.</summary>
    public static bool TryValidateOptions(string? options, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(options))
        {
            return true;
        }

        string trimmed = options.Trim();
        if (trimmed.Length > MaxOptionsLength)
        {
            return false;
        }

        bool inQuotes = false;
        bool escaped = false;
        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
            {
                return false;
            }

            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (c == '\\' && inQuotes)
            {
                escaped = true;
                continue;
            }

            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                // Unquoted whitespace separates options from the key type in authorized_keys.
                return false;
            }
        }

        if (inQuotes || escaped)
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }

    internal static string BuildListCommand() =>
        "ak=\"$HOME/.ssh/authorized_keys\"; " +
        $"if [ -L \"$ak\" ]; then echo {SymlinkRefusedMarker}; exit 1; fi; " +
        $"if [ -f \"$ak\" ]; then head -c {MaxRemoteReadBytes} \"$ak\"; fi";

    /// <summary>
    /// Builds the listing command for the given file set: one section per file, each introduced by a
    /// <see cref="FileSectionMarker"/> line. A symbolic link as the first file stops everything (as before); a
    /// symbolic link as a later file is reported and never read.
    /// </summary>
    internal static string BuildListCommand(AuthorizedKeysFileSet files, string nonce)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (string.IsNullOrEmpty(nonce) || nonce.Any(static c => !char.IsAsciiHexDigit(c)))
        {
            throw new ArgumentException("The section marker nonce must be hexadecimal.", nameof(nonce));
        }

        // The marker carries a per-call random nonce: a line inside a file can never forge it.
        string marker = $"{FileSectionMarker}_{nonce}";
        var sb = new StringBuilder();
        for (int index = 0; index < files.RelativePaths.Count; index++)
        {
            string relative = RequireSafeRelativePath(files.RelativePaths[index]);
            // A file longer than the read limit is reported, never silently cut: a key past the limit must not be missed.
            string read =
                $"n=$(wc -c < \"$ak\" | tr -d ' \\t'); case $n in ''|*[!0-9]*) echo '{marker} {index} UNREADABLE';; " +
                $"*) if [ \"$n\" -le {MaxRemoteReadBytes} ]; then head -c {MaxRemoteReadBytes} \"$ak\" || {{ echo; echo '{marker} {index} UNREADABLE'; }}; " +
                $"else echo '{marker} {index} TRUNCATED'; fi;; esac; echo; ";
            sb.Append($"ak=\"$HOME/\"{InputValidator.EscapeShellArg(relative)}; ");
            if (index == 0)
            {
                sb.Append($"if [ -L \"$ak\" ]; then echo {SymlinkRefusedMarker}_{nonce}; exit 1; fi; ");
                sb.Append($"echo {marker} {index}; ");
                sb.Append($"if [ -f \"$ak\" ]; then {read}fi; ");
            }
            else
            {
                sb.Append($"if [ -L \"$ak\" ]; then echo '{marker} {index} SYMLINK'; ");
                sb.Append($"elif [ -f \"$ak\" ]; then echo {marker} {index}; {read}fi; ");
            }
        }

        return sb.ToString().TrimEnd();
    }

    internal static string NewListNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    internal static string BuildAddKeyCommand(
        string validatedPublicKeyLine,
        string? validatedOptions,
        IReadOnlyList<string>? files = null)
    {
        string fullLine = string.IsNullOrWhiteSpace(validatedOptions)
            ? validatedPublicKeyLine
            : $"{validatedOptions} {validatedPublicKeyLine}";
        string[] parts = validatedPublicKeyLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string keyIdentity = parts.Length >= 2 ? $"{parts[0]} {parts[1]}" : validatedPublicKeyLine;

        string payloadB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(fullLine));
        string identityB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(keyIdentity));

        if (files is not null)
        {
            return BuildAddKeyCommandForFiles(payloadB64, identityB64, files);
        }

        return
            $"key=$(printf '%s' '{payloadB64}' | base64 -d) && " +
            $"key_id=$(printf '%s' '{identityB64}' | base64 -d) && " +
            "mkdir -p \"$HOME/.ssh\" && chmod 700 \"$HOME/.ssh\" && " +
            "ak=\"$HOME/.ssh/authorized_keys\" && " +
            $"if [ -L \"$ak\" ]; then echo {SymlinkRefusedMarker}; exit 1; fi && " +
            "touch \"$ak\" && chmod 600 \"$ak\" && " +
            $"((grep -Ev '^[[:space:]]*(#|$)' \"$ak\" | grep -Fq -- \"$key_id\") && echo {KeyExistsMarker} || " +
            $"((! [ -s \"$ak\" ] || [ -z \"$(tail -c 1 \"$ak\")\" ] || printf '\\n' >> \"$ak\") && " +
            $"printf '%s\\n' \"$key\" >> \"$ak\" && echo {KeyAddedMarker}))";
    }

    // Adds to the first file; the "already there" check covers every inspected file (a symbolic link among the
    // later ones is skipped, never read).
    private static string BuildAddKeyCommandForFiles(string payloadB64, string identityB64, IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            throw new ArgumentException("At least one authorized_keys file is required.", nameof(files));
        }

        string primary = RequireSafeRelativePath(files[0]);
        int slash = primary.LastIndexOf('/');
        string directory = slash > 0 ? primary[..slash] : string.Empty;
        string prepareDirectory = directory.Length == 0
            ? string.Empty
            : string.Equals(directory, ".ssh", StringComparison.Ordinal)
                ? "mkdir -p \"$HOME/.ssh\" && chmod 700 \"$HOME/.ssh\" && "
                : $"mkdir -p \"$HOME/\"{InputValidator.EscapeShellArg(directory)} && ";

        var others = new StringBuilder();
        for (int index = 1; index < files.Count; index++)
        {
            others.Append($" \"$HOME/\"{InputValidator.EscapeShellArg(RequireSafeRelativePath(files[index]))}");
        }

        return
            $"key=$(printf '%s' '{payloadB64}' | base64 -d) && " +
            $"key_id=$(printf '%s' '{identityB64}' | base64 -d) && " +
            prepareDirectory +
            $"ak=\"$HOME/\"{InputValidator.EscapeShellArg(primary)} && " +
            $"if [ -L \"$ak\" ]; then echo {SymlinkRefusedMarker}; exit 1; fi && " +
            "touch \"$ak\" && chmod 600 \"$ak\" && " +
            "(({ for f in \"$ak\"" + others + "; do if [ -f \"$f\" ] && [ ! -L \"$f\" ]; then " +
            "grep -Ev '^[[:space:]]*(#|$)' \"$f\"; fi; done; } | grep -Fq -- \"$key_id\") " +
            $"&& echo {KeyExistsMarker} || " +
            $"((! [ -s \"$ak\" ] || [ -z \"$(tail -c 1 \"$ak\")\" ] || printf '\\n' >> \"$ak\") && " +
            $"printf '%s\\n' \"$key\" >> \"$ak\" && echo {KeyAddedMarker}))";
    }

    private static string RequireSafeRelativePath(string relativePath)
    {
        if (!AuthorizedKeysFileResolver.IsSafeRelativePath(relativePath))
        {
            throw new ArgumentException("The authorized_keys file path is not usable.", nameof(relativePath));
        }

        return relativePath;
    }

    internal static string BuildRemoveKeyCommand(
        string keyType,
        string keyBase64,
        bool allowRemoveLastKey,
        string? exactRawLine = null,
        string? relativePath = null,
        IReadOnlyList<string>? effectiveOtherFiles = null)
    {
        if (string.IsNullOrWhiteSpace(keyType)
            || !SupportedKeyTypes.Contains(keyType)
            || string.IsNullOrWhiteSpace(keyBase64))
        {
            throw new ArgumentException("Valid key type and base64 blob are required.");
        }

        _ = Convert.FromBase64String(keyBase64);

        // The guard runs on the staged file: refuse to leave authorized_keys without any usable key line.
        string lastKeyGuard = allowRemoveLastKey ? string.Empty : BuildLastKeyGuard(effectiveOtherFiles);

        return AuthorizedKeysRemovalScript.Build(
            keyType,
            keyBase64,
            exactRawLine,
            lastKeyGuard,
            SymlinkRefusedMarker,
            KeyRemovedMarker,
            relativePath);
    }

    // Replaces every line carrying this key in one file by the new restricted line, in one atomic swap.
    internal static string BuildReplaceKeyCommand(
        string keyType,
        string keyBase64,
        string replacementLine,
        string relativePath)
    {
        if (string.IsNullOrWhiteSpace(keyType)
            || !SupportedKeyTypes.Contains(keyType)
            || string.IsNullOrWhiteSpace(keyBase64))
        {
            throw new ArgumentException("Valid key type and base64 blob are required.");
        }

        _ = Convert.FromBase64String(keyBase64);

        return AuthorizedKeysRemovalScript.Build(
            keyType,
            keyBase64,
            exactRawLine: null,
            guardShell: string.Empty,
            SymlinkRefusedMarker,
            KeyReplacedMarker,
            relativePath,
            appendLine: replacementLine);
    }

    // Without other files the text is the historical guard. With other files in the last-key scope (see
    // AuthorizedKeysScopeRules.CountsForLastKey) the key list is only considered empty when none of them holds a
    // non-comment line either.
    private static string BuildLastKeyGuard(IReadOnlyList<string>? effectiveOtherFiles)
    {
        const string stagedHasKey = "if ! grep -Eq '^[[:space:]]*[^[:space:]#]' \"$tmp\"; then ";
        if (effectiveOtherFiles is null || effectiveOtherFiles.Count == 0)
        {
            return stagedHasKey + $"rm -f \"$tmp\"; echo {LastKeyRefusedMarker}; exit 1; fi; ";
        }

        var list = new StringBuilder();
        foreach (string other in effectiveOtherFiles)
        {
            list.Append($" \"$HOME/\"{InputValidator.EscapeShellArg(RequireSafeRelativePath(other))}");
        }

        return stagedHasKey +
               "others=0; for o in" + list + "; do " +
               "if [ -f \"$o\" ] && [ ! -L \"$o\" ] && grep -Eq '^[[:space:]]*[^[:space:]#]' \"$o\"; then others=1; break; fi; done; " +
               "if [ \"$others\" -eq 0 ]; then " +
               $"rm -f \"$tmp\"; echo {LastKeyRefusedMarker}; exit 1; fi; fi; ";
    }

    /// <summary>Connects and reads the remote user's <c>~/.ssh/authorized_keys</c>.</summary>
    public static async Task<SshAuthorizedKeysListResult> ListAsync(
        SshConnectionParams connParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        try
        {
            using var client = await OpenConnectedClientAsync(connParams, hostKeyStore, verifier, ct).ConfigureAwait(false);
            AuthorizedKeysFileSet files = await ResolveFilesAsync(client, ct).ConfigureAwait(false);
            return await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SshAuthorizedKeysListResult(false, [], ex.Message, SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, connParams)
            };
        }
    }

    /// <summary>Validates and appends a public key (with optional restrictions) to remote <c>~/.ssh/authorized_keys</c>.</summary>
    public static async Task<SshAuthorizedKeysMutationResult> AddKeyAsync(
        SshConnectionParams connParams,
        string publicKeyLine,
        string? options,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!SshPublicKeyDeployer.TryValidatePublicKeyLine(publicKeyLine, out string normalizedKey))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Invalid OpenSSH public key line.",
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidPublicKey);
        }

        if (!TryValidateOptions(options, out string normalizedOptions))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Invalid authorized_keys options.",
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidOptions);
        }

        try
        {
            using var client = await OpenConnectedClientAsync(connParams, hostKeyStore, verifier, ct).ConfigureAwait(false);
            AuthorizedKeysFileSet files = await ResolveFilesAsync(client, ct).ConfigureAwait(false);
            if (files.PrimaryPath is null)
            {
                return FilesDisabledMutation();
            }

            var (exitStatus, output, error) = await RunCommandOnClientAsync(
                client,
                BuildAddKeyCommand(normalizedKey, normalizedOptions, files.RelativePaths),
                ct).ConfigureAwait(false);
            return ParseAddResponse(exitStatus, output, error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SshAuthorizedKeysMutationResult(false, ErrorMessage: ex.Message, ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, connParams)
            };
        }
    }

    /// <summary>Atomically removes a matching key from remote <c>~/.ssh/authorized_keys</c>.</summary>
    public static async Task<SshAuthorizedKeysMutationResult> RemoveKeyAsync(
        SshConnectionParams connParams,
        string keyType,
        string keyBase64,
        bool allowRemoveLastKey,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default,
        string? exactRawLine = null,
        string? authorizedKeysFile = null)
    {
        ArgumentNullException.ThrowIfNull(connParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!TryBuildRemoveCommand(
                keyType,
                keyBase64,
                allowRemoveLastKey,
                exactRawLine,
                authorizedKeysFile,
                null,
                out string commandText,
                out SshAuthorizedKeysMutationResult? invalid))
        {
            return invalid!;
        }

        try
        {
            using var client = await OpenConnectedClientAsync(connParams, hostKeyStore, verifier, ct).ConfigureAwait(false);
            if (authorizedKeysFile is not null)
            {
                // The file to work on was named: count the other files the server reads before the last-key guard.
                AuthorizedKeysFileSet files = await ResolveFilesAsync(client, ct).ConfigureAwait(false);
                IReadOnlyList<string>? others = OtherFilesInLastKeyScope(files, authorizedKeysFile);
                if (others is not null
                    && !TryBuildRemoveCommand(
                        keyType,
                        keyBase64,
                        allowRemoveLastKey,
                        exactRawLine,
                        authorizedKeysFile,
                        others,
                        out commandText,
                        out invalid))
                {
                    return invalid!;
                }
            }

            var (exitStatus, output, error) = await RunCommandOnClientAsync(client, commandText, ct).ConfigureAwait(false);
            return WithRemovedFrom(ParseRemoveResponse(exitStatus, output, error), authorizedKeysFile);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SshAuthorizedKeysMutationResult(false, ErrorMessage: ex.Message, ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, connParams)
            };
        }
    }

    private static bool TryBuildRemoveCommand(
        string keyType,
        string keyBase64,
        bool allowRemoveLastKey,
        string? exactRawLine,
        string? authorizedKeysFile,
        IReadOnlyList<string>? effectiveOtherFiles,
        out string commandText,
        out SshAuthorizedKeysMutationResult? failure)
    {
        commandText = string.Empty;
        failure = null;
        try
        {
            commandText = BuildRemoveKeyCommand(
                keyType,
                keyBase64,
                allowRemoveLastKey,
                exactRawLine,
                authorizedKeysFile,
                effectiveOtherFiles);
            return true;
        }
        catch (InvalidRemovalTargetException ex)
        {
            failure = new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: ex.Message,
                ErrorCode: ex.Reason == InvalidRemovalTargetReason.ControlCharacter
                    ? SshAuthorizedKeysErrorCode.InvalidTargetControlCharacter
                    : SshAuthorizedKeysErrorCode.InvalidTarget);
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            failure = new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: ex.Message,
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidPublicKey);
            return false;
        }
    }

    private static bool TryParseSingleLine(string line, int lineNumber, out AuthorizedKeyEntry? entry)
    {
        entry = null;
        int pos = 0;
        string options = string.Empty;

        string? firstToken = ReadToken(line, ref pos);
        if (firstToken is null)
        {
            return false;
        }

        string keyType;
        if (SupportedKeyTypes.Contains(firstToken))
        {
            keyType = firstToken;
        }
        else
        {
            // Leading options field (may include quoted strings with spaces).
            options = firstToken;
            string? nextToken = ReadToken(line, ref pos);
            if (nextToken is null || !SupportedKeyTypes.Contains(nextToken))
            {
                return false;
            }

            keyType = nextToken;
        }

        string? keyBase64 = ReadToken(line, ref pos);
        if (string.IsNullOrWhiteSpace(keyBase64))
        {
            return false;
        }

        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(keyBase64);
            if (blob.Length < 16)
            {
                return false;
            }
        }
        catch (FormatException)
        {
            return false;
        }

        string fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
        string comment = pos < line.Length ? line[pos..].Trim() : string.Empty;

        entry = new AuthorizedKeyEntry(lineNumber, options, keyType, keyBase64, fingerprint, comment, line);
        return true;
    }

    private static string? ReadToken(string line, ref int pos)
    {
        while (pos < line.Length && char.IsWhiteSpace(line[pos]))
        {
            pos++;
        }

        if (pos >= line.Length)
        {
            return null;
        }

        int start = pos;
        bool inQuotes = false;
        bool escaped = false;
        while (pos < line.Length)
        {
            char c = line[pos];
            if (escaped)
            {
                escaped = false;
                pos++;
                continue;
            }

            if (c == '\\' && inQuotes)
            {
                escaped = true;
                pos++;
                continue;
            }

            if (c == '"')
            {
                inQuotes = !inQuotes;
                pos++;
                continue;
            }

            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                break;
            }

            pos++;
        }

        return line[start..pos];
    }

    internal static async Task<SshClient> OpenConnectedClientAsync(
        SshConnectionParams connParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct)
    {
        var pinned = await SshConnectionFactory.ResolveHostKeyAsync(
                connParams,
                hostKeyStore,
                verifier,
                ct)
            .ConfigureAwait(false);

        var client = SshConnectionFactory.CreateSshClient(connParams);
        try
        {
            SshConnectionFactory.AttachPinnedHostKeyVerification(client, connParams, pinned);

            await SshConnectionFactory.ConnectWithTransportBoundAsync(
                    client,
                    connParams,
                    token => SshConnectionFactory.ConnectWithCancellationAsync(client, token),
                    ct)
                .ConfigureAwait(false);

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal static async Task<(int? ExitStatus, string Output, string Error)> RunCommandOnClientAsync(
        SshClient client,
        string commandText,
        CancellationToken ct)
    {
        using var cmd = client.CreateCommand(commandText);
        cmd.CommandTimeout = CommandTimeout;
        var ar = cmd.BeginExecute();
        using var reg = ct.Register(static state =>
        {
            try { ((SshCommand)state!).CancelAsync(); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }, cmd);
        string output = await Task<string>.Factory.FromAsync(ar, cmd.EndExecute).ConfigureAwait(false);
        return (cmd.ExitStatus, output ?? string.Empty, cmd.Error ?? string.Empty);
    }

    internal static SshAuthorizedKeysListResult ParseListResponse(int? exitStatus, string output, string error)
    {
        if (output.Contains(SymlinkRefusedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysListResult(
                false,
                [],
                "Remote authorized_keys is a symbolic link.",
                SshAuthorizedKeysErrorCode.SymlinkRefused);
        }

        if (exitStatus != 0)
        {
            string err = string.IsNullOrWhiteSpace(error)
                ? $"Remote command exited with status {exitStatus}."
                : error.Trim();
            return new SshAuthorizedKeysListResult(
                false,
                [],
                err,
                SshAuthorizedKeysErrorCode.RemoteCommandFailed);
        }

        return new SshAuthorizedKeysListResult(true, ParseLines(output));
    }

    /// <summary>
    /// Parses the output of <see cref="BuildListCommand(AuthorizedKeysFileSet, string)"/>: every key line is attributed to the
    /// file of its section, a later file that is a symbolic link or cannot be read is reported instead of read, and
    /// only a marker carrying this call's nonce counts: a line inside a file can never move a section.
    /// </summary>
    internal static SshAuthorizedKeysListResult ParseListResponse(
        int? exitStatus,
        string output,
        string error,
        AuthorizedKeysFileSet files,
        string nonce)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(nonce);

        string[] outputLines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (exitStatus != 0)
        {
            // The first file being a symbolic link is announced by a marker carrying the nonce, on its own line:
            // a key comment that merely contains the plain marker text does not count.
            if (exitStatus == 1
                && outputLines.Any(l => string.Equals(l.TrimEnd(), $"{SymlinkRefusedMarker}_{nonce}", StringComparison.Ordinal)))
            {
                return new SshAuthorizedKeysListResult(
                    false,
                    [],
                    "Remote authorized_keys is a symbolic link.",
                    SshAuthorizedKeysErrorCode.SymlinkRefused);
            }

            string err = string.IsNullOrWhiteSpace(error)
                ? $"Remote command exited with status {exitStatus}."
                : error.Trim();
            return new SshAuthorizedKeysListResult(false, [], err, SshAuthorizedKeysErrorCode.RemoteCommandFailed);
        }

        // Text before any section marker (a plain single-file answer) belongs to the first file.
        var contents = new Dictionary<int, StringBuilder> { [0] = new StringBuilder() };
        var symlinks = new HashSet<int>();
        var unreadable = new HashSet<int>();
        int current = 0;
        int last = -1;
        foreach (string rawLine in outputLines)
        {
            if (TryParseSectionLine(rawLine, nonce, out int index, out string kind))
            {
                bool inRange = index >= 0 && index < files.RelativePaths.Count;
                bool isNote = kind is SectionUnreadable or SectionTruncated;

                // A note (unreadable, truncated) must repeat the section it belongs to, once. A new section must
                // come strictly later; the first one is the plain index 0; the first file is never a symlink here
                // (that case fails the whole command with its own marker).
                bool valid = inRange
                    && (isNote
                        ? index == current && last >= 0 && contents.ContainsKey(index) && !unreadable.Contains(index)
                        : index > last && (last >= 0 || (index == 0 && kind == SectionPlain)));
                if (!valid)
                {
                    return new SshAuthorizedKeysListResult(
                        false,
                        [],
                        "The remote listing is malformed.",
                        SshAuthorizedKeysErrorCode.RemoteCommandFailed);
                }

                if (isNote)
                {
                    unreadable.Add(index);
                    continue;
                }

                last = index;
                current = index;
                if (kind == SectionSymlink)
                {
                    symlinks.Add(index);
                }
                else
                {
                    contents[index] = new StringBuilder();
                }

                continue;
            }

            if (contents.TryGetValue(current, out StringBuilder? section))
            {
                section.Append(rawLine).Append('\n');
            }
        }

        var entries = new List<AuthorizedKeyEntry>();
        var inspected = new List<string>();
        var notInspected = new List<string>();
        for (int index = 0; index < files.RelativePaths.Count; index++)
        {
            string relative = files.RelativePaths[index];
            string display = index < files.DisplayPaths.Count ? files.DisplayPaths[index] : relative;
            if (symlinks.Contains(index) || unreadable.Contains(index))
            {
                notInspected.Add(display);
                continue;
            }

            inspected.Add(display);
            if (!contents.TryGetValue(index, out StringBuilder? content))
            {
                continue;
            }

            foreach (AuthorizedKeyEntry parsed in ParseLines(content.ToString()))
            {
                entries.Add(parsed with { SourceFile = relative, SourceFileDisplay = display });
            }
        }

        return new SshAuthorizedKeysListResult(true, entries)
        {
            InspectedFiles = inspected,
            FilesSource = files.Source,
            NotInspected = notInspected
        };
    }

    private const string SectionPlain = "";
    private const string SectionSymlink = "SYMLINK";
    private const string SectionUnreadable = "UNREADABLE";
    private const string SectionTruncated = "TRUNCATED";

    private static bool TryParseSectionLine(string line, string nonce, out int index, out string kind)
    {
        index = -1;
        kind = SectionPlain;
        string trimmed = line.TrimEnd();
        string prefix = $"{FileSectionMarker}_{nonce} ";
        if (!trimmed.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        string[] fields = trimmed[prefix.Length..].Split(' ');
        if (fields.Length is < 1 or > 2
            || !int.TryParse(fields[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index))
        {
            return false;
        }

        if (fields.Length == 2)
        {
            if (!string.Equals(fields[1], SectionSymlink, StringComparison.Ordinal)
                && !string.Equals(fields[1], SectionUnreadable, StringComparison.Ordinal)
                && !string.Equals(fields[1], SectionTruncated, StringComparison.Ordinal))
            {
                return false;
            }

            kind = fields[1];
        }

        return true;
    }

    internal static SshAuthorizedKeysMutationResult ParseAddResponse(int? exitStatus, string output, string error)
    {
        if (output.Contains(SymlinkRefusedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Remote authorized_keys is a symbolic link.",
                ErrorCode: SshAuthorizedKeysErrorCode.SymlinkRefused);
        }

        if (exitStatus == 0 && output.Contains(KeyExistsMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(true, AlreadyPresent: true);
        }

        if (exitStatus == 0 && output.Contains(KeyAddedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(true, AlreadyPresent: false);
        }

        string err = string.IsNullOrWhiteSpace(error)
            ? $"Remote command exited with status {exitStatus}."
            : error.Trim();
        return new SshAuthorizedKeysMutationResult(
            false,
            ErrorMessage: err,
            ErrorCode: SshAuthorizedKeysErrorCode.RemoteCommandFailed,
            ExitStatus: exitStatus);
    }

    internal static SshAuthorizedKeysMutationResult ParseRemoveResponse(int? exitStatus, string output, string error)
    {
        if (output.Contains(SymlinkRefusedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Remote authorized_keys is a symbolic link.",
                ErrorCode: SshAuthorizedKeysErrorCode.SymlinkRefused);
        }

        if (output.Contains(LastKeyRefusedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Cannot remove the last remaining key without confirmation.",
                ErrorCode: SshAuthorizedKeysErrorCode.LastKeyProtected);
        }

        if (output.Contains(NoAwkMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "awk is not available on the remote host.",
                ErrorCode: SshAuthorizedKeysErrorCode.NoAwk);
        }

        if (output.Contains(KeyNotFoundMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "The key was not found in remote authorized_keys; nothing was removed.",
                ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound);
        }

        if (exitStatus == 0 && output.Contains(KeyRemovedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(true);
        }

        if (exitStatus == 0)
        {
            // The remote shell ran nothing useful (for example base64 is missing, so sh read an empty script):
            // it exits 0 without printing any marker. Nothing was removed.
            return new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "The remote shell returned no result; nothing was removed.",
                ErrorCode: SshAuthorizedKeysErrorCode.NoRemoteResult,
                ExitStatus: exitStatus);
        }

        string err = string.IsNullOrWhiteSpace(error)
            ? $"Remote command exited with status {exitStatus}."
            : error.Trim();
        return new SshAuthorizedKeysMutationResult(
            false,
            ErrorMessage: err,
            ErrorCode: SshAuthorizedKeysErrorCode.RemoteCommandFailed,
            ExitStatus: exitStatus);
    }

    /// <summary>
    /// Adds a public key and refreshes the remote key list over a single SSH connection so users with
    /// interactive 2FA, hardware FIDO2 keys, or signing confirmation prompts authenticate once.
    /// </summary>
    public static async Task<(SshAuthorizedKeysMutationResult Mutation, SshAuthorizedKeysListResult? List)> AddKeyAndListAsync(
        SshConnectionParams connParams,
        string publicKeyLine,
        string? options,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!SshPublicKeyDeployer.TryValidatePublicKeyLine(publicKeyLine, out string normalizedKey))
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Invalid OpenSSH public key line.",
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidPublicKey), null);
        }

        if (!TryValidateOptions(options, out string normalizedOptions))
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Invalid authorized_keys options.",
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidOptions), null);
        }

        try
        {
            using var client = await OpenConnectedClientAsync(connParams, hostKeyStore, verifier, ct).ConfigureAwait(false);
            AuthorizedKeysFileSet files = await ResolveFilesAsync(client, ct).ConfigureAwait(false);
            if (files.PrimaryPath is null)
            {
                return (FilesDisabledMutation(), null);
            }

            // Look first, on this same connection: a key that is already there is never appended a second time,
            // and one that is there with other options is reported instead of silently kept.
            SshAuthorizedKeysListResult before = await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false);
            if (!before.Success)
            {
                return (MutationFromListFailure(before), null);
            }

            switch (AuthorizedKeysAddPlanner.Classify(before.Entries, normalizedKey, normalizedOptions))
            {
                case AuthorizedKeysAddClassification.AlreadyPresent:
                    return (new SshAuthorizedKeysMutationResult(true, AlreadyPresent: true), before);
                case AuthorizedKeysAddClassification.PresentWithOtherOptions:
                    return (new SshAuthorizedKeysMutationResult(true) { PresentWithOtherOptions = true }, before);
            }

            var (exitStatus, output, error) = await RunCommandOnClientAsync(
                client,
                BuildAddKeyCommand(normalizedKey, normalizedOptions, files.RelativePaths),
                ct).ConfigureAwait(false);
            var mutation = ParseAddResponse(exitStatus, output, error);
            if (!mutation.Success)
            {
                return (mutation, null);
            }

            return (mutation, await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: ex.Message,
                ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, connParams)
            }, null);
        }
    }

    /// <summary>
    /// Replaces the lines that carry a key by one restricted line (the requested options), over a single connection.
    /// The first file is rewritten in one atomic swap; a copy of the key in any other inspected file is removed
    /// only after that succeeded. A key that is absent is simply added; one that already has exactly these
    /// options is left alone.
    /// </summary>
    public static async Task<(SshAuthorizedKeysMutationResult Mutation, SshAuthorizedKeysListResult? List)> ReplaceKeyAndListAsync(
        SshConnectionParams connParams,
        string publicKeyLine,
        string? options,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!SshPublicKeyDeployer.TryValidatePublicKeyLine(publicKeyLine, out string normalizedKey))
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Invalid OpenSSH public key line.",
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidPublicKey), null);
        }

        if (!TryValidateOptions(options, out string normalizedOptions) || normalizedOptions.Length == 0)
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "Invalid authorized_keys options.",
                ErrorCode: SshAuthorizedKeysErrorCode.InvalidOptions), null);
        }

        try
        {
            using var client = await OpenConnectedClientAsync(connParams, hostKeyStore, verifier, ct).ConfigureAwait(false);
            AuthorizedKeysFileSet files = await ResolveFilesAsync(client, ct).ConfigureAwait(false);
            if (files.PrimaryPath is null)
            {
                return (FilesDisabledMutation(), null);
            }

            SshAuthorizedKeysListResult before = await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false);
            if (!before.Success)
            {
                return (MutationFromListFailure(before), null);
            }

            AuthorizedKeysAddClassification plan = AuthorizedKeysAddPlanner.Classify(before.Entries, normalizedKey, normalizedOptions);
            if (plan == AuthorizedKeysAddClassification.AlreadyPresent)
            {
                return (new SshAuthorizedKeysMutationResult(true, AlreadyPresent: true), before);
            }

            // Writing to a first file that could not be read would not be a replacement: refuse before any change.
            SshAuthorizedKeysMutationResult? refused = RefuseWhenPrimaryNotInspected(files, before.NotInspected);
            if (refused is not null)
            {
                return (refused, before);
            }

            string[] parts = normalizedKey.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            string keyType = parts[0];
            string keyBase64 = parts[1];
            string newLine = $"{normalizedOptions} {normalizedKey}";
            string primary = files.PrimaryPath;

            if (plan == AuthorizedKeysAddClassification.Absent)
            {
                var (addExit, addOut, addErr) = await RunCommandOnClientAsync(
                    client,
                    BuildAddKeyCommand(normalizedKey, normalizedOptions, files.RelativePaths),
                    ct).ConfigureAwait(false);
                var added = ParseAddResponse(addExit, addOut, addErr);
                return (added, added.Success ? await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false) : null);
            }

            List<string> removedFrom = [];
            bool inPrimary = before.Entries.Any(e =>
                string.Equals(e.SourceFile, primary, StringComparison.Ordinal)
                && string.Equals(e.KeyType, keyType, StringComparison.Ordinal)
                && string.Equals(e.KeyBase64, keyBase64, StringComparison.Ordinal));

            SshAuthorizedKeysMutationResult firstStep;
            if (inPrimary)
            {
                var (exit, output, error) = await RunCommandOnClientAsync(
                    client,
                    BuildReplaceKeyCommand(keyType, keyBase64, newLine, primary),
                    ct).ConfigureAwait(false);
                firstStep = ParseReplaceResponse(exit, output, error);
                if (firstStep.Success)
                {
                    removedFrom.Add(primary);
                }
            }
            else
            {
                // The key is only in other files: the "already there" check looks at the first file alone, or it
                // would find the old copy and write nothing before that copy is removed.
                var (exit, output, error) = await RunCommandOnClientAsync(
                    client,
                    BuildAddKeyCommand(normalizedKey, normalizedOptions, [primary]),
                    ct).ConfigureAwait(false);
                firstStep = ParseAddResponse(exit, output, error);
            }

            if (!firstStep.Success)
            {
                return (firstStep, null);
            }

            // The new line is in place: the same key may now leave the other files, where it would still be read.
            foreach (string other in files.RelativePaths.Skip(1))
            {
                bool inOther = before.Entries.Any(e =>
                    string.Equals(e.SourceFile, other, StringComparison.Ordinal)
                    && string.Equals(e.KeyType, keyType, StringComparison.Ordinal)
                    && string.Equals(e.KeyBase64, keyBase64, StringComparison.Ordinal));
                if (!inOther)
                {
                    continue;
                }

                var (exit, output, error) = await RunCommandOnClientAsync(
                    client,
                    BuildReplaceOtherFileRemoval(keyType, keyBase64, files, other),
                    ct).ConfigureAwait(false);
                var removal = ParseRemoveResponse(exit, output, error);
                if (!removal.Success)
                {
                    return (
                        ReplacePartial(removal, removedFrom, files, primary, other),
                        await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false));
                }

                removedFrom.Add(other);
            }

            return (
                ReplaceSuccess(removedFrom, before.NotInspected),
                await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: ex.Message,
                ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, connParams)
            }, null);
        }
    }

    // Removing the old copy from another file may leave that file empty. That is only fine when the server really
    // reads every inspected file (the new line is in the first one); with a guessed file set the guard stays on and a
    // refusal is reported as a partial result.
    internal static bool ReplaceMayEmptyOtherFile(AuthorizedKeysFileSet files)
        => files.Source == AuthorizedKeysFileSource.Effective;

    // The command that removes the old copy of the key from another file once the new line is written.
    internal static string BuildReplaceOtherFileRemoval(string keyType, string keyBase64, AuthorizedKeysFileSet files, string other)
        => BuildRemoveKeyCommand(keyType, keyBase64, ReplaceMayEmptyOtherFile(files), exactRawLine: null, relativePath: other);

    // A replacement that wrote the new line: files that could not be read may still hold the old line, so they are named.
    internal static SshAuthorizedKeysMutationResult ReplaceSuccess(IReadOnlyList<string> removedFrom, IReadOnlyList<string> notInspected)
        => new(true) { RemovedFrom = removedFrom, NotInspected = notInspected };

    // The new line was written but removing the old copy from another file was refused or failed: say where each is.
    internal static SshAuthorizedKeysMutationResult ReplacePartial(
        SshAuthorizedKeysMutationResult removal,
        IReadOnlyList<string> removedFrom,
        AuthorizedKeysFileSet files,
        string primary,
        string other)
        => removal with
        {
            RemovedFrom = removedFrom,
            WrittenToDisplay = DisplayOf(files, primary),
            KeptInDisplay = DisplayOf(files, other)
        };

    private static string DisplayOf(AuthorizedKeysFileSet files, string relative)
    {
        int index = files.RelativePaths.ToList().IndexOf(relative);
        return index >= 0 && index < files.DisplayPaths.Count ? files.DisplayPaths[index] : relative;
    }

    // The first file receives the new line. When it could not be read (too large, unreadable) nothing is written.
    internal static SshAuthorizedKeysMutationResult? RefuseWhenPrimaryNotInspected(
        AuthorizedKeysFileSet files,
        IReadOnlyList<string> notInspected)
        => files.PrimaryPath is { } primary && notInspected.Contains(DisplayOf(files, primary), StringComparer.Ordinal)
            ? new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: "The first authorized_keys file could not be inspected; nothing was changed.",
                ErrorCode: SshAuthorizedKeysErrorCode.RemoteCommandFailed)
            { NotInspected = notInspected, PrimaryFileNotInspected = true }
            : null;

    internal static SshAuthorizedKeysMutationResult ParseReplaceResponse(int? exitStatus, string output, string error)
    {
        if (exitStatus == 0
            && output.Contains(KeyReplacedMarker, StringComparison.Ordinal)
            && !output.Contains(SymlinkRefusedMarker, StringComparison.Ordinal))
        {
            return new SshAuthorizedKeysMutationResult(true);
        }

        // Every refusal marker maps exactly as for a removal; only the success marker differs.
        return ParseRemoveResponse(exitStatus, output.Replace(KeyReplacedMarker, string.Empty, StringComparison.Ordinal), error);
    }

    /// <summary>Resolves the files sshd reads for this user on an open connection; any doubt falls back to the defaults.</summary>
    internal static async Task<AuthorizedKeysFileSet> ResolveFilesAsync(SshClient client, CancellationToken ct)
    {
        try
        {
            var (_, output, _) = await RunCommandOnClientAsync(client, AuthorizedKeysFileResolver.ResolveCommand, ct)
                .ConfigureAwait(false);
            return AuthorizedKeysFileResolver.Parse(output);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or InvalidOperationException or IOException or ObjectDisposedException)
        {
            return AuthorizedKeysFileSet.Default;
        }
    }

    internal static async Task<SshAuthorizedKeysListResult> ListFilesOnClientAsync(
        SshClient client,
        AuthorizedKeysFileSet files,
        CancellationToken ct)
    {
        if (files.RelativePaths.Count == 0)
        {
            return new SshAuthorizedKeysListResult(true, [])
            {
                InspectedFiles = [],
                FilesSource = files.Source
            };
        }

        string nonce = NewListNonce();
        var (listExit, listOut, listErr) = await RunCommandOnClientAsync(client, BuildListCommand(files, nonce), ct)
            .ConfigureAwait(false);
        return ParseListResponse(listExit, listOut, listErr, files, nonce);
    }

    // The files inspected next to the one being worked on whose keys also count for its last-key guard
    // (AuthorizedKeysScopeRules.CountsForLastKey).
    internal static IReadOnlyList<string>? OtherFilesInLastKeyScope(AuthorizedKeysFileSet files, string currentFile)
    {
        if (!files.RelativePaths.Contains(currentFile))
        {
            return null;
        }

        List<string> others = files.RelativePaths
            .Where(p => !string.Equals(p, currentFile, StringComparison.Ordinal)
                && AuthorizedKeysScopeRules.CountsForLastKey(currentFile, p, files.Source))
            .ToList();
        return others.Count == 0 ? null : others;
    }

    private static SshAuthorizedKeysMutationResult WithRemovedFrom(SshAuthorizedKeysMutationResult mutation, string? file)
        => mutation.Success
            ? mutation with { RemovedFrom = [file ?? AuthorizedKeysFileResolver.DefaultPrimaryPath] }
            : mutation;

    private static SshAuthorizedKeysMutationResult FilesDisabledMutation()
        => new(
            false,
            ErrorMessage: "The server does not read any authorized_keys file (AuthorizedKeysFile is none).",
            ErrorCode: SshAuthorizedKeysErrorCode.FilesDisabled);

    private static SshAuthorizedKeysMutationResult MutationFromListFailure(SshAuthorizedKeysListResult failed)
        => new(false, ErrorMessage: failed.ErrorMessage, ErrorCode: failed.ErrorCode);

    /// <summary>
    /// Removes a key and refreshes the remote key list over a single SSH connection.
    /// </summary>
    public static async Task<(SshAuthorizedKeysMutationResult Mutation, SshAuthorizedKeysListResult? List)> RemoveKeyAndListAsync(
        SshConnectionParams connParams,
        string keyType,
        string keyBase64,
        bool allowRemoveLastKey,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default,
        string? exactRawLine = null,
        string? authorizedKeysFile = null)
    {
        ArgumentNullException.ThrowIfNull(connParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!TryBuildRemoveCommand(
                keyType,
                keyBase64,
                allowRemoveLastKey,
                exactRawLine,
                authorizedKeysFile,
                null,
                out string commandText,
                out SshAuthorizedKeysMutationResult? invalid))
        {
            return (invalid!, null);
        }

        try
        {
            using var client = await OpenConnectedClientAsync(connParams, hostKeyStore, verifier, ct).ConfigureAwait(false);
            AuthorizedKeysFileSet files = await ResolveFilesAsync(client, ct).ConfigureAwait(false);
            if (authorizedKeysFile is not null)
            {
                IReadOnlyList<string>? others = OtherFilesInLastKeyScope(files, authorizedKeysFile);
                if (others is not null
                    && !TryBuildRemoveCommand(
                        keyType,
                        keyBase64,
                        allowRemoveLastKey,
                        exactRawLine,
                        authorizedKeysFile,
                        others,
                        out commandText,
                        out invalid))
                {
                    return (invalid!, null);
                }
            }

            var (exitStatus, output, error) = await RunCommandOnClientAsync(client, commandText, ct)
                .ConfigureAwait(false);
            var mutation = WithRemovedFrom(ParseRemoveResponse(exitStatus, output, error), authorizedKeysFile);
            if (!mutation.Success && mutation.ErrorCode != SshAuthorizedKeysErrorCode.KeyNotFound)
            {
                return (mutation, null);
            }

            // A key that was not there still gets a fresh list: the caller's view of the file is stale.
            return (mutation, await ListFilesOnClientAsync(client, files, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: ex.Message,
                ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, connParams)
            }, null);
        }
    }
}
