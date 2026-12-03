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

namespace Heimdall.Core.Ssh;

/// <summary>
/// Pure parser for clear OpenSSH known_hosts entries.
/// </summary>
public static class KnownHostsParser
{
    /// <summary>
    /// Hard cap on the length of a single known_hosts line.
    /// Lines longer than this are rejected with a <see cref="KnownHostsDiagnosticCode.MalformedLine"/>
    /// diagnostic, defending against malicious or corrupted files attempting
    /// to exhaust memory with one giant line.
    /// </summary>
    public const int MaxLineLength = 65_536;

    /// <summary>
    /// Hard cap on the size in bytes of a known_hosts file accepted by the
    /// streaming importer. Files larger than this are rejected entirely.
    /// </summary>
    public const long MaxFileSizeBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Diagnostic context value used when a single line exceeds <see cref="MaxLineLength"/>.
    /// </summary>
    public const string LineTooLongContext = "line too long";

    /// <summary>Smallest key blob accepted on an <c>@cert-authority</c> or <c>@revoked</c> line.</summary>
    private const int MinPolicyKeyBlobLength = 16;

    /// <summary>
    /// Set of host key algorithms recognized by the importer. Kept internal
    /// to prevent ad-hoc mutation; consumers in other assemblies use
    /// <see cref="IsSupportedKeyType"/> to validate against the same allow-list.
    /// </summary>
    private static readonly IReadOnlySet<string> SupportedKeyTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "ssh-ed25519",
        "ecdsa-sha2-nistp256",
        "ecdsa-sha2-nistp384",
        "ecdsa-sha2-nistp521",
        "ssh-rsa",
        "ssh-dss",
        "sk-ecdsa-sha2-nistp256@openssh.com",
        "sk-ssh-ed25519@openssh.com"
    };

    /// <summary>
    /// Canonicalizes an SSH host key algorithm name to its underlying key type.
    /// The RFC 8332 RSA SHA-2 signature algorithm names (<c>rsa-sha2-256</c>,
    /// <c>rsa-sha2-512</c>) are negotiated over an <c>ssh-rsa</c> key and are
    /// mapped to it. A null value yields an empty string; any other value is
    /// returned unchanged.
    /// </summary>
    public static string CanonicalizeKeyType(string? algorithm)
    {
        return algorithm switch
        {
            "rsa-sha2-256" or "rsa-sha2-512" => "ssh-rsa",
            null => string.Empty,
            _ => algorithm,
        };
    }

    /// <summary>
    /// Returns whether the supplied SSH host key algorithm name is recognized.
    /// RFC 8332 RSA SHA-2 signature algorithm names are accepted as their
    /// underlying <c>ssh-rsa</c> key type. Used by trust services to flag
    /// entries with unrecognized algorithms.
    /// </summary>
    public static bool IsSupportedKeyType(string? algorithm)
    {
        return !string.IsNullOrWhiteSpace(algorithm)
            && SupportedKeyTypes.Contains(CanonicalizeKeyType(algorithm));
    }

    /// <summary>
    /// Whether two host key types stand for the same pin slot of a host: they canonicalize to the
    /// same type, or either one is unknown or unsupported (it cannot be told apart from any other).
    /// Two keys of conflicting types under one host with different fingerprints are a changed key.
    /// </summary>
    public static bool KeyTypesConflict(string? first, string? second)
        => !IsSupportedKeyType(first)
            || !IsSupportedKeyType(second)
            || string.Equals(CanonicalizeKeyType(first), CanonicalizeKeyType(second), StringComparison.Ordinal);

    public static KnownHostsParseResult Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        return Parse(content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n'));
    }

    /// <summary>
    /// Extracts <c>@cert-authority</c> and <c>@revoked</c> policy rules from a <c>known_hosts</c> document.
    /// Identical rules are reported once.
    /// </summary>
    public static KnownHostsPolicyEntries ParsePolicyEntries(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var collector = new PolicyCollector();
        using var reader = new StringReader(content);
        string? rawLine;
        var lineNumber = 0;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (rawLine.Length > MaxLineLength)
            {
                continue;
            }

            var trimmed = rawLine.TrimStart();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            var marker = DetectPolicyMarker(trimmed);
            if (marker == PolicyMarker.None)
            {
                continue;
            }

            TryParsePolicyLine(trimmed, lineNumber, marker, collector, out _);
        }

        return collector.ToEntries();
    }

    private enum PolicyMarker
    {
        None,
        CertAuthority,
        Revoked
    }

    private static PolicyMarker DetectPolicyMarker(string trimmed)
    {
        if (trimmed.StartsWith("@cert-authority ", StringComparison.Ordinal)
            || trimmed.StartsWith("@cert-authority\t", StringComparison.Ordinal))
        {
            return PolicyMarker.CertAuthority;
        }

        if (trimmed.StartsWith("@revoked ", StringComparison.Ordinal)
            || trimmed.StartsWith("@revoked\t", StringComparison.Ordinal))
        {
            return PolicyMarker.Revoked;
        }

        return PolicyMarker.None;
    }

    /// <summary>
    /// Parses one marker line into <paramref name="collector"/>. Returns false, with a short
    /// diagnostic reason, only when the line really fails to parse.
    /// </summary>
    private static bool TryParsePolicyLine(
        string trimmed,
        int lineNumber,
        PolicyMarker marker,
        PolicyCollector collector,
        out string reason)
    {
        reason = string.Empty;
        var fields = trimmed.Split((char[]?)null, 5, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 4)
        {
            reason = $"{fields.Length} fields";
            return false;
        }

        var hostPatterns = fields[1];
        var keyType = fields[2];
        var base64 = fields[3];

        if (!SupportedKeyTypes.Contains(keyType)
            && !OpenSshCertificateParser.IsCertificateKeyType(keyType))
        {
            reason = keyType;
            return false;
        }

        byte[] keyBlob;
        try
        {
            keyBlob = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            reason = "bad base64";
            return false;
        }

        if (keyBlob.Length < MinPolicyKeyBlobLength)
        {
            reason = "key too short";
            return false;
        }

        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(keyBlob);
        var canonicalType = CanonicalizeKeyType(keyType);
        if (marker == PolicyMarker.CertAuthority)
        {
            collector.Add(new KnownHostsCertAuthorityEntry(
                hostPatterns,
                canonicalType,
                fingerprint,
                keyBlob,
                lineNumber));
        }
        else
        {
            collector.Add(new KnownHostsRevokedEntry(
                hostPatterns,
                canonicalType,
                fingerprint,
                lineNumber));
        }

        return true;
    }

    /// <summary>Collects policy rules, keeping the first occurrence of each (patterns, fingerprint) pair.</summary>
    private sealed class PolicyCollector
    {
        private readonly List<KnownHostsCertAuthorityEntry> _certAuthorities = [];
        private readonly List<KnownHostsRevokedEntry> _revokedKeys = [];
        private readonly HashSet<string> _seenCertAuthorities = new(StringComparer.Ordinal);
        private readonly HashSet<string> _seenRevoked = new(StringComparer.Ordinal);

        public void Add(KnownHostsCertAuthorityEntry entry)
        {
            if (_seenCertAuthorities.Add($"{entry.HostPatterns}|{entry.CaFingerprint}"))
            {
                _certAuthorities.Add(entry);
            }
        }

        public void Add(KnownHostsRevokedEntry entry)
        {
            if (_seenRevoked.Add($"{entry.HostPatterns}|{entry.Fingerprint}"))
            {
                _revokedKeys.Add(entry);
            }
        }

        public KnownHostsPolicyEntries ToEntries() => new(_certAuthorities, _revokedKeys);
    }

    /// <summary>
    /// Stream-parse known_hosts from a <see cref="TextReader"/>, line by line.
    /// Use this overload when reading from a file to avoid allocating the
    /// whole content as a managed string.
    /// </summary>
    public static KnownHostsParseResult Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return Parse(EnumerateLines(reader));
    }

    private static IEnumerable<string> EnumerateLines(TextReader reader)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            yield return line;
        }
    }

    public static KnownHostsParseResult Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var entries = new List<KnownHostsRawEntry>();
        var diagnostics = new List<KnownHostsImportDiagnostic>();
        var policyCollector = new PolicyCollector();

        var lineNumber = 0;
        foreach (var rawLine in lines)
        {
            lineNumber++;
            var line = rawLine ?? string.Empty;

            if (line.Length > MaxLineLength)
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    lineNumber,
                    KnownHostsDiagnosticCode.MalformedLine,
                    LineTooLongContext));
                continue;
            }

            var trimmedStart = line.TrimStart();
            if (string.IsNullOrWhiteSpace(trimmedStart) || trimmedStart.StartsWith('#'))
            {
                continue;
            }

            var policyMarker = DetectPolicyMarker(trimmedStart);
            if (policyMarker != PolicyMarker.None)
            {
                if (!TryParsePolicyLine(trimmedStart, lineNumber, policyMarker, policyCollector, out var policyReason))
                {
                    diagnostics.Add(new KnownHostsImportDiagnostic(
                        KnownHostsDiagnosticLevel.Warning,
                        lineNumber,
                        KnownHostsDiagnosticCode.PolicyLineInvalid,
                        policyReason));
                }

                continue;
            }

            var fields = trimmedStart.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 3)
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    lineNumber,
                    KnownHostsDiagnosticCode.MalformedLine,
                    $"{fields.Length} fields"));
                continue;
            }

            var hostsField = fields[0];
            var keyType = fields[1];
            var base64 = fields[2];

            if (!SupportedKeyTypes.Contains(keyType))
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Info,
                    lineNumber,
                    KnownHostsDiagnosticCode.UnsupportedKeyType,
                    keyType));
                continue;
            }

            if (string.Equals(keyType, "ssh-dss", StringComparison.Ordinal))
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    lineNumber,
                    KnownHostsDiagnosticCode.LegacyKeyType,
                    keyType));
            }

            byte[] rawKeyBlob;
            try
            {
                rawKeyBlob = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    lineNumber,
                    KnownHostsDiagnosticCode.MalformedLine,
                    "bad base64"));
                continue;
            }

            // A line whose key-type label disagrees with the type the key blob itself names is refused:
            // the label decides which pin slot the key is stored under, so accepting it would store a key
            // under a type it is not. A blob that names no readable type is left to the other checks.
            var blobKeyType = ReadBlobKeyType(rawKeyBlob);
            if (blobKeyType is not null && !string.Equals(blobKeyType, keyType, StringComparison.Ordinal))
            {
                diagnostics.Add(new KnownHostsImportDiagnostic(
                    KnownHostsDiagnosticLevel.Warning,
                    lineNumber,
                    KnownHostsDiagnosticCode.KeyTypeLabelMismatch,
                    // The blob names the type, so it is shown only when it is a type known here.
                    $"{keyType} / {(SupportedKeyTypes.Contains(blobKeyType) ? blobKeyType : "unknown")}"));
                continue;
            }

            foreach (var token in hostsField.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (string.IsNullOrWhiteSpace(token))
                {
                    continue;
                }

                if (token.StartsWith("|1|", StringComparison.Ordinal))
                {
                    if (!KnownHostsHash.TryParse(token, out _, out _))
                    {
                        diagnostics.Add(new KnownHostsImportDiagnostic(
                            KnownHostsDiagnosticLevel.Warning,
                            lineNumber,
                            KnownHostsDiagnosticCode.MalformedLine,
                            "bad hashed host"));
                        continue;
                    }

                    entries.Add(new KnownHostsRawEntry
                    {
                        Host = token,
                        // Placeholder key part: a hashed line cannot reveal its port, so 22 is not the port.
                        Port = 22,
                        IsHashedHost = true,
                        KeyType = keyType,
                        Base64Key = rawKeyBlob,
                        SourceLineNumber = lineNumber
                    });
                    continue;
                }

                if (token.IndexOfAny(['*', '?', '!', '%']) >= 0)
                {
                    diagnostics.Add(new KnownHostsImportDiagnostic(
                        KnownHostsDiagnosticLevel.Info,
                        lineNumber,
                        KnownHostsDiagnosticCode.UnsupportedHostPattern,
                        token));
                    continue;
                }

                if (!TryParseHostToken(token, out var host, out var port, out var context))
                {
                    diagnostics.Add(new KnownHostsImportDiagnostic(
                        KnownHostsDiagnosticLevel.Info,
                        lineNumber,
                        KnownHostsDiagnosticCode.UnsupportedHostPattern,
                        context));
                    continue;
                }

                entries.Add(new KnownHostsRawEntry
                {
                    Host = host,
                    Port = port,
                    IsHashedHost = false,
                    KeyType = keyType,
                    Base64Key = rawKeyBlob,
                    SourceLineNumber = lineNumber
                });
            }
        }

        return new KnownHostsParseResult(entries, diagnostics, policyCollector.ToEntries());
    }

    /// <summary>
    /// Reads the key type a public key blob starts with (its first length-prefixed string), or null
    /// when the blob is too short or that string is not a printable ASCII name.
    /// </summary>
    private static string? ReadBlobKeyType(byte[] blob)
    {
        const int LengthPrefixBytes = sizeof(uint);
        if (blob.Length < LengthPrefixBytes)
        {
            return null;
        }

        var length = ((uint)blob[0] << 24) | ((uint)blob[1] << 16) | ((uint)blob[2] << 8) | blob[3];
        if (length == 0 || length > blob.Length - LengthPrefixBytes)
        {
            return null;
        }

        var chars = new char[length];
        for (var i = 0; i < chars.Length; i++)
        {
            var b = blob[LengthPrefixBytes + i];
            if (b is < 0x20 or > 0x7E)
            {
                return null;
            }

            chars[i] = (char)b;
        }

        return new string(chars);
    }

    private static bool TryParseHostToken(
        string token,
        out string host,
        out int port,
        out string context)
    {
        host = string.Empty;
        port = 22;
        context = token;

        if (token.StartsWith("[", StringComparison.Ordinal))
        {
            var closing = token.IndexOf(']');
            if (closing <= 0)
            {
                return false;
            }

            host = token[1..closing];
            if (host.Length == 0 || host.Contains("%", StringComparison.Ordinal))
            {
                context = token;
                return false;
            }

            if (closing == token.Length - 1)
            {
                return true;
            }

            if (token[closing + 1] != ':')
            {
                context = token;
                return false;
            }

            var portToken = token[(closing + 2)..];
            if (int.TryParse(portToken, out port) && port is >= 1 and <= 65535)
            {
                return true;
            }

            context = token;
            return false;
        }

        var colonCount = token.Count(ch => ch == ':');
        if (colonCount >= 2)
        {
            if (!IPAddress.TryParse(token, out _))
            {
                context = "invalid multi-colon host token";
                return false;
            }

            host = token;
            port = 22;
            return true;
        }

        if (colonCount == 1)
        {
            context = "bare colon non-IPv6";
            return false;
        }

        host = token;
        port = 22;
        return true;
    }
}
